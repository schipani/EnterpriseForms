using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.Search.FieldSearch;
using EnterpriseForms.Application.Features.Search.Verification;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Search.CrossFormSearch;

/// <summary>
/// Phase C16 — CLAUDE.md §11 #13 within ADR-PB-004 (OD-AI-11): global free-text search ("all text fields") and FieldConcept semantic
/// search across the forms the caller may search, through the C7 trusted path only.
/// <para>
/// Field-predicate authorization comes first and only from the Authority: for each candidate form the caller's Authority capability
/// list (AC-6 Active approvals ∩ the caller's <c>field_searcher</c> permission ∩ organization plaintext policy) decides which fields take
/// part. Free text uses the form's approved <c>String</c> fields approved for <c>contains</c>; a concept uses the fields a designer
/// mapped to it (untrusted metadata that only selects candidates) that are approved with the requested operator and have the concept's
/// type. Confidential/Restricted and encrypted fields are never approved, so they never take part, whatever a mapping says.
/// </para>
/// <para>
/// Execution reuses V1 unchanged per form: the Authority catalogue (AC-5) fixes the expected population, every contentful record is
/// verified (records locked by an access challenge are excluded as in V1), and only top-level values the caller may read are evaluated;
/// conditions on the fields of one form combine with OR. One record and byte budget, one time budget and one authorization revision
/// span the whole search; every snapshot is re-validated at the end. Any limit (candidate forms, searched forms, fields per form,
/// records, bytes, time), verification failure or snapshot change is a typed failure — never a partial result. Execution evidence
/// (fields, operators, counts; never values) is journaled per form snapshot by the Authority; without it nothing is returned.
/// </para>
/// </summary>
public sealed class CrossFormSearchHandler(FieldSearchLimits limits, IFieldSearchPolicyAuthority policy, TrustedScopeVerifier verifier, FieldSearchAdmission admission,
    IAuthorizationAuthorityClient authority, IOpaqueCursorProtector cursors, IRecordDisplayDirectory directory, IFieldConceptSearchSource concepts, TimeProvider clock)
{
    public const string FreeTextMode = "FreeText";

    public const string ConceptMode = "Concept";

    /// <summary>Scope statement code (parameters scopeRecordCount, pendingCreationCount, searchedFormCount).</summary>
    public const string ScopeCrossFormVerifiedCode = "FIELD_SEARCH_SCOPE_CROSS_FORM_VERIFIED";

    /// <summary>Authority execution evidence accepts at most this many field ids per entry; a form's fields are journaled in chunks.</summary>
    private const int EvidenceFieldsPerEntry = 5;

    /// <summary>A stand-in id used only to run the shared request-shape validator over the single typed condition of the request.</summary>
    private static readonly Guid ValidationPlaceholder = new("00000000-0000-7000-8000-000000000001");

    private sealed record FormPlan(Guid FormDefinitionId, IReadOnlyList<AuthoritySearchableField> Fields, IReadOnlyList<FieldSearchEvaluator.PreparedCondition> Conditions);

    public async Task<CrossFormSearchCapabilitiesResponse> CapabilitiesAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var active = await concepts.GetActiveConceptsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        return new CrossFormSearchCapabilitiesResponse(limits.ExecutionEnabled, limits.ExecutionEnabled ? null : SearchUnavailableReasons.TrustedSearchNotEnabled, limits.MinimumPartialTextLength,
            limits.MaximumTextValueLength, active.Select(c => new CrossFormSearchConceptResponse(c.FieldConceptId, c.ConceptDisplayName, c.ConceptDataType, FieldSearchOperators.ForValueType(c.ConceptDataType))).ToList());
    }

    public async Task<FieldSearchResponse> SearchAsync(RequestContext context, CrossFormSearchRequest? request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (request is null)
        {
            throw SearchException.RequestInvalid("request body required", ErrorReason.Of("REQUEST_BODY_REQUIRED"));
        }

        // Candidate forms (C16-AIR-06/18): only the forms the Authority lists as field-searchable for the caller (live, an Active approval,
        // query_fields) — never business form rows, so a business-database writer cannot make a form silently drop out of a "complete"
        // result. A concept narrows them to its mapped forms (mappings only select; they never add a form or a field).
        Dictionary<Guid, HashSet<Guid>>? mapped = null;
        FieldSearchCondition condition;
        switch (request.SearchMode)
        {
            case FreeTextMode:
                condition = ValidateCondition(request, new FieldSearchCondition(ValidationPlaceholder, FieldSearchOperators.Contains, FieldSearchValueTypes.StringType, request.Text));
                break;
            case ConceptMode when request.FieldConceptId is { } conceptId && conceptId != Guid.Empty:
                var scope = await concepts.GetConceptScopeAsync(context.OrganizationId, conceptId, cancellationToken).ConfigureAwait(false)
                            ?? throw SearchException.RequestInvalid("the concept is not available for search", ErrorReason.Of("FIELD_CONCEPT_NOT_AVAILABLE"));
                condition = ValidateCondition(request, new FieldSearchCondition(ValidationPlaceholder, request.Operator ?? string.Empty, scope.Concept.ConceptDataType, request.Value, request.LowerBound, request.UpperBound));
                mapped = scope.MappedFields.GroupBy(f => f.FormDefinitionId).ToDictionary(g => g.Key, g => g.Select(f => f.FieldDefinitionId).ToHashSet());
                break;
            case ConceptMode:
                throw SearchException.RequestInvalid("choose a concept", ErrorReason.Of("FIELD_CONCEPT_REQUIRED"));
            default:
                throw SearchException.RequestInvalid("searchMode must be FreeText or Concept", ErrorReason.Of("SEARCH_MODE_INVALID"));
        }

        if (!limits.ExecutionEnabled)
        {
            throw SearchException.TrustedSearchNotEnabled();
        }

        AuthoritySearchableForms searchable;
        try
        {
            searchable = await policy.GetSearchableFormsAsync(context.ToDelegatedUser(), new SearchableFormsQuery(context.OrganizationId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw ex.HttpStatusCode >= 500 || ex.Retryable ? SearchException.VerificationUnavailable("AUTHORITY_UNAVAILABLE", retryable: true) : SearchException.SnapshotChanged();
        }

        IReadOnlyList<Guid> candidates = mapped is null ? searchable.FormDefinitionIds : searchable.FormDefinitionIds.Where(mapped.ContainsKey).ToList();
        if (candidates.Count > limits.MaximumCrossFormCandidateForms)
        {
            throw SearchException.VerificationLimit("forms");
        }

        using var lease = await admission.AdmitAsync(context.LocalUserId, cancellationToken).ConfigureAwait(false);
        var started = clock.GetTimestamp();
        var budget = TimeSpan.FromSeconds(limits.MaximumExecutionSeconds);
        var (plans, revision) = await PlanAsync(context, candidates, mapped, condition, searchable.AuthorizationRevision, started, budget, cancellationToken).ConfigureAwait(false);

        var snapshots = new List<Guid>();
        var matches = new List<CrossFormSearchMatch>();
        long scopeRecords = 0, pending = 0;
        var remainingRecords = limits.MaximumEligibleRecords;
        var remainingBytes = limits.MaximumVerifiedBytes;
        var expires = DateTimeOffset.MaxValue;
        var evidence = new List<(Guid Snapshot, FormPlan Plan, int Evaluated, int Matched)>();
        foreach (var plan in plans)
        {
            if (remainingRecords <= 0 || clock.GetElapsedTime(started) > budget)
            {
                await RecordFailureAsync(context, evidence, SearchErrorCodes.VerificationLimit, started, cancellationToken).ConfigureAwait(false);
                throw SearchException.VerificationLimit(remainingRecords <= 0 ? "records" : "time");
            }

            Guid? issued = null;
            VerifiedScope scope;
            try
            {
                scope = await verifier.VerifyAsync(context, plan.FormDefinitionId, budget - clock.GetElapsedTime(started), id => issued = id, remainingRecords, remainingBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (SearchException ex)
            {
                if (issued is { } failedSnapshot)
                {
                    evidence.Add((failedSnapshot, plan, 0, 0));
                }

                await RecordFailureAsync(context, evidence, ex.ErrorCode, started, cancellationToken).ConfigureAwait(false);
                throw;
            }

            if (scope.AuthorizationRevision != revision)
            {
                evidence.Add((scope.SearchCatalogueSnapshotId, plan, 0, 0));
                await RecordFailureAsync(context, evidence, SearchErrorCodes.SnapshotChanged, started, cancellationToken).ConfigureAwait(false);
                throw SearchException.SnapshotChanged();
            }

            snapshots.Add(scope.SearchCatalogueSnapshotId);
            remainingRecords -= scope.CatalogueEntryCount;
            remainingBytes -= scope.Metrics.VerifiedBytes;
            scopeRecords += scope.CatalogueEntryCount;
            pending += scope.RecordsWithoutContent;
            expires = scope.SnapshotExpiresOn != default && scope.SnapshotExpiresOn < expires ? scope.SnapshotExpiresOn : expires;
            var (evaluated, formMatches) = Evaluate(request, plan, scope, out var failed);
            evidence.Add((scope.SearchCatalogueSnapshotId, plan, evaluated, formMatches.Count));
            if (failed)
            {
                await RecordFailureAsync(context, evidence, SearchErrorCodes.VerificationUnavailable, started, cancellationToken).ConfigureAwait(false);
                throw SearchException.VerificationUnavailable("RECORD_VERIFICATION_FAILED", retryable: false);
            }

            matches.AddRange(formMatches);
        }

        // Every snapshot but the last was verified before later forms were read: all must still hold now (one coherent answer).
        foreach (var snapshot in snapshots.Take(Math.Max(0, snapshots.Count - 1)))
        {
            await RequireValidAsync(context, snapshot, revision, cancellationToken).ConfigureAwait(false);
        }

        if (clock.GetElapsedTime(started) > budget)
        {
            await RecordFailureAsync(context, evidence, SearchErrorCodes.VerificationLimit, started, cancellationToken).ConfigureAwait(false);
            throw SearchException.VerificationLimit("time");
        }

        // Execution evidence is mandatory (OD-8): without it no result leaves the server.
        await RecordEvidenceAsync(context, evidence, "COMPLETED", started, mandatory: true, cancellationToken).ConfigureAwait(false);
        var names = await directory.GetNamesAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var ordered = Sort(matches, request.SortBy, request.SortDirection, names.FormNames);
        var statement = $"Complete: all {scopeRecords} records that you can find in the {plans.Count} form(s) you can search this way were verified at one Authority snapshot"
                        + (pending > 0 ? $"; {pending} pending creation(s) without accepted content cannot match" : string.Empty)
                        + ". Only approved fields you can read are searched; repeating sections, related records, documents and encrypted fields are not searched.";
        var now = clock.GetUtcNow();
        var cursor = new CrossFormSearchCursor(context.OrganizationId, context.LocalUserId, snapshots, revision, Digest(request), request.PageSize,
            expires == DateTimeOffset.MaxValue ? now.AddMinutes(15) : expires, statement, ScopeCrossFormVerifiedCode, scopeRecords, pending, plans.Count, ordered);
        return await PageResponseAsync(context, cursor, 0, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Another page of a search across forms: every snapshot must still be valid at the result's revision. Nothing is re-evaluated.</summary>
    public async Task<FieldSearchResponse> PageAsync(RequestContext context, string? token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!limits.ExecutionEnabled)
        {
            throw SearchException.TrustedSearchNotEnabled();
        }

        var (cursor, offset) = CrossFormSearchCursor.Decode(cursors, token, context, clock.GetUtcNow());
        foreach (var snapshot in cursor.SearchCatalogueSnapshotIds)
        {
            await RequireValidAsync(context, snapshot, cursor.AuthorizationRevision, cancellationToken).ConfigureAwait(false);
        }

        return await PageResponseAsync(context, cursor, offset, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The request shape (the typed value, metadata filters, sort and page size) through the shared V1 validator.</summary>
    private FieldSearchCondition ValidateCondition(CrossFormSearchRequest request, FieldSearchCondition condition)
    {
        FieldSearchRequestValidator.Validate(new FieldSearchRequest(ValidationPlaceholder, [condition], request.RecordStatus, request.IncludeArchived, request.IncludeChildren, request.SortBy, request.SortDirection, request.PageSize), limits);
        return condition;
    }

    private async Task<(List<FormPlan> Plans, long Revision)> PlanAsync(RequestContext context, IReadOnlyCollection<Guid> candidates, Dictionary<Guid, HashSet<Guid>>? mapped,
        FieldSearchCondition condition, long listedAtRevision, long started, TimeSpan budget, CancellationToken cancellationToken)
    {
        var plans = new List<FormPlan>();
        // The capabilities of every form must be read at the revision the searchable-form list was read at (one coherent state).
        long? revision = listedAtRevision;
        foreach (var formId in candidates.OrderBy(id => id))
        {
            if (clock.GetElapsedTime(started) > budget)
            {
                throw SearchException.VerificationLimit("time");
            }

            AuthorityFieldSearchCapabilities capabilities;
            try
            {
                capabilities = await policy.GetFieldSearchCapabilitiesAsync(context.ToDelegatedUser(), new FieldSearchCapabilitiesQuery(context.OrganizationId, formId), cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex)
            {
                throw ex.HttpStatusCode >= 500 || ex.Retryable ? SearchException.VerificationUnavailable("AUTHORITY_UNAVAILABLE", retryable: true) : SearchException.SnapshotChanged();
            }

            // One authorization revision for the whole search: predicate authorization and every catalogue at the same state.
            if (revision is { } known && known != capabilities.AuthorizationRevision)
            {
                throw SearchException.SnapshotChanged();
            }

            revision = capabilities.AuthorizationRevision;
            if (capabilities.PublicationPending || !capabilities.PlaintextSearchPermitted)
            {
                continue; // C-188 BF-1 / organization policy: nothing on this form is searchable now (fails closed for this form).
            }

            var fields = capabilities.Fields.Where(f => string.Equals(f.FieldDataType, condition.ValueType, StringComparison.Ordinal)
                                                        && f.Operators.Contains(condition.Operator, StringComparer.Ordinal)
                                                        && (mapped is null || (mapped.TryGetValue(formId, out var ids) && ids.Contains(f.FieldDefinitionId))))
                .OrderBy(f => f.FieldDefinitionId).ToList();
            if (fields.Count == 0)
            {
                continue;
            }

            if (fields.Count > limits.MaximumCrossFormFieldsPerForm)
            {
                throw SearchException.VerificationLimit("fields");
            }

            plans.Add(new FormPlan(formId, fields, FieldSearchEvaluator.Prepare(fields.Select(f => condition with { FieldDefinitionId = f.FieldDefinitionId }).ToList(), limits)));
            if (plans.Count > limits.MaximumCrossFormSearchedForms)
            {
                throw SearchException.VerificationLimit("forms");
            }
        }

        return (plans, revision ?? 0);
    }

    /// <summary>
    /// The verified records of one form that match: a record is evaluated on each predicate field whose every top-level value the caller
    /// may read (V1 rule, per field), and matches when any evaluated field holds (OR). Unreadable fields never contribute, so nothing
    /// about them can be inferred. A verified record without its signed header for this form makes the whole search fail.
    /// </summary>
    private static (int Evaluated, List<CrossFormSearchMatch> Matches) Evaluate(CrossFormSearchRequest request, FormPlan plan, VerifiedScope scope, out bool failed)
    {
        failed = false;
        var evaluated = 0;
        var matches = new List<CrossFormSearchMatch>();
        var filter = new FieldSearchRequest(plan.FormDefinitionId, null, request.RecordStatus, request.IncludeArchived, request.IncludeChildren);
        foreach (var record in scope.Records)
        {
            var header = record.Content?.Header;
            if (header is null || header.FormDefinitionId != plan.FormDefinitionId)
            {
                failed = true;
                return (evaluated, matches);
            }

            if (!FieldSearchHandler.MetadataMatches(filter, header))
            {
                continue;
            }

            var readable = plan.Conditions.Where(c => FieldSearchEvaluator.Evaluable(record, [c])).ToList();
            if (readable.Count == 0)
            {
                continue;
            }

            evaluated++;
            if (readable.Any(c => FieldSearchEvaluator.Matches(record, [c])))
            {
                matches.Add(new CrossFormSearchMatch(plan.FormDefinitionId, new FieldSearchMatch(record.FormRecordId, record.RegisteredOn ?? DateTimeOffset.UnixEpoch,
                    record.HeadModifiedOn ?? record.RegisteredOn ?? DateTimeOffset.UnixEpoch, header.RecordStatus, header.CreatedByUserId, header.ParentFormRecordId)));
            }
        }

        return (evaluated, matches);
    }

    private async Task RequireValidAsync(RequestContext context, Guid snapshotId, long revision, CancellationToken cancellationToken)
    {
        CatalogueSnapshotValidation validation;
        try
        {
            validation = await authority.ValidateSearchCatalogueAsync(context.ToDelegatedUser(), snapshotId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw ex.HttpStatusCode >= 500 || ex.Retryable ? SearchException.VerificationUnavailable("AUTHORITY_UNAVAILABLE", retryable: true) : SearchException.SnapshotChanged();
        }

        if (!validation.Valid || validation.CurrentAuthorizationRevision != revision)
        {
            throw validation.InvalidationReason == "ORGANIZATION_GATE_CLOSED" ? SearchException.VerificationUnavailable("AUTHORITY_GATE_CLOSED", retryable: true) : SearchException.SnapshotChanged();
        }
    }

    private Task RecordFailureAsync(RequestContext context, List<(Guid Snapshot, FormPlan Plan, int Evaluated, int Matched)> evidence, string outcome, long started, CancellationToken cancellationToken) =>
        RecordEvidenceAsync(context, evidence, outcome, started, mandatory: false, cancellationToken);

    /// <summary>
    /// Journals the execution on each form snapshot: field ids and operators in entries of at most five (the Authority's evidence bound),
    /// counts on the first entry of a form. Failure evidence is best effort; completion evidence is mandatory.
    /// </summary>
    private async Task RecordEvidenceAsync(RequestContext context, List<(Guid Snapshot, FormPlan Plan, int Evaluated, int Matched)> evidence, string outcome, long started, bool mandatory, CancellationToken cancellationToken)
    {
        foreach (var (snapshot, plan, evaluated, matched) in evidence)
        {
            var first = true;
            foreach (var chunk in plan.Conditions.Chunk(EvidenceFieldsPerEntry))
            {
                try
                {
                    await policy.RecordSearchExecutionAsync(context.ToDelegatedUser(), snapshot,
                        new SearchExecutionEvidence(chunk.Select(c => c.FieldDefinitionId).ToList(), chunk.Select(c => c.Operator).ToList(), chunk.Length, outcome,
                            first && outcome == "COMPLETED" ? evaluated : null, first && outcome == "COMPLETED" ? matched : null, (long)clock.GetElapsedTime(started).TotalMilliseconds), cancellationToken).ConfigureAwait(false);
                }
                catch (AuthorityClientException) when (!mandatory)
                {
                    // Evidence of a failed search is best effort; the failure is returned regardless.
                }
                catch (AuthorityClientException)
                {
                    throw SearchException.VerificationUnavailable("EXECUTION_EVIDENCE_UNAVAILABLE", retryable: true);
                }

                first = false;
            }
        }
    }

    /// <summary>Metadata sort on verified facts (no field-value sort); form name from the directory; last change then record id make it total.</summary>
    private static List<CrossFormSearchMatch> Sort(List<CrossFormSearchMatch> matches, string? sortBy, string? sortDirection, IReadOnlyDictionary<Guid, string> formNames)
    {
        var sort = string.IsNullOrEmpty(sortBy) ? "modifiedOn" : sortBy;
        var descending = (string.IsNullOrEmpty(sortDirection) ? (sort is "formName" or "recordStatus" ? "asc" : "desc") : sortDirection) == "desc";
        string Name(CrossFormSearchMatch m) => formNames.GetValueOrDefault(m.FormDefinitionId, string.Empty);
        IOrderedEnumerable<CrossFormSearchMatch> ordered = sort switch
        {
            "createdOn" => descending ? matches.OrderByDescending(m => m.Match.CreatedOn) : matches.OrderBy(m => m.Match.CreatedOn),
            "recordStatus" => descending ? matches.OrderByDescending(m => m.Match.RecordStatus, StringComparer.Ordinal) : matches.OrderBy(m => m.Match.RecordStatus, StringComparer.Ordinal),
            "formName" => descending ? matches.OrderByDescending(Name, StringComparer.CurrentCultureIgnoreCase) : matches.OrderBy(Name, StringComparer.CurrentCultureIgnoreCase),
            _ => descending ? matches.OrderByDescending(m => m.Match.ModifiedOn) : matches.OrderBy(m => m.Match.ModifiedOn),
        };
        return (descending ? ordered.ThenByDescending(m => m.Match.ModifiedOn).ThenByDescending(m => m.Match.FormRecordId) : ordered.ThenBy(m => m.Match.ModifiedOn).ThenBy(m => m.Match.FormRecordId)).ToList();
    }

    private async Task<FieldSearchResponse> PageResponseAsync(RequestContext context, CrossFormSearchCursor cursor, int offset, CancellationToken cancellationToken)
    {
        var page = cursor.Matches.Skip(offset).Take(cursor.PageSize).ToList();
        var editable = new HashSet<Guid>();
        if (page.Count > 0)
        {
            var decisions = await authority.CheckPermissionsBatchAsync(context.ToDelegatedUser(),
                page.Select(m => new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, m.Match.FormRecordId), ProtectedAction.Edit)).ToList(),
                cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < page.Count; i++)
            {
                if (decisions[i].Allowed)
                {
                    editable.Add(page[i].Match.FormRecordId);
                }
            }
        }

        var names = await directory.GetNamesAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var localized = new Dictionary<Guid, LocalizedFormName?>();
        foreach (var formId in page.Select(m => m.FormDefinitionId).Distinct())
        {
            localized[formId] = await directory.GetFormNameLocalizationAsync(context.OrganizationId, formId, cancellationToken).ConfigureAwait(false);
        }

        var items = page.Select(p =>
        {
            var m = p.Match;
            var name = localized.GetValueOrDefault(p.FormDefinitionId);
            return new RecordListItemResponse(m.FormRecordId, p.FormDefinitionId, names.FormNames.GetValueOrDefault(p.FormDefinitionId, string.Empty), m.RecordStatus, m.CreatedOn, m.ModifiedOn, m.ParentFormRecordId, true,
                directory.ReferenceFor(m.FormRecordId), names.UserNames.GetValueOrDefault(m.CreatedByUserId), m.CreatedByUserId == context.LocalUserId, editable.Contains(m.FormRecordId))
            { FormNameSourceLanguage = name?.SourceLanguage, FormNameTranslations = name?.Translations };
        }).ToList();
        var now = clock.GetUtcNow();
        var next = offset + page.Count < cursor.Matches.Count ? cursor.Encode(cursors, offset + page.Count, now) : null;
        var previous = offset > 0 ? cursor.Encode(cursors, Math.Max(0, offset - cursor.PageSize), now) : null;
        var parameters = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["scopeRecordCount"] = cursor.ScopeRecordCount,
            ["pendingCreationCount"] = cursor.PendingCreationCount,
            ["searchedFormCount"] = cursor.SearchedFormCount,
        };
        return new FieldSearchResponse(items, cursor.Matches.Count, cursor.Matches.Count == 0 ? 0 : offset + 1, cursor.PageSize, SnapshotReference(cursor.SearchCatalogueSnapshotIds), cursor.AuthorizationRevision,
            FieldSearchHandler.CompletenessComplete, cursor.ScopeStatement, next, previous, FieldSearchResultBases.VerifiedScan, cursor.ScopeStatementCode, parameters);
    }

    /// <summary>An opaque reference to the set of snapshots (the client never parses it).</summary>
    private static string SnapshotReference(IReadOnlyList<Guid> snapshots) =>
        "cross-form:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", snapshots.Select(s => s.ToString("D"))))))[..32];

    /// <summary>Digest of everything that shaped the result (kept inside the protected cursor; never logged).</summary>
    private static string Digest(CrossFormSearchRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
}
