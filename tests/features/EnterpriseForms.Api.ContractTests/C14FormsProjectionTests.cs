using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C14FormsWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 (WP-0 invariant 6, §3.6, §4; AC-C14-09): translations travel on the element they translate, so the authorized projections
/// that remove an element remove its translations, option translations and languages with it; the languages a form display language
/// selector may offer come from the projection only; <c>sourceDigest</c> reaches design authority only.
/// </summary>
public sealed class C14FormsProjectionTests
{
    private static readonly string Digest = new('d', 64);

    private static string Translated() => DraftLayout(
        titleTranslations: $"{{\"fr\":{Text("Accueil", Digest)}}}",
        sectionTranslations: $"{{\"fr\":{{\"title\":{Text("Principal")}}}}}",
        nameTranslations: $"{{\"fr\":{{\"label\":{Text("Nom complet", Digest)}}},\"hi\":{{\"label\":{Text("\u0928\u093E\u092E")}}}}}",
        statusTranslations: $"{{\"de\":{{\"label\":{Text("Zustand")}}},\"ar\":{{\"label\":{Text("\u0627\u0644\u062D\u0627\u0644\u0629")}}}}}",
        optionTranslations: $"{{\"{ActiveOption}\":{{\"ru\":{Text("\u0410\u043A\u0442\u0438\u0432\u043D\u044B\u0439")}}}}}",
        filesTranslations: $"{{\"es\":{{\"label\":{Text("Archivos")}}}}}",
        listTranslations: $"{{\"it\":{{\"label\":{Text("Indirizzi")}}}}}");

    private static async Task<(C14FormsWorld World, FormLayout Published)> PublishedAsync()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, Translated());
        var version = await world.PublishAsync(handlers, "v1");
        return (world, FormLayoutCodec.Parse(version.LayoutJson));
    }

    [Fact]
    public async Task APartialProjectionCarriesNoTranslationLanguageOrDigestOfUnauthorizedElements()
    {
        var (_, published) = await PublishedAsync();
        Assert.Equal(["fr", "es", "it", "de", "ar", "hi", "ru"], LayoutTranslationInventory.Languages(published));

        // A share reader authorized for the name field only.
        var projected = AuthorizedRecordLayout.Project(published, new HashSet<Guid> { NameField }, new HashSet<Guid>());
        var json = FormLayoutCodec.SerializePresentation(projected);
        Assert.Contains("Nom complet", json, StringComparison.Ordinal);
        foreach (var hidden in new[] { "Zustand", "Archivos", "Indirizzi", "\\u0410", "\\u0627\\u0644\\u062D", StatusField.ToString("D"), ActiveOption.ToString("D"), FilesField.ToString("D"), "\"de\"", "\"ar\"", "\"ru\"", "\"es\"", "\"it\"", "sourceDigest", "optionTranslations" })
        {
            Assert.DoesNotContain(hidden, json, StringComparison.Ordinal);
        }

        // The form display language selector offers only languages present in this projection (the title, section and name field).
        Assert.Equal(["fr", "hi"], LayoutTranslationInventory.Languages(FormLayoutCodec.Parse(json)));
    }

    [Fact]
    public async Task AFieldSelectionKeepsTheTranslationsOfSelectedElementsOnly()
    {
        var (_, published) = await PublishedAsync();
        var selected = AuthorizedRecordLayout.ProjectToSelection(published, new HashSet<Guid> { StatusField }, new HashSet<Guid>());
        var json = FormLayoutCodec.SerializePresentation(selected);
        Assert.Contains("Zustand", json, StringComparison.Ordinal);
        Assert.Contains("\\u0410", json, StringComparison.Ordinal); // the selected dropdown's option translation travels with it
        Assert.DoesNotContain("Nom complet", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Archivos", json, StringComparison.Ordinal);
        Assert.DoesNotContain("sourceDigest", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSourceDigestReachesDesignAuthorityOnly()
    {
        var (world, _) = await PublishedAsync();
        var designer = await world.Handlers().GetAsync(Context, world.Definition.FormDefinitionId, CancellationToken.None);
        Assert.Contains("sourceDigest", designer.CurrentVersion!.LayoutJson, StringComparison.Ordinal);
        Assert.Contains("sourceDigest", (await world.Handlers().ListVersionsAsync(Context, world.Definition.FormDefinitionId, CancellationToken.None)).Single().LayoutJson, StringComparison.Ordinal);

        // A user who may only create records: the same translations, no digest and no draft.
        world.DesignAllowed = false;
        var user = await world.Handlers().GetAsync(Context, world.Definition.FormDefinitionId, CancellationToken.None);
        Assert.Null(user.Draft);
        Assert.DoesNotContain("sourceDigest", user.CurrentVersion!.LayoutJson, StringComparison.Ordinal);
        Assert.Contains("Nom complet", user.CurrentVersion.LayoutJson, StringComparison.Ordinal);
        Assert.Equal(LayoutTranslationInventory.Fingerprint(FormLayoutCodec.Parse(designer.CurrentVersion.LayoutJson)), LayoutTranslationInventory.Fingerprint(FormLayoutCodec.Parse(user.CurrentVersion.LayoutJson)));
    }
}
