using System.Collections.Concurrent;
using System.Reflection;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDesigner.FieldConcepts;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.Search.CrossFormSearch;
using EnterpriseForms.Application.Features.Search.FieldSearch;
using EnterpriseForms.Application.Features.Search.Verification;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 (CLAUDE.md Â§11 #13 within ADR-PB-004): search across forms with the Authority stubbed â€” only Authority-approved fields of
/// forms the caller may search take part (protected or unapproved fields never match, whatever a concept mapping says), conditions combine
/// with OR within a form, counts describe searched forms only, limits and snapshot changes are typed failures with no partial result, and
/// concepts of another organization are unknown. The concept-mapping compatibility rules (Confidential/Restricted/encrypted refused) too.
/// </summary>
public sealed class C16CrossFormSearchTests
{
    private static readonly RequestContext Context = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.invalid", "subject", "Tester", "assertion", Guid.CreateVersion7());
    private static readonly Guid FormA = Guid.CreateVersion7();
    private static readonly Guid FormB = Guid.CreateVersion7();
    private static readonly Guid FormHidden = Guid.CreateVersion7();
    private static readonly Guid NameA = Guid.CreateVersion7();
    private static readonly Guid NotesA = Guid.CreateVersion7();
    private static readonly Guid SecretA = Guid.CreateVersion7();
    private static readonly Guid EmailB = Guid.CreateVersion7();
    private static readonly Guid AgeB = Guid.CreateVersion7();
    private static readonly Guid EmailHidden = Guid.CreateVersion7();
    private static readonly Guid EmailConcept = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Rec(Guid form)
    {
        public Guid Id { get; } = Guid.CreateVersion7();
        public Guid Form { get; } = form;
        public bool Complete { get; set; } = true;
        public HashSet<Guid> Unreadable { get; } = [];
        public List<AcceptedFieldValue> Values { get; } = [];

        public Rec Text(Guid field, string value)
        {
            Values.Add(new(field, Guid.CreateVersion7(), null, "String", Text: value));
            return this;
        }

        public Rec Int(Guid field, long value)
        {
            Values.Add(new(field, Guid.CreateVersion7(), null, "Integer", IntegerValue: value));
            return this;
        }
    }

    private sealed class World
    {
        public List<Rec> Records { get; } = [];
        public long Revision { get; set; } = 7;
        public Dictionary<Guid, long> RevisionByForm { get; } = [];
        public List<Guid> CatalogueForms { get; } = [];
        public Dictionary<Guid, Guid> SnapshotForm { get; } = [];
        public HashSet<Guid> InvalidSnapshots { get; } = [];
        public bool InvalidateAll { get; set; }
        public List<(Guid Snapshot, SearchExecutionEvidence Evidence)> Evidence { get; } = [];
        public FieldSearchLimits Limits { get; } = new() { ExecutionEnabled = true };
        public List<FieldConceptMappedField> Mapped { get; } = [];
        public HashSet<Guid> HideFromDirectory { get; } = [];

        /// <summary>What the Authority lists for the caller per form: approved fields only (the secret field is never approved).</summary>
        public Dictionary<Guid, List<AuthoritySearchableField>> Searchable { get; } = new()
        {
            [FormA] = [new(NameA, "Name", "String", ["equals", "startsWith", "contains"], [], 1), new(NotesA, "Notes", "String", ["contains"], [], 1)],
            [FormB] = [new(EmailB, "Email", "String", ["equals", "contains"], [], 1), new(AgeB, "Age", "Integer", ["equals", "greaterThan"], [], 1)],
            [FormHidden] = [],
        };

        public CrossFormSearchHandler Handler()
        {
            var authority = DispatchProxy.Create<IAuthorizationAuthorityClient, PhaseC7ScopeVerificationTests.Stub<IAuthorizationAuthorityClient>>();
            ((PhaseC7ScopeVerificationTests.Stub<IAuthorizationAuthorityClient>)(object)authority).Handler = (method, args) => method.Name switch
            {
                nameof(IAuthorizationAuthorityClient.IssueSearchCatalogueAsync) => Catalogue((SearchCatalogueRequest)args[1]!),
                nameof(IAuthorizationAuthorityClient.VerifyRecordProjectionsAsync) => Verify((VerifyRecordProjectionsRequest)args[1]!),
                nameof(IAuthorizationAuthorityClient.ValidateSearchCatalogueAsync) => Validate((Guid)args[1]!),
                nameof(IAuthorizationAuthorityClient.CheckPermissionsBatchAsync) => Task.FromResult<IReadOnlyList<PermissionDecision>>(((IReadOnlyList<PermissionCheckRequest>)args[1]!).Select(_ => new PermissionDecision(true, null, Revision, Revision, null, Guid.Empty)).ToList()),
                _ => throw new NotSupportedException(method.Name),
            };
            return new CrossFormSearchHandler(Limits, new Policy(this), new TrustedScopeVerifier(authority, new RecordsReader(this), Limits, TimeProvider.System), new FieldSearchAdmission(Limits),
                authority, new Cursors(), new Directory(HideFromDirectory), new Concepts(this), TimeProvider.System);
        }

        private long RevisionOf(Guid form) => RevisionByForm.GetValueOrDefault(form, Revision);

        private Task<SearchCatalogue> Catalogue(SearchCatalogueRequest request)
        {
            CatalogueForms.Add(request.FormDefinitionId);
            var records = Records.Where(r => r.Form == request.FormDefinitionId).ToList();
            if (records.Count > request.MaximumEntries)
            {
                return Task.FromException<SearchCatalogue>(new AuthorityClientException("LIMIT_EXCEEDED", 422, false));
            }

            var snapshot = Guid.CreateVersion7();
            SnapshotForm[snapshot] = request.FormDefinitionId;
            var entries = records.Select(r => new CatalogueEntry(r.Id, 1, r.Id, false, false, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow)).ToList();
            return Task.FromResult(new SearchCatalogue(snapshot, Context.OrganizationId, request.FormDefinitionId, RevisionOf(request.FormDefinitionId), 1, 1, entries, DateTimeOffset.UtcNow.AddMinutes(5), Guid.Empty));
        }

        private Task<CatalogueSnapshotValidation> Validate(Guid snapshot)
        {
            var valid = !InvalidateAll && !InvalidSnapshots.Contains(snapshot);
            return Task.FromResult(new CatalogueSnapshotValidation(snapshot, valid, valid ? null : "AUTHORIZATION_CHANGED", Revision, 1, Guid.Empty));
        }

        private Task<VerifyRecordProjectionsResponse> Verify(VerifyRecordProjectionsRequest request)
        {
            var form = Records.Single(r => r.Id == request.Records[0].FormRecordId).Form;
            return Task.FromResult(new VerifyRecordProjectionsResponse(request.Records.Select(item =>
            {
                var rec = Records.Single(r => r.Id == item.FormRecordId);
                var readable = new List<VerifiedProjectionItem> { new(ManifestItemKind.RecordHeader, rec.Id) };
                readable.AddRange(rec.Values.Where(v => !rec.Unreadable.Contains(v.FieldDefinitionId)).Select(v => new VerifiedProjectionItem(ManifestItemKind.FieldValue, v.ItemId)));
                return new BatchVerificationResult(rec.Id, true, null, 1, rec.Id, rec.Complete, readable);
            }).ToList(), RevisionOf(form), Guid.Empty));
        }

        private sealed class RecordsReader(World world) : IAcceptedRecordItemsReader
        {
            public Task<IReadOnlyList<StagedContentItem>> ReadObservedItemsAsync(Guid formRecordId, Guid committedOperationId, CancellationToken cancellationToken) => throw new NotSupportedException();

            public Task<AcceptedRecordContent> ReadAcceptedContentAsync(Guid formRecordId, Guid committedOperationId, CancellationToken cancellationToken)
            {
                var rec = world.Records.Single(r => r.Id == formRecordId);
                return Task.FromResult(new AcceptedRecordContent([new StagedContentItem(ManifestItemKind.RecordHeader, rec.Id, Convert.ToBase64String(new byte[64]), Convert.ToBase64String(new byte[32]))],
                    new AcceptedRecordHeaderFacts(rec.Form, "Submitted", Guid.Empty, null), rec.Values));
            }
        }

        private sealed class Policy(World world) : IFieldSearchPolicyAuthority
        {
            /// <summary>The Authority's list: forms with approvals for the caller (independent of business form rows).</summary>
            public Task<AuthoritySearchableForms> GetSearchableFormsAsync(DelegatedUserContext user, SearchableFormsQuery query, CancellationToken cancellationToken) =>
                Task.FromResult(new AuthoritySearchableForms(query.OrganizationId, world.Revision, world.Searchable.Where(f => f.Value.Count > 0).Select(f => f.Key).OrderBy(id => id).ToList(), Guid.Empty));

            public Task<AuthorityFieldSearchCapabilities> GetFieldSearchCapabilitiesAsync(DelegatedUserContext user, FieldSearchCapabilitiesQuery query, CancellationToken cancellationToken)
            {
                Assert.Equal(Context.OrganizationId, query.OrganizationId);
                return Task.FromResult(new AuthorityFieldSearchCapabilities(query.FormDefinitionId, true, 1, world.RevisionOf(query.FormDefinitionId), world.Searchable.GetValueOrDefault(query.FormDefinitionId) ?? [], null, Guid.Empty));
            }

            public Task<AuthorityFieldSearchAdministration> GetFieldSearchAdministrationAsync(DelegatedUserContext user, FieldSearchAdministrationQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

            public Task RecordSearchExecutionAsync(DelegatedUserContext user, Guid searchCatalogueSnapshotId, SearchExecutionEvidence evidence, CancellationToken cancellationToken)
            {
                world.Evidence.Add((searchCatalogueSnapshotId, evidence));
                return Task.CompletedTask;
            }
        }

        /// <summary>Concepts of the caller's organization only; an id of another organization is unknown (null).</summary>
        private sealed class Concepts(World world) : IFieldConceptSearchSource
        {
            public Task<IReadOnlyList<FieldConceptSearchEntry>> GetActiveConceptsAsync(Guid organizationId, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<FieldConceptSearchEntry>>([new(EmailConcept, "Email address", "String")]);

            public Task<FieldConceptSearchScope?> GetConceptScopeAsync(Guid organizationId, Guid fieldConceptId, CancellationToken cancellationToken) =>
                Task.FromResult(organizationId == Context.OrganizationId && fieldConceptId == EmailConcept ? new FieldConceptSearchScope(new(EmailConcept, "Email address", "String"), world.Mapped) : null);
        }
    }

    private sealed class Cursors : IOpaqueCursorProtector
    {
        private readonly ConcurrentDictionary<string, string> issued = new();

        public string Protect(string payload, TimeSpan lifetime)
        {
            var handle = Guid.NewGuid().ToString("N");
            issued[handle] = payload;
            return handle;
        }

        public string? Unprotect(string token) => issued.TryGetValue(token, out var payload) ? payload : null;
    }

    private sealed class Directory(HashSet<Guid> hidden) : IRecordDisplayDirectory
    {
        public Task<RecordDisplayNames> GetNamesAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(new RecordDisplayNames(new Dictionary<Guid, string> { [FormA] = "Accused", [FormB] = "Witness", [FormHidden] = "Hidden" }.Where(f => !hidden.Contains(f.Key)).ToDictionary(), new Dictionary<Guid, string>()));

        public string ReferenceFor(Guid formRecordId) => "REC-" + formRecordId.ToString("N")[^8..];
    }

    private static CrossFormSearchRequest FreeText(string text, int pageSize = 25) => new("FreeText", Text: text, PageSize: pageSize);

    private static CrossFormSearchRequest Concept(string op, string value) => new("Concept", FieldConceptId: EmailConcept, Operator: op, Value: value);

    [Fact]
    public async Task FreeTextMatchesAnyApprovedReadableTextFieldAcrossPermittedFormsOnly()
    {
        var world = new World();
        var a1 = new Rec(FormA).Text(NameA, "Jordan Smith");
        var a2 = new Rec(FormA).Text(NotesA, "met jordan at court");
        var a3 = new Rec(FormA).Text(SecretA, "jordan"); // a field the Authority never approved (e.g. Confidential): never matched
        var b1 = new Rec(FormB).Text(EmailB, "JORDAN@example.ca");
        var b2 = new Rec(FormB).Int(AgeB, 41); // an Integer field is not a text field
        var hidden = new Rec(FormHidden).Text(EmailHidden, "jordan"); // a form the caller cannot search
        world.Records.AddRange([a1, a2, a3, b1, b2, hidden]);

        var result = await world.Handler().SearchAsync(Context, FreeText("jordan"), Ct);

        Assert.Equal(new HashSet<Guid> { a1.Id, a2.Id, b1.Id }, result.Items.Select(i => i.FormRecordId).ToHashSet());
        Assert.Equal("Complete", result.Completeness);
        Assert.Equal(CrossFormSearchHandler.ScopeCrossFormVerifiedCode, result.ScopeStatementCode);
        // Only forms with approved fields were enumerated; the hidden form's records were never catalogued, verified or counted.
        Assert.DoesNotContain(FormHidden, world.CatalogueForms);
        Assert.Equal(5L, Convert.ToInt64(result.ScopeStatementParameters!["scopeRecordCount"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(2, Convert.ToInt32(result.ScopeStatementParameters!["searchedFormCount"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.All(world.Evidence, e => Assert.DoesNotContain(SecretA, e.Evidence.FieldDefinitionIds));
        Assert.Equal("Witness", result.Items.Single(i => i.FormRecordId == b1.Id).FormDefinitionName);
    }

    [Fact]
    public async Task CandidateFormsComeFromTheAuthorityNotFromBusinessFormRows()
    {
        // C16-AIR-06: a business-database writer hides form B from the business directory (deleted row or Deleted status). The
        // Authority still lists it, so its matching records are still searched and the result stays truthfully complete.
        var world = new World { HideFromDirectory = { FormB } };
        var b1 = new Rec(FormB).Text(EmailB, "quinn@example.ca");
        world.Records.Add(b1);

        var result = await world.Handler().SearchAsync(Context, FreeText("quinn"), Ct);

        Assert.Equal([b1.Id], result.Items.Select(i => i.FormRecordId));
        Assert.Contains(FormB, world.CatalogueForms);
    }

    [Fact]
    public async Task ConceptSearchUsesOnlyMappedFieldsTheAuthorityApprovedWithTheOperator()
    {
        var world = new World();
        // Mappings are untrusted metadata: a forged mapping to the unapproved secret field and to a field of a form the caller cannot
        // search confers nothing.
        world.Mapped.AddRange([new(FormB, EmailB), new(FormA, SecretA), new(FormHidden, EmailHidden)]);
        var b1 = new Rec(FormB).Text(EmailB, "lee@example.ca");
        var a1 = new Rec(FormA).Text(SecretA, "lee@example.ca");
        var a2 = new Rec(FormA).Text(NameA, "lee@example.ca"); // not mapped to the concept
        var hidden = new Rec(FormHidden).Text(EmailHidden, "lee@example.ca");
        world.Records.AddRange([b1, a1, a2, hidden]);

        var result = await world.Handler().SearchAsync(Context, Concept("equals", "LEE@example.ca"), Ct);

        Assert.Equal([b1.Id], result.Items.Select(i => i.FormRecordId));
        Assert.Equal([FormB], world.CatalogueForms);
        // An operator the approval does not cover selects no field: no form is searched, the answer is complete and empty.
        world.CatalogueForms.Clear();
        var startsWith = await world.Handler().SearchAsync(Context, Concept("startsWith", "lee"), Ct);
        Assert.Empty(startsWith.Items);
        Assert.Empty(world.CatalogueForms);
    }

    [Fact]
    public async Task AnUnreadableValueIsNeitherMatchedNorEvaluated()
    {
        var world = new World();
        // One approved text field, so a record is evaluated only through it (a record without a value of a field is evaluable on it, as in V1).
        world.Searchable[FormA] = [new(NameA, "Name", "String", ["contains"], [], 1)];
        var visible = new Rec(FormA).Text(NameA, "Kim");
        var locked = new Rec(FormA) { Complete = false }.Text(NameA, "Kim");
        locked.Unreadable.Add(NameA);
        world.Records.AddRange([visible, locked]);

        var result = await world.Handler().SearchAsync(Context, FreeText("kim"), Ct);

        Assert.Equal([visible.Id], result.Items.Select(i => i.FormRecordId));
        Assert.Equal(1, world.Evidence.Single(e => world.SnapshotForm[e.Snapshot] == FormA && e.Evidence.EvaluatedRecordCount is not null).Evidence.EvaluatedRecordCount);
    }

    [Fact]
    public async Task LimitsAreTypedFailuresWithNoPartialResult()
    {
        var records = new World { Limits = { MaximumEligibleRecords = 3 } };
        records.Records.AddRange([new Rec(FormA).Text(NameA, "zed"), new Rec(FormA).Text(NameA, "zed"), new Rec(FormB).Text(EmailB, "zed"), new Rec(FormB).Text(EmailB, "zed")]);
        var tooMany = await Assert.ThrowsAsync<SearchException>(() => records.Handler().SearchAsync(Context, FreeText("zed"), Ct));
        Assert.Equal(SearchErrorCodes.VerificationLimit, tooMany.ErrorCode);
        Assert.Equal("records", tooMany.LimitKind);

        var forms = new World { Limits = { MaximumCrossFormSearchedForms = 1 } };
        forms.Records.Add(new Rec(FormA).Text(NameA, "zed"));
        var tooManyForms = await Assert.ThrowsAsync<SearchException>(() => forms.Handler().SearchAsync(Context, FreeText("zed"), Ct));
        Assert.Equal("forms", tooManyForms.LimitKind);
        Assert.Empty(forms.CatalogueForms); // refused before any record was enumerated

        // C16-AIR-18: the candidate limit counts only forms the Authority lists for the caller (two here), not every business form.
        var candidates = new World { Limits = { MaximumCrossFormCandidateForms = 2 } };
        Assert.Equal("Complete", (await candidates.Handler().SearchAsync(Context, FreeText("zed"), Ct)).Completeness);
        var oneCandidate = new World { Limits = { MaximumCrossFormCandidateForms = 1 } };
        Assert.Equal("forms", (await Assert.ThrowsAsync<SearchException>(() => oneCandidate.Handler().SearchAsync(Context, FreeText("zed"), Ct))).LimitKind);

        var fields = new World { Limits = { MaximumCrossFormFieldsPerForm = 1 } };
        Assert.Equal("fields", (await Assert.ThrowsAsync<SearchException>(() => fields.Handler().SearchAsync(Context, FreeText("zed"), Ct))).LimitKind);
    }

    [Fact]
    public async Task AnAuthorizationChangeBetweenFormsOrBeforeTheEndFailsTheWholeSearch()
    {
        var moved = new World();
        moved.RevisionByForm[FormB] = 8; // the second form is read at another authorization revision
        moved.Records.AddRange([new Rec(FormA).Text(NameA, "ash"), new Rec(FormB).Text(EmailB, "ash")]);
        Assert.Equal(SearchErrorCodes.SnapshotChanged, (await Assert.ThrowsAsync<SearchException>(() => moved.Handler().SearchAsync(Context, FreeText("ash"), Ct))).ErrorCode);

        var invalidated = new World { InvalidateAll = true };
        invalidated.Records.AddRange([new Rec(FormA).Text(NameA, "ash"), new Rec(FormB).Text(EmailB, "ash")]);
        Assert.Equal(SearchErrorCodes.SnapshotChanged, (await Assert.ThrowsAsync<SearchException>(() => invalidated.Handler().SearchAsync(Context, FreeText("ash"), Ct))).ErrorCode);
        Assert.DoesNotContain(invalidated.Evidence, e => e.Evidence.Outcome == "COMPLETED");
    }

    [Fact]
    public async Task PagesComeFromTheCursorAndEverySnapshotIsRevalidated()
    {
        var world = new World();
        for (var i = 0; i < 12; i++)
        {
            world.Records.Add(new Rec(i % 2 == 0 ? FormA : FormB).Text(i % 2 == 0 ? NameA : EmailB, "page " + i));
        }

        var handler = world.Handler();
        var paged = await handler.SearchAsync(Context, FreeText("page", pageSize: 10), Ct);
        Assert.NotNull(paged.ContinuationToken);
        Assert.True(CrossFormSearchCursor.IsCrossFormToken(paged.ContinuationToken));
        var second = await handler.PageAsync(Context, paged.ContinuationToken, Ct);
        Assert.Equal(11, second.PageStart);
        Assert.Empty(paged.Items.Select(i => i.FormRecordId).Intersect(second.Items.Select(i => i.FormRecordId)));

        world.InvalidSnapshots.Add(world.SnapshotForm.Keys.Last());
        Assert.Equal(SearchErrorCodes.SnapshotChanged, (await Assert.ThrowsAsync<SearchException>(() => handler.PageAsync(Context, paged.ContinuationToken, Ct))).ErrorCode);
        // Another caller cannot page this result.
        var other = Context with { LocalUserId = Guid.CreateVersion7() };
        Assert.Equal(SearchErrorCodes.SnapshotChanged, (await Assert.ThrowsAsync<SearchException>(() => handler.PageAsync(other, paged.ContinuationToken, Ct))).ErrorCode);
    }

    [Fact]
    public async Task EvidenceIsJournaledPerSnapshotInEntriesOfAtMostFiveFields()
    {
        var world = new World();
        world.Searchable[FormA] = Enumerable.Range(0, 7).Select(i => new AuthoritySearchableField(Guid.CreateVersion7(), "Text " + i, "String", ["contains"], [], 1)).ToList();
        world.Searchable[FormB] = [];
        world.Records.Add(new Rec(FormA).Text(world.Searchable[FormA][6].FieldDefinitionId, "needle"));

        var result = await world.Handler().SearchAsync(Context, FreeText("needle"), Ct);

        Assert.Single(result.Items);
        Assert.Equal(2, world.Evidence.Count);
        Assert.All(world.Evidence, e => Assert.True(e.Evidence.FieldDefinitionIds.Count <= 5 && e.Evidence.Outcome == "COMPLETED"));
        Assert.Equal(7, world.Evidence.Sum(e => e.Evidence.FieldDefinitionIds.Count));
    }

    [Fact]
    public async Task AnotherOrganizationsConceptAndMalformedRequestsAreRefusedBeforeAnyRecordIsRead()
    {
        var world = new World();
        world.Records.Add(new Rec(FormB).Text(EmailB, "x@example.ca"));
        var otherConcept = await Assert.ThrowsAsync<SearchException>(() => world.Handler().SearchAsync(Context, new CrossFormSearchRequest("Concept", FieldConceptId: Guid.CreateVersion7(), Operator: "equals", Value: "x"), Ct));
        Assert.Equal(SearchErrorCodes.RequestInvalid, otherConcept.ErrorCode);
        Assert.Equal(SearchErrorCodes.RequestInvalid, (await Assert.ThrowsAsync<SearchException>(() => world.Handler().SearchAsync(Context, new CrossFormSearchRequest("Everything", Text: "abc"), Ct))).ErrorCode);
        Assert.Equal(SearchErrorCodes.RequestInvalid, (await Assert.ThrowsAsync<SearchException>(() => world.Handler().SearchAsync(Context, FreeText("ab"), Ct))).ErrorCode); // below the minimum length
        Assert.Equal(SearchErrorCodes.OperatorNotSupported, (await Assert.ThrowsAsync<SearchException>(() => world.Handler().SearchAsync(Context, Concept("greaterThan", "x"), Ct))).ErrorCode);
        Assert.Empty(world.CatalogueForms);

        var off = new World { Limits = { ExecutionEnabled = false } };
        Assert.Equal(SearchUnavailableReasons.TrustedSearchNotEnabled, (await Assert.ThrowsAsync<SearchException>(() => off.Handler().SearchAsync(Context, FreeText("abc"), Ct))).UnavailableReason);
    }

    [Theory]
    [InlineData("Confidential", "ApplicationEncrypted", "FIELD_CONCEPT_FIELD_PROTECTED")]
    [InlineData("Restricted", "ApplicationEncrypted", "FIELD_CONCEPT_FIELD_PROTECTED")]
    [InlineData("Internal", "ApplicationEncrypted", "FIELD_CONCEPT_FIELD_PROTECTED")]
    public void AProtectedFieldIsNeverMappedToAConcept(string classification, string protection, string reason)
    {
        var field = new FieldDefinition { FieldDataType = "String", FieldClassification = classification, FieldProtectionMode = protection };
        var refused = Assert.Throws<BusinessException>(() => FieldConceptHandlers.RequireCompatible(field, new FieldConcept { ConceptDataType = "String" }));
        Assert.Equal("FIELD_CONCEPT_NOT_COMPATIBLE", refused.ErrorCode);
        Assert.Equal(reason, refused.Reason!.ReasonCode);
    }

    [Fact]
    public void OnlyAnActiveConceptOfTheSameTypeAcceptsAPublicOrInternalStandardField()
    {
        FieldConceptHandlers.RequireCompatible(new FieldDefinition { FieldDataType = "String", FieldClassification = "Public" }, new FieldConcept { ConceptDataType = "String" });
        FieldConceptHandlers.RequireCompatible(new FieldDefinition { FieldDataType = "Date", FieldClassification = "Internal" }, new FieldConcept { ConceptDataType = "Date" });
        Assert.Equal("FIELD_CONCEPT_TYPE_MISMATCH", Assert.Throws<BusinessException>(() => FieldConceptHandlers.RequireCompatible(new FieldDefinition { FieldDataType = "Integer", FieldClassification = "Public" }, new FieldConcept { ConceptDataType = "String" })).Reason!.ReasonCode);
        Assert.Equal("FIELD_CONCEPT_RETIRED", Assert.Throws<BusinessException>(() => FieldConceptHandlers.RequireCompatible(new FieldDefinition { FieldDataType = "String", FieldClassification = "Public" }, new FieldConcept { ConceptDataType = "String", ConceptLifecycleStatus = FieldConceptLifecycle.Retired })).Reason!.ReasonCode);
    }
}
