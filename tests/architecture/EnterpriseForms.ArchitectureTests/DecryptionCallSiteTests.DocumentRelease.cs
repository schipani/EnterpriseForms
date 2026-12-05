using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§5.5): every product call site that decrypts a document (the verified document reader) must pass through the
/// Authority's content-release decision in the same user-written method: it calls <c>DocumentContentRelease.DecideAsync</c> or
/// <c>RequireReleasedAsync</c>, or reads <c>DocumentContentReleaseDecision.Released</c> of a decision it was handed. The exemptions are
/// reviewed and listed with their reason; a new document decryption site fails until it is wired or reviewed.
/// </summary>
public sealed partial class DecryptionCallSiteTests
{
    private const string ReleaseHelper = "EnterpriseForms.Application.Common.Authority.DocumentContentRelease";
    private const string ReleaseDecision = "EnterpriseForms.Application.Common.Authority.DocumentContentReleaseDecision";
    private const string DocumentDecryption = "IFileEncryptionService.DecryptVerifiedAsync";

    /// <summary>Document decryption sites that release nothing to anyone, with the reason they need no release decision.</summary>
    private static readonly Dictionary<string, string> ReleaseExempt = new(StringComparer.Ordinal)
    {
        ["EnterpriseForms.Application.Features.FormRecords.History.RestoredDocumentWriter.DecryptIntoAsync"] =
            "Phase C16 document restore: the plaintext goes only into the re-encryption of the restored attachment (nothing is released to the caller); the restore is registered as an Authority Restore intent that binds the verified source digest before the commit (BL-DOCSEC-01 DS-1).",
    };

    private static bool IsReleaseMarker(MethodReference target)
    {
        var type = target.DeclaringType.GetElementType().FullName;
        return (type == ReleaseHelper && target.Name is "DecideAsync" or "RequireReleasedAsync")
               || (type == ReleaseDecision && target.Name == "get_Released");
    }

    private static HashSet<string> CallersPassingTheReleaseDecision()
    {
        var callers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in ProductAssemblies())
        {
            using var assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadSymbols = false });
            foreach (var method in assembly.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
            {
                if (method.Body.Instructions.Any(i => i.Operand is MethodReference target && i.OpCode.Code is Code.Call or Code.Callvirt && IsReleaseMarker(target)))
                {
                    callers.Add(Caller(method));
                }
            }
        }

        return callers;
    }

    [Fact]
    public void EveryDocumentDecryptionCallSitePassesTheAuthorityReleaseDecision()
    {
        var documentSites = Allowed.Keys.Where(k => k.EndsWith(" -> " + DocumentDecryption, StringComparison.Ordinal))
            .Select(k => k[..k.IndexOf(" -> ", StringComparison.Ordinal)])
            .Where(c => c.StartsWith("EnterpriseForms.Application.", StringComparison.Ordinal))
            .ToList();
        Assert.Contains("EnterpriseForms.Application.Features.Documents.Documents.DocumentHandlers.DownloadAsync", documentSites);
        Assert.Contains("EnterpriseForms.Application.Features.Exports.Generation.VerifiedExportRecordSource.OpenDocumentAsync", documentSites);

        var passing = CallersPassingTheReleaseDecision();
        var unwired = documentSites.Where(c => !passing.Contains(c) && !ReleaseExempt.ContainsKey(c)).ToList();
        Assert.Empty(unwired);
        Assert.All(ReleaseExempt.Keys, exempt => Assert.Contains(exempt, documentSites));
    }

    [Fact]
    public void TheStreamRecheckAndTheExportPathsAskTheAuthorityForTheirOwnPurpose()
    {
        var passing = CallersPassingTheReleaseDecision();
        foreach (var expected in new[]
        {
            "EnterpriseForms.Application.Features.Documents.Documents.DocumentHandlers.RecheckAsync",
            "EnterpriseForms.Application.Features.Exports.Generation.VerifiedExportRecordSource.AuthorizeDocumentReleaseAsync",
            "EnterpriseForms.Application.Features.Exports.Generation.ExportGenerationService.GenerateStepAsync",
            "EnterpriseForms.Application.Features.Exports.Download.ExportDownloadHandlers.DocumentSecurityRefusalAsync",
        })
        {
            Assert.Contains(expected, passing);
        }
    }
}
