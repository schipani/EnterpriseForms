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
