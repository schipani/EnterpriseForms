using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Sweeping;

namespace EnterpriseForms.Worker.Features.Imports;

/// <summary>
/// Phase C13 WP3 (WP-0 §3.12): the import sweeper loop, hosted by the Worker (service identity; it makes no user decision). Expiry with
/// Authority revocation (revoke only), the evidence-derived final report, and crypto-erasure of source parts, reports and the sealed seed.
/// Logs counts and exception types only; no exception escapes the loop.
/// <para>Phase C16 (OD-AI-10): after each import sweep, the registration abandonment sweep nominates stale registrations without accepted
/// content to the Authority and frees the child-list slots of the ones it abandoned (counts only in the log).</para>
/// </summary>
public sealed partial class ImportSweeperWorker(ImportSweeperService sweeper, RegistrationAbandonmentSweeper abandonment, ImportOptions options, ILogger<ImportSweeperWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger, options.SweepIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await sweeper.SweepAsync(stoppingToken).ConfigureAwait(false);
                if (result.AnyActivity)
                {
                    LogSwept(logger, result.ExpiredJobs, result.ExpiryFailures, result.ErasedJobs, result.ErasureFailures, result.LedgerReconciledJobs, result.OutcomesReconciledJobs,
                        result.EvidenceReconciliationFailures, result.EvidenceReconciliationsStopped, result.OpenJobLedgersStaged, result.OpenJobLedgerFailures);
                }

                if (result.UnexpectedJobFailures > 0)
                {
                    LogUnexpected(logger, result.UnexpectedJobFailures);
                }

                // Fourth AI review F7: one warning per unexpected job failure, with the job, the phase and the exception's type name only.
                foreach (var failure in result.UnexpectedFailures ?? [])
                {
                    LogUnexpectedJobFailure(logger, failure.ImportJobId, failure.SweepPhaseName, failure.ExceptionTypeName);
                }

                // Sixth AI review m6: one warning per job whose revocation could not be confirmed after repeated attempts (ids, phase, kind, count).
                foreach (var escalation in result.RevocationEscalations ?? [])
                {
                    LogRevocationNotConfirmed(logger, escalation.ImportJobId, escalation.SweepPhaseName, escalation.FailureKindName, escalation.AttemptCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A sweeper loop must survive every failure; it logs the exception type only and retries at the next interval.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogLoopError(logger, ex.GetType().Name);
            }

            try
            {
                var abandoned = await abandonment.SweepAsync(stoppingToken).ConfigureAwait(false);
                if (abandoned.AnyActivity)
                {
                    LogAbandonment(logger, abandoned.NominatedRecords, abandoned.AbandonedRecords, abandoned.NotEligibleRecords, abandoned.AuthorityFailures, abandoned.CleanedUpRecords);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // As above: the abandonment sweep is retried at the next interval; the exception type only is logged.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogLoopError(logger, ex.GetType().Name);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(options.SweepIntervalSeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Import sweeper started (interval {IntervalSeconds} s).")]
    private static partial void LogStarted(ILogger logger, int intervalSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import sweep: {Expired} expired ({ExpiryFailures} failed), {Erased} erased ({ErasureFailures} failed), {LedgersReconciled} duplicate ledgers and {OutcomesReconciled} outcomes reconciled ({ReconciliationFailures} failed, {ReconciliationsStopped} stopped on an integrity failure), {OpenLedgersStaged} open-job ledgers staged ({OpenLedgerFailures} failed).")]
    private static partial void LogSwept(ILogger logger, int expired, int expiryFailures, int erased, int erasureFailures, int ledgersReconciled, int outcomesReconciled, int reconciliationFailures,
        int reconciliationsStopped, int openLedgersStaged, int openLedgerFailures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import sweep: {Count} job failures of an unexpected kind (each confined to its job and counted).")]
    private static partial void LogUnexpected(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import sweep: unexpected failure of import job {ImportJobId} in {SweepPhase}: {ExceptionType} (confined to the job and counted).")]
    private static partial void LogUnexpectedJobFailure(ILogger logger, Guid importJobId, string sweepPhase, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import sweep: import job {ImportJobId} is still not reconciled in {SweepPhase} ({FailureKind}) after {AttemptCount} attempts.")]
    private static partial void LogRevocationNotConfirmed(ILogger logger, Guid importJobId, string sweepPhase, string failureKind, int attemptCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Registration abandonment sweep: {Nominated} nominated, {Abandoned} abandoned, {NotEligible} not eligible, {AuthorityFailures} Authority failures, {CleanedUp} list slots freed.")]
    private static partial void LogAbandonment(ILogger logger, int nominated, int abandoned, int notEligible, int authorityFailures, int cleanedUp);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import sweeper transient failure {ExceptionType}.")]
    private static partial void LogLoopError(ILogger logger, string exceptionType);
}
