using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Imports.Sweeping;

public sealed record ImportSweepResult(int ExpiredJobs, int ErasedJobs, int ErasureFailures, int LedgerReconciledJobs = 0, int OpenJobLedgersStaged = 0, int LedgerReconciliationFailures = 0);

/// <summary>
/// Phase C13 WP3 (WP-0 §3.12 "Retention", §4): the Worker's import sweeper. It makes no user decision: it revokes the Authority import
/// authorization of an expired or abandoned job with the business workload credential (revoke only), derives the final report from the
/// Authority evidence read as the workload, and erases the artifacts — source parts, reports and the sealed seed — 7 days after a job is
/// terminal (immediately for a job abandoned before approval): blobs deleted, wrapped data keys and the sealed seed erased. Job metadata and
/// the duplicate ledger stay (retention is Phase C16).
/// <para>
/// Owner decision 2026-11-29 (item 4): a terminal job with duplicate detection whose ledger was not reconciled when it ended (the Authority's
/// evidence could not be read) is reconciled here from the workload's evidence and the MACs stored on its rows at approval: the entry of every
/// record committed by the import is written, before or after its artifacts are erased (erasure does not wait for it and it does not need the
/// source, the seed or the MAC key). It creates no record and uses only the business workload evidence path.
/// </para>
/// <para>
/// Duplicate-ledger review corrections: an open job whose step lease expired without being released (a crashed step) has the ledger entries
/// of its committed records staged from the same evidence and stored MACs, which bounds the time a committed record lacks its entry (M2 b;
/// the job is not changed, its expired lease is released). Every job's work is isolated: a failure of one job (an outage, a busy organization
/// lock, an integrity failure) never ends the sweep for the others (M3 c); a failed reconciliation is counted on the job, and the least recently
/// attempted jobs are taken first (M3 a); an integrity failure records the existing integrity incident (M3 b; one active incident absorbs
/// repeats). After erasure, the stored MACs of a reconciled job's rows that did not commit are cleared (minor 5, data minimization).
/// </para>
/// </summary>
public sealed class ImportSweeperService(IBusinessStore store, IImportAuthorizationAuthority authority, ImportEvidenceReconciler reconciler, ImportSourceStore sources, ISecurityIncidentRecorder incidents, TimeProvider clock, ImportOptions options)
{
    /// <summary>The incident detection source of the sweeper's integrity failures.</summary>
    public const string DetectionSource = "ImportSweeper";

    public async Task<ImportSweepResult> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var batch = options.SweepBatchSize;
        List<ImportJob> due;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            due = await scope.GetImportJobsDueForSweepAsync(now, now.AddDays(-options.ArtifactRetentionDays), batch, cancellationToken).ConfigureAwait(false);
        }

        var expired = 0;
        foreach (var job in due.Where(j => !ImportJobStates.IsTerminal(j.ImportJobState) && j.ExpiresOn <= now))
        {
            try
            {
                await ExpireAsync(job, cancellationToken).ConfigureAwait(false);
                expired++;
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                // Retried by the next sweep; the Authority's own expiry bounds the authorization regardless.
            }
        }

        // Review M2 (b): open jobs whose step crashed (an expired, unreleased lease) get the ledger entries of their committed records now.
        var staged = 0;
        List<ImportJob> crashed;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            crashed = await scope.GetOpenImportJobsWithExpiredLeaseAsync(now, batch, cancellationToken).ConfigureAwait(false);
        }

        foreach (var job in crashed)
        {
            try
            {
                if (await StageOpenJobLedgerAsync(job, cancellationToken).ConfigureAwait(false))
                {
                    staged++;
                }
            }
            catch (ImportIntegrityException ex)
            {
                await IntegrityIncidentAsync(job, ex).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                // Retried by the next sweep while the lease stays expired; the job's own next step backfills the same entries.
            }
        }

        var reconciled = 0;
        var reconciliationFailures = 0;
        List<ImportJob> unreconciled;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            unreconciled = await scope.GetImportJobsAwaitingLedgerReconciliationAsync(batch, cancellationToken).ConfigureAwait(false);
        }

        foreach (var job in unreconciled)
        {
            try
            {
                if (await ReconcileLedgerAsync(job, cancellationToken).ConfigureAwait(false))
                {
                    reconciled++;
                    continue;
                }
            }
            catch (ImportIntegrityException ex)
            {
                await IntegrityIncidentAsync(job, ex).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                // Retried by a later sweep: the stored MACs and the Authority's evidence do not expire with the artifacts.
            }

            reconciliationFailures++;
            await RecordReconciliationAttemptAsync(job, cancellationToken).ConfigureAwait(false);
        }

        var erased = 0;
        var failures = 0;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            due = await scope.GetImportJobsDueForSweepAsync(now, now.AddDays(-options.ArtifactRetentionDays), batch, cancellationToken).ConfigureAwait(false);
        }

        // §3.12 "Retention": 7 days after a job is terminal, or as soon as an abandoned job expired (24 h after creation before approval, or when
        // the approval itself expired; AI review m6), whether or not it had been approved.
        foreach (var job in due.Where(j => ImportJobStates.IsTerminal(j.ImportJobState) && j.ArtifactsErasedOn is null
            && (j.TerminalOn <= now.AddDays(-options.ArtifactRetentionDays) || j.StateReasonCode == ImportErrorCodes.Expired)))
        {
            bool done;
            try
            {
                done = await EraseAsync(job, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
            {
                done = false;
            }

            if (done)
            {
                erased++;
            }
            else
            {
                failures++;
            }
        }

        return new ImportSweepResult(expired, erased, failures, reconciled, staged, reconciliationFailures);
    }

    /// <summary>A failure confined to one job: the sweep continues with the next one (review M3 c). A requested cancellation is not one.</summary>
    private static bool IsJobFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is AuthorityClientException or HttpRequestException or IOException or ImportIntegrityException or BusinessException or Documents.Ports.EncryptionUnavailableException
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>
    /// Item 4, review minor 1: the ledger entries of a terminal job's committed records from the workload's evidence, then the job is marked
    /// reconciled; when its artifacts are already erased, the MACs of its rows that did not commit are cleared (minor 5). Stored evidence that
    /// is not whole is an integrity failure (thrown; the job stays unreconciled).
    /// </summary>
    private async Task<bool> ReconcileLedgerAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var evidence = await reconciler.EvidenceAsync(null, job, cancellationToken).ConfigureAwait(false);
        if (!ImportEvidenceReconciler.IsCompleteEvidence(job, evidence))
        {
            return false;
        }

        bool erased;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || !ImportJobStates.IsTerminal(tracked.ImportJobState) || tracked.LedgerReconciledOn is not null || tracked.AuthorityImportAuthorizationId != job.AuthorityImportAuthorizationId)
            {
                return false;
            }

            var now = clock.GetUtcNow();
            var rows = await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (!ImportEvidenceReconciler.LedgerEvidenceIntact(tracked, rows))
            {
                throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
            }

            await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, tracked, rows, evidence, now, cancellationToken).ConfigureAwait(false);
            tracked.LedgerReconciledOn = now;
            ImportJobLifecycle.Touch(tracked, now);
            erased = tracked.ArtifactsErasedOn is not null;
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (erased)
        {
            await ClearUncommittedMacsAsync(job, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Review M2 (b): an open job whose step lease expired without being released. The ledger entries of the records the workload's evidence
    /// shows committed by it are staged from the MACs stored at approval (the same path as every other ledger write), under the organization's
    /// import lock; the job itself is not changed (a later step of the importer continues it unchanged), and the expired lease is released so
    /// the next sweep does not take the job again. True when entries were staged.
    /// </summary>
    private async Task<bool> StageOpenJobLedgerAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var evidence = await reconciler.EvidenceAsync(null, job, cancellationToken).ConfigureAwait(false);
        var staged = 0;
        if (evidence.Any(e => e.FirstContentCommittedUnderImport))
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            await scope.AcquireImportOrganizationLockAsync(job.TenantId, cancellationToken).ConfigureAwait(false);
            var rows = await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (!ImportEvidenceReconciler.LedgerEvidenceIntact(job, rows))
            {
                throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
            }

            staged = await ImportEvidenceReconciler.StageLedgerEntriesAsync(scope, job, rows, evidence, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            if (staged > 0)
            {
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // Only the crashed owner's expired lease: a step that took the lease meanwhile holds it under another owner and is not affected.
        await using (var release = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await release.ReleaseImportJobLeaseAsync(job.ImportJobId, job.JobLeaseOwnerText!, cancellationToken).ConfigureAwait(false);
            await release.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return staged > 0;
    }

    /// <summary>Review M3 (a): a failed reconciliation is counted on the terminal job, which moves it behind the jobs attempted less recently.</summary>
    private async Task RecordReconciliationAttemptAsync(ImportJob job, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is null || !ImportJobStates.IsTerminal(tracked.ImportJobState) || tracked.LedgerReconciledOn is not null)
            {
                return;
            }

            var now = clock.GetUtcNow();
            tracked.LedgerReconciliationAttemptCount++;
            tracked.LedgerReconciliationAttemptedOn = tracked.LedgerReconciliationAttemptedOn is { } last && last > now ? last : now;
            ImportJobLifecycle.Touch(tracked, now);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsJobFailure(ex, cancellationToken))
        {
            // The attempt is not counted; the job keeps its place and is retried.
        }
    }

    /// <summary>
    /// Review M3 (b): the existing integrity incident (ConfirmedIntegrityMismatch) for a job whose stored duplicate-ledger evidence or Authority
    /// binding failed verification, as the execution paths record it (ids and codes only; the recorder's deduplication folds repeats into one
    /// active incident; recording never throws).
    /// </summary>
    private Task IntegrityIncidentAsync(ImportJob job, ImportIntegrityException ex) =>
        incidents.RecordAsync(new SecurityIncidentObservation(job.TenantId, null, Guid.CreateVersion7(), SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, DetectionSource,
            SecurityIncidentClassifier.SanitizeCode(ex.ReasonCode)), CancellationToken.None);

    /// <summary>
    /// Review minor 5 (data minimization): once a terminal job's ledger is reconciled and its artifacts are erased, the stored source-key MACs
    /// of its rows whose final outcome is not a commit are cleared (the guard allows exactly this). Their ledger role is over: a committed
    /// record's entry is already in the ledger, and nothing is ever written from a row that did not commit. Committed rows keep theirs.
    /// </summary>
    private async Task ClearUncommittedMacsAsync(ImportJob job, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
        if (tracked is not { TerminalOn: not null, ArtifactsErasedOn: not null, LedgerReconciledOn: not null })
        {
            return;
        }

        var now = clock.GetUtcNow();
        var cleared = 0;
        foreach (var row in await scope.GetImportJobRowsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false))
        {
            if (row.SourceKeyMacHex is not null && ImportRowOutcomes.FinalNotCommitted.Contains(row.RowOutcomeCode))
            {
                row.SourceKeyMacHex = null;
                row.DuplicateMacKeyVersion = null;
                row.RowModifiedOn = now;
                cleared++;
            }
        }

        if (cleared > 0)
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ExpireAsync(ImportJob job, CancellationToken cancellationToken)
    {
        if (job.AuthorityImportAuthorizationId is { } authorizationId)
        {
            await authority.RevokeAsWorkloadAsync(new AuthorityRevokeImportRequest(job.TenantId, authorizationId, null, "EXPIRED"), cancellationToken).ConfigureAwait(false);
            var evidence = await reconciler.EvidenceAsync(null, job, cancellationToken).ConfigureAwait(false);
            await reconciler.FinalizeAsync(null, job.ImportJobId, job.TenantId, job.RequestedByUserId, evidence, ImportJobStates.Failed, ImportErrorCodes.Expired, cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
        if (tracked is null || ImportJobStates.IsTerminal(tracked.ImportJobState))
        {
            return;
        }

        tracked.LastErrorCode = ImportErrorCodes.Expired;
        ImportJobLifecycle.Move(tracked, ImportJobStates.CanTransition(tracked.ImportJobState, ImportJobStates.Failed) ? ImportJobStates.Failed : ImportJobStates.Cancelled, clock.GetUtcNow(), ImportErrorCodes.Expired);
        reconciler.Record(scope, null, tracked, AuditActions.ImportExpired, "an abandoned import expired before approval", new { importJobId = tracked.ImportJobId, reasonCode = ImportErrorCodes.Expired });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Crypto-erase: every blob deleted first; a key is erased only once its blob is gone (a failed delete is retried by the next sweep).</summary>
    private async Task<bool> EraseAsync(ImportJob job, CancellationToken cancellationToken)
    {
        List<ImportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
        }

        var complete = true;
        var purged = 0;
        foreach (var part in parts.Where(p => p.PartPurgedOn is null))
        {
            try
            {
                await sources.DeleteAsync(part, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                complete = false;
                continue;
            }

            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var tracked = (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Single(p => p.ImportJobPartId == part.ImportJobPartId);
            if (tracked.PartPurgedOn is null)
            {
                tracked.WrappedDataKeyBytes = null;
                tracked.PartPurgedOn = clock.GetUtcNow();
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                purged++;
            }
        }

        if (!complete)
        {
            return false;
        }

        var reconciled = false;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await scope.FindImportJobAsync(job.TenantId, job.RequestedByUserId, job.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (tracked is not null && tracked.ArtifactsErasedOn is null)
            {
                tracked.SealedJobSeedBytes = null;
                tracked.JobSeedWrappedKeyBytes = null;
                tracked.ArtifactsErasedOn = clock.GetUtcNow();
                ImportJobLifecycle.Touch(tracked, clock.GetUtcNow());
                reconciler.Record(scope, null, tracked, AuditActions.ImportArtifactsErased, "import source parts, reports and the sealed seed were erased", new { importJobId = tracked.ImportJobId, partCount = purged });
                reconciled = tracked.LedgerReconciledOn is not null;
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (reconciled)
        {
            await ClearUncommittedMacsAsync(job, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }
}
