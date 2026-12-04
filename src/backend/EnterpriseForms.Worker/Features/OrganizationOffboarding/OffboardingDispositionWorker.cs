using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.OrganizationOffboarding;

namespace EnterpriseForms.Worker.Features.OrganizationOffboarding;

/// <summary>
/// C17: the offboarding disposition runs in the Worker only, under the business worker's Authority workload identity, periodically. Every
/// step is idempotent (the retention engine resumes by case id; the Authority accepts one report per case), so several Worker instances may
/// run it. Logs carry counts and exception type names only.
/// </summary>
public sealed partial class OffboardingDispositionWorker(OffboardingDispositionRunner runner, ILogger<OffboardingDispositionWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pass = await runner.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                if (pass.Pending > 0 || pass.FailureKinds.Count > 0)
                {
                    var failures = string.Join(",", pass.FailureKinds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
                    LogPass(logger, pass.Pending, pass.Reported, pass.Resumable, failures);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or InvalidOperationException)
            {
                LogFailure(logger, ex.GetType().Name);
            }

            await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Offboarding disposition pass: pending {Pending}, reported {Reported}, resumable {Resumable}, failures {Failures}.")]
    private static partial void LogPass(ILogger logger, int pending, int reported, int resumable, string failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Offboarding disposition pass failed: {ExceptionType}")]
    private static partial void LogFailure(ILogger logger, string exceptionType);
}
