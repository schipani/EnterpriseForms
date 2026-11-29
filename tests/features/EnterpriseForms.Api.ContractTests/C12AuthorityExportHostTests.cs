using AuthorizationAuthority.Application.Features.Exports;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C12 WP1: the composed Authority host resolves the export-authorization service (Unavailable seal unless configured), and refuses
/// to start with an export manifest seal key that is the search seal's (C12-DR2-4).
/// </summary>
public sealed class C12AuthorityExportHostTests
{
    [Fact]
    public void TheComposedHostResolvesTheExportServiceWithAnUnavailableSealByDefault()
    {
        using var authority = new WebApplicationFactory<AuthorizationAuthority.Api.Program>().WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using var scope = authority.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ExportAuthorizationService>());
        var gate = scope.ServiceProvider.GetRequiredService<ExportManifestSigningGate>();
        Assert.False(gate.Operational);
        Assert.False(scope.ServiceProvider.GetRequiredService<ExportAuthorizationService>().GetSigningKeys().SigningAvailable);
    }

    [Fact]
    public void AnExportKeyNamedLikeTheSearchSealKeyRefusesStartup()
    {
        using var authority = new WebApplicationFactory<AuthorizationAuthority.Api.Program>().WithWebHostBuilder(b =>
        {
            // UseSetting: the composition reads these while the host is being built (as the search seal composition does).
            b.UseEnvironment("Development");
            b.UseSetting("Exports:ManifestSeal:Provider", "LocalDevelopment");
            b.UseSetting("Exports:ManifestSeal:SigningKeyName", "search-entry-seal-v1");
            b.UseSetting("Exports:ManifestSeal:SigningKeyVersion", "1");
        });
        StartupRefusal.Assert(authority, "equals the search seal key name");
    }
}
