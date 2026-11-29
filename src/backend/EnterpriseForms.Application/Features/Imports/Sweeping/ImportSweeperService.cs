using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Sweeping;

public sealed record ImportSweepResult(int ExpiredJobs, int ErasedJobs, int ErasureFailures);

/// <summary>
/// Phase C13 WP3 (WP-0 §3.12 "Retention", §4): the Worker's import sweeper. It makes no user decision: it revokes the Authority import
/// authorization of an expired or abandoned job with the business workload credential (revoke only), derives the final report from the
/// Authority evidence read as the workload, and erases the artifacts — source parts, reports and the sealed seed — 7 days after a job is
/// terminal (immediately for a job abandoned before approval): blobs deleted, wrapped data keys and the sealed seed erased. Job metadata and
/// the duplicate ledger stay (retention is Phase C16).
/// </summary>
public sealed class ImportSweeperService(IBusinessStore store, IImportAuthorizationAuthority authority, ImportEvidenceReconciler reconciler, ImportSourceStore sources, TimeProvider clock, ImportOptions options)
{
    private const int BatchSize = 50;

    public async Task<ImportSweepResult> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        List<ImportJob> due;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            due = await scope.GetImportJobsDueForSweepAsync(now, now.AddDays(-options.ArtifactRetentionDays), BatchSize, cancellationToken).ConfigureAwait(false);
        }

        var expired = 0;
        foreach (var job in due.Where(j => !ImportJobStates.IsTerminal(j.ImportJobState) && j.ExpiresOn <= now))
        {
            try
            {
                await ExpireAsync(job, cancellationToken).ConfigureAwait(false);
                expired++;
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or IOException or ImportIntegrityException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Retried by the next sweep; the Authority's own expiry bounds the authorization regardless.
            }
        }

        var erased = 0;
        var failures = 0;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            due = await scope.GetImportJobsDueForSweepAsync(now, now.AddDays(-options.ArtifactRetentionDays), BatchSize, cancellationToken).ConfigureAwait(false);
        }

        // §3.12 "Retention": 7 days after a job is terminal, or as soon as an abandoned job expired (24 h after creation before approval, or when
        // the approval itself expired; AI review m6), whether or not it had been approved.
        foreach (var job in due.Where(j => ImportJobStates.IsTerminal(j.ImportJobState) && j.ArtifactsErasedOn is null
            && (j.TerminalOn <= now.AddDays(-options.ArtifactRetentionDays) || j.StateReasonCode == ImportErrorCodes.Expired)))
        {
            if (await EraseAsync(job, cancellationToken).ConfigureAwait(false))
            {
                erased++;
            }
            else
            {
                failures++;
            }
        }

        return new ImportSweepResult(expired, erased, failures);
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
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return true;
    }
}
