using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Organizations.Retention;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EnterpriseForms.Infrastructure.Features.Organizations.Retention;

/// <summary>Phase C16: the purge credential's connection (separate least-privilege role with DELETE on disposable tables only).</summary>
public sealed class RetentionPurgeConnection(string? connectionString)
{
    public string? ConnectionString { get; } = string.IsNullOrWhiteSpace(connectionString) ? null : connectionString;
}

/// <summary>
/// Phase C16 (OD-AI-9): the business PostgreSQL adapter of the retention feature. Administrative state and candidate reads use the runtime
/// credential (no DELETE, G08). Every disposition runs in one transaction on the separate purge credential and inserts the item outcome in the
/// same transaction, so an item is either disposed and recorded, or neither. A record purge keeps the <c>form_records</c> row (identity,
/// status <c>Deleted</c>; no content) so references stay valid; the Authority already answers RECORD_PURGED for it.
/// </summary>
public sealed class RetentionStore(IDbContextFactory<BusinessDbContext> contextFactory, RetentionPurgeConnection purge) : IRetentionStore
{
    /// <summary>The record status a purged record keeps (an existing reserved state; the Authority head is authoritative).</summary>
    public const string PurgedRecordStatus = "Deleted";

    private static readonly string[] TerminalExportStates = [ExportJobStates.Cancelled, ExportJobStates.Failed, ExportJobStates.Invalidated, ExportJobStates.Expired];
    private static readonly string[] TerminalImportStates = [ImportJobStates.Completed, ImportJobStates.PartiallyCompleted, ImportJobStates.Failed, ImportJobStates.Cancelled, ImportJobStates.Quarantined, ImportJobStates.Stale];
    private static readonly string[] ResolvedRequestStates = ["Fulfilled", "Declined", "Cancelled", "Closed"];

    public async Task<List<RetentionPolicy>> GetPoliciesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.RetentionPolicies.AsNoTracking().Where(p => p.TenantId == tenantId).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<LegalHold>> GetHoldsAsync(Guid tenantId, bool activeOnly, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.LegalHolds.AsNoTracking().Where(h => h.TenantId == tenantId && (!activeOnly || h.HoldStatusName == LegalHoldStates.Active)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<RetentionPurgeProposal>> GetProposalsAsync(Guid tenantId, int limit, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.RetentionPurgeProposals.AsNoTracking().Where(p => p.TenantId == tenantId).OrderByDescending(p => p.ProposedOn).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<RetentionPurgeApproval>> GetApprovalsAsync(Guid tenantId, IReadOnlyCollection<Guid> proposalIds, CancellationToken cancellationToken)
    {
        if (proposalIds.Count == 0)
        {
            return [];
        }

        var ids = proposalIds.ToList();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.RetentionPurgeApprovals.AsNoTracking().Where(a => a.TenantId == tenantId && ids.Contains(a.RetentionPurgeProposalId)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<RetentionPurgeRun>> GetRunsAsync(Guid tenantId, int limit, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.RetentionPurgeRuns.AsNoTracking().Where(r => r.TenantId == tenantId).OrderByDescending(r => r.RunQueuedOn).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<RetentionPurgeRun?> FindRunByOperationAsync(Guid dispositionOperationId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.RetentionPurgeRuns.AsNoTracking().FirstOrDefaultAsync(r => r.DispositionOperationId == dispositionOperationId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<(string Category, string Outcome, int Count)>> GetItemCountsAsync(Guid retentionPurgeRunId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.RetentionDispositionItems.AsNoTracking().Where(i => i.RetentionPurgeRunId == retentionPurgeRunId)
            .GroupBy(i => new { i.RetentionCategoryName, i.DispositionOutcomeName }).Select(g => new { g.Key.RetentionCategoryName, g.Key.DispositionOutcomeName, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(r => (r.RetentionCategoryName, r.DispositionOutcomeName, r.Count)).ToList();
    }

    public async Task<List<RetentionDispositionItem>> GetItemsAsync(Guid tenantId, Guid retentionPurgeRunId, int limit, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.RetentionDispositionItems.AsNoTracking().Where(i => i.TenantId == tenantId && i.RetentionPurgeRunId == retentionPurgeRunId)
            .OrderBy(i => i.RetentionCategoryName).ThenBy(i => i.DispositionRecordedOn).ThenBy(i => i.RetentionDispositionItemId).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Dictionary<Guid, string>> GetUserDisplayNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
        {
            return [];
        }

        var ids = userIds.ToList();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Users.AsNoTracking().Where(u => u.TenantId == tenantId && ids.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Dictionary<Guid, string>> GetFormNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken)
    {
        if (formDefinitionIds.Count == 0)
        {
            return [];
        }

        var ids = formDefinitionIds.ToList();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.FormDefinitions.AsNoTracking().Where(f => f.TenantId == tenantId && ids.Contains(f.FormDefinitionId))
            .ToDictionaryAsync(f => f.FormDefinitionId, f => f.FormDefinitionName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RecordExistsAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.FormRecords.AsNoTracking().AnyAsync(r => r.TenantId == tenantId && r.FormRecordId == formRecordId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountAuditEventsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.AuditEvents.AsNoTracking().CountAsync(e => e.TenantId == tenantId, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsync(RetentionChangeSet change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        foreach (var entity in change.Updated)
        {
            context.Update(entity);
        }

        foreach (var entity in change.Added)
        {
            context.Add(entity);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<RetentionPurgeRun?> TryLeaseNextRunAsync(string leaseOwner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var candidate = await context.RetentionPurgeRuns.AsNoTracking()
            .Where(r => r.RunStatusName == RetentionPurgeRunStates.Queued || (r.RunStatusName == RetentionPurgeRunStates.Running && (r.RunLeaseExpiresOn == null || r.RunLeaseExpiresOn < now)))
            .Where(r => r.DispositionBasisName == "RetentionPolicy")
            .OrderBy(r => r.RunQueuedOn).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (candidate is null)
        {
            return null;
        }

        // Compare-and-set on the lease columns: only one worker wins a run.
        var won = await context.RetentionPurgeRuns
            .Where(r => r.RetentionPurgeRunId == candidate.RetentionPurgeRunId && r.RunStatusName == candidate.RunStatusName && r.RunLeaseExpiresOn == candidate.RunLeaseExpiresOn)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RunLeaseOwnerText, leaseOwner).SetProperty(r => r.RunLeaseExpiresOn, leaseUntil)
                .SetProperty(r => r.RunStatusName, RetentionPurgeRunStates.Running).SetProperty(r => r.RunStartedOn, r => r.RunStartedOn ?? now)
                .SetProperty(r => r.RunAttemptCount, r => r.RunAttemptCount + 1), cancellationToken).ConfigureAwait(false);
        return won == 1 ? await context.RetentionPurgeRuns.AsNoTracking().FirstAsync(r => r.RetentionPurgeRunId == candidate.RetentionPurgeRunId, cancellationToken).ConfigureAwait(false) : null;
    }

    // ---- candidates ----

    public async Task<List<RetentionRecordCandidate>> GetRecordCandidatesAsync(RetentionCandidateFilter filter, bool archivedOnly, Guid runId, string category, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.FormRecords.AsNoTracking().Where(r => r.TenantId == filter.TenantId && r.RecordStatus != PurgedRecordStatus);
        query = archivedOnly ? query.Where(r => r.RecordStatus == "Archived") : query.Where(r => r.RecordStatus != "Archived");
        if (filter.Cutoff is { } cutoff)
        {
            query = query.Where(r => r.ModifiedOn < cutoff); // an archived record cannot be edited: its last modification is its archiving
        }

        if (filter.FormDefinitionId is { } form)
        {
            query = query.Where(r => r.FormDefinitionId == form);
        }

        if (filter.FormRecordId is { } record)
        {
            query = query.Where(r => r.FormRecordId == record);
        }

        var rows = await query
            .Where(r => !context.RetentionDispositionItems.Any(i => i.RetentionPurgeRunId == runId && i.RetentionCategoryName == category && i.DisposedEntityId == r.FormRecordId))
            .OrderBy(r => r.FormRecordId).Take(limit)
            .Select(r => new { r.FormRecordId, r.FormDefinitionId, r.RecordStatus, r.AcceptedContentChangeOperationId, Children = context.FormRecords.Any(c => c.ParentFormRecordId == r.FormRecordId && c.RecordStatus != PurgedRecordStatus) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(r => new RetentionRecordCandidate(r.FormRecordId, r.FormDefinitionId, r.RecordStatus, r.Children, r.AcceptedContentChangeOperationId)).ToList();
    }

    public async Task<List<RetentionAttachmentVersionCandidate>> GetAttachmentVersionCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // Versions no longer current: the whole attachment was removed, or a later version superseded this one. Never the current version
        // of a Ready attachment. Already disposed versions (any run) are excluded.
        var query = from v in context.FileAttachmentVersions.AsNoTracking()
                    join a in context.FileAttachments.AsNoTracking() on v.FileAttachmentId equals a.FileAttachmentId
                    join r in context.FormRecords.AsNoTracking() on v.FormRecordId equals r.FormRecordId
                    where v.TenantId == filter.TenantId && r.RecordStatus != PurgedRecordStatus
                          && (a.AttachmentLifecycleState == AttachmentLifecycleStates.Removed || v.VersionNumber < a.CurrentVersionNumber)
                          && (v.VersionState == "Superseded" || v.VersionState == "Removed" || v.VersionState == "Committed")
                          && !context.RetentionDispositionItems.Any(i => i.RetentionCategoryName == "SoftDeletedAttachmentVersions" && i.DisposedEntityId == v.FileAttachmentVersionId
                                                                       && (i.RetentionPurgeRunId == runId || i.DispositionOutcomeName == "Deleted"))
                    select new { v, a, r.FormDefinitionId };
        if (filter.Cutoff is { } cutoff)
        {
            query = query.Where(x => x.a.AttachmentModifiedOn < cutoff);
        }

        if (filter.FormDefinitionId is { } form)
        {
            query = query.Where(x => x.FormDefinitionId == form);
        }

        if (filter.FormRecordId is { } record)
        {
            query = query.Where(x => x.v.FormRecordId == record);
        }

        var rows = await query.OrderBy(x => x.v.FileAttachmentVersionId).Take(limit)
            .Select(x => new { x.v.FileAttachmentVersionId, x.v.FormRecordId, x.FormDefinitionId, x.v.StorageObjectKey, x.v.FileAttachmentId, x.v.VersionNumber }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(x => new RetentionAttachmentVersionCandidate(x.FileAttachmentVersionId, x.FormRecordId, x.FormDefinitionId, x.StorageObjectKey, x.FileAttachmentId, x.VersionNumber)).ToList();
    }

    public async Task<List<RetentionJobCandidate>> GetImportJobCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.ImportJobs.AsNoTracking().Where(j => j.TenantId == filter.TenantId && TerminalImportStates.Contains(j.ImportJobState) && j.TerminalOn != null);
        if (filter.Cutoff is { } cutoff)
        {
            query = query.Where(j => j.TerminalOn < cutoff);
        }

        if (filter.FormDefinitionId is { } form)
        {
            query = query.Where(j => j.TargetFormDefinitionId == form);
        }

        var rows = await query.Where(j => !context.RetentionDispositionItems.Any(i => i.RetentionPurgeRunId == runId && i.RetentionCategoryName == "ImportJobMetadata" && i.DisposedEntityId == j.ImportJobId))
            .OrderBy(j => j.ImportJobId).Take(limit)
            .Select(j => new { j.ImportJobId, j.TargetFormDefinitionId, Purged = !context.ImportJobParts.Any(p => p.ImportJobId == j.ImportJobId && p.PartPurgedOn == null) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(j => new RetentionJobCandidate(j.ImportJobId, j.TargetFormDefinitionId, j.Purged)).ToList();
    }

    public async Task<List<RetentionJobCandidate>> GetExportJobCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.ExportJobs.AsNoTracking().Where(j => j.TenantId == filter.TenantId && TerminalExportStates.Contains(j.ExportJobState) && j.TerminalOn != null);
        if (filter.ExcludedExportJobId is { } retained)
        {
            query = query.Where(j => j.ExportJobId != retained); // C17 re-review R-8: the offboarding case's bound export
        }

        if (filter.Cutoff is { } cutoff)
        {
            query = query.Where(j => j.TerminalOn < cutoff);
        }

        if (filter.FormDefinitionId is { } form)
        {
            query = query.Where(j => j.ScopeFormDefinitionId == form);
        }

        var rows = await query.Where(j => !context.RetentionDispositionItems.Any(i => i.RetentionPurgeRunId == runId && i.RetentionCategoryName == "ExportJobMetadata" && i.DisposedEntityId == j.ExportJobId))
            .OrderBy(j => j.ExportJobId).Take(limit)
            .Select(j => new { j.ExportJobId, j.ScopeFormDefinitionId, Purged = !context.ExportJobParts.Any(p => p.ExportJobId == j.ExportJobId && p.PartPurgedOn == null) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(j => new RetentionJobCandidate(j.ExportJobId, j.ScopeFormDefinitionId, j.Purged)).ToList();
    }

    public async Task<List<RetentionAccessRequestCandidate>> GetAccessRequestCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = from q in context.RecordAccessRequests.AsNoTracking()
                    join r in context.FormRecords.AsNoTracking() on q.FormRecordId equals r.FormRecordId
                    where q.TenantId == filter.TenantId && ResolvedRequestStates.Contains(q.RequestStatusName) && q.RequestResolvedOn != null
                    select new { q, r.FormDefinitionId };
        if (filter.Cutoff is { } cutoff)
        {
            query = query.Where(x => x.q.RequestResolvedOn < cutoff);
        }

        if (filter.FormDefinitionId is { } form)
        {
            query = query.Where(x => x.FormDefinitionId == form);
        }

        if (filter.FormRecordId is { } record)
        {
            query = query.Where(x => x.q.FormRecordId == record);
        }

        var rows = await query.Where(x => !context.RetentionDispositionItems.Any(i => i.RetentionPurgeRunId == runId && i.RetentionCategoryName == "ResolvedAccessRequests" && i.DisposedEntityId == x.q.RecordAccessRequestId))
            .OrderBy(x => x.q.RecordAccessRequestId).Take(limit).Select(x => new { x.q.RecordAccessRequestId, x.q.FormRecordId, x.FormDefinitionId }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(x => new RetentionAccessRequestCandidate(x.RecordAccessRequestId, x.FormRecordId, x.FormDefinitionId)).ToList();
    }

    public async Task<List<RetentionPlaintextHistoryCandidate>> GetPlaintextHistoryCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // (record, field) pairs: the field is application-encrypted now (strengthened before the cut-off) and the record still holds plaintext
        // value rows of the field in an earlier revision (any typed plaintext table). The pair's entity id is derived in the engine.
        var fields = context.FieldDefinitions.AsNoTracking().Where(f => f.FieldProtectionMode == FieldProtectionModes.ApplicationEncrypted && f.ProtectionChangedOn != null);
        if (filter.Cutoff is { } cutoff)
        {
            fields = fields.Where(f => f.ProtectionChangedOn < cutoff);
        }

        if (filter.FormDefinitionId is { } form)
        {
            fields = fields.Where(f => f.FormDefinitionId == form);
        }

        var plaintext = context.FieldStringValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision })
            .Concat(context.FieldIntegerValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision }))
            .Concat(context.FieldDecimalValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision }))
            .Concat(context.FieldDateValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision }))
            .Concat(context.FieldDateTimeValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision }))
            .Concat(context.FieldGuidValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision }))
            .Concat(context.FieldBooleanValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision }))
            .Concat(context.FieldOptionValues.AsNoTracking().Select(v => new { v.TenantId, v.FormRecordId, v.FieldDefinitionId, v.ContentRevision }));
        var query = from v in plaintext
                    join f in fields on v.FieldDefinitionId equals f.FieldDefinitionId
                    join r in context.FormRecords.AsNoTracking() on v.FormRecordId equals r.FormRecordId
                    where v.TenantId == filter.TenantId && r.RecordStatus != PurgedRecordStatus && v.ContentRevision < r.RecordRevision
                    select new { v.FormRecordId, r.FormDefinitionId, v.FieldDefinitionId };
        if (filter.FormRecordId is { } record)
        {
            query = query.Where(x => x.FormRecordId == record);
        }

        // Pairs already recorded for this run are excluded by the engine's stable entity id (the digest cannot be computed in SQL).
        var recorded = await context.RetentionDispositionItems.AsNoTracking().Where(i => i.RetentionPurgeRunId == runId && i.RetentionCategoryName == "PreEncryptionPlaintextHistory")
            .Select(i => i.DisposedEntityId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var recordedSet = recorded.ToHashSet();
        var pairs = await query.Distinct().OrderBy(x => x.FormRecordId).ThenBy(x => x.FieldDefinitionId).Take(limit + recordedSet.Count).ToListAsync(cancellationToken).ConfigureAwait(false);
        return pairs.Select(x => new RetentionPlaintextHistoryCandidate(x.FormRecordId, x.FormDefinitionId, x.FieldDefinitionId))
            .Where(c => !recordedSet.Contains(Application.Features.Organizations.Retention.RetentionDispositionService.HistoryEntityId(c))).Take(limit).ToList();
    }

    public async Task<List<RetentionAttachmentVersionRow>> GetAttachmentVersionRowsAsync(Guid tenantId, Guid formRecordId, Guid? fileAttachmentVersionId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.FileAttachmentVersions.AsNoTracking().Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId);
        if (fileAttachmentVersionId is { } versionId)
        {
            query = query.Where(v => v.FileAttachmentVersionId == versionId);
        }

        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(v => new RetentionAttachmentVersionRow(v.FileAttachmentVersionId,
            Convert.ToBase64String(Application.Features.FormRecords.Integrity.BusinessSignedSchemas.Encode(v, (uint)v.RowSignatureKeyVersion)), v.StorageObjectKey)).ToList();
    }

    // ---- dispositions (purge credential) ----

    public Task DeleteRecordContentAsync(Guid tenantId, Guid formRecordId, RetentionDispositionItem item, CancellationToken cancellationToken) =>
        PurgeAsync(item, async context =>
        {
            await context.FieldStringValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldIntegerValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldDecimalValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldDateValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldDateTimeValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldGuidValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldBooleanValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldOptionValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldEncryptedValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FormRecordGroupRevisions.Where(g => g.TenantId == tenantId && g.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FileAttachmentVersions.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FileAttachments.Where(a => a.TenantId == tenantId && a.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            var sessions = context.UploadSessions.Where(s => s.TenantId == tenantId && s.FormRecordId == formRecordId).Select(s => s.UploadSessionId);
            await context.DocumentProcessingJobs.Where(j => sessions.Contains(j.UploadSessionId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.UploadSessions.Where(s => s.TenantId == tenantId && s.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FormRecordRevisions.Where(r => r.TenantId == tenantId && r.FormRecordId == formRecordId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FormRecords.Where(r => r.TenantId == tenantId && r.FormRecordId == formRecordId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.RecordStatus, PurgedRecordStatus), cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task DeletePlaintextHistoryAsync(Guid tenantId, Guid formRecordId, Guid fieldDefinitionId, long beforeContentRevision, RetentionDispositionItem item, CancellationToken cancellationToken) =>
        PurgeAsync(item, async context =>
        {
            // Plaintext typed tables only (never field_encrypted_values) and only revisions the Authority accepted as disposable.
            await context.FieldStringValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldIntegerValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldDecimalValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldDateValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldDateTimeValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldGuidValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldBooleanValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.FieldOptionValues.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && v.FieldDefinitionId == fieldDefinitionId && v.ContentRevision < beforeContentRevision).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task DeleteImportJobMetadataAsync(Guid tenantId, Guid importJobId, RetentionDispositionItem item, CancellationToken cancellationToken) =>
        PurgeAsync(item, async context =>
        {
            await context.ImportDuplicateKeys.Where(k => k.TenantId == tenantId && k.ImportJobId == importJobId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.ImportJobRows.Where(r => r.TenantId == tenantId && r.ImportJobId == importJobId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.ImportJobParts.Where(p => p.TenantId == tenantId && p.ImportJobId == importJobId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.ImportJobs.Where(j => j.TenantId == tenantId && j.ImportJobId == importJobId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task DeleteExportJobMetadataAsync(Guid tenantId, Guid exportJobId, RetentionDispositionItem item, CancellationToken cancellationToken) =>
        PurgeAsync(item, async context =>
        {
            await context.ExportJobRecords.Where(r => r.TenantId == tenantId && r.ExportJobId == exportJobId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.ExportJobParts.Where(p => p.TenantId == tenantId && p.ExportJobId == exportJobId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.ExportJobs.Where(j => j.TenantId == tenantId && j.ExportJobId == exportJobId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task DeleteAccessRequestAsync(Guid tenantId, Guid recordAccessRequestId, RetentionDispositionItem item, CancellationToken cancellationToken) =>
        PurgeAsync(item, async context =>
            await context.RecordAccessRequests.Where(r => r.TenantId == tenantId && r.RecordAccessRequestId == recordAccessRequestId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken);

    // ---- C17-M4: offboarding-only classes ----

    public async Task<List<RetentionOffboardingCandidate>> GetOffboardingCandidatesAsync(Guid tenantId, string category, Guid runId, int limit, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var recorded = context.RetentionDispositionItems.AsNoTracking().Where(i => i.RetentionPurgeRunId == runId && i.RetentionCategoryName == category).Select(i => i.DisposedEntityId);
        switch (category)
        {
            case RetentionCategories.ImportedRecordProvenance:
            case RetentionCategories.MigrationImportJobs:
            {
                var provenance = category == RetentionCategories.ImportedRecordProvenance;
                var jobs = await context.MigrationImportJobs.AsNoTracking().Where(j => j.TenantId == tenantId && !recorded.Contains(j.MigrationImportJobId))
                    .Where(j => !provenance || context.ImportedRecordRevisions.Any(r => r.MigrationImportJobId == j.MigrationImportJobId))
                    .OrderBy(j => j.MigrationImportJobId).Take(limit).Select(j => j.MigrationImportJobId).ToListAsync(cancellationToken).ConfigureAwait(false);
                var result = new List<RetentionOffboardingCandidate>();
                foreach (var job in jobs)
                {
                    var rows = await (from r in context.ImportedRecordRevisions.AsNoTracking()
                                      join f in context.FormRecords.AsNoTracking() on r.FormRecordId equals f.FormRecordId
                                      where r.TenantId == tenantId && r.MigrationImportJobId == job
                                      select new { r.FormRecordId, f.FormDefinitionId }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
                    var keys = provenance ? [] : await context.MigrationImportJobParts.AsNoTracking().Where(p => p.TenantId == tenantId && p.MigrationImportJobId == job && p.StorageObjectKey != null)
                        .Select(p => p.StorageObjectKey!).ToListAsync(cancellationToken).ConfigureAwait(false);
                    result.Add(new RetentionOffboardingCandidate(job, "MigrationImportJob", rows.Select(r => r.FormDefinitionId).Distinct().ToList(), rows.Select(r => r.FormRecordId).Distinct().ToList(), keys));
                }

                return result;
            }

            case RetentionCategories.FormDefinitions:
            {
                var forms = await context.FormDefinitions.AsNoTracking().Where(f => f.TenantId == tenantId && !recorded.Contains(f.FormDefinitionId))
                    .OrderBy(f => f.FormDefinitionId).Take(limit).Select(f => f.FormDefinitionId).ToListAsync(cancellationToken).ConfigureAwait(false);
                var result = new List<RetentionOffboardingCandidate>();
                foreach (var form in forms)
                {
                    // Records whose content is still present (not purged) keep the form: holds covering them retain it.
                    var retained = await context.FormRecords.AsNoTracking().Where(r => r.TenantId == tenantId && r.FormDefinitionId == form && r.RecordStatus != PurgedRecordStatus)
                        .OrderBy(r => r.FormRecordId).Take(1000).Select(r => r.FormRecordId).ToListAsync(cancellationToken).ConfigureAwait(false);
                    // C17 re-review R-6: staged upload objects of the form's fields go before their upload-session rows.
                    var staged = await (from s in context.UploadSessions.AsNoTracking()
                                        join f in context.FieldDefinitions.AsNoTracking() on s.FieldDefinitionId equals f.FieldDefinitionId
                                        where s.TenantId == tenantId && f.FormDefinitionId == form && s.StagingObjectPurgedOn == null
                                        select s.StagingObjectKey).ToListAsync(cancellationToken).ConfigureAwait(false);
                    result.Add(new RetentionOffboardingCandidate(form, "FormDefinition", [form], retained, staged.Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList()));
                }

                return result;
            }

            case RetentionCategories.OrganizationSettings:
            case RetentionCategories.OperationalRecords:
                return await recorded.ContainsAsync(tenantId, cancellationToken).ConfigureAwait(false) ? [] : [new RetentionOffboardingCandidate(tenantId, "Organization", [], [], [])];

            case RetentionCategories.OrganizationRecord:
                return await recorded.ContainsAsync(tenantId, cancellationToken).ConfigureAwait(false) || !await context.Tenants.AsNoTracking().AnyAsync(t => t.TenantId == tenantId, cancellationToken).ConfigureAwait(false)
                    ? [] : [new RetentionOffboardingCandidate(tenantId, "Tenant", [], [], [])];

            case RetentionCategories.SecurityIncidents:
                return (await context.SecurityIncidents.AsNoTracking().Where(i => i.TenantId == tenantId && !recorded.Contains(i.SecurityIncidentId)).OrderBy(i => i.SecurityIncidentId).Take(limit)
                    .Select(i => i.SecurityIncidentId).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(i => new RetentionOffboardingCandidate(i, "SecurityIncident", [], [], [])).ToList();

            case RetentionCategories.RetentionAdministration:
            {
                var proposals = await context.RetentionPurgeProposals.AsNoTracking().Where(p => p.TenantId == tenantId && !recorded.Contains(p.RetentionPurgeProposalId)).OrderBy(p => p.RetentionPurgeProposalId).Take(limit)
                    .Select(p => p.RetentionPurgeProposalId).ToListAsync(cancellationToken).ConfigureAwait(false);
                var runs = await context.RetentionPurgeRuns.AsNoTracking().Where(r => r.TenantId == tenantId && !recorded.Contains(r.RetentionPurgeRunId)).OrderBy(r => r.RetentionPurgeRunId).Take(limit)
                    .Select(r => r.RetentionPurgeRunId).ToListAsync(cancellationToken).ConfigureAwait(false);
                return [.. proposals.Select(p => new RetentionOffboardingCandidate(p, "RetentionPurgeProposal", [], [], [])), .. runs.Select(r => new RetentionOffboardingCandidate(r, "RetentionPurgeRun", [], [], []))];
            }

            case RetentionCategories.DirectoryPersonalData:
            case RetentionCategories.DirectoryIdentifiers:
            {
                var users = await context.Users.AsNoTracking().Where(u => u.TenantId == tenantId && !recorded.Contains(u.UserId)).OrderBy(u => u.UserId).Take(limit)
                    .Select(u => u.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
                var result = users.Select(u => new RetentionOffboardingCandidate(u, "User", [], [], [])).ToList();
                if (category == RetentionCategories.DirectoryPersonalData && result.Count < limit)
                {
                    var teams = await context.Teams.AsNoTracking().Where(t => t.TenantId == tenantId && !recorded.Contains(t.TeamId)).OrderBy(t => t.TeamId).Take(limit - result.Count)
                        .Select(t => t.TeamId).ToListAsync(cancellationToken).ConfigureAwait(false);
                    result.AddRange(teams.Select(t => new RetentionOffboardingCandidate(t, "Team", [], [], [])));
                }

                return result;
            }

            case RetentionCategories.RetentionPoliciesAndReleasedHolds:
            {
                var policies = await context.RetentionPolicies.AsNoTracking().Where(p => p.TenantId == tenantId && !recorded.Contains(p.RetentionPolicyId)).OrderBy(p => p.RetentionPolicyId).Take(limit)
                    .Select(p => p.RetentionPolicyId).ToListAsync(cancellationToken).ConfigureAwait(false);
                var result = policies.Select(p => new RetentionOffboardingCandidate(p, "RetentionPolicy", [], [], [])).ToList();
                if (result.Count < limit)
                {
                    var holds = await context.LegalHolds.AsNoTracking().Where(h => h.TenantId == tenantId && !recorded.Contains(h.LegalHoldId)).OrderBy(h => h.LegalHoldId).Take(limit - result.Count)
                        .Select(h => new { h.LegalHoldId, h.HoldStatusName, h.FormDefinitionId, h.FormRecordId }).ToListAsync(cancellationToken).ConfigureAwait(false);
                    result.AddRange(holds.Select(h => new RetentionOffboardingCandidate(h.LegalHoldId, "LegalHold", h.FormDefinitionId is { } f ? [f] : [], h.FormRecordId is { } r ? [r] : [], [],
                        h.HoldStatusName == LegalHoldStates.Active)));
                }

                return result;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(category), category, "not an offboarding-only class");
        }
    }

    public Task DisposeOffboardingEntityAsync(Guid tenantId, string category, RetentionOffboardingCandidate candidate, RetentionDispositionItem item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var id = candidate.EntityId;
        return PurgeOffboardingAsync(item, category switch
        {
            RetentionCategories.ImportedRecordProvenance => async context =>
                await context.Database.ExecuteSqlAsync($"DELETE FROM imported_record_revisions WHERE tenant_id = {tenantId} AND migration_import_job_id = {id}", cancellationToken).ConfigureAwait(false),
            RetentionCategories.MigrationImportJobs => async context =>
            {
                await context.Database.ExecuteSqlAsync($"DELETE FROM migration_import_job_parts WHERE tenant_id = {tenantId} AND migration_import_job_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM migration_import_jobs WHERE tenant_id = {tenantId} AND migration_import_job_id = {id}", cancellationToken).ConfigureAwait(false);
            },
            RetentionCategories.FormDefinitions => context => DeleteFormDefinitionAsync(context, tenantId, id, cancellationToken),
            RetentionCategories.OrganizationSettings => context => DeleteOrganizationSettingsAsync(context, tenantId, cancellationToken),
            RetentionCategories.OperationalRecords => async context =>
            {
                // C17 re-review R-6: duplicate-detection key material, registration abandonment checks and Authority command operations.
                await context.Database.ExecuteSqlAsync($"DELETE FROM import_duplicate_mac_keys WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM record_registration_abandonment_checks WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM authority_command_operations WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
            },
            RetentionCategories.DirectoryPersonalData when candidate.EntityTypeName == "Team" => async context =>
            {
                await context.Database.ExecuteSqlAsync($"DELETE FROM team_membership_projection_states WHERE tenant_id = {tenantId} AND team_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM team_memberships WHERE tenant_id = {tenantId} AND team_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM teams WHERE tenant_id = {tenantId} AND team_id = {id}", cancellationToken).ConfigureAwait(false);
            },
            RetentionCategories.DirectoryPersonalData => async context =>
            {
                await context.Database.ExecuteSqlAsync($"DELETE FROM user_preferences WHERE tenant_id = {tenantId} AND user_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM user_ui_preferences WHERE tenant_id = {tenantId} AND user_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM user_presences WHERE tenant_id = {tenantId} AND user_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM user_notifications WHERE tenant_id = {tenantId} AND recipient_user_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM team_membership_projection_states WHERE tenant_id = {tenantId} AND member_user_id = {id}", cancellationToken).ConfigureAwait(false);
                await context.Database.ExecuteSqlAsync($"DELETE FROM team_memberships WHERE tenant_id = {tenantId} AND user_id = {id}", cancellationToken).ConfigureAwait(false);
                // The organization is marked offboarded first, so a case owner's later sign-in never writes names, times or presence again (R-5).
                await context.Database.ExecuteSqlAsync($"UPDATE tenants SET tenant_lifecycle_status = {Domain.Features.Identity.Tenant.OffboardedStatus} WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
                // Personal fields erased; the id, issuer and subject stay (evidence references the id; case owners sign in for the receipt).
                var placeholder = "erased-" + id.ToString("N") + "@offboarded.invalid";
                await context.Database.ExecuteSqlAsync($"UPDATE users SET display_name = {ErasedDisplayName}, email_address = {placeholder}, identity_display_name = '', preferred_name = NULL, job_title = NULL, is_active = FALSE, is_display_name_overridden = TRUE, last_signed_in_on = NULL WHERE tenant_id = {tenantId} AND user_id = {id}", cancellationToken).ConfigureAwait(false);
            },
            RetentionCategories.RetentionPoliciesAndReleasedHolds when candidate.EntityTypeName == "LegalHold" => async context =>
            {
                var deleted = await context.Database.ExecuteSqlAsync($"DELETE FROM legal_holds WHERE tenant_id = {tenantId} AND legal_hold_id = {id} AND hold_status_name = 'Released'", cancellationToken).ConfigureAwait(false);
                if (deleted == 0)
                {
                    throw new RetentionDisposalBlockedException("LEGAL_HOLD_NOT_RELEASED");
                }
            },
            RetentionCategories.RetentionPoliciesAndReleasedHolds => async context =>
                await context.Database.ExecuteSqlAsync($"DELETE FROM retention_policies WHERE tenant_id = {tenantId} AND retention_policy_id = {id}", cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "not a disposable offboarding-only class"),
        }, cancellationToken);
    }

    /// <summary>The display name an offboarded user keeps (no personal data).</summary>
    public const string ErasedDisplayName = "Former member";

    /// <summary>
    /// C17-M4: one form definition with everything that belongs to it: the shells of its purged records (and their shares, links, requests and
    /// provenance), fields, options, groups, drafts, versions, translations, relationship definitions, import keys, protection migrations and
    /// released holds. Any row still referenced by retained data makes the transaction fail and roll back (reported for manual review).
    /// </summary>
    private static async Task DeleteFormDefinitionAsync(BusinessDbContext context, Guid tenantId, Guid formId, CancellationToken cancellationToken)
    {
        var db = context.Database;
        await db.ExecuteSqlAsync($"""
            DELETE FROM record_share_fields WHERE tenant_id = {tenantId} AND record_share_id IN (
                SELECT s.record_share_id FROM record_shares s JOIN form_records r ON r.form_record_id = s.form_record_id WHERE r.tenant_id = {tenantId} AND r.form_definition_id = {formId})
            """, cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM record_shares WHERE tenant_id = {tenantId} AND form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"""
            DELETE FROM form_record_relationships WHERE tenant_id = {tenantId} AND (
                parent_form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId})
                OR child_form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId}))
            """, cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM record_access_requests WHERE tenant_id = {tenantId} AND form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM imported_record_revisions WHERE tenant_id = {tenantId} AND form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM form_record_creation_attempts WHERE tenant_id = {tenantId} AND form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"""
            DELETE FROM field_protection_migration_items WHERE tenant_id = {tenantId} AND (
                form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId})
                OR field_protection_migration_id IN (SELECT field_protection_migration_id FROM field_protection_migrations WHERE tenant_id = {tenantId} AND form_definition_id = {formId}))
            """, cancellationToken).ConfigureAwait(false);
        // Only purged shells remain (the engine refuses a form with records whose content is still present).
        await db.ExecuteSqlAsync($"DELETE FROM form_records WHERE tenant_id = {tenantId} AND form_definition_id = {formId} AND record_status = {PurgedRecordStatus}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM field_protection_reconciliations WHERE tenant_id = {tenantId} AND form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM field_protection_migrations WHERE tenant_id = {tenantId} AND form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"""
            DELETE FROM document_processing_jobs WHERE upload_session_id IN (
                SELECT s.upload_session_id FROM upload_sessions s JOIN field_definitions f ON f.field_definition_id = s.field_definition_id WHERE s.tenant_id = {tenantId} AND f.form_definition_id = {formId})
            """, cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM upload_sessions WHERE tenant_id = {tenantId} AND field_definition_id IN (SELECT field_definition_id FROM field_definitions WHERE form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM record_share_fields WHERE tenant_id = {tenantId} AND field_definition_id IN (SELECT field_definition_id FROM field_definitions WHERE form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"""
            DELETE FROM organization_catalog_option_policies WHERE tenant_id = {tenantId} AND field_option_id IN (
                SELECT o.field_option_id FROM field_options o JOIN field_definitions f ON f.field_definition_id = o.field_definition_id WHERE f.form_definition_id = {formId})
            """, cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM field_options WHERE field_definition_id IN (SELECT field_definition_id FROM field_definitions WHERE form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM field_definitions WHERE form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM group_definitions WHERE form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM form_relationship_definitions WHERE tenant_id = {tenantId} AND (parent_form_definition_id = {formId} OR child_form_definition_id = {formId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM form_definition_translations WHERE tenant_id = {tenantId} AND form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM import_duplicate_keys WHERE tenant_id = {tenantId} AND target_form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM legal_holds WHERE tenant_id = {tenantId} AND form_definition_id = {formId} AND hold_status_name = 'Released'", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM form_drafts WHERE form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM form_versions WHERE form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        var deleted = await db.ExecuteSqlAsync($"DELETE FROM form_definitions WHERE tenant_id = {tenantId} AND form_definition_id = {formId}", cancellationToken).ConfigureAwait(false);
        if (deleted != 1)
        {
            throw new RetentionDisposalBlockedException("FORM_DEFINITION_NOT_FOUND");
        }
    }

    /// <summary>C17-M4: the organization's settings, branding, security policy, catalogue configuration, option lists and field concepts.</summary>
    private static async Task DeleteOrganizationSettingsAsync(BusinessDbContext context, Guid tenantId, CancellationToken cancellationToken)
    {
        var db = context.Database;
        await db.ExecuteSqlAsync($"DELETE FROM organization_setting_candidates WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM organization_settings WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM organization_brandings WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM organization_security_policies WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM organization_catalog_option_policies WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM organization_list_configurations WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM list_option_dependencies WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM option_geographic_affinities WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM option_list_items WHERE option_list_id IN (SELECT option_list_id FROM option_lists WHERE tenant_id = {tenantId})", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM option_lists WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM organization_catalog_changes WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
        await db.ExecuteSqlAsync($"DELETE FROM field_concepts WHERE tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <see cref="PurgeAsync"/> for the offboarding-only classes: a refusal by retained rows (foreign key, guard trigger or check) rolls the
    /// transaction back and becomes <see cref="RetentionDisposalBlockedException"/>.
    /// </summary>
    private async Task PurgeOffboardingAsync(RetentionDispositionItem item, Func<BusinessDbContext, Task> delete, CancellationToken cancellationToken)
    {
        try
        {
            await PurgeAsync(item, delete, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (FindPostgres(ex) is { SqlState: "23503" or "23514" or "23001" or "P0001" } blocked)
        {
            throw new RetentionDisposalBlockedException(blocked.SqlState == "23503" ? "REFERENCED_BY_RETAINED_ROWS" : "REFUSED_BY_DATABASE_GUARD", ex);
        }
    }

    private static Npgsql.PostgresException? FindPostgres(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is Npgsql.PostgresException postgres)
            {
                return postgres;
            }
        }

        return null;
    }

    public async Task<int> RecordItemFailureAsync(Guid tenantId, Guid retentionPurgeRunId, string categoryName, Guid entityId, DateTimeOffset failedOn, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var attempt = await context.RetentionItemAttempts.FirstOrDefaultAsync(a => a.TenantId == tenantId && a.RetentionPurgeRunId == retentionPurgeRunId
            && a.RetentionCategoryName == categoryName && a.DisposedEntityId == entityId, cancellationToken).ConfigureAwait(false);
        if (attempt is null)
        {
            attempt = new RetentionItemAttempt
            {
                RetentionItemAttemptId = Guid.CreateVersion7(), TenantId = tenantId, RetentionPurgeRunId = retentionPurgeRunId, RetentionCategoryName = categoryName,
                DisposedEntityId = entityId, FailedAttemptCount = 1, LastFailedOn = failedOn,
            };
            context.RetentionItemAttempts.Add(attempt);
        }
        else
        {
            attempt.FailedAttemptCount++;
            attempt.LastFailedOn = failedOn;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return attempt.FailedAttemptCount;
    }

    public async Task RecordItemAsync(RetentionDispositionItem item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.RetentionDispositionItems.Add(item);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task PurgeAsync(RetentionDispositionItem item, Func<BusinessDbContext, Task> delete, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (purge.ConnectionString is null)
        {
            throw new RetentionPurgeCredentialUnavailableException();
        }

        await using var context = new BusinessDbContext(new DbContextOptionsBuilder<BusinessDbContext>().UseNpgsql(purge.ConnectionString).Options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await delete(context).ConfigureAwait(false);
        context.RetentionDispositionItems.Add(item);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
