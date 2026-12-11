using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.4 "Where it is evaluated", §3.8.1 "Extension"; C12-DR2-4): the export permission is evaluated only by the
/// Authority export-authorization service, and the export manifest seal is a separate purpose that cannot resolve or be resolved as the
/// search entry seal.
/// </summary>
public sealed partial class ExportAuthorizationBoundaryTests
{
    private static IEnumerable<(string Path, string Text)> Sources(params string[] roots) =>
        roots.SelectMany(root => Directory.EnumerateFiles(RepositoryPaths.Combine("src", root), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(RepositoryPaths.Combine("src"), f).Replace('\\', '/'), File.ReadAllText(f))));

    private static List<string> Matching(Regex pattern, params string[] roots) => Sources(roots).Where(s => pattern.IsMatch(s.Text)).Select(s => s.Path).Order(StringComparer.Ordinal).ToList();

    [GeneratedRegex("\"export_records\"")]
    private static partial Regex ExportPermissionLiteral();

    [GeneratedRegex(@"\bExportRecordsPermission\b")]
    private static partial Regex ExportPermissionConstant();

    [GeneratedRegex(@"\bExportManifestSigner\b")]
    private static partial Regex ExportSignerUse();

    [GeneratedRegex(@"\b(SearchSealSigningGate|SearchSealVerifier|ISearchSealSigner|SearchSealOptions)\b")]
    private static partial Regex SearchSealTypes();

    [Fact]
    public void OnlyTheExportAuthorizationServiceEvaluatesExportRecords()
    {
        // The permission name appears in code exactly once (the service's constant), in no business, worker or console source.
        Assert.Equal(["authority/AuthorizationAuthority.Application/Features/Exports/ExportAuthorizationService.cs"], Matching(ExportPermissionLiteral(), "authority", "backend", "platform-console", "shared"));
        Assert.All(Matching(ExportPermissionConstant(), "authority", "backend", "platform-console", "shared"),
            path => Assert.StartsWith("authority/AuthorizationAuthority.Application/Features/Exports/ExportAuthorizationService", path, StringComparison.Ordinal));

        // The generic permission check cannot ask for it: no requested action maps to export.
        Assert.DoesNotContain(Enum.GetNames<RequestedAction>(), name => name.Contains("Export", StringComparison.OrdinalIgnoreCase));
        var check = Sources("authority").Single(s => s.Path.EndsWith("Features/Authorization/PermissionCheckService.cs", StringComparison.Ordinal)).Text;
        Assert.DoesNotContain("export", check, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheExportServiceCannotResolveTheSearchSealAndTheSearchSealCannotResolveTheExportSeal()
    {
        var searchTypes = new[] { typeof(SearchSealSigningGate), typeof(SearchSealVerifier), typeof(ISearchSealSigner), typeof(SearchSealOptions) };
        foreach (var type in new[] { typeof(ExportAuthorizationService), typeof(ExportManifestSigningGate), typeof(ExportManifestVerifier) })
        {
            foreach (var constructor in type.GetConstructors())
            {
                Assert.DoesNotContain(constructor.GetParameters(), p => searchTypes.Contains(p.ParameterType));
            }
        }

        Assert.Equal([typeof(ExportManifestSigner), typeof(ExportManifestVerifier)], Assert.Single(typeof(ExportManifestSigningGate).GetConstructors()).GetParameters().Select(p => p.ParameterType));
        Assert.Equal([typeof(ExportManifestSealOptions)], Assert.Single(typeof(ExportManifestVerifier).GetConstructors()).GetParameters().Select(p => p.ParameterType));
        Assert.False(typeof(ISearchSealSigner).IsAssignableFrom(typeof(ExportManifestSigner)));
        Assert.NotEqual(typeof(SearchSealOptions), typeof(ExportManifestSealOptions));
        Assert.Null(typeof(ExportManifestSealOptions).GetProperty(nameof(ExportManifestSealOptions.SigningKeyName))!.GetValue(new ExportManifestSealOptions()));

        foreach (var type in new[] { typeof(SearchSealSigningGate), typeof(SearchSealVerifier) })
        {
            Assert.DoesNotContain(type.GetConstructors().SelectMany(c => c.GetParameters()), p => p.ParameterType.Namespace == typeof(ExportManifestSigner).Namespace);
        }

        // The export service source never names a search seal type; only the export seal file wraps the provider interface.
        var service = Sources("authority").Where(s => s.Path.Contains("Features/Exports/ExportAuthorizationService", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(service);
        Assert.All(service, s => Assert.DoesNotMatch(SearchSealTypes(), s.Text));
        var searchComposition = Sources("authority").Single(s => s.Path.EndsWith("Composition/SearchIndexComposition.cs", StringComparison.Ordinal)).Text;
        Assert.DoesNotContain("Export", searchComposition, StringComparison.Ordinal);
    }

    [Fact]
    public void TheExportSignerIsReachedOnlyThroughItsPinCheckingGate()
    {
        Assert.Equal(
            [
                "authority/AuthorizationAuthority.Api/Composition/ExportAuthorizationComposition.cs",
                "authority/AuthorizationAuthority.Application/Features/Exports/ExportManifestSeal.cs",
            ],
            Matching(ExportSignerUse(), "authority", "backend", "platform-console", "shared"));
    }

    [Fact]
    public void TheExportAuthorizationRoutesHaveNoSignArbitraryBytesOperation()
    {
        var endpoints = Sources("authority").Single(s => s.Path.EndsWith("Features/Exports/ExportAuthorizationEndpoints.cs", StringComparison.Ordinal)).Text;
        Assert.DoesNotContain("SignAsync", endpoints, StringComparison.Ordinal);
        // Eleven routes: resolve, four purpose-specific checks (CodeQL alert #10: the purpose is the route, never a body value),
        // publication, issue and consume download authorization, revoke, signing keys and (BL-DOCSEC-01 DS-2a WP-D, C-255) the read-only
        // retained-version inventory of a governance export, which signs nothing.
        Assert.Equal(11, Regex.Count(endpoints, @"group\.Map(Get|Post)\("));
        Assert.Contains("\"/{exportAuthorizationId:guid}/retained-version-inventory\"", endpoints, StringComparison.Ordinal);
        Assert.Equal(
            ["/check/download\"", "/check/generation\"", "/check/publication\"", "/check/published-read\""],
            Regex.Matches(endpoints, @"/check[^""]*""").Select(m => m.Value).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("request.Purpose", endpoints, StringComparison.Ordinal);
    }
}
