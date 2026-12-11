using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// Phase C17 (OD-AI-15, <c>docs/data-lifecycle/C17_MIGRATION_PACKAGE_FORMAT.md</c>): the governance intents <c>FullTenantAuthorized</c>
/// and <c>MigrationPackage</c>. Their content basis is the executed data-governance grant, never the requester's own access (an
/// OrganizationOwner is not a reader of every record): the record set is every registered record of the grant scope with accepted content,
/// as complete projections, children reached through the Authority's own parent edges; challenged records (own or ancestor) are left out
/// and counted, never released. Always <c>JsonArchive</c> with documents and related records; never a field selection.
/// </summary>
public sealed partial class ExportAuthorizationService
{
    private static NormalizedScope NormalizeGovernance(ExportScopeRequest request)
    {
        if (request.DataGovernanceGrantId is not { } grantId || grantId == Guid.Empty)
        {
            throw GrantRequired();
        }

        if (request.ExportFormat != ExportFormats.JsonArchive || !request.DocumentsIncluded || !request.RelatedRecordsIncluded)
        {
            throw new AuthorityException(ExportErrorCodes.FormatNotAvailable, 422, false, "a governance export is a JsonArchive with documents and related records");
        }

        if (request.SelectedFieldDefinitionIds is not null || (request.RecordHistoryIncluded && request.ExportIntent != ExportIntents.MigrationPackage))
        {
            throw AuthorityException.Invalid("a governance export has no field selection; record history is a MigrationPackage option");
        }

        if (string.IsNullOrWhiteSpace(request.PresentationIanaTimeZoneId) || request.PresentationIanaTimeZoneId.Length > 64 || !IanaZonePattern().IsMatch(request.PresentationIanaTimeZoneId))
        {
            throw AuthorityException.Invalid("presentation_iana_time_zone_id must be an IANA time zone id");
        }

        return request.ScopeKind switch
        {
            ExportScopeKinds.Organization when request.FormDefinitionId is null && request.FormRecordIds is null =>
                new NormalizedScope(request.ExportIntent, request.ExportFormat, ExportScopeKinds.Organization, null, null, true, true, null, request.PresentationIanaTimeZoneId, grantId, request.RecordHistoryIncluded),
            ExportScopeKinds.Form when request.FormDefinitionId is { } form && form != Guid.Empty && request.FormRecordIds is null =>
                new NormalizedScope(request.ExportIntent, request.ExportFormat, ExportScopeKinds.Form, form, null, true, true, null, request.PresentationIanaTimeZoneId, grantId, request.RecordHistoryIncluded),
            _ => throw AuthorityException.Invalid("a governance export has scope_kind Organization, or Form with form_definition_id"),
        };
    }

    private async Task<ExportResolution> ResolveGovernanceScopeAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, NormalizedScope request, string mode, Guid? exportJobId,
        Guid correlationId, CancellationToken cancellationToken)
    {
        var organizationId = state.OrganizationId;
        var now = clock.GetUtcNow();
        var grant = await scope.Exports.FindGrantAsync(request.DataGovernanceGrantId!.Value, cancellationToken).ConfigureAwait(false);
        var matches = grant is not null && grant.OrganizationId == organizationId && grant.RequestedByUserId == bound.AuthorityUserId && grant.ExportIntentName == request.Intent
            && grant.RecordHistoryIncluded == request.RecordHistoryIncluded
            && (grant.GrantScopeKindName == DataGovernanceGrantScopeKinds.Organization
                ? request.ScopeKind == ExportScopeKinds.Organization
                : request.ScopeKind == ExportScopeKinds.Form && request.FormDefinitionId == grant.ScopeFormDefinitionId);
        // Preview also accepts the executed grant: the business re-resolves the scope (counts and classifications only, nothing is
        // released by a preview) before it writes the manifest.
        var usable = matches && mode switch
        {
            ExportResolveModes.Resume => grant!.GrantStatusName == DataGovernanceGrantStatuses.Executed && grant.ExecutedExportJobId == exportJobId,
            ExportResolveModes.Submit => grant!.IsExecutable(now) || (grant.GrantStatusName == DataGovernanceGrantStatuses.Executed && grant.ExecutedExportJobId == exportJobId),
            _ => grant!.IsExecutable(now) || grant.GrantStatusName == DataGovernanceGrantStatuses.Executed,
        };
        if (!usable)
        {
            // PB13-12: no usable grant, whatever the reason (missing, foreign, someone else's, mismatched, undecided, expired, executed, revoked).
            throw GrantRequired();
        }

        // C17 review C17-B1: the requester must still hold manage_configuration and the approver an approver role (checked before anything is
        // resolved or staged; again at execution under the organization lock).
        if (mode != ExportResolveModes.Preview && !await GovernanceHoldersCurrentAsync(scope, state, grant!, grant!.ExecutedExportAuthorizationId, organizationLocked: false, correlationId, cancellationToken).ConfigureAwait(false))
        {
            throw GrantRequired();
        }

        var pin = await verifier.PinAsync(scope, state, organizationLocked: false, correlationId, cancellationToken).ConfigureAwait(false);
        var parentEdges = (await scope.GetActiveEdgesAsync(organizationId, cancellationToken).ConfigureAwait(false))
            .Where(e => e.ResourceTypeName == ResourceTypeNames.FormRecord && e.RelationshipName == "parent" && e.SubjectTypeName == ResourceTypeNames.FormRecord && e.RemovedBySecurityCommandId is null)
            .ToList();
        var childrenOf = parentEdges.ToLookup(e => e.SubjectEntityId, e => e.ResourceEntityId);
        var parentOf = parentEdges.GroupBy(e => e.ResourceEntityId).ToDictionary(g => g.Key, g => g.First().SubjectEntityId);

        List<AuthorityResource> candidates;
        var forms = new HashSet<Guid>();
        if (request.ScopeKind == ExportScopeKinds.Organization)
        {
            candidates = await scope.GetResourcesByTypeAsync(organizationId, [ResourceTypeNames.FormRecord], RecordScopeStates, cancellationToken).ConfigureAwait(false);
            // Every active form of the organization is exported with its definition, even without records (offboarding, migration).
            forms.UnionWith((await scope.GetResourcesByTypeAsync(organizationId, [ResourceTypeNames.FormDefinition], [ResourceLifecycleStates.Active], cancellationToken).ConfigureAwait(false))
                .Select(f => f.ResourceEntityId));
        }
        else
        {
            var form = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormDefinition, request.FormDefinitionId!.Value, cancellationToken).ConfigureAwait(false);
            if (form is null || form.ResourceLifecycleState != ResourceLifecycleStates.Active)
            {
                throw NotAvailable();
            }

            forms.Add(form.ResourceEntityId);
            candidates = await scope.GetFormRecordResourcesAsync(organizationId, form.ResourceEntityId, RecordScopeStates, cancellationToken).ConfigureAwait(false);
            var seen = candidates.Select(c => c.ResourceEntityId).ToHashSet();
            var frontier = seen.ToList();
            while (frontier.Count > 0 && seen.Count <= options.MaximumGovernanceRecords)
            {
                var childIds = frontier.SelectMany(p => childrenOf[p]).Where(seen.Add).ToList();
                if (childIds.Count == 0)
                {
                    break;
                }

                var children = (await scope.GetResourcesAsync(organizationId, ResourceTypeNames.FormRecord, childIds, cancellationToken).ConfigureAwait(false))
                    .Where(r => RecordScopeStates.Contains(r.ResourceLifecycleState)).ToList();
                candidates.AddRange(children);
                frontier = children.Select(c => c.ResourceEntityId).ToList();
            }
        }

        candidates = candidates.Where(r => r.ParentResourceEntityId is not null).DistinctBy(r => r.ResourceEntityId).OrderBy(r => r.ResourceEntityId).ToList();
        if (candidates.Count > options.MaximumGovernanceRecords)
        {
            throw TooLarge();
        }

        var heads = (await scope.GetContentHeadsAsync(organizationId, candidates.Select(r => r.ResourceEntityId).ToList(), cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        candidates = candidates.Where(r => heads.GetValueOrDefault(r.ResourceEntityId) is { CommittedContentRevision: > 0, CommittedOperationId: not null }).ToList();

        // Challenges are never bypassed: a record whose chain (itself or an ancestor) holds an enabled challenge is left out and counted.
        var challenged = await RecordChallenges.RecordChallengeGate.LockedRecordsAsync(scope, state, Guid.Empty, null, candidates.Select(r => r.ResourceEntityId).ToList(), now, cancellationToken).ConfigureAwait(false);
        var included = candidates.Where(r => !challenged.Contains(r.ResourceEntityId)).ToList();
        var ids = included.Select(r => r.ResourceEntityId).ToHashSet();
        var records = included.Select(r => new ExportResolvedRecord(r.ResourceEntityId, r.ParentResourceEntityId!.Value, heads[r.ResourceEntityId].CommittedOperationId!.Value,
            heads[r.ResourceEntityId].CommittedContentRevision, parentOf.TryGetValue(r.ResourceEntityId, out var parent) && ids.Contains(parent) ? parent : null)).ToList();
        forms.UnionWith(records.Select(r => r.FormDefinitionId));
        var formList = forms.Order().ToList();

        byte[]? readable = null;
        if (mode != ExportResolveModes.Preview)
        {
            var projections = new List<ExpectedProjection>();
            foreach (var record in records)
            {
                var leaves = await scope.GetManifestLeavesAsync(heads[record.FormRecordId].CurrentRecordManifestCommitId!.Value, cancellationToken).ConfigureAwait(false);
                var (projection, _) = await ExpectedProjectionAsync(scope, verifier, pin, organizationId, bound.AuthorityUserId, record.FormRecordId, complete: true, leaves, null, documentsIncluded: true, cancellationToken).ConfigureAwait(false);
                if (projection is null)
                {
                    throw NotAvailable();
                }

                projections.Add(projection);
            }

            readable = ReadableProjectionDigest(projections);
        }

        if (!await verifier.CompleteAsync(pin, "export-governance-scope", cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.NotReady("authorization state moved during export scope resolution");
        }

        var fields = await ClassificationsAsync(scope, organizationId, formList, cancellationToken).ConfigureAwait(false);
        return new ExportResolution(records, formList, fields, null, state, GovernanceScopeDigest(organizationId, bound.AuthorityUserId, request), RecordSetDigest(records), readable, challenged.Count);
    }

    /// <summary>Marks the grant executed by <paramref name="authorization"/> (single use), re-validated under the organization lock.</summary>
    private async Task ExecuteGrantAsync(IAuthorityScope scope, OrganizationAuthorizationState locked, Guid grantId, ExportAuthorization authorization, DateTimeOffset now, Guid correlationId, CancellationToken cancellationToken)
    {
        var grant = await scope.Exports.FindGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant is null || !grant.IsExecutable(now) || grant.RequestedByUserId != authorization.RequestedByAuthorityUserId || grant.OrganizationId != authorization.OrganizationId
            || !await GovernanceHoldersCurrentAsync(scope, locked, grant, null, organizationLocked: true, correlationId, cancellationToken).ConfigureAwait(false))
        {
            // C17 review C17-B1: also when the requester is no longer an Organization Owner or the approver no longer eligible.
            throw GrantRequired();
        }

        var head = await GovernanceGrantJournal.LockAsync(scope, platformJournal, clock, correlationId, cancellationToken).ConfigureAwait(false);
        grant.GrantStatusName = DataGovernanceGrantStatuses.Executed;
        grant.ExecutedExportAuthorizationId = authorization.ExportAuthorizationId;
        grant.ExecutedExportJobId = authorization.ExportJobId;
        grant.GrantExecutedOn = now;
        grant.GrantRevision++;
        GovernanceGrantJournal.Append(scope, head, grant, DataGovernanceJournalKinds.Executed, correlationId, now);
        AuditJournal.Append(scope, locked, DataGovernanceJournalKinds.Executed, new GrantExecutedBody(grant.DataGovernanceGrantId, authorization.ExportAuthorizationId, authorization.ExportJobId,
            authorization.RequestedByAuthorityUserId, grant.ExportIntentName, authorization.ResolvedRecordCount, authorization.ExcludedChallengedRecordCount, correlationId), clock);
    }

    /// <summary>
    /// C17 review C17-B1: whether the grant's requester still holds <c>manage_configuration</c> and its approver <c>manage_configuration</c> or
    /// <c>administer_security</c> (pinned projection check, as every export permission). The export bound to a revoked organization's
    /// offboarding case stays retrievable by an owner named on the case (no role is left after revocation).
    /// </summary>
    private async Task<bool> GovernanceHoldersCurrentAsync(IAuthorityScope scope, OrganizationAuthorizationState state, DataGovernanceGrant grant, Guid? exportAuthorizationId, bool organizationLocked,
        Guid correlationId, CancellationToken cancellationToken)
    {
        if (exportAuthorizationId is { } bound && await OrganizationOffboarding.OffboardingRevocation.IsBoundOffboardingExportAsync(scope, state, bound, grant.RequestedByUserId, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        if (grant.ApprovedByUserId is not { } approver)
        {
            return false;
        }

        var organization = grant.OrganizationId.ToString("D");
        var pin = await verifier.PinAsync(scope, state, organizationLocked, correlationId, cancellationToken).ConfigureAwait(false);
        var outcomes = await verifier.CheckBulkAsync(pin,
        [
            new SpiceDbCheck(ResourceTypeNames.Organization, organization, "manage_configuration", ResourceTypeNames.User, grant.RequestedByUserId.ToString("D")),
            new SpiceDbCheck(ResourceTypeNames.Organization, organization, "manage_configuration", ResourceTypeNames.User, approver.ToString("D")),
            new SpiceDbCheck(ResourceTypeNames.Organization, organization, "administer_security", ResourceTypeNames.User, approver.ToString("D")),
        ], cancellationToken).ConfigureAwait(false);
        if (!await verifier.CompleteAsync(pin, "export-governance-holders", cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.NotReady("authorization state moved during the governance check");
        }

        return outcomes[0] == SpiceDbCheckOutcome.Allowed && (outcomes[1] == SpiceDbCheckOutcome.Allowed || outcomes[2] == SpiceDbCheckOutcome.Allowed);
    }

    /// <summary>A governance authorization holds only while its grant is executed by it and not revoked (null: no share expiry applies).</summary>
    private async Task<DateTimeOffset?> RequireExecutedGrantAsync(IAuthorityScope scope, OrganizationAuthorizationState state, ExportAuthorization authorization, bool organizationLocked, Guid correlationId, CancellationToken cancellationToken)
    {
        var grant = await scope.Exports.FindGrantAsync(authorization.DataGovernanceGrantId!.Value, cancellationToken).ConfigureAwait(false);
        if (grant is null || grant.GrantStatusName != DataGovernanceGrantStatuses.Executed || grant.ExecutedExportAuthorizationId != authorization.ExportAuthorizationId)
        {
            throw Revoked();
        }

        // C17 review C17-B1: the requester must still hold manage_configuration and the approver manage_configuration or administer_security.
        if (!await GovernanceHoldersCurrentAsync(scope, state, grant, authorization.ExportAuthorizationId, organizationLocked, correlationId, cancellationToken).ConfigureAwait(false))
        {
            throw Revoked();
        }

        return null;
    }

    /// <summary>
    /// Bind checks of the schema 3 members (format §4): the governance block equals the executed grant; <c>definitions</c> are exactly the
    /// authorization's forms, each listing every version the Authority registered for it (distinct numbers) and the versions of its exported
    /// records; <c>histories</c> appear only with record history and then exactly: each exported record with exported revision R carries its
    /// newest min(N, R - 1) accepted earlier revisions in ascending order, N the configured number per record (WP-D, C-255: a subset is
    /// <c>HISTORY_INCOMPLETE</c>, an extra revision or record <c>HISTORY_MISMATCH</c>); every named entry is listed in <c>entries</c>. Null when
    /// all hold, otherwise a fixed failure code.
    /// </summary>
    private async Task<string?> ValidateGovernanceManifestAsync(IAuthorityScope scope, Guid organizationId, ExportAuthorization authorization, EnterpriseForms.Integrity.Exports.ExportManifestV1 manifest, CancellationToken cancellationToken)
    {
        var grant = await scope.Exports.FindGrantAsync(authorization.DataGovernanceGrantId!.Value, cancellationToken).ConfigureAwait(false);
        if (grant is null || grant.GrantStatusName != DataGovernanceGrantStatuses.Executed || grant.ExecutedExportAuthorizationId != authorization.ExportAuthorizationId)
        {
            return "GOVERNANCE_GRANT_NOT_EXECUTED";
        }

        var block = manifest.Governance!;
        if (block.DataGovernanceGrantId != grant.DataGovernanceGrantId || block.GrantScopeKind != grant.GrantScopeKindName || block.ScopeFormDefinitionId != grant.ScopeFormDefinitionId
            || block.ApprovedByUserId != grant.ApprovedByUserId || block.TargetOrganizationId != grant.TargetOrganizationId || block.TargetApprovedByUserId != grant.TargetApprovedByUserId
            || block.RecordHistoryIncluded != authorization.RecordHistoryIncluded || block.ExcludedChallengedRecordCount != authorization.ExcludedChallengedRecordCount
            || block.RetainedVersionsComplete != true)
        {
            // WP-D round-2 N3: the retained-version completeness marker is required, so a signed governance manifest carries it exactly when
            // this Authority verified the exact document inventory (an importer relies on it to accept a version gap as a disposal).
            return "GOVERNANCE_MISMATCH";
        }

        var entryNames = manifest.Entries.Select(e => e.EntryName).ToHashSet(StringComparer.Ordinal);
        var named = new List<string> { manifest.IdentitiesEntryName! };
        var forms = Forms(authorization);
        if (manifest.Definitions!.Select(d => d.FormDefinitionId).Distinct().Count() != manifest.Definitions!.Count || !manifest.Definitions.Select(d => d.FormDefinitionId).ToHashSet().SetEquals(forms))
        {
            return "DEFINITIONS_MISMATCH";
        }

        var recordVersions = manifest.Records.GroupBy(r => r.FormDefinitionId).ToDictionary(g => g.Key, g => g.Select(r => r.FormVersionId).ToHashSet());
        foreach (var definition in manifest.Definitions)
        {
            var numbers = definition.Versions.Select(v => v.VersionNumber).ToList();
            var published = await scope.GetPublishedFormVersionsAsync(organizationId, definition.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            var registered = published.Select(v => v.FormVersionNumber).ToHashSet();
            // Review C17-m6: a version the Authority registered is bound to its registered layout digest (unregistered legacy versions have none).
            var digests = published.GroupBy(v => v.FormVersionNumber).ToDictionary(g => g.Key, g => Convert.ToHexStringLower(g.First().LayoutDigest));
            if (definition.Versions.Any(v => v.LayoutDigest is null || (digests.TryGetValue(v.VersionNumber, out var digest) && !string.Equals(digest, v.LayoutDigest, StringComparison.Ordinal))))
            {
                return "DEFINITION_LAYOUT_UNCONFIRMED";
            }

            if (numbers.Any(n => n < 1) || numbers.Distinct().Count() != numbers.Count || !numbers.Order().SequenceEqual(numbers) || !registered.IsSubsetOf(numbers)
                || definition.Versions.Select(v => v.FormVersionId).Distinct().Count() != definition.Versions.Count
                || (recordVersions.TryGetValue(definition.FormDefinitionId, out var used) && !used.IsSubsetOf(definition.Versions.Select(v => v.FormVersionId))))
            {
                return "DEFINITION_VERSIONS_MISMATCH";
            }

            named.Add(definition.EntryName);
            named.AddRange(definition.Versions.Select(v => v.EntryName));
        }

        var records = manifest.Records.ToDictionary(r => r.FormRecordId);
        var histories = manifest.Histories!;
        if ((!authorization.RecordHistoryIncluded && histories.Count > 0) || histories.Select(h => h.FormRecordId).Distinct().Count() != histories.Count
            || histories.Any(h => !records.ContainsKey(h.FormRecordId)))
        {
            return "HISTORY_MISMATCH";
        }

        // WP-D (C-255, format §4): with record history, every exported record carries exactly its newest min(N, R - 1) accepted revisions
        // below its exported revision R (N = MaximumHistoryRevisionsPerRecord): no subset, no extra revision, no history for R = 1.
        var historyOf = histories.ToDictionary(h => h.FormRecordId);
        foreach (var record in authorization.RecordHistoryIncluded ? manifest.Records : [])
        {
            var expectedCount = (int)Math.Min(options.MaximumHistoryRevisionsPerRecord, Math.Max(0, record.ContentRevision - 1));
            if (!historyOf.TryGetValue(record.FormRecordId, out var history))
            {
                if (expectedCount > 0)
                {
                    return "HISTORY_INCOMPLETE";
                }

                continue;
            }

            // WP-D review minors 2 and 3: an entry for a record that has no earlier revision to carry (R = 1, expected count 0) is an extra
            // entry, and a revision outside [first, R - 1] (the exported head itself, or one older than the newest N) or listed twice is an
            // extra revision: both are HISTORY_MISMATCH, classified before the count-based classification.
            var first = record.ContentRevision - expectedCount;
            if (expectedCount == 0 || history.Revisions.Any(r => r.ContentRevision < first || r.ContentRevision >= record.ContentRevision)
                || history.Revisions.Select(r => r.ContentRevision).Distinct().Count() != history.Revisions.Count)
            {
                return "HISTORY_MISMATCH";
            }

            if (history.Revisions.Count != expectedCount)
            {
                return history.Revisions.Count < expectedCount ? "HISTORY_INCOMPLETE" : "HISTORY_MISMATCH";
            }

            var accepted = await scope.GetManifestCommitsAsync(organizationId, history.FormRecordId, first - 1, expectedCount, cancellationToken).ConfigureAwait(false);
            if (accepted.Count != expectedCount || accepted.Select((c, i) => c.CommittedContentRevision != first + i || c.OrganizationId != organizationId || c.FormRecordId != history.FormRecordId).Any(bad => bad))
            {
                // The Authority's own history below the exported revision is not contiguous: nothing can be confirmed (fail closed).
                return "HISTORY_REVISION_UNCONFIRMED";
            }

            for (var i = 0; i < expectedCount; i++)
            {
                var revision = history.Revisions[i];
                var commit = accepted[i];
                if (revision.ContentRevision != commit.CommittedContentRevision)
                {
                    // Distinct, in range and complete (checked above): only the ascending order can differ.
                    return "HISTORY_MISMATCH";
                }

                if (commit.CommittedOperationId != revision.CommittedOperationId)
                {
                    return "HISTORY_REVISION_UNCONFIRMED";
                }

                // Review C17-m5: the revision is bound to that accepted commit by its leaf count and exactly its field value and selection leaves
                // (identity and kind) as the history entry's items. The values are not bound here (the exporter reads them through the historic
                // verification; per-value binding would need the canonical row bytes in the package, re-review m5).
                var leaves = await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false);
                var expected = leaves.Where(l => l.ManifestItemKindCode is (byte)ManifestItemKind.FieldValue or (byte)ManifestItemKind.FieldSelection)
                    .Select(l => (l.ManifestItemKindCode, l.ManifestItemId)).ToHashSet();
                var listed = (revision.Items ?? []).Select(i => (i.ItemKind == nameof(ManifestItemKind.FieldValue) ? (byte)ManifestItemKind.FieldValue : i.ItemKind == nameof(ManifestItemKind.FieldSelection) ? (byte)ManifestItemKind.FieldSelection : (byte)0, i.ItemId)).ToList();
                if (revision.LeafCount != commit.ManifestLeafCount || listed.Distinct().Count() != listed.Count || !listed.ToHashSet().SetEquals(expected))
                {
                    return "HISTORY_REVISION_UNCONFIRMED";
                }

                named.Add(revision.EntryName);
            }
        }

        return named.Distinct(StringComparer.Ordinal).Count() == named.Count && named.All(entryNames.Contains) ? null : "GOVERNANCE_ENTRIES_MISSING";
    }

    internal static byte[] GovernanceScopeDigest(Guid organizationId, Guid userId, NormalizedScope scope) => CanonicalJson.Digest(CanonicalJson.SerializeBytes(new GovernanceScopeDigestBody(
        "EnterpriseForms/ExportScope/v2", organizationId, userId, scope.Intent, scope.Format, scope.ScopeKind, scope.FormDefinitionId, scope.DataGovernanceGrantId!.Value, scope.RecordHistoryIncluded, scope.TimeZone)));

    private static AuthorityException GrantRequired() =>
        new(DataGovernanceErrorCodes.Required, 403, false, "this export intent requires an approved, unexpired data-governance grant of the requester that matches the export");

    private sealed record GovernanceScopeDigestBody(string Domain, Guid OrganizationId, Guid RequestedByUserId, string Intent, string Format, string ScopeKind, Guid? FormDefinitionId,
        Guid DataGovernanceGrantId, bool RecordHistoryIncluded, string PresentationIanaTimeZoneId);

    private sealed record GovernanceAuthorizedBody(Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, string ExportIntent, string ExportFormat, string ScopeKind, Guid? FormDefinitionId,
        IReadOnlyList<Guid> FormDefinitionIds, int RecordCount, Guid DataGovernanceGrantId, bool RecordHistoryIncluded, int ExcludedChallengedRecordCount, string ScopeDigest, string RecordSetDigest,
        DateTimeOffset GenerationDeadlineOn, long AuthorizationRevision, Guid CorrelationId);

    private sealed record GrantExecutedBody(Guid DataGovernanceGrantId, Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, string ExportIntent, int RecordCount, int ExcludedChallengedRecordCount, Guid CorrelationId);
}
