using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;

namespace EnterpriseForms.Worker.Features.Organizations;

/// <summary>
/// Phase C14b (WP-0 §3.7.4, §3.7.6; re-review CM-2): the catalogue reconciler runs in the Worker only, under the business worker's Authority
/// workload identity — at startup (bootstrap of existing organizations before any catalogue validation succeeds for them; until then every
/// catalogue use fails closed) and then periodically (finalize committed-but-unfinalized commands, abandon stale uncommitted ones,
/// materialize new organizations' settings rows). The Business API hosts no catalogue recovery. Idempotent; several Worker instances may run
/// it (every step is an idempotent Authority command decided from the Authority journal).
/// </summary>
public sealed partial class CatalogueRecoveryWorker(CatalogueRecoveryService recovery, ILogger<CatalogueRecoveryWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var report = await recovery.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                LogPass(logger, report.Organizations, report.Bootstrapped, report.BootstrapRefused, report.Finalized, report.Switched, report.Abandoned, report.Blocked, report.SettingsMaterialized, report.Failures);
                if (report.FailureKinds.Count > 0)
                {
                    // Review M-3: each failing organization was isolated; only exception type names are logged (no identifiers, no data).
                    LogOrganizationFailures(logger, string.Join(",", report.FailureKinds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or InvalidOperationException or Npgsql.NpgsqlException or Microsoft.EntityFrameworkCore.DbUpdateException)
            {
                LogFailure(logger, ex.GetType().Name);
            }

            await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalogue recovery pass: organizations {Organizations}, bootstrapped {Bootstrapped}, bootstrap refused {Refused}, finalized {Finalized}, switched {Switched}, abandoned {Abandoned}, blocked {Blocked}, settings materialized {Materialized}, failures {Failures}.")]
    private static partial void LogPass(ILogger logger, int organizations, int bootstrapped, int refused, int finalized, int switched, int abandoned, int blocked, int materialized, int failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Catalogue recovery: some organizations could not be reconciled this pass: {ExceptionTypes}")]
    private static partial void LogOrganizationFailures(ILogger logger, string exceptionTypes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Catalogue recovery pass failed: {ExceptionType}")]
    private static partial void LogFailure(ILogger logger, string exceptionType);
}
