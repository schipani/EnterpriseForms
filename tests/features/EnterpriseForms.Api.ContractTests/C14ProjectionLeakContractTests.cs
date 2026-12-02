using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormDesigner;
using EnterpriseForms.Contracts.Features;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C14FormsWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 (WP-0 §3.4, §4; AC-C14-09, AC-C14-04/-06) through the real <see cref="Application.Features.FormDesigner.FormDesignerHandlers"/>:
/// the comparison page (version comparison) and the publish impact are design-authority responses — a caller without design permission is
/// refused before any form data is read, with nothing of any translation in the refusal — and even for the designer they carry no
/// <c>sourceDigest</c>; the field manifest registered with the Authority, from which the search builder's labels and options come, carries
/// no translation text, language or digest (OD-C14-10 A); and the comparison marks an element as unlabelled from the element itself, never
/// by comparing its label with the placeholder text. Stage B (<c>C14ProjectionLeakTests</c>) proves the same on the real stack.
/// </summary>
public sealed class C14ProjectionLeakContractTests
{
    private static readonly string Digest = new('e', 64);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Every translated text of the two layouts below (none is a source text).
    private static readonly string[] TranslatedTexts =
    [
        "Accueil", "Principal", "Nom complet", "नाम", "Zustand", "الحالة", "Активный", "Archivos", "Indirizzi",
        "Accueil 2", "Nom et prénom", "Estado", "Aktiv",
    ];

    private static string V1() => DraftLayout(
        titleTranslations: $"{{\"fr\":{Text("Accueil", Digest)}}}",
        sectionTranslations: $"{{\"fr\":{{\"title\":{Text("Principal", Digest)}}}}}",
        nameTranslations: $"{{\"fr\":{{\"label\":{Text("Nom complet", Digest)}}},\"hi\":{{\"label\":{Text("नाम")}}}}}",
        statusTranslations: $"{{\"de\":{{\"label\":{Text("Zustand")}}},\"ar\":{{\"label\":{Text("الحالة", Digest)}}}}}",
        optionTranslations: $"{{\"{ActiveOption}\":{{\"ru\":{Text("Активный", Digest)}}}}}",
        filesTranslations: $"{{\"es\":{{\"label\":{Text("Archivos")}}}}}",
        listTranslations: $"{{\"it\":{{\"label\":{Text("Indirizzi")}}}}}");

    private static string V2() => DraftLayout(
        titleTranslations: $"{{\"fr\":{Text("Accueil 2", Digest)}}}",
        sectionTranslations: $"{{\"fr\":{{\"title\":{Text("Principal", Digest)}}}}}",
        nameTranslations: $"{{\"fr\":{{\"label\":{Text("Nom et prénom", Digest)}}}}}",
        statusTranslations: $"{{\"es\":{{\"label\":{Text("Estado", Digest)}}}}}",
        optionTranslations: $"{{\"{ActiveOption}\":{{\"de\":{Text("Aktiv", Digest)}}}}}");

    private static async Task<(C14FormsWorld World, FormVersionResponse V1)> PublishedWithDraftAsync()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, V1());
        var v1 = await world.PublishAsync(handlers, "v1 multilingual");
        await world.SaveAsync(handlers, V2());
        return (world, v1);
    }

    private static void AssertNoDigest(string what, string json)
    {
        Assert.False(json.Contains("sourceDigest", StringComparison.OrdinalIgnoreCase), what + ": a sourceDigest property");
        Assert.False(json.Contains(Digest, StringComparison.Ordinal), what + ": a designer source digest value");
    }

    [Fact]
    public async Task TheComparisonPageAndPublishImpactShowTranslationChangesToTheDesignerWithoutAnySourceDigest()
    {
        var (world, v1) = await PublishedWithDraftAsync();
        var handlers = world.Handlers();

        var comparison = await handlers.CompareVersionsAsync(Context, world.Definition.FormDefinitionId, v1.FormVersionId.ToString("D"), FormDesignerHandlers.DraftReference, CancellationToken.None);
        var comparisonJson = JsonSerializer.Serialize(comparison, Web);
        AssertNoDigest("comparison", comparisonJson);
        var details = comparison.Comparison.Changes.SelectMany(c => c.Details).ToList();
        Assert.Contains(details, d => d.Aspect == LayoutChangeAspects.LabelTranslation && d.LanguageCode == "es" && d.After == "Estado");
        Assert.Contains(details, d => d.Aspect == LayoutChangeAspects.OptionLabelTranslation && d.LanguageCode == "ru" && d.Before == "Активный" && d.After is null);
        Assert.Contains(details, d => d.Aspect == LayoutChangeAspects.TitleTranslation && d.LanguageCode == "fr" && d.After == "Accueil 2");

        var impact = await handlers.PreviewPublishImpactAsync(Context, world.Definition.FormDefinitionId, world.Draft!.DraftRevision, CancellationToken.None);
        AssertNoDigest("publish impact", JsonSerializer.Serialize(impact, Web));
        Assert.Contains(impact.TranslationCompleteness!, c => c.LanguageCode == "es");
    }

    [Fact]
    public async Task WithoutDesignPermissionTheComparisonAndPublishImpactAreRefusedBeforeAnyFormDataIsRead()
    {
        var (world, v1) = await PublishedWithDraftAsync();
        world.DesignAllowed = false; // a form user (may create records), a share recipient, an organization administrator without design
        var handlers = world.Handlers();
        var opened = world.ScopesOpened;

        var refusals = new List<BusinessException>
        {
            await Assert.ThrowsAsync<BusinessException>(() => handlers.CompareVersionsAsync(Context, world.Definition.FormDefinitionId, v1.FormVersionId.ToString("D"), FormDesignerHandlers.DraftReference, CancellationToken.None)),
            await Assert.ThrowsAsync<BusinessException>(() => handlers.CompareVersionsAsync(Context, world.Definition.FormDefinitionId, FormDesignerHandlers.DraftReference, v1.FormVersionId.ToString("D"), CancellationToken.None)),
            await Assert.ThrowsAsync<BusinessException>(() => handlers.PreviewPublishImpactAsync(Context, world.Definition.FormDefinitionId, world.Draft!.DraftRevision, CancellationToken.None)),
        };

        Assert.All(refusals, r => Assert.Equal((404, "NOT_FOUND"), (r.HttpStatusCode, r.ErrorCode)));
        Assert.Equal(opened, world.ScopesOpened); // refused by the Authority's design decision before the store was opened
        foreach (var refusal in refusals)
        {
            var text = refusal.Message + " " + JsonSerializer.Serialize(refusal.Reason?.ToResponse(), Web) + " " + string.Join(",", refusal.FieldKeys ?? []);
            Assert.All(TranslatedTexts, t => Assert.DoesNotContain(t, text, StringComparison.Ordinal));
            Assert.DoesNotContain(Digest, text, StringComparison.Ordinal);
            Assert.DoesNotContain(StatusField.ToString("D"), text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task TheFieldManifestTheSearchBuilderLabelsComeFromCarriesNoTranslationLanguageOrDigest()
    {
        var (world, _) = await PublishedWithDraftAsync();
        await world.PublishAsync(world.Handlers(), "v2 other translations");
        Assert.Equal(2, world.Registrations.Count);
        foreach (var registration in world.Registrations)
        {
            var staged = registration.GetRawText();
            var unescaped = JsonSerializer.Serialize(registration, Relaxed);
            Assert.All(TranslatedTexts, t => Assert.DoesNotContain(t, unescaped, StringComparison.Ordinal));
            foreach (var property in new[] { "translations", "titleTranslations", "optionTranslations", "sourceDigest", "sourceLanguage" })
            {
                Assert.DoesNotContain($"\"{property}\"", staged, StringComparison.Ordinal);
            }

            Assert.DoesNotContain(Digest, staged, StringComparison.Ordinal);
            // The search builder's labels and options are the source texts.
            var fields = registration.GetProperty("fields").GetRawText();
            Assert.Contains("Full name", fields, StringComparison.Ordinal);
            Assert.Contains("Active", fields, StringComparison.Ordinal);
        }
    }

    /// <summary>A draft layout with the notes element's label replaced (<paramref name="notesLabel"/>), made required, or removed (null).</summary>
    private static FormLayout Layout(string statusLabel, string? statusTranslations, string? notesLabel, bool notesRequired = false)
    {
        var root = JsonNode.Parse(DraftLayout(statusLabel: statusLabel, statusTranslations: statusTranslations))!.AsObject();
        var elements = root["sections"]![0]!["elements"]!.AsArray();
        var notes = elements.Single(e => (string?)e!["fieldDefinitionId"] == NotesField.ToString("D"))!.AsObject();
        if (notesLabel is null)
        {
            elements.Remove(notes);
        }
        else
        {
            notes["label"] = notesLabel;
            if (notesRequired)
            {
                notes["required"] = true;
            }
        }

        return FormLayoutCodec.ParseInput(root.ToJsonString());
    }

    [Fact]
    public void TheComparisonMarksAnUnlabelledElementFromTheElementNeverByComparingItsLabelWithThePlaceholderText()
    {
        // The designer labelled the dropdown with the placeholder's own wording, and left the notes field without a label.
        const string Placeholder = FormLayoutComparison.MissingLabel;
        var before = Layout(Placeholder, null, notesLabel: string.Empty);
        var after = Layout(Placeholder, $"{{\"fr\":{{\"label\":{Text("Statut")}}}}}", notesLabel: string.Empty, notesRequired: true);
        var changes = FormLayoutComparison.Compare(before, after).Changes;

        var status = Assert.Single(changes, c => c.ElementId == StatusField.ToString("D"));
        Assert.Equal(Placeholder, status.Label);
        Assert.False(status.LabelMissing); // a real label that reads like the placeholder is still a label
        var notes = Assert.Single(changes, c => c.ElementId == NotesField.ToString("D"));
        Assert.True(notes.LabelMissing);
        Assert.Equal(Placeholder, notes.Label); // the deprecated English fallback for the unlabelled element

        // Added and removed elements are marked the same way; a removed or added labelled element is not.
        var withoutNotes = Layout(Placeholder, null, notesLabel: null);
        var removed = Assert.Single(FormLayoutComparison.Compare(before, withoutNotes).Changes, c => c.ElementId == NotesField.ToString("D"));
        Assert.Equal((LayoutChangeTypes.Removed, true), (removed.ChangeType, removed.LabelMissing));
        var added = Assert.Single(FormLayoutComparison.Compare(withoutNotes, before).Changes, c => c.ElementId == NotesField.ToString("D"));
        Assert.Equal((LayoutChangeTypes.Added, true), (added.ChangeType, added.LabelMissing));
        var labelled = Assert.Single(FormLayoutComparison.Compare(withoutNotes, Layout(Placeholder, null, notesLabel: Placeholder)).Changes, c => c.ElementId == NotesField.ToString("D"));
        Assert.Equal((LayoutChangeTypes.Added, false), (labelled.ChangeType, labelled.LabelMissing));
    }
}
