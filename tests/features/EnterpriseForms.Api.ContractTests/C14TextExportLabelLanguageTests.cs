using System.IO.Compression;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Integrity.Exports;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C12ExportWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 R-SB-1 (OD-C14-8 A, AC-C14-13): an export keeps its invariant source labels and records, in the signed manifest (schema 2), the
/// language those labels are in — the exported version's layout <c>sourceLanguage</c> (<c>en</c> before layout schema 3) — never the
/// requester's interface or form display language.
/// </summary>
public sealed class C14TextExportLabelLanguageTests
{
    [Theory]
    [InlineData(null, "en")] // a layout before schema 3: English source labels
    [InlineData("fr", "fr")]
    [InlineData("ar", "ar")]
    public async Task TheManifestRecordsTheSourceLabelLanguageOfEachExportedVersion(string? sourceLanguage, string expected)
    {
        var world = new C12ExportWorld();
        if (sourceLanguage is not null)
        {
            world.Source.Version.LayoutJson = $$"""{"layoutSchemaVersion":3,"sourceLanguage":"{{sourceLanguage}}","title":"Inspection","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[]}]}""";
        }

        var job = await world.SubmitAsync(documents: true);
        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);
        Assert.Equal(ExportJobStates.Ready, ready.ExportJobState);

        var zip = await world.DownloadAsync(As(Owner), job.ExportJobId);
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        using var stream = archive.GetEntry("manifest.json")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var manifest = ExportManifestJsonV1.Parse(buffer.ToArray());

        Assert.Equal(ExportManifestJsonV1.SchemaVersion2, manifest.SchemaVersion);
        var version = Assert.Single(manifest.FormVersions!);
        Assert.Equal((world.Source.Version.FormVersionId, expected), (version.FormVersionId, version.LabelLanguage));
        Assert.NotEmpty(manifest.Fields);
        Assert.All(manifest.Fields, f => Assert.Equal(expected, f.LabelLanguage));
    }
}
