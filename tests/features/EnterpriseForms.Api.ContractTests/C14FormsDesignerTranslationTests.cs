using System.Text.Json;
using System.Text.Json.Nodes;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormDesigner;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C14FormsWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 (WP-0 §3.4; AC-C14-07, -08, -11, -12, -14): designer translations through the real <see cref="Application.Features.FormDesigner.FormDesignerHandlers"/>
/// — draft save (v3, NFC, revision-checked), the publish freeze of option translations (inactive included, absent options dropped), the
/// draft → publish → restore → draft round trip, translation-only publishes (publishable, same Authority field entries, audited without
/// text), publish impact completeness and the D9-9a comparison.
/// </summary>
public sealed class C14FormsDesignerTranslationTests
{
    private static readonly string Digest = new('b', 64);

    private static string OptionMap(string language, string active, string closed) =>
        $"{{\"{ActiveOption}\":{{\"{language}\":{Text(active)}}},\"{ClosedOption}\":{{\"{language}\":{Text(closed, Digest)}}}}}";

    private static string FullDraft(string frStatus = "Statut", string? extraOptionMap = null) => DraftLayout(
        titleTranslations: $"{{\"fr\":{Text("Accueil")},\"ar\":{Text("\u0627\u0633\u062A\u0642\u0628\u0627\u0644")}}}",
        sectionTranslations: $"{{\"fr\":{{\"title\":{Text("Principal")},\"description\":{Text("Au sujet du dossier")}}}}}",
        nameTranslations: $"{{\"fr\":{{\"label\":{Text("Nom complet", Digest)},\"helpText\":{Text("Comme sur la carte")},\"placeholder\":{Text("Pr\u00E9nom et nom")}}},\"hi\":{{\"label\":{Text("\u092A\u0942\u0930\u093E \u0928\u093E\u092E")}}}}}",
        statusTranslations: $"{{\"fr\":{{\"label\":{Text(frStatus)}}}}}",
        optionTranslations: extraOptionMap ?? OptionMap("fr", "Actif", "Ferm\u00E9"),
        filesTranslations: $"{{\"fr\":{{\"label\":{Text("Pi\u00E8ces")}}}}}",
        listTranslations: $"{{\"fr\":{{\"label\":{Text("Adresses")}}}}}");

    private static JsonNode Element(string layoutJson, Guid id) =>
        JsonNode.Parse(layoutJson)!["sections"]![0]!["elements"]!.AsArray().First(e => (string?)(e!["fieldDefinitionId"] ?? e["formRelationshipDefinitionId"]) == id.ToString("D"))!;

    [Fact]
    public async Task ADraftSaveStoresV3WithEveryTranslationAndIsRevisionChecked()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, FullDraft());
        Assert.Equal((3, 1L), (world.Draft!.LayoutSchemaVersion, world.Draft.DraftRevision));
        var draft = FormLayoutCodec.Parse(world.Draft.LayoutJson); // the strict reader accepts what was stored
        Assert.Equal("en", draft.SourceLanguage);
        var status = Element(world.Draft.LayoutJson, StatusField);
        Assert.Equal("Actif", (string?)status["optionTranslations"]![ActiveOption.ToString("D")]!["fr"]!["text"]);
        Assert.Equal(Digest, (string?)status["optionTranslations"]![ClosedOption.ToString("D")]!["fr"]!["sourceDigest"]);
        Assert.Equal("Pi\u00E8ces", (string?)Element(world.Draft.LayoutJson, FilesField)["translations"]!["fr"]!["label"]!["text"]);
        Assert.Equal("Adresses", (string?)Element(world.Draft.LayoutJson, AddressList)["translations"]!["fr"]!["label"]!["text"]);

        // A stale revision is a conflict and changes nothing.
        var stale = await Assert.ThrowsAsync<BusinessException>(() => handlers.SaveDraftAsync(Context, world.Definition.FormDefinitionId, new SaveDraftRequest(0, FullDraft("Autre")), CancellationToken.None));
        Assert.Equal((409, "DRAFT_REVISION_CONFLICT"), (stale.HttpStatusCode, stale.ErrorCode));
        Assert.Equal("Statut", (string?)Element(world.Draft.LayoutJson, StatusField)["translations"]!["fr"]!["label"]!["text"]);
    }

    [Fact]
    public async Task ADraftSaveNormalizesToNfcAndLiftsAV2LayoutToV3()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, FullDraft("Statut d" + char.ConvertFromUtf32(0x00E9) + "cide" + char.ConvertFromUtf32(0x0301))); // decomposed final e-acute
        Assert.Equal("Statut d" + char.ConvertFromUtf32(0x00E9) + "cid" + char.ConvertFromUtf32(0x00E9), (string?)Element(world.Draft!.LayoutJson, StatusField)["translations"]!["fr"]!["label"]!["text"]);
        await world.SaveAsync(handlers, DraftLayout(schemaVersion: 2).Replace(",\"sourceLanguage\":\"en\"", string.Empty, StringComparison.Ordinal));
        Assert.Equal(3, world.Draft.LayoutSchemaVersion);
        Assert.Contains("\"layoutSchemaVersion\":3,\"sourceLanguage\":\"en\"", world.Draft.LayoutJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionTranslationsMustNameOptionsOfTheDropdownAndLiveOutsideTheSnapshotInADraft()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        async Task<BusinessException> Refused(string layout) =>
            await Assert.ThrowsAsync<BusinessException>(() => handlers.SaveDraftAsync(Context, world.Definition.FormDefinitionId, new SaveDraftRequest(0, layout), CancellationToken.None));

        Assert.Equal("LAYOUT_INVALID", (await Refused(DraftLayout(optionTranslations: $"{{\"{Guid.CreateVersion7()}\":{{\"fr\":{Text("Inconnu")}}}}}"))).ErrorCode);
        // An option of another field is not an option of this dropdown.
        world.Options.Add(new Domain.Features.FormDefinitions.FieldOption { FieldOptionId = Guid.CreateVersion7(), FieldDefinitionId = NotesField, OptionKey = "other", OptionDisplayText = "Other", IsActive = true });
        Assert.Equal("LAYOUT_INVALID", (await Refused(DraftLayout(optionTranslations: $"{{\"{world.Options[^1].FieldOptionId}\":{{\"fr\":{Text("Autre")}}}}}"))).ErrorCode);
        // Option translations on a text field, and translations on a draft's option snapshot entries, are refused.
        var onText = DraftLayout().Replace("\"label\":\"Notes\"", $"\"label\":\"Notes\",\"optionTranslations\":{{\"{ActiveOption}\":{{\"fr\":{Text("Actif")}}}}}", StringComparison.Ordinal);
        Assert.Equal("LAYOUT_INVALID", (await Refused(onText)).ErrorCode);
        var onSnapshot = DraftLayout().Replace("\"label\":\"Status\"", $"\"label\":\"Status\",\"options\":[{{\"fieldOptionId\":\"{ActiveOption}\",\"optionKey\":\"active\",\"label\":\"Active\",\"sortOrder\":1,\"isActive\":true,\"translations\":{{\"fr\":{Text("Actif")}}}}}]", StringComparison.Ordinal);
        Assert.Equal("LAYOUT_INVALID", (await Refused(onSnapshot)).ErrorCode);
        Assert.Null(world.Draft);
    }

    [Fact]
    public async Task PublishingFreezesOptionTranslationsOnTheSnapshotIncludingInactiveOptionsAndDropsAbsentOnes()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var gone = Guid.CreateVersion7();
        world.Options.Add(new Domain.Features.FormDefinitions.FieldOption { FieldOptionId = gone, FieldDefinitionId = StatusField, OptionKey = "gone", OptionDisplayText = "Gone", OptionSortOrder = 3, IsActive = true });
        await world.SaveAsync(handlers, FullDraft(extraOptionMap: $"{{\"{ActiveOption}\":{{\"fr\":{Text("Actif")}}},\"{ClosedOption}\":{{\"fr\":{Text("Ferm\u00E9")},\"ar\":{Text("\u0645\u063A\u0644\u0642")}}},\"{gone}\":{{\"fr\":{Text("Parti")}}}}}"));
        world.Options.RemoveAll(o => o.FieldOptionId == gone); // the option left the catalog after the draft was saved
        var version = await world.PublishAsync(handlers, "v1 with translations");

        var status = Element(version.LayoutJson, StatusField);
        Assert.Null(status["optionTranslations"]);
        var options = status["options"]!.AsArray();
        Assert.Equal([ActiveOption.ToString("D"), ClosedOption.ToString("D")], options.Select(o => (string)o!["fieldOptionId"]!));
        Assert.Equal("Actif", (string?)options[0]!["translations"]!["fr"]!["text"]);
        Assert.False((bool)options[1]!["isActive"]!);
        Assert.Equal("Closed old", (string?)options[1]!["label"]); // the snapshot text, without markup characters
        Assert.Equal(["ar", "fr"], options[1]!["translations"]!.AsObject().Select(kv => kv.Key)); // ordinal key order
        Assert.DoesNotContain("Parti", version.LayoutJson, StringComparison.Ordinal);

        // Later drafts never change the published version.
        var published = version.LayoutJson;
        await world.SaveAsync(handlers, FullDraft("Statut modifi\u00E9"));
        Assert.Equal(published, world.Versions.Single().LayoutJson);
    }

    [Fact]
    public async Task DraftPublishRestoreDraftRoundTripsEveryTranslationExactly()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, FullDraft());
        var firstDraft = FormLayoutCodec.Parse(world.Draft!.LayoutJson);
        var v1 = await world.PublishAsync(handlers, "v1");
        await world.SaveAsync(handlers, FullDraft("Statut 2", OptionMap("de", "Aktiv", "Geschlossen")));
        var v2 = await world.PublishAsync(handlers, "v2 other translations");
        Assert.NotEqual(v1.LayoutJson, v2.LayoutJson);

        await handlers.RestoreToDraftAsync(Context, world.Definition.FormDefinitionId, new RestoreVersionRequest(v1.FormVersionId), CancellationToken.None);
        var restored = FormLayoutCodec.Parse(world.Draft.LayoutJson);
        var restoredStatus = restored.Elements.Single(e => e.FieldDefinitionId == StatusField);
        var originalStatus = firstDraft.Elements.Single(e => e.FieldDefinitionId == StatusField);
        Assert.Equal(Flatten(originalStatus.OptionTranslations!), Flatten(restoredStatus.OptionTranslations!)); // including the sourceDigest
        Assert.All(restoredStatus.Options!, o => Assert.Null(o.Translations)); // one source per text in the draft
        Assert.Equal(LayoutTranslationInventory.Fingerprint(FormLayoutCodec.Parse(v1.LayoutJson)), LayoutTranslationInventory.Fingerprint(FormLayoutCodec.Parse(FormLayoutCodec.Serialize(restored))) is var s ? s : null);

        var v3 = await world.PublishAsync(handlers, "v3 restores v1");
        Assert.Equal(v1.LayoutJson, v3.LayoutJson); // the restored version is reproduced byte for byte, in every language
        Assert.Equal(v1.FormVersionId, v3.RestoredFromFormVersionId);
    }

    private static List<string> Flatten(IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, LayoutText>> map) =>
        map.SelectMany(o => o.Value.Select(l => $"{o.Key:D}|{l.Key}|{l.Value.Text}|{l.Value.SourceDigest}")).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task ATranslationOnlyChangeIsPublishableKeepsTheAuthorityFieldEntriesAndIsAuditedWithoutText()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, DraftLayout());
        await world.PublishAsync(handlers, "v1 source only");
        Assert.DoesNotContain(world.AuditEvents, e => e.EventAction == AuditActions.FormTranslationsPublished); // nothing translated yet

        // Identical draft: nothing to publish.
        var identical = await Assert.ThrowsAsync<BusinessException>(() => world.PublishAsync(handlers, "nothing"));
        Assert.Equal("NO_DRAFT_CHANGES", identical.ErrorCode);

        await world.SaveAsync(handlers, FullDraft());
        var impact = await handlers.PreviewPublishImpactAsync(Context, world.Definition.FormDefinitionId, world.Draft!.DraftRevision, CancellationToken.None);
        Assert.True(impact.CanPublish);
        Assert.Equal("en", impact.SourceLanguage);
        // title, section title and description, three name texts, status label, two option labels, notes, files label, list label = 12
        Assert.Equal([("fr", 11, 12), ("ar", 1, 12), ("hi", 1, 12)], impact.TranslationCompleteness!.Select(c => (c.LanguageCode, c.TranslatedTextCount, c.TranslatableTextCount)));
        Assert.Contains(impact.Notices, n => n.Code == "PRESENTATION_ONLY");
        Assert.Equal(0, impact.Comparison.BehaviourChangeCount);
        Assert.Contains(impact.Comparison.Changes.SelectMany(c => c.Details), d => d.Aspect == LayoutChangeAspects.OptionLabelTranslation && d.LanguageCode == "fr" && d.After == "Ferm\u00E9" && d.Subject == "Closed old");

        await world.PublishAsync(handlers, "v2 translations only");
        // OD-C14-10 A: the field entries the Authority registers (labels, options, types) are identical, so search approvals are preserved.
        Assert.Equal(world.Registrations[0].GetProperty("fields").GetRawText(), world.Registrations[1].GetProperty("fields").GetRawText());
        Assert.Equal(world.Registrations[0].GetProperty("form_title").GetRawText(), world.Registrations[1].GetProperty("form_title").GetRawText());
        Assert.NotEqual(world.Registrations[0].GetProperty("layout_digest_hex").GetString(), world.Registrations[1].GetProperty("layout_digest_hex").GetString()); // translations are inside the digest

        var audit = Assert.Single(world.AuditEvents, e => e.EventAction == AuditActions.FormTranslationsPublished);
        using var metadata = JsonDocument.Parse(audit.EventMetadataJson);
        Assert.Equal("fr,ar,hi", metadata.RootElement.GetProperty("translationLanguages").GetString());
        Assert.Equal(13, metadata.RootElement.GetProperty("translatedTextCount").GetInt32());
        Assert.Equal(13, metadata.RootElement.GetProperty("changedTranslationCount").GetInt32());
        Assert.Equal(2, metadata.RootElement.GetProperty("versionNumber").GetInt32());
        foreach (var text in new[] { "Statut", "Actif", "Accueil", "Pi\u00E8ces", "\u092A\u0942\u0930\u093E" })
        {
            Assert.All(world.AuditEvents, e => Assert.DoesNotContain(text, e.EventMetadataJson + e.EventDescription, StringComparison.Ordinal));
        }

        // The comparison of the two versions shows only presentation (translation) changes.
        var comparison = await handlers.CompareVersionsAsync(Context, world.Definition.FormDefinitionId, world.Versions[0].FormVersionId.ToString("D"), world.Versions[1].FormVersionId.ToString("D"), CancellationToken.None);
        Assert.All(comparison.Comparison.Changes, c => Assert.Equal("Presentation", c.Significance));
        Assert.Contains(comparison.Comparison.Changes.SelectMany(c => c.Details), d => d.Aspect == LayoutChangeAspects.LabelTranslation && d.LanguageCode == "hi");
    }

    /// <summary>
    /// Review (audit): a publish that removes every translation is audited with <c>translationLanguages</c> absent (null), never as an
    /// empty string, which the audit catalog would withhold as a value in an unexpected form; the event renders with nothing withheld.
    /// </summary>
    [Fact]
    public async Task APublishRemovingEveryTranslationIsAuditedWithoutAnEmptyLanguageList()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, FullDraft());
        await world.PublishAsync(handlers, "v1 with translations");
        await world.SaveAsync(handlers, DraftLayout());
        await world.PublishAsync(handlers, "v2 every translation removed");

        var removal = world.AuditEvents.Where(e => e.EventAction == AuditActions.FormTranslationsPublished).Last();
        using var metadata = JsonDocument.Parse(removal.EventMetadataJson);
        Assert.Equal(2, metadata.RootElement.GetProperty("versionNumber").GetInt32());
        Assert.False(metadata.RootElement.TryGetProperty("translationLanguages", out var languages) && languages.ValueKind != JsonValueKind.Null);
        Assert.Equal(0, metadata.RootElement.GetProperty("translationLanguageCount").GetInt32());

        var rendered = AuditEventCatalog.Render(removal);
        Assert.True(rendered.Recognized);
        Assert.Empty(rendered.Withheld);
        Assert.DoesNotContain(rendered.Metadata, m => m.Key == "translationLanguages");
        Assert.Contains(rendered.Metadata, m => m.Key == "translationLanguageCount" && m.Value == "0");
    }

    /// <summary>
    /// Review m-1 (AC-C14-12): a v2 version whose label and option label are decomposed (NFD) is restored and republished with only a
    /// translation added. The v3 publish sends the labels to the Authority in NFC (ordinally different from the v2-era approval
    /// snapshots), and the Authority's approval comparison treats them as the same text, so the field-search approval survives; a
    /// genuinely different label still differs.
    /// </summary>
    [Fact]
    public async Task ATranslationOnlyRepublishOfADecomposedV2LabelMatchesTheApprovalSnapshotUnderNfc()
    {
        const string decomposedLabel = "Statut caf" + "e\u0301";
        const string decomposedOption = "Activ" + "e\u0301";
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        world.Options[0].OptionDisplayText = decomposedOption; // the catalog text as stored before C14
        var v2 = new FormVersion
        {
            FormVersionId = Guid.CreateVersion7(), FormDefinitionId = world.Definition.FormDefinitionId, VersionNumber = 1, LayoutSchemaVersion = 2, ChangeReason = "v2-era version",
            LayoutJson = $$"""
                {"layoutSchemaVersion":2,"title":"Intake","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[
                  {"kind":"field","fieldDefinitionId":"{{NameField}}","control":"text","label":"Full name"},
                  {"kind":"field","fieldDefinitionId":"{{StatusField}}","control":"select","label":"{{decomposedLabel}}","options":[{"fieldOptionId":"{{ActiveOption}}","optionKey":"active","label":"{{decomposedOption}}","sortOrder":1,"isActive":true}]}]}]}
                """,
        };
        world.Versions.Add(v2);
        world.Definition.CurrentFormVersionId = v2.FormVersionId;

        await handlers.RestoreToDraftAsync(Context, world.Definition.FormDefinitionId, new RestoreVersionRequest(v2.FormVersionId), CancellationToken.None);
        var draft = JsonNode.Parse(world.Draft!.LayoutJson)!;
        var status = draft["sections"]![0]!["elements"]!.AsArray().First(e => (string?)e!["fieldDefinitionId"] == StatusField.ToString("D"))!;
        status["translations"] = JsonNode.Parse($"{{\"fr\":{{\"label\":{Text("Statut du caf\u00E9")}}}}}");
        await world.SaveAsync(handlers, draft.ToJsonString());
        await world.PublishAsync(handlers, "translation only");

        var registered = world.Registrations.Last().GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field_definition_id").GetGuid() == StatusField);
        var publishedLabel = registered.GetProperty("field_label").GetString()!;
        var publishedOptions = registered.GetProperty("options").EnumerateArray()
            .Select(o => new AuthorizationAuthority.Contracts.V1.PublishedOptionEntry(o.GetProperty("field_option_id").GetGuid(), o.GetProperty("option_label").GetString()!)).ToList();
        Assert.Equal("Statut caf\u00E9", publishedLabel); // v3 publishes NFC
        Assert.NotEqual(decomposedLabel, publishedLabel);
        Assert.Contains(publishedOptions, o => o.FieldOptionId == ActiveOption && o.OptionLabel == "Activ\u00E9");

        // The approval frozen from the v2-era registration holds the decomposed texts; the Authority compares under NFC.
        var approval = new AuthorizationAuthority.Domain.Features.FieldSearch.FieldSearchApproval
        {
            ApprovedFieldLabelSnapshot = decomposedLabel,
            ApprovedOptionSnapshotJson = FieldSearchRules.WriteOptions(publishedOptions.Select(o => o.FieldOptionId == ActiveOption ? o with { OptionLabel = decomposedOption } : o)),
        };
        Assert.True(FieldSearchRules.SameLabel(approval.ApprovedFieldLabelSnapshot, publishedLabel));
        Assert.True(FieldSearchRules.SameOptions(approval, publishedOptions));
        Assert.False(FieldSearchRules.SameLabel(approval.ApprovedFieldLabelSnapshot, "Statut caf\u00E8"));
        Assert.False(FieldSearchRules.SameOptions(approval, publishedOptions.Select(o => o.FieldOptionId == ActiveOption ? o with { OptionLabel = "Activ\u00E8" } : o)));
    }

    /// <summary>
    /// Review m-2: the v3 reader bounds the root title to 200 characters, while v1/v2 read it without a limit. The designer never
    /// produces a longer title (a new form's draft title is its name, at most <see cref="FormDefinitionNameRules.MaximumLength"/> = 200,
    /// and no designer surface edits the root title), but before C14 a client could write any title through the draft API. Restoring
    /// such a version is refused with the existing reason TEXT_INVALID (property <c>title</c>, maxLength 200) before anything is
    /// written, and the stored version is left unchanged.
    /// </summary>
    [Fact]
    public async Task ARestoredV2VersionWithATitleOverTheV3BoundIsRefusedClearlyBeforeAnyWrite()
    {
        Assert.Equal(200, FormDefinitionNameRules.MaximumLength); // the designer's only source of a root title
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var title = new string('T', 201);
        var json = $$"""{"layoutSchemaVersion":2,"title":"{{title}}","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[{"kind":"field","fieldDefinitionId":"{{NameField}}","control":"text","label":"Full name"}]}]}""";
        var v2 = new FormVersion { FormVersionId = Guid.CreateVersion7(), FormDefinitionId = world.Definition.FormDefinitionId, VersionNumber = 1, LayoutSchemaVersion = 2, LayoutJson = json, ChangeReason = "API-written v2" };
        world.Versions.Add(v2);
        Assert.Equal(title, FormLayoutCodec.Parse(json).Title); // v1/v2 reads the long title unchanged (no limit)

        var refused = await Assert.ThrowsAsync<BusinessException>(() => handlers.RestoreToDraftAsync(Context, world.Definition.FormDefinitionId, new RestoreVersionRequest(v2.FormVersionId), CancellationToken.None));
        Assert.Equal((422, "LAYOUT_INVALID", "TEXT_INVALID"), (refused.HttpStatusCode, refused.ErrorCode, refused.Reason?.ReasonCode));
        Assert.Equal(0, world.Commits);
        Assert.Equal(json, v2.LayoutJson);

        // A title of exactly 200 characters restores.
        v2.LayoutJson = json.Replace(title, new string('T', 200), StringComparison.Ordinal);
        await handlers.RestoreToDraftAsync(Context, world.Definition.FormDefinitionId, new RestoreVersionRequest(v2.FormVersionId), CancellationToken.None);
        Assert.Equal(200, FormLayoutCodec.Parse(world.Draft!.LayoutJson).Title.Length);
    }

    /// <summary>
    /// R-BF-10 (option a): a form name may contain <c>&lt;</c>/<c>&gt;</c>, but layout v3 refuses them in titles. A new form's first draft
    /// derives its root and section titles from the name with both removed (the name keeps them), so the draft saves and publishes.
    /// </summary>
    [Fact]
    public async Task AFormNamedWithAngleBracketsGetsADraftThatSavesAndPublishesWithTheBracketsRemovedFromItsTitles()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var created = await handlers.CreateAsync(Context, new CreateFormDefinitionV2Request("A<b>c", string.Empty, [], [], "en"), "c14-create-angle-0001", CancellationToken.None);
        var id = created.Summary.FormDefinitionId;
        Assert.Equal("A<b>c", Assert.Single(world.CreatedForms).FormDefinitionName); // form-name validation is unchanged
        var draft = FormLayoutCodec.Parse(world.Draft!.LayoutJson);
        Assert.Equal(("Abc", "Abc", "main"), (draft.Title, draft.Sections.Single().Title, draft.Sections.Single().SectionKey));

        // The designer round-trips the draft (titles unchanged) and places a field: it saves and publishes; the published title is "Abc".
        await handlers.SaveDraftAsync(Context, id, new SaveDraftRequest(world.Draft.DraftRevision, world.Draft.LayoutJson), CancellationToken.None);
        var placed = JsonNode.Parse(world.Draft.LayoutJson)!;
        placed["sections"]![0]!["elements"]!.AsArray().Add(JsonNode.Parse($"{{\"kind\":\"field\",\"fieldDefinitionId\":\"{NameField}\",\"control\":\"text\",\"label\":\"Full name\"}}"));
        await handlers.SaveDraftAsync(Context, id, new SaveDraftRequest(world.Draft.DraftRevision, placed.ToJsonString()), CancellationToken.None);
        var published = await handlers.PublishAsync(Context, id, new PublishFormRequest(world.Draft.DraftRevision, 0, "first version of A<b>c"), CancellationToken.None);
        Assert.Equal("Abc", FormLayoutCodec.Parse(published.LayoutJson).Title);

        // Nothing left after removal: the section title falls back to its key, the root title to the section title; plain names unchanged.
        var empty = FormDesignerHandlers.FirstDraftLayout("<>");
        Assert.Equal(("main", "main"), (empty.Title, empty.Sections.Single().Title));
        var plain = FormDesignerHandlers.FirstDraftLayout("Intake 2026");
        Assert.Equal(("Intake 2026", "Intake 2026"), (plain.Title, plain.Sections.Single().Title));
        Assert.Equal(("xy", "a b", "keep  me ", "fallback"), (FormLayoutCodec.DerivedTitle("x<y", "fallback"), FormLayoutCodec.DerivedTitle(" <a b> ", "fallback"), FormLayoutCodec.DerivedTitle("keep  me ", "fallback"), FormLayoutCodec.DerivedTitle(" <> ", "fallback")));
    }

    /// <summary>
    /// R-BF-10 (option a): a v1/v2 root title was read without the markup rule. Lifting it to v3 removes <c>&lt;</c>/<c>&gt;</c> from the root
    /// title only, deterministically: restoring such a version succeeds with the stripped title, the restored draft compares equal to the
    /// lifted version (no spurious change; publishing it unchanged is NO_DRAFT_CHANGES), and v3 input still refuses markup in a title.
    /// </summary>
    [Fact]
    public async Task ARestoredV2VersionWhoseTitleContainsMarkupLiftsToTheStrippedTitleAndComparesUnchanged()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, DraftLayout());
        var v1 = await world.PublishAsync(handlers, "v1");
        // The same version as a pre-C14 (v2) layout whose root title carries markup.
        var stored = world.Versions.Single(v => v.FormVersionId == v1.FormVersionId);
        var legacy = JsonNode.Parse(stored.LayoutJson)!.AsObject();
        legacy["layoutSchemaVersion"] = 2;
        legacy.Remove("sourceLanguage");
        legacy["title"] = "x<y";
        stored.LayoutSchemaVersion = 2;
        stored.LayoutJson = legacy.ToJsonString();
        Assert.Equal("x<y", FormLayoutCodec.Parse(stored.LayoutJson).Title); // v2 reads it as stored

        await handlers.RestoreToDraftAsync(Context, world.Definition.FormDefinitionId, new RestoreVersionRequest(stored.FormVersionId), CancellationToken.None);
        Assert.Equal("xy", FormLayoutCodec.Parse(world.Draft!.LayoutJson).Title);
        Assert.True(FormDesignerHandlers.SameAsPublished(stored, world.Draft.LayoutJson));
        var nothing = await Assert.ThrowsAsync<BusinessException>(() => world.PublishAsync(handlers, "restored unchanged"));
        Assert.Equal("NO_DRAFT_CHANGES", nothing.ErrorCode);
        Assert.Equal(FormLayoutCodec.Serialize(FormLayoutCodec.ToCurrentVersion(FormLayoutCodec.Parse(stored.LayoutJson))), FormLayoutCodec.Serialize(FormLayoutCodec.ToCurrentVersion(FormLayoutCodec.ToCurrentVersion(FormLayoutCodec.Parse(stored.LayoutJson))))); // idempotent

        // Nothing left after removal: the lifted title falls back to the first section's title.
        legacy["title"] = "<>";
        Assert.Equal("Main", FormLayoutCodec.ToCurrentVersion(FormLayoutCodec.Parse(legacy.ToJsonString())).Title);

        // v3 input keeps the markup rule for titles.
        var v3 = JsonNode.Parse(world.Draft.LayoutJson)!.AsObject();
        v3["title"] = "x<y";
        var refused = Assert.Throws<BusinessException>(() => FormLayoutCodec.ParseInput(v3.ToJsonString()));
        Assert.Equal("TEXT_INVALID", refused.Reason?.ReasonCode);
    }

    [Fact]
    public async Task AFormCreatedWithASourceLanguageStartsAV3DraftInThatLanguage()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var created = await handlers.CreateAsync(Context, new CreateFormDefinitionV2Request("\u0627\u0633\u062A\u0645\u0627\u0631\u0629", string.Empty, [], [], "ar"), "c14-create-ar-0001", CancellationToken.None);
        Assert.Equal("ar", created.Summary.FormNameSourceLanguage);
        Assert.Empty(created.Summary.FormNameTranslations!);
        Assert.Equal("ar", Assert.Single(world.CreatedForms).NameSourceLanguageCode);
        Assert.Equal(("ar", 3), (FormLayoutCodec.Parse(world.Draft!.LayoutJson).SourceLanguage, world.Draft.LayoutSchemaVersion));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => handlers.CreateAsync(Context, new CreateFormDefinitionV2Request("X", string.Empty, [], [], "xx"), "c14-create-xx-0001", CancellationToken.None));
        Assert.Equal(422, refused.HttpStatusCode);
    }
}
