using System.Security.Cryptography;
using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Exports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C12 WP1 (C12-DR2-4/5): the export manifest seal composition. Distinct options section without a default key, providers only in
/// Development/Testing (Unavailable elsewhere whatever is configured), startup refusal of a key or pin shared with the search seal, and
/// no search seal registration resolving the export signer (or the reverse).
/// </summary>
public sealed class ExportSealCompositionTests
{
    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "AuthorizationAuthority.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static readonly ECDsa ExportKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly ECDsa SearchKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static IConfiguration Configuration(string provider, string? keyName = "export-manifest-seal-v1", string? pin = null, Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["SearchIndex:Seal:SigningKeyName"] = "search-entry-seal-v1",
            ["SearchIndex:Seal:PinnedKeys:0:KeyName"] = "search-entry-seal-v1",
            ["SearchIndex:Seal:PinnedKeys:0:KeyVersion"] = "1",
            ["SearchIndex:Seal:PinnedKeys:0:SubjectPublicKeyInfoBase64"] = Convert.ToBase64String(SearchKey.ExportSubjectPublicKeyInfo()),
            ["Exports:ManifestSeal:Provider"] = provider,
            ["Exports:ManifestSeal:SigningKeyName"] = keyName,
            ["Exports:ManifestSeal:SigningKeyVersion"] = "1",
            ["Exports:ManifestSeal:PinnedKeys:0:KeyName"] = keyName,
            ["Exports:ManifestSeal:PinnedKeys:0:KeyVersion"] = "1",
            ["Exports:ManifestSeal:PinnedKeys:0:SubjectPublicKeyInfoBase64"] = pin ?? Convert.ToBase64String(ExportKey.ExportSubjectPublicKeyInfo()),
            ["Exports:ManifestSeal:LocalPrivateKeyPkcs8Base64"] = Convert.ToBase64String(ExportKey.ExportPkcs8PrivateKey()),
            ["Signing:VaultAddress"] = "http://vault.invalid:8200",
        };
        foreach (var (key, value) in extra ?? [])
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static ServiceProvider Compose(IConfiguration configuration, string environment)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddExportAuthorization(configuration, new Environment(environment));
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("Production", "LocalDevelopment")]
    [InlineData("Production", "VaultTransit")]
    [InlineData("Production", "AzureManagedHsm")]
    [InlineData("Staging", "LocalDevelopment")]
    [InlineData("Staging", "VaultTransit")]
    [InlineData("Development", "AzureManagedHsm")]
    [InlineData("Testing", "Unconfigured")]
    public async Task EveryOtherEnvironmentOrProviderComposesTheUnavailableSigner(string environment, string provider)
    {
        using var services = Compose(Configuration(provider), environment);
        var gate = services.GetRequiredService<ExportManifestSigningGate>();
        Assert.False(gate.Operational);
        Assert.Equal("Unavailable", gate.ProviderName);
        await Assert.ThrowsAsync<ExportManifestSealUnavailableException>(() => gate.EnsurePinnedAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task TheLocalProviderSignsInDevelopmentAndTestingAfterThePinCheck(string environment)
    {
        using var services = Compose(Configuration("LocalDevelopment"), environment);
        var gate = services.GetRequiredService<ExportManifestSigningGate>();
        Assert.True(gate.Operational);
        Assert.Equal("LocalDevelopment", gate.ProviderName);
        await gate.EnsurePinnedAsync(TestContext.Current.CancellationToken);
        Assert.Null(services.GetService<ISearchSealSigner>()); // nothing of the search seal is registered by the export composition
    }

    [Fact]
    public void TheVaultProviderUsesItsOwnNamedClient()
    {
        using var services = Compose(Configuration("VaultTransit"), "Testing");
        Assert.Equal("VaultTransit", services.GetRequiredService<ExportManifestSigningGate>().ProviderName);
        Assert.NotEqual(AuthorizationAuthority.Infrastructure.Signing.VaultTransitHmacProvider.HttpClientName, ExportAuthorizationComposition.VaultHttpClientName);
    }

    [Fact]
    public void StartupRefusesASharedKeyNameAPinOfTheSearchSealOrAMissingKey()
    {
        Assert.Throws<InvalidOperationException>(() => Compose(Configuration("LocalDevelopment", keyName: "search-entry-seal-v1"), "Testing"));
        Assert.Throws<InvalidOperationException>(() => Compose(Configuration("LocalDevelopment", pin: Convert.ToBase64String(SearchKey.ExportSubjectPublicKeyInfo())), "Testing"));
        Assert.Throws<InvalidOperationException>(() => Compose(Configuration("Unconfigured", pin: Convert.ToBase64String(SearchKey.ExportSubjectPublicKeyInfo())), "Production"));
        Assert.Throws<InvalidOperationException>(() => Compose(Configuration("LocalDevelopment", extra: new() { ["Exports:ManifestSeal:SigningKeyName"] = null, ["Exports:ManifestSeal:PinnedKeys:0:KeyName"] = "export-manifest-seal-v1" }), "Testing"));
        Assert.Null(new ExportManifestSealOptions().SigningKeyName);
        Assert.Equal(0, new ExportManifestSealOptions().SigningKeyVersion);
    }
}

/// <summary>Phase C12 WP1: the synthetic export seal key configured for the Docker stacks is the documented one, matches its pin and is not the search key.</summary>
public sealed class ExportSealSyntheticKeyTests
{
    private const string Fingerprint = "307bb915216427f207a69568146914bfb54f907417b9d991835bfc857a1f8951";

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static string Value(string text, string key)
    {
        var line = text.Split('\n').Single(l => l.TrimStart().StartsWith(key + ":", StringComparison.Ordinal));
        return line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim().Trim('"');
    }

    [Fact]
    public void TheStacksPinTheDocumentedSyntheticKeyAndItIsNotTheSearchKey()
    {
        var docker = Path.Combine(Root(), "infrastructure", "docker");
        var sectest = File.ReadAllText(Path.Combine(docker, "compose.security-test.yaml"));
        var development = File.ReadAllText(Path.Combine(docker, "compose.dev-persistent.yaml"));
        var pin = Value(sectest, "Exports__ManifestSeal__PinnedKeys__0__SubjectPublicKeyInfoBase64");
        Assert.Equal(pin, Value(development, "Exports__ManifestSeal__PinnedKeys__0__SubjectPublicKeyInfoBase64"));
        Assert.Equal(Fingerprint, Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(pin))));
        Assert.Contains(Fingerprint, File.ReadAllText(Path.Combine(Root(), "docs", "dynamic-forms", "export-manifest-seal-format.md")), StringComparison.Ordinal);

        using var vaultKey = ECDsa.Create();
        vaultKey.ImportPkcs8PrivateKey(Convert.FromBase64String(Value(sectest, "EXPORT_SEAL_TEST_KEY")), out _);
        Assert.Equal(pin, Convert.ToBase64String(vaultKey.ExportSubjectPublicKeyInfo()));
        using var localKey = ECDsa.Create();
        localKey.ImportPkcs8PrivateKey(Convert.FromBase64String(Value(development, "Exports__ManifestSeal__LocalPrivateKeyPkcs8Base64")), out _);
        Assert.Equal(pin, Convert.ToBase64String(localKey.ExportSubjectPublicKeyInfo()));

        Assert.NotEqual(pin, Value(sectest, "SearchIndex__Seal__PinnedKeys__0__SubjectPublicKeyInfoBase64"));
        Assert.Equal("export-manifest-seal-v1", Value(sectest, "Exports__ManifestSeal__SigningKeyName"));
        Assert.Equal("VaultTransit", Value(sectest, "Exports__ManifestSeal__Provider"));
        ExportManifestSealPolicy.RequireSeparation(new ExportManifestSealOptions
        {
            Provider = ExportManifestSealProviderKind.VaultTransit,
            SigningKeyName = "export-manifest-seal-v1",
            SigningKeyVersion = 1,
            PinnedKeys = [new PinnedExportSealKey { KeyName = "export-manifest-seal-v1", KeyVersion = 1, SubjectPublicKeyInfoBase64 = pin }],
        }, Value(sectest, "SearchIndex__Seal__SigningKeyName"), [Value(sectest, "SearchIndex__Seal__PinnedKeys__0__SubjectPublicKeyInfoBase64")]);
    }
}
