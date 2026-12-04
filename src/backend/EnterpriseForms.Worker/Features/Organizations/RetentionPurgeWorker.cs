using EnterpriseForms.Application.Features.Organizations.Retention;

namespace EnterpriseForms.Worker.Features.Organizations;

/// <summary>
/// Phase C16 (OD-AI-9): the retention purge loop. Executes approved purge runs one bounded step at a time (resumable, idempotent per item);
/// logs counts and codes only, never identifiers or content.
/// </summary>
public sealed partial class RetentionPurgeWorker(RetentionWorkerService service, ILogger<RetentionPurgeWorker> logger) : BackgroundService
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var owner = Environment.MachineName + ":" + Guid.CreateVersion7().ToString("N");
        LogStarted(logger);
        while (!stoppingToken.IsCancellationRequested)
        {
            var busy = false;
            try
            {
                var step = await service.StepAsync(owner, stoppingToken).ConfigureAwait(false);
                busy = step.RanAny && step.FailureCode is null;
                if (step.Completed || step.FailureCode is { } and not "TRANSIENT")
                {
                    LogStep(logger, step.Completed, step.FailureCode ?? "-");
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

            if (!busy)
            {
                await Task.Delay(IdleDelay, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention purge worker started.")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention purge run finished: completed={Completed}, failure={FailureCode}.")]
    private static partial void LogStep(ILogger logger, bool completed, string failureCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention purge worker transient failure {ExceptionType}.")]
    private static partial void LogLoopError(ILogger logger, string exceptionType);
}
