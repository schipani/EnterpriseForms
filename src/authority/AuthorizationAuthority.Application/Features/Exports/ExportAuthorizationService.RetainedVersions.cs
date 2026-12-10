using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): the retained-version inventory route of a governance export. The business generator asks the Authority
/// which document versions (and, with record history, which revisions) a record must carry, instead of enumerating them from BusinessDb
/// staged rows: a version whose staged row or stored content is missing is then an integrity failure of generation, never a silent
/// omission. Publication re-computes the same inventory under the organization lock and refuses any difference.
/// </summary>
public sealed partial class ExportAuthorizationService
{
    /// <summary>
    /// Read-only (records and journals nothing). Requires everything the generation check requires (the caller's own governance
    /// authorization, live session equal to the generation binding, not revoked, before the deadline, the executed grant, no challenged
    /// record); the record must be of the resolved set at exactly the named committed operation, which must still be the accepted head.
    /// </summary>
    public async Task<ExportRetainedVersionInventory> GetRetainedVersionInventoryAsync(VerifiedActor actor, Guid exportAuthorizationId, ExportRetainedVersionInventoryRequest request, Guid correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FormRecordId == Guid.Empty || request.CommittedOperationId == Guid.Empty)
        {
            throw AuthorityException.Invalid("form_record_id and committed_operation_id are required");
        }

        await CheckCoreAsync(actor, exportAuthorizationId, request.OrganizationId, request.SessionDigestBase64, ExportCheckPurpose.Generation, null, correlationId, cancellationToken).ConfigureAwait(false);

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, _, authorization) = await RequireOwnAsync(scope, request.OrganizationId, exportAuthorizationId, actor, cancellationToken).ConfigureAwait(false);
        if (authorization.AuthorizationRevokedOn is not null)
        {
            throw Revoked();
        }

        if (!authorization.IsGovernance)
        {
            throw AuthorityException.Invalid("the retained-version inventory belongs to governance exports (FullTenantAuthorized, MigrationPackage)");
        }

        var resolved = ResolvedRecords(authorization).FirstOrDefault(r => r.FormRecordId == request.FormRecordId)
            ?? throw AuthorityException.Invalid("the record is not in the export's resolved set");
        if (resolved.CommittedOperationId != request.CommittedOperationId)
        {
            throw AuthorityException.Invalid("the committed operation is not the resolved one");
        }

        var head = (await scope.GetContentHeadsAsync(state.OrganizationId, [request.FormRecordId], cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (head is null || head.ContentHeadQuarantined)
        {
            throw AuthorityException.Quarantined("the record is quarantined");
        }

        if (head.CommittedOperationId != request.CommittedOperationId || head.CommittedContentRevision != resolved.CommittedContentRevision || head.CurrentRecordManifestCommitId is not { } headCommit)
        {
            throw ContentChanged();
        }

        // Documents are inventoried only when the export carries documents (publication compares them only then); then always, also for a
        // record with no attachment on its head (review M1: an attachment removed from the head still has versions to carry). One call
        // covers one record with the per-publication budget (review M3); publication enforces the budget over the whole manifest.
        var leaves = await scope.GetManifestLeavesAsync(headCommit, cancellationToken).ConfigureAwait(false);
        var current = leaves.Where(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment).GroupBy(l => l.ManifestItemId).ToDictionary(g => g.Key, g => g.First().AttachmentVersionNumber);
        var inventory = !authorization.DocumentsIncluded ? RetainedVersionInventoryResult.Empty
            : await RetainedVersionInventory.ComputeAsync(scope, state.OrganizationId, request.FormRecordId, request.CommittedOperationId, head.CommittedContentRevision, current,
                strict: true, options.MaximumRetainedVersionHistoryCommits, RetainedVersionBudget.From(options), cancellationToken).ConfigureAwait(false);
        switch (inventory.Failure)
        {
            case null:
                break;
            case RetainedVersionReasons.EvidenceMissing:
                throw new AuthorityException(ExportErrorCodes.RetainedVersionEvidenceMissing, 422, false,
                    "an accepted attachment leaf of the record has no version number (accepted before C10 WP8): the export cannot prove that it carries every retained version");
            case RetainedVersionReasons.BoundExceeded:
                throw new AuthorityException(ExportErrorCodes.RetainedVersionInventoryBoundExceeded, 422, false, "the record's accepted history is longer than the configured retained-version bound");
            case RetainedVersionReasons.BudgetExceeded:
                throw new AuthorityException(ExportErrorCodes.RetainedVersionInventoryBudgetExceeded, 422, false, "the record's retained-version inventory exceeds the configured publication budget");
            case RetainedVersionReasons.ContentChanged:
                throw ContentChanged();
            default:
                throw new AuthorityException(AuthorityErrorCodes.IntegrityVerificationFailed, 423, false, "the record's accepted history is not consistent");
        }

        var history = new List<ExportHistoryRevisionReference>();
        if (authorization.RecordHistoryIncluded)
        {
            // Format §4: the newest min(N, R - 1) accepted revisions below the exported revision R, ascending (publication requires exactly these).
            var count = (int)Math.Min(options.MaximumHistoryRevisionsPerRecord, head.CommittedContentRevision - 1);
            if (count > 0)
            {
                var first = head.CommittedContentRevision - count;
                var commits = await scope.GetManifestCommitsAsync(state.OrganizationId, request.FormRecordId, first - 1, count, cancellationToken).ConfigureAwait(false);
                if (commits.Count != count || commits.Select((c, i) => c.CommittedContentRevision != first + i || c.OrganizationId != state.OrganizationId || c.FormRecordId != request.FormRecordId).Any(bad => bad))
                {
                    throw new AuthorityException(AuthorityErrorCodes.IntegrityVerificationFailed, 423, false, "the record's accepted history is not consistent");
                }

                history.AddRange(commits.Select(c => new ExportHistoryRevisionReference(c.CommittedContentRevision, c.CommittedOperationId)));
            }
        }

        return new ExportRetainedVersionInventory(request.FormRecordId, request.CommittedOperationId, head.CommittedContentRevision,
            inventory.Retained.Select(r => new ExportRetainedDocumentVersion(r.FileAttachmentId, r.VersionNumber, r.SourceCommittedOperationId, r.SourceContentRevision, r.RemovedFromHead)).ToList(), history, correlationId);
    }

    private static AuthorityException ContentChanged() =>
        new(AuthorityErrorCodes.ContentRevisionConflict, 409, false, "the record's accepted content changed since the export was authorized");
}
