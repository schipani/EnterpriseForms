using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Infrastructure.Signing;
using Microsoft.Extensions.Options;

namespace AuthorizationAuthority.Api.Composition;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.4, §3.8.1; C12-DR2-4/5): the export-authorization service and its manifest seal. The seal is a separate
/// purpose: its own options section (<c>Exports:ManifestSeal</c>, no default key), its own signer, gate and verifier types, its own
/// Vault HTTP client, and startup refuses a key name or a pinned public key it would share with the search seal. Providers:
/// LocalDevelopment or VaultTransit in Development/Testing only; every other environment (and every other configured value,
/// Managed HSM included) composes the Unavailable signer, so exports fail closed at publication until PRD-3.
/// </summary>
public static class ExportAuthorizationComposition
{
    /// <summary>The export seal's own named Vault client (never the search seal's or the integrity MAC's).</summary>
    public const string VaultHttpClientName = "vault-transit-export-manifest-seal";

    public static IServiceCollection AddExportAuthorization(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var options = configuration.GetSection(ExportAuthorizationOptions.SectionName).Get<ExportAuthorizationOptions>() ?? new ExportAuthorizationOptions();
        ExportAuthorizationOptions.Validate(options);
        var seal = ReadSealOptions(configuration);
        var search = configuration.GetSection(SearchSealOptions.SectionName).Get<SearchSealOptions>() ?? new SearchSealOptions();
        ExportManifestSealPolicy.RequireSeparation(seal, search.SigningKeyName, search.PinnedKeys.Select(p => p.SubjectPublicKeyInfoBase64));
        var developmentOrTesting = environment.IsDevelopment() || environment.IsEnvironment("Testing");
        var effective = ExportManifestSealPolicy.Effective(seal.Provider, developmentOrTesting);

        services.AddSingleton(options);
        services.AddSingleton(seal);
        services.AddSingleton(_ => new ExportManifestVerifier(seal));
        switch (effective)
        {
            case ExportManifestSealProviderKind.LocalDevelopment:
                if (string.IsNullOrWhiteSpace(seal.LocalPrivateKeyPkcs8Base64))
                {
                    throw new InvalidOperationException("Exports:ManifestSeal:LocalPrivateKeyPkcs8Base64 is required for the LocalDevelopment export seal provider. Refusing to start.");
                }

                services.AddSingleton(_ => new ExportManifestSigner(new LocalSearchSealSigner(ProviderOptions(seal))));
                break;
            case ExportManifestSealProviderKind.VaultTransit:
                var vaultAddress = configuration["Signing:VaultAddress"];
                if (string.IsNullOrWhiteSpace(vaultAddress))
                {
                    throw new InvalidOperationException("Exports:ManifestSeal:Provider=VaultTransit needs Signing:VaultAddress. Refusing to start.");
                }

                services.Configure<VaultTransitOptions>(configuration.GetSection(VaultTransitOptions.SectionName));
                services.AddHttpClient(VaultHttpClientName, client => client.BaseAddress = new Uri(vaultAddress, UriKind.Absolute));
                services.AddSingleton(sp => new ExportManifestSigner(new VaultTransitSearchSealSigner(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IOptions<VaultTransitOptions>>(),
                    ProviderOptions(seal), VaultHttpClientName)));
                break;
            default:
                var reason = developmentOrTesting ? "EXPORT_SEAL_UNCONFIGURED" : "EXPORT_SEAL_NOT_VALIDATED_FOR_THIS_ENVIRONMENT";
                services.AddSingleton(_ => ExportManifestSigner.Unavailable(reason, seal));
                break;
        }

        services.AddSingleton(sp => new ExportManifestSigningGate(sp.GetRequiredService<ExportManifestSigner>(), sp.GetRequiredService<ExportManifestVerifier>()));
        services.AddSingleton<ExportAuthorizationService>();
        services.AddSingleton<DataGovernanceGrantService>(); // Phase C17 (OD-AI-15)
        return services;
    }

    public static ExportManifestSealOptions ReadSealOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetSection(ExportManifestSealOptions.SectionName).Get<ExportManifestSealOptions>() ?? new ExportManifestSealOptions();
    }

    /// <summary>A private provider-options instance carrying only the export key (never registered; the search seal options are untouched).</summary>
    private static SearchSealOptions ProviderOptions(ExportManifestSealOptions seal) => new()
    {
        Provider = SearchSealProviderKind.Unconfigured,
        SigningKeyName = seal.SigningKeyName!,
        SigningKeyVersion = seal.SigningKeyVersion,
        LocalPrivateKeyPkcs8Base64 = seal.LocalPrivateKeyPkcs8Base64,
        PinnedKeys = [],
    };
}
