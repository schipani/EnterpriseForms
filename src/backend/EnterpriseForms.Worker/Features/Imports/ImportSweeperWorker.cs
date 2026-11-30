using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Sweeping;

namespace EnterpriseForms.Worker.Features.Imports;

/// <summary>
/// Phase C13 WP3 (WP-0 §3.12): the import sweeper loop, hosted by the Worker (service identity; it makes no user decision). Expiry with
/// Authority revocation (revoke only), the evidence-derived final report, and crypto-erasure of source parts, reports and the sealed seed.
/// Logs counts and exception types only; no exception escapes the loop.
/// </summary>
public sealed partial class ImportSweeperWorker(ImportSweeperService sweeper, ImportOptions options, ILogger<ImportSweeperWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger, options.SweepIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await sweeper.SweepAsync(stoppingToken).ConfigureAwait(false);
                if (result.ExpiredJobs + result.ErasedJobs + result.ErasureFailures + result.LedgerReconciledJobs > 0)
                {
                    LogSwept(logger, result.ExpiredJobs, result.ErasedJobs, result.ErasureFailures, result.LedgerReconciledJobs);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Import sweep: {Expired} expired, {Erased} erased, {Failures} erasure failures, {Reconciled} duplicate ledgers reconciled.")]
    private static partial void LogSwept(ILogger logger, int expired, int erased, int failures, int reconciled);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import sweeper transient failure {ExceptionType}.")]
    private static partial void LogLoopError(ILogger logger, string exceptionType);
}
