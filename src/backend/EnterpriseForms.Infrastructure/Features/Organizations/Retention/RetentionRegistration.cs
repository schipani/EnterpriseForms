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
        services.AddSingleton<IRetentionDispositionLookup>(sp => sp.GetRequiredService<RetentionStore>());
        services.AddSingleton<IRetentionAuthority>(sp => sp.GetRequiredService<AuthorityHttpClient>());
        services.AddSingleton<RetentionDispositionService>();
        services.AddSingleton<IRetentionDispositionService>(sp => sp.GetRequiredService<RetentionDispositionService>());
        services.AddSingleton<RetentionHandlers>();
        services.AddSingleton<RetentionWorkerService>();
        return services;
    }
}
