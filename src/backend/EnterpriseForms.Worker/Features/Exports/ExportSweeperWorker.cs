using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.Sweeping;

namespace EnterpriseForms.Worker.Features.Exports;

/// <summary>
/// Phase C12 WP3 (WP-0 §3.9): the export sweeper loop, hosted by the Worker (service identity; deletes only by rows). Expiry, Authority
/// revocation on expiry, purge with key erasure, and uncommitted part attempts older than the sweep age. Logs counts and exception types only.
/// </summary>
public sealed partial class ExportSweeperWorker(ExportSweeperService sweeper, ExportOptions options, ILogger<ExportSweeperWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger, options.SweepIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await sweeper.SweepAsync(stoppingToken).ConfigureAwait(false);
                if (result.JobsExpired + result.SubmissionsFailed + result.PartsPurged + result.PurgeFailures > 0)
                {
                    LogSwept(logger, result.JobsExpired, result.SubmissionsFailed, result.PartsPurged, result.PurgeFailures);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or Microsoft.EntityFrameworkCore.DbUpdateException or IOException or InvalidOperationException or HttpRequestException)
            {
                LogLoopError(logger, ex.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(options.SweepIntervalSeconds), stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Export sweeper started (interval {IntervalSeconds} s).")]
    private static partial void LogStarted(ILogger logger, int intervalSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Export sweep: {Expired} expired, {Failed} stale submissions failed, {Purged} parts purged, {PurgeFailures} purge failures.")]
    private static partial void LogSwept(ILogger logger, int expired, int failed, int purged, int purgeFailures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Export sweeper transient failure {ExceptionType}.")]
    private static partial void LogLoopError(ILogger logger, string exceptionType);
}
