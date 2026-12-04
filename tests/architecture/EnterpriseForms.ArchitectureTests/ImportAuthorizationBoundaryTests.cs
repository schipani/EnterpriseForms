using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §3.13; OD-C13-2 A): the import permission is evaluated only by the Authority import rules, no generic
/// permission check can ask for it, the import-authorization routes have no signing operation, and the business-side import port never
/// reaches Authority internals.
/// </summary>
public sealed partial class ImportAuthorizationBoundaryTests
{
    private static IEnumerable<(string Path, string Text)> Sources(params string[] roots) =>
        roots.SelectMany(root => Directory.EnumerateFiles(RepositoryPaths.Combine("src", root), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(RepositoryPaths.Combine("src"), f).Replace('\\', '/'), File.ReadAllText(f))));

    [GeneratedRegex("\"record_importer\"")]
    private static partial Regex ImporterRelationLiteral();

    [GeneratedRegex(@"\bRecordImporterRelation\b")]
    private static partial Regex ImporterRelationConstant();

    [Fact]
    public void OnlyTheImportRulesAndPlannerUseTheImporterRelation()
    {
        Assert.Equal(["authority/AuthorizationAuthority.Application/Features/SecurityCommands/CommandPlanner.RecordImporters.cs"],
            Sources("authority", "backend", "platform-console", "shared").Where(s => ImporterRelationLiteral().IsMatch(s.Text)).Select(s => s.Path).ToList());
        Assert.All(Sources("authority", "backend", "platform-console", "shared").Where(s => ImporterRelationConstant().IsMatch(s.Text)).Select(s => s.Path),
            path => Assert.True(path.StartsWith("authority/AuthorizationAuthority.Application/Features/Imports/", StringComparison.Ordinal)
                                || path == "authority/AuthorizationAuthority.Application/Features/SecurityCommands/CommandPlanner.RecordImporters.cs", path));

        // No generic permission check can ask for it.
        Assert.DoesNotContain(Enum.GetNames<RequestedAction>(), name => name.Contains("Import", StringComparison.OrdinalIgnoreCase));
        var check = Sources("authority").Single(s => s.Path.EndsWith("Features/Authorization/PermissionCheckService.cs", StringComparison.Ordinal)).Text;
        Assert.DoesNotContain("import", check, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheImportRoutesHaveNoSigningOperationAndTheServiceHoldsNoKey()
    {
        var endpoints = Sources("authority").Single(s => s.Path.EndsWith("Features/Imports/ImportAuthorizationEndpoints.cs", StringComparison.Ordinal)).Text;
        Assert.DoesNotContain("SignAsync", endpoints, StringComparison.Ordinal);
        // Seven routes: approve, the permission read (C13 WP2), check, rebind, revoke, evidence, and the record-importers read.
        Assert.Equal(7, Regex.Count(endpoints, @"\.MapPost\("));
        Assert.DoesNotMatch(@"\.Map(Get|Put|Delete|Patch)\(", endpoints);

        // Phase C17 (OD-AI-16): the identity-mapping routes (resolve, approve) live in their own file; no signing operation and no key either.
        var mappings = Sources("authority").Single(s => s.Path.EndsWith("Features/Imports/ImportIdentityMappingEndpoints.cs", StringComparison.Ordinal)).Text;
        Assert.DoesNotContain("SignAsync", mappings, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(mappings, @"\.MapPost\("));
        Assert.DoesNotMatch(@"\.Map(Get|Put|Delete|Patch)\(", mappings);
        Assert.All(typeof(ImportIdentityMappingService).GetConstructors().SelectMany(c => c.GetParameters()), p => Assert.DoesNotContain("Mac", p.ParameterType.Name, StringComparison.Ordinal));

        foreach (var constructor in typeof(ImportAuthorizationService).GetConstructors())
        {
            Assert.DoesNotContain(constructor.GetParameters(), p => p.ParameterType.Name.Contains("Mac", StringComparison.Ordinal) || p.ParameterType.Name.Contains("Signer", StringComparison.Ordinal)
                || p.ParameterType.Name.Contains("Seal", StringComparison.Ordinal) || p.ParameterType.Name.Contains("SpiceDb", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void TheBusinessImportPortReachesNoAuthorityInternals()
    {
        var files = Sources("backend").Where(s => s.Path.Contains("/Features/Imports/", StringComparison.Ordinal) || s.Path.EndsWith("AuthorityHttpClient.Imports.cs", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(files);
        foreach (var (path, text) in files)
        {
            var code = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal)));
            Assert.DoesNotContain("using AuthorizationAuthority", code, StringComparison.Ordinal);
            Assert.DoesNotContain("SpiceDb", code, StringComparison.Ordinal);
            Assert.DoesNotContain("import_records", code, StringComparison.Ordinal);
            Assert.DoesNotContain("record_importer", code, StringComparison.Ordinal);
            Assert.DoesNotContain("File.WriteAll", code, StringComparison.Ordinal);
            _ = path;
        }
    }
}
