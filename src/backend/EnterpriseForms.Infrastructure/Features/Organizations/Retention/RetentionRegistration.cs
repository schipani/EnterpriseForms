using EnterpriseForms.Application.Features.Organizations.Retention;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Infrastructure.Authority;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EnterpriseForms.Infrastructure.Features.Organizations.Retention;

/// <summary>
/// Phase C16 (OD-AI-9): composition of the retention feature for the Api and the Worker. The purge credential
/// (<c>ConnectionStrings:BusinessRetentionPurge</c>, a separate least-privilege role) is optional: without it dispositions fail closed.
/// </summary>
public static class RetentionRegistration
{
    public static IServiceCollection AddRetention(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = configuration.GetSection(RetentionOptions.SectionName).Get<RetentionOptions>() ?? new RetentionOptions();
        services.AddSingleton(options);
        services.AddSingleton(new RetentionPurgeConnection(configuration.GetConnectionString("BusinessRetentionPurge")));
        services.AddSingleton<RetentionStore>();
        services.AddSingleton<IRetentionStore>(sp => sp.GetRequiredService<RetentionStore>());
        services.AddSingleton<IRetentionAuthority>(sp => sp.GetRequiredService<AuthorityHttpClient>());
        // C16-AIR-01: the retention worker's own credential (configured in the Worker only; refused when partial).
        var worker = configuration.GetSection(RetentionWorkerOptions.SectionName).Get<RetentionWorkerOptions>() ?? new RetentionWorkerOptions();
        if (worker.IsPartlyConfigured)
        {
            throw new InvalidOperationException("RetentionWorker must be configured completely (issuer, audience, at least a 256-bit key) or not at all.");
        }

        if (worker.IsConfigured)
        {
            // Its own key and issuer: the business API host (which holds the workload key) can never mint a retention-worker token.
            var workload = configuration.GetSection(AuthorityClientOptions.SectionName).Get<AuthorityClientOptions>() ?? new AuthorityClientOptions();
            var reconciler = configuration.GetSection(TeamMembershipReconcilerOptions.SectionName).Get<TeamMembershipReconcilerOptions>() ?? new TeamMembershipReconcilerOptions();
            var verifier = configuration.GetSection(ProtectionVerifierOptions.SectionName).Get<ProtectionVerifierOptions>() ?? new ProtectionVerifierOptions();
            var keys = new[] { workload.WorkloadSharedKeyBase64, reconciler.SharedKeyBase64, verifier.SharedKeyBase64 };
            var issuers = new[] { workload.WorkloadIssuer, reconciler.Issuer, verifier.Issuer };
            if (keys.Any(k => !string.IsNullOrWhiteSpace(k) && k == worker.SharedKeyBase64) || issuers.Any(i => !string.IsNullOrWhiteSpace(i) && i == worker.Issuer))
            {
                throw new InvalidOperationException("The retention worker credential must have its own key and issuer, distinct from the business workload, reconciler and verifier credentials (C16-AIR-01).");
            }
        }

        services.Configure<RetentionWorkerOptions>(configuration.GetSection(RetentionWorkerOptions.SectionName));
        services.AddHttpClient(RetentionWorkerHttpClient.HttpClientName);
        services.AddSingleton<RetentionWorkerHttpClient>();
        services.AddSingleton<IRetentionWorkerAuthority>(sp => sp.GetRequiredService<RetentionWorkerHttpClient>());
        services.AddSingleton<EnterpriseForms.Application.Common.Authority.IOffboardingDispositionAuthority>(sp => sp.GetRequiredService<RetentionWorkerHttpClient>()); // C17 fix
        services.AddSingleton<RetentionDispositionService>();
        services.AddSingleton<IRetentionDispositionService>(sp => sp.GetRequiredService<RetentionDispositionService>());
        services.AddSingleton<RetentionHandlers>();
        services.AddSingleton<RetentionWorkerService>();
        return services;
    }
}
