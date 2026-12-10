using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.OrganizationOffboarding;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C17 (OD-AI-17): the Worker's offboarding disposition runs the retention purge engine at organization scope with the case id as the idempotent
/// operation, reports only a complete result (count-only) and nothing at all without the engine; one failing case never blocks another.
/// </summary>
public sealed class C17OffboardingDispositionTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Case = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnAuthorizedDispositionRunsTheRealEngineAtOrganizationScopeAndReportsOnlyWhenComplete()
    {
        // C17 integration: the real retention purge engine (in-memory business store); the Authority answers for the case id only once two
        // platform operators authorized its disposition (AuthorizationAuthority.Tests covers that acceptance on the Authority side).
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var archived = w.AddArchivedRecord(ageDays: 1);
        var second = w.AddArchivedRecord(ageDays: 1);
        var held = w.AddArchivedRecord(ageDays: 1);
        var foreign = w.AddArchivedRecord(ageDays: 1, organization: C16RetentionWorld.OtherOrganization);
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new Contracts.Features.PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Matter retained past offboarding", true), Ct);
        var authority = new FakeAuthority { Pending = [new(Case, org, DateTimeOffset.UtcNow)] };
        var runner = new OffboardingDispositionRunner(authority, w.Engine);

        // Not (yet) an Approved authorization at the Authority: nothing is disposed and nothing is reported.
        var refused = await runner.RunOnceAsync(Ct);
        Assert.Contains(nameof(AuthorityClientException), refused.FailureKinds);
        Assert.Empty(authority.Reports);
        Assert.Empty(w.Authority.PurgeCalls);
        Assert.Equal("Archived", archived.RecordStatus);

        // The Authority's answer for a case in the disposition-authorized stage: basis OrganizationOffboarding, proposed by the requesting
        // owner, decided by the platform operator who completed the two-operator stage.
        var now = DateTimeOffset.UtcNow;
        w.Authority.Authorizations[Case] = new AuthorityRetentionPurgeAuthorization(Case, org, RetentionDispositionBases.OrganizationOffboarding, "Approved", new string('b', 64),
            C16RetentionWorld.Owner, now, Guid.CreateVersion7(), now, now.AddDays(30), "Organization", null, RetentionCategories.Configurable, []);

        // A partial run (one item per call) resumes by operation id and reports nothing until it is complete.
        w.Options.ItemsPerCall = 1;
        var first = await runner.RunOnceAsync(Ct);
        Assert.Equal((1, 0, 1), (first.Pending, first.Reported, first.Resumable));
        Assert.Empty(authority.Reports);
        w.Options.ItemsPerCall = 200;
        var last = await runner.RunOnceAsync(Ct);
        Assert.Equal(1, last.Reported);

        // Organization scope, no retention period under offboarding, current holds observed, another organization untouched.
        Assert.Equal(("Deleted", "Deleted", "Archived", "Archived"), (archived.RecordStatus, second.RecordStatus, held.RecordStatus, foreign.RecordStatus));
        Assert.DoesNotContain(foreign.FormRecordId, w.Authority.PurgeCalls);
        var report = Assert.Single(authority.Reports);
        Assert.Equal(Case, report.CaseId);
        Assert.True(report.Command.IsComplete);
        var records = report.Command.Categories.Single(c => c.CategoryName == RetentionCategories.ArchivedRecords);
        Assert.Equal((2, 1), (records.DeletedCount, records.RetainedByLegalHoldCount));
        Assert.True(report.Command.Categories.Single(c => c.CategoryName == RetentionCategories.ImmutableSecurityEvidence).RetainedByImmutableAuditPolicyCount > 0);
    }

    private static void Approve(C16RetentionWorld w)
    {
        var now = DateTimeOffset.UtcNow;
        w.Authority.Authorizations[Case] = new AuthorityRetentionPurgeAuthorization(Case, C16RetentionWorld.Organization, RetentionDispositionBases.OrganizationOffboarding, "Approved", new string('b', 64),
            C16RetentionWorld.Owner, now, Guid.CreateVersion7(), now, now.AddDays(30), "Organization", null, RetentionCategories.Configurable, []);
    }

    private static RetentionCategoryDisposition Class(RetentionDispositionResult result, string category) => result.Categories.Single(c => c.CategoryName == category);

    [Fact]
    public async Task C17M4OffboardingDisposesEveryOrganizationClassAndReportsWhatItKeeps()
    {
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var plainForm = Guid.CreateVersion7();
        var heldForm = Guid.CreateVersion7();
        var referencedForm = Guid.CreateVersion7();
        var purged = w.AddArchivedRecord(ageDays: 1, form: plainForm);
        var held = w.AddArchivedRecord(ageDays: 1, form: heldForm);
        w.Store.Forms.AddRange([(plainForm, org), (heldForm, org), (referencedForm, org), (Guid.CreateVersion7(), C16RetentionWorld.OtherOrganization)]);
        w.Store.BlockedEntities.Add(referencedForm); // still referenced by retained rows: reported for manual review, never as deleted
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new Contracts.Features.PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Matter retained past offboarding", true), Ct);
        var staged = "staging/" + Guid.CreateVersion7().ToString("N");
        w.Storage.Objects.Add(staged);
        w.Store.MigrationJobs.Add(new MemoryRetentionStore.MigrationJobRow(Guid.CreateVersion7(), org, [staged]) { ProvenanceRecordIds = [purged.FormRecordId] });
        var (alice, bob) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        w.Store.Users.AddRange([(alice, org), (bob, org), (Guid.CreateVersion7(), C16RetentionWorld.OtherOrganization)]);
        w.Store.Teams.Add((Guid.CreateVersion7(), org));
        w.Store.SettingsTenants.UnionWith([org, C16RetentionWorld.OtherOrganization]);
        w.Store.OperationalTenants.Add(org);
        w.Store.TenantRows.Add(org);
        w.Store.Incidents.Add((Guid.CreateVersion7(), org));
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        Approve(w);

        var result = await w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct);

        Assert.True(result.IsComplete);
        Assert.All(RetentionCategories.OffboardingClasses, c => Assert.Contains(result.Categories, r => r.CategoryName == c));
        Assert.Equal((1, 1, 0, 1), Counts(Class(result, RetentionCategories.FormDefinitions))); // plain deleted, held retained, referenced for review
        Assert.Equal(new[] { heldForm, referencedForm }.Order(), w.Store.Forms.Where(f => f.TenantId == org).Select(f => f.FormDefinitionId).Order());
        Assert.Equal((1, 0, 0, 0), Counts(Class(result, RetentionCategories.ImportedRecordProvenance)));
        Assert.Equal((1, 0, 0, 0), Counts(Class(result, RetentionCategories.MigrationImportJobs)));
        Assert.DoesNotContain(staged, w.Storage.Objects); // the staged package object went before its rows
        Assert.Equal((1, 0, 0, 0), Counts(Class(result, RetentionCategories.OrganizationSettings)));
        Assert.Equal([C16RetentionWorld.OtherOrganization], w.Store.SettingsTenants.ToArray());
        Assert.Equal((3, 0, 0, 0), Counts(Class(result, RetentionCategories.DirectoryPersonalData))); // two users erased, one team deleted
        Assert.Equal((0, 0, 2, 0), Counts(Class(result, RetentionCategories.DirectoryIdentifiers))); // ids and sign-in subjects kept
        Assert.Equal(new[] { alice, bob }.Order(), w.Store.ErasedUsers.Order());
        Assert.Equal(3, w.Store.Users.Count); // rows kept (identifiers), personal data erased
        Assert.DoesNotContain(w.Store.Teams, t => t.TenantId == org);
        var policies = Class(result, RetentionCategories.RetentionPoliciesAndReleasedHolds);
        Assert.Equal((1, 1), (policies.DeletedCount, policies.RetainedByLegalHoldCount)); // the policy after use; the Active hold row stays
        Assert.Contains(w.Store.Items, i => i.RetentionCategoryName == RetentionCategories.FormDefinitions && i.DisposedEntityId == referencedForm && i.DispositionReasonCode == "REFERENCED_BY_RETAINED_ROWS");

        // C17 re-review R-6: operational rows deleted; the tenant row, incidents and the disposition's own records kept and listed.
        Assert.Equal((1, 0, 0, 0), Counts(Class(result, RetentionCategories.OperationalRecords)));
        Assert.Empty(w.Store.OperationalTenants);
        Assert.Equal((0, 0, 0, 1), Counts(Class(result, RetentionCategories.OrganizationRecord)));
        Assert.Equal((0, 0, 0, 1), Counts(Class(result, RetentionCategories.SecurityIncidents)));
        Assert.True(Class(result, RetentionCategories.RetentionAdministration).ExceptionRequiresManualReviewCount >= 1); // at least this run
        Assert.Contains(w.Store.Items, i => i.RetentionCategoryName == RetentionCategories.OrganizationRecord && i.DispositionReasonCode == "TENANT_ROW_ANCHORS_RETAINED_ROWS");

        // Idempotent: a second call disposes and counts nothing twice.
        var again = await w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct);
        Assert.Equal(result.Categories, again.Categories);
    }

    [Fact]
    public async Task DS2aAnInvalidatedCaseStopsTheBusinessOnlyClassesBeforeTheNextClass()
    {
        // BL-DOCSEC-01 DS-2a (C-255, review M1): the holds are re-read before every offboarding class. A hold re-evaluation or an export
        // revocation after the first class makes the Authority refuse (the case no longer awaits its disposition, or its evidence no longer
        // holds): the pass stops, and nothing of the later business-only classes is deleted.
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var form = Guid.CreateVersion7();
        var purged = w.AddArchivedRecord(ageDays: 1, form: form);
        w.Store.Forms.Add((form, org));
        var staged = "staging/" + Guid.CreateVersion7().ToString("N");
        w.Storage.Objects.Add(staged);
        w.Store.MigrationJobs.Add(new MemoryRetentionStore.MigrationJobRow(Guid.CreateVersion7(), org, [staged]) { ProvenanceRecordIds = [purged.FormRecordId] });
        var user = Guid.CreateVersion7();
        w.Store.Users.Add((user, org));
        w.Store.SettingsTenants.Add(org);
        Approve(w);
        w.Authority.RefuseHoldReads = () => w.Store.Items.Any(i => i.RetentionCategoryName == RetentionCategories.OffboardingClasses[0]);

        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() =>
            w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct));
        Assert.Equal((409, "RETENTION_PURGE_AUTHORIZATION_CONFLICT"), (refused.HttpStatusCode, refused.ErrorCode));
        Assert.Contains(w.Store.Items, i => i.RetentionCategoryName == RetentionCategories.ImportedRecordProvenance);
        Assert.DoesNotContain(w.Store.Items, i => i.RetentionCategoryName != RetentionCategories.ImportedRecordProvenance && RetentionCategories.OffboardingClasses.Contains(i.RetentionCategoryName));
        Assert.Contains(w.Store.Forms, f => f.FormDefinitionId == form);
        Assert.Contains(org, w.Store.SettingsTenants);
        Assert.Empty(w.Store.ErasedUsers);
        Assert.Contains(staged, w.Storage.Objects); // the migration import jobs class (the second) did not run
    }

    [Fact]
    public async Task DS2aN4TheBusinessOnlyClassesReReadTheHoldsBeforeEveryBatchOfAHundred()
    {
        // BL-DOCSEC-01 DS-2a re-review N4: within one class the holds (and with them the Authority's revalidation of the case) are re-read
        // before every batch of at most 100 candidates, not once per class: a refusal after the first batch stops the class there.
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        for (var i = 0; i < 150; i++)
        {
            w.Store.Users.Add((Guid.CreateVersion7(), org));
        }

        Approve(w);
        w.Authority.RefuseHoldReads = () => w.Store.ErasedUsers.Count >= 100;

        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() =>
            w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct));
        Assert.Equal((409, "RETENTION_PURGE_AUTHORIZATION_CONFLICT"), (refused.HttpStatusCode, refused.ErrorCode));
        Assert.Equal(100, w.Store.ErasedUsers.Count); // the second batch never started
    }

    [Fact]
    public async Task DS2aN6AnOffboardingRunReadsTheHoldsOncePerBatchOfMetadataItems()
    {
        // BL-DOCSEC-01 DS-2a re-review N6: under an offboarding case every hold read makes the Authority revalidate the whole disposition
        // evidence, so the metadata categories read the holds once per batch (at most 100 items), not once per item.
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var record = w.AddArchivedRecord(ageDays: 1);
        for (var i = 0; i < 150; i++)
        {
            w.Store.AccessRequests.Add(new MemoryRetentionStore.AccessRequestRow(Guid.CreateVersion7(), record.FormRecordId, org, DateTimeOffset.UtcNow.AddDays(-1)));
        }

        Approve(w);
        var result = await w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct);

        Assert.True(result.IsComplete);
        Assert.Equal(150, Class(result, RetentionCategories.ResolvedAccessRequests).DeletedCount);
        Assert.InRange(w.Authority.HoldReadCount, 2, 20); // two batches of access requests plus one per batch of each business-only class; never 150
    }

    [Fact]
    public async Task C17R8ARelatedFormTreeIsDisposedChildrenFirstInsteadOfLeavingTheParentForReview()
    {
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var parent = w.AddArchivedRecord(ageDays: 1);
        var child = w.AddArchivedRecord(ageDays: 1);
        var index = w.Store.Records.IndexOf(child);
        w.Store.Records[index] = child with { ParentFormRecordId = parent.FormRecordId };
        Approve(w);

        var result = await w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct);

        Assert.True(result.IsComplete);
        Assert.Equal((2, 0, 0, 0), Counts(Class(result, RetentionCategories.ArchivedRecords))); // the parent waited for its child, then went too
        Assert.All(w.Store.Records.Where(r => r.TenantId == org), r => Assert.Equal("Deleted", r.RecordStatus));
        Assert.DoesNotContain(w.Store.Items, i => i.DispositionReasonCode == "RECORD_HAS_CHILD_RECORDS");
    }

    [Fact]
    public async Task C17R8AParentWhoseChildIsHeldIsReportedOnceForReview()
    {
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var parent = w.AddArchivedRecord(ageDays: 1);
        var child = w.AddArchivedRecord(ageDays: 1);
        w.Store.Records[w.Store.Records.IndexOf(child)] = child with { ParentFormRecordId = parent.FormRecordId };
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new Contracts.Features.PlaceLegalHoldRequest("Record", null, child.FormRecordId, "Matter retained past offboarding", true), Ct);
        Approve(w);

        var result = await w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct);

        Assert.True(result.IsComplete);
        Assert.Equal((0, 1, 0, 1), Counts(Class(result, RetentionCategories.ArchivedRecords)));
        Assert.Single(w.Store.Items, i => i.DisposedEntityId == parent.FormRecordId && i.DispositionReasonCode == "RECORD_HAS_CHILD_RECORDS");
    }

    [Fact]
    public async Task C17M10TheOperatorsCeremonyDecidesOnlyAnOffboardingAuthorization()
    {
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var record = w.AddArchivedRecord(ageDays: 1);
        var now = DateTimeOffset.UtcNow;
        // An offboarding case's authorization names the completing platform operator in its own field (no Authority user id).
        w.Authority.Authorizations[Case] = new AuthorityRetentionPurgeAuthorization(Case, org, RetentionDispositionBases.OrganizationOffboarding, "Approved", new string('b', 64),
            C16RetentionWorld.Owner, now, null, now, now.AddDays(30), "Organization", null, RetentionCategories.Configurable, [], DecidedByPlatformOperatorId: Guid.CreateVersion7());

        var result = await w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct);
        Assert.True(result.IsComplete);
        Assert.Equal("Deleted", record.RecordStatus);

        // The same shape under the retention-policy basis is not an approval (two administrators decide those).
        var other = Guid.CreateVersion7();
        w.Authority.Authorizations[other] = w.Authority.Authorizations[Case] with { RetentionPurgeAuthorizationId = other, DispositionBasis = RetentionDispositionBases.RetentionPolicy };
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Engine.DisposeAsync(new RetentionDispositionRequest(org, other, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct));
    }

    [Fact]
    public async Task C17M4AnOrganizationHoldRetainsEveryOffboardingClass()
    {
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        w.Store.Forms.Add((Guid.CreateVersion7(), org));
        w.Store.Users.Add((Guid.CreateVersion7(), org));
        w.Store.SettingsTenants.Add(org);
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new Contracts.Features.PlaceLegalHoldRequest("Organization", null, null, "Litigation hold on the whole organization", true), Ct);
        Approve(w);

        var result = await w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct);

        Assert.True(result.IsComplete);
        Assert.All(result.Categories, c => Assert.Equal(0, c.DeletedCount));
        Assert.Equal(1, Class(result, RetentionCategories.FormDefinitions).RetainedByLegalHoldCount);
        Assert.Equal(1, Class(result, RetentionCategories.OrganizationSettings).RetainedByLegalHoldCount);
        Assert.Equal(1, Class(result, RetentionCategories.DirectoryPersonalData).RetainedByLegalHoldCount);
        Assert.Empty(w.Store.ErasedUsers);
        Assert.Contains(org, w.Store.SettingsTenants);
    }

    [Fact]
    public async Task ARetentionPolicyAuthorizationNeverRunsTheOffboardingClasses()
    {
        // The basis check (C16-AIR-07): an offboarding request against a retention-policy authorization is refused before anything is disposed.
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        w.Store.Forms.Add((Guid.CreateVersion7(), org));
        var now = DateTimeOffset.UtcNow;
        w.Authority.Authorizations[Case] = new AuthorityRetentionPurgeAuthorization(Case, org, RetentionDispositionBases.RetentionPolicy, "Approved", new string('b', 64),
            C16RetentionWorld.Owner, now, Guid.CreateVersion7(), now, now.AddDays(30), "Organization", null, RetentionCategories.Configurable, []);
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Engine.DisposeAsync(new RetentionDispositionRequest(org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), Ct));
        Assert.Single(w.Store.Forms);
        Assert.Empty(w.Store.Items);
    }

    private static (int Deleted, int Held, int Immutable, int Review) Counts(RetentionCategoryDisposition c) => (c.DeletedCount, c.RetainedByLegalHoldCount, c.RetainedByImmutableAuditPolicyCount, c.ExceptionRequiresManualReviewCount);

    [Fact]
    public async Task WithoutTheRetentionEngineNothingIsDisposedOrReported()
    {
        var authority = new FakeAuthority { Pending = [new(Case, Org, DateTimeOffset.UtcNow)] };
        var pass = await new OffboardingDispositionRunner(authority).RunOnceAsync(Ct);
        Assert.Contains("RetentionDispositionServiceUnavailable", pass.FailureKinds);
        Assert.Equal(0, authority.PendingReads);
        Assert.Empty(authority.Reports);
    }

    [Fact]
    public async Task AFailingCaseIsIsolatedAndRetriedOnTheNextPass()
    {
        var other = Guid.CreateVersion7();
        var authority = new FakeAuthority { Pending = [new(Case, Org, DateTimeOffset.UtcNow), new(other, Org, DateTimeOffset.UtcNow)], RefuseCase = Case };
        var pass = await new OffboardingDispositionRunner(authority, new FakeEngine()).RunOnceAsync(Ct);
        Assert.Equal(1, pass.Reported);
        Assert.Contains(nameof(AuthorityClientException), pass.FailureKinds);
        Assert.Equal(other, Assert.Single(authority.Reports).CaseId);
    }

    private sealed class FakeEngine : IRetentionDispositionService
    {
        public int CompleteAfter { get; init; } = 1;

        public List<RetentionDispositionRequest> Requests { get; } = [];

        public Task<RetentionDispositionResult> DisposeAsync(RetentionDispositionRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var complete = Requests.Count(r => r.DispositionOperationId == request.DispositionOperationId) >= CompleteAfter;
            return Task.FromResult(new RetentionDispositionResult(request.DispositionOperationId, complete,
                [new RetentionCategoryDisposition(RetentionCategories.DeletedRecords, 10, 3, 0, 0), new RetentionCategoryDisposition(RetentionCategories.ImmutableSecurityEvidence, 0, 0, 5, 0)]));
        }
    }

    private sealed class FakeAuthority : IOffboardingDispositionAuthority
    {
        public List<AuthorityOffboardingDispositionItem> Pending { get; init; } = [];

        public Guid? RefuseCase { get; init; }

        public int PendingReads { get; private set; }

        public List<(Guid CaseId, OffboardingDispositionReportCommand Command)> Reports { get; } = [];

        public Task<AuthorityOffboardingDispositionPending> GetPendingOffboardingDispositionsAsync(OffboardingDispositionPendingLookup lookup, CancellationToken cancellationToken)
        {
            PendingReads++;
            return Task.FromResult(new AuthorityOffboardingDispositionPending(Pending.Where(p => !Reports.Any(r => r.CaseId == p.CaseId)).ToList(), Guid.Empty));
        }

        public Task<AuthorityOffboardingDispositionReportResult> ReportOffboardingDispositionAsync(Guid caseId, OffboardingDispositionReportCommand command, CancellationToken cancellationToken)
        {
            if (caseId == RefuseCase)
            {
                throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "test");
            }

            Reports.Add((caseId, command));
            return Task.FromResult(new AuthorityOffboardingDispositionReportResult(caseId, "Retained", true, Guid.Empty));
        }
    }
}
