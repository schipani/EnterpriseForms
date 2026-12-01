using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.4, §11 "translation persistence; versioned translations including option translations; publish and
/// restore; stable field and option ids; ten-language form coverage"; AC-C14-07, -08, -14): multilingual Accused forms through the real
/// business API, Authority and PostgreSQL. A designer saves a layout schema version 3 draft with translations in all nine non-source form
/// languages (Arabic and Devanagari including ZWNJ/ZWJ), texts are NFC-normalized, bidirectional controls and other format characters are
/// refused with stable reason sub-codes while ZWNJ/ZWJ are accepted, publishing freezes the translations (option translations move from the
/// draft's <c>optionTranslations</c> onto the snapshot entries), later drafts never change a published version, and draft → publish →
/// restore → draft → publish reproduces a version byte for byte in every language with the same Authority-registered digest. A form whose
/// source language is Spanish refuses translations into Spanish. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14FormTranslationTests(StageBFixture fixture)
{
    private async Task<(StageBScenario S, C14LocalizationHarness H, Dictionary<string, Guid> Status)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        return (s, h, await h.OptionIdsAsync(s.AccusedFormId, "case_status"));
    }

    /// <summary>The Accused layout with translations in every non-source form language (title, section, fields, list, collection, options).</summary>
    private static string Translated(StageBScenario s, Dictionary<string, Guid> status, string frGivenName = "Prénom", string frOpen = "Ouvert") =>
        V3(s.AccusedLayout(),
            titleTranslations: RootTitles(("fr", "Accusé"), ("ar", ArabicTitle), ("hi", HindiWithZwj)),
            sections: new Dictionary<string, JsonObject> { ["identity"] = Titles(("fr", "Identité"), ("de", "Identität")), ["related"] = Titles(("fr", "Liés")) },
            elements: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["given_name"]] = Labels(("fr", frGivenName), ("es", "Nombre"), ("it", "Nome"), ("zh-Hans", HanGivenName), ("de", "Vorname"), ("pt", "Nome próprio"), ("ar", ArabicGivenName), ("hi", HindiGivenName), ("ru", CyrillicGivenName)),
                [s.AccusedFields["family_name"]] = new JsonObject { ["fr"] = new JsonObject { ["label"] = Text("Nom de famille", DesignerDigest) } },
                [s.AccusedFields["case_status"]] = Labels(("fr", "Statut du dossier")),
                [s.AccusedFields["case_documents"]] = Labels(("fr", "Documents du dossier")),
                [s.RelationshipId] = Labels(("fr", "Adresses"), ("ar", ArabicWithZwnj)),
            },
            optionTranslations: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["case_status"]] = OptionMap((status["open"], "fr", frOpen), (status["open"], "ar", ArabicOpen), (status["closed"], "fr", "Fermé")),
            });

    private static string LabelText(string layoutJson, Guid id, string language) => (string)Element(layoutJson, id)["translations"]![language]!["label"]!["text"]!;

    [Fact]
    public async Task ADesignerSavesTranslationsInEveryFormLanguageAsNfcV3AndPublishingFreezesThem()
    {
        var (s, h, status) = await WorkspaceAsync("c14-translations");
        var given = s.AccusedFields["given_name"];

        // The draft is saved as v3 with NFC texts (a decomposed "e" + U+0301 arrives as U+00E9); ZWJ and ZWNJ are kept.
        var saved = await h.SaveDraftRawAsync(s.AccusedFormId, Translated(s, status, frGivenName: "Prénom"));
        Assert.True(saved.IsSuccess, saved.Body);
        var draft = saved.Root.GetProperty("layoutJson").GetString()!;
        Assert.Equal(3, saved.Root.GetProperty("layoutSchemaVersion").GetInt32());
        Assert.Equal(("en", 3), ((string)JsonNode.Parse(draft)!["sourceLanguage"]!, (int)JsonNode.Parse(draft)!["layoutSchemaVersion"]!));
        Assert.Equal("Prénom", LabelText(draft, given, "fr"));
        Assert.Equal(HindiGivenName, LabelText(draft, given, "hi"));
        Assert.Equal(ArabicWithZwnj, LabelText(draft, s.RelationshipId, "ar"));
        Assert.Equal(HindiWithZwj, (string)JsonNode.Parse(draft)!["titleTranslations"]!["hi"]!["text"]!);
        Assert.Equal(FormLanguages.Skip(1).Order(StringComparer.Ordinal), TranslationLanguages(draft).Order(StringComparer.Ordinal)); // all nine non-source languages
        Assert.Equal("Ouvert", (string)Element(draft, s.AccusedFields["case_status"])["optionTranslations"]![status["open"].ToString("D")]!["fr"]!["text"]!);

        // The stored draft (jsonb) holds the same NFC text; nothing decomposed reached the database.
        var stored = (await s.GetFormAsync(s.AccusedFormId)).GetProperty("draft").GetProperty("layoutJson").GetString()!;
        Assert.Equal("Prénom", LabelText(stored, given, "fr"));
        Assert.Equal("0", h.Business($"SELECT count(*) FROM form_drafts WHERE form_definition_id = '{s.AccusedFormId:D}' AND position(U&'\\0301' in layout_json::text) > 0;"));

        // Publishing freezes the translations: options carry them on their snapshot entries, the element no optionTranslations.
        var v2 = await s.PublishAsync(s.AccusedFormId, "translations");
        var published = v2.GetProperty("layoutJson").GetString()!;
        var versionId = v2.GetProperty("formVersionId").GetGuid();
        var statusElement = Element(published, s.AccusedFields["case_status"]);
        Assert.Null(statusElement["optionTranslations"]);
        var options = statusElement["options"]!.AsArray().ToDictionary(o => Guid.Parse((string)o!["fieldOptionId"]!), o => o!);
        Assert.Equal(["ar", "fr"], options[status["open"]]["translations"]!.AsObject().Select(kv => kv.Key)); // ordinal key order
        Assert.Equal(ArabicOpen, (string)options[status["open"]]["translations"]!["ar"]!["text"]!);
        Assert.Equal("Fermé", (string)options[status["closed"]]["translations"]!["fr"]!["text"]!);
        Assert.Equal(("Open", "Closed"), ((string)options[status["open"]]["label"]!, (string)options[status["closed"]]["label"]!)); // source labels stay the labels
        Assert.Equal(DesignerDigest, (string)Element(published, s.AccusedFields["family_name"])["translations"]!["fr"]!["label"]!["sourceDigest"]!); // designer response
        Assert.Equal(given.ToString("D"), (string)Element(published, given)["fieldDefinitionId"]!); // stable field ids, unchanged by translations

        // A later draft never changes the published version (stored text and the Authority's registered digest).
        var storedVersion = h.StoredLayout(versionId);
        var digest = h.AuthorityDigest(s.AccusedFormId, v2.GetProperty("versionNumber").GetInt32());
        Assert.Equal(Sha256Hex(published), digest);
        var later = await h.SaveDraftRawAsync(s.AccusedFormId, Translated(s, status, frGivenName: "Prénom modifié", frOpen: "Ouvert (modifié)"));
        Assert.True(later.IsSuccess, later.Body);
        Assert.Equal(storedVersion, h.StoredLayout(versionId));
        Assert.Equal(digest, h.AuthorityDigest(s.AccusedFormId, v2.GetProperty("versionNumber").GetInt32()));
        var listed = await fixture.Api.GetAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}/versions", s.Token(s.Designer));
        Assert.True(listed.IsSuccess, listed.Body);
        var listedVersion = listed.Root.EnumerateArray().Single(v => v.GetProperty("formVersionId").GetGuid() == versionId).GetProperty("layoutJson").GetString()!;
        Assert.Equal("Prénom", LabelText(listedVersion, given, "fr"));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(published), JsonNode.Parse(listedVersion)), "the listed version differs from the published one");

        // Stored record values never change with translations: a record keeps its option key and its entered text, untranslated.
        var record = await s.CreateAccusedAsync(s.Clerk);
        var values = (await s.WaitProjectionAsync(s.Clerk, record)).Root.GetProperty("record").GetProperty("values").EnumerateArray()
            .ToDictionary(v => v.GetProperty("fieldKey").GetString()!, v => v.GetProperty("stringValue").GetString(), StringComparer.Ordinal);
        Assert.Equal(("open", "Avery"), (values["case_status"], values["given_name"]));
    }

    [Fact]
    public async Task RefusedTranslationsCarryLayoutInvalidReasonsAndParametersAndChangeNothing()
    {
        var (s, h, status) = await WorkspaceAsync("c14-refusals");
        var given = s.AccusedFields["given_name"];
        var revision = await s.CurrentDraftRevisionAsync(s.AccusedFormId);
        var otherOption = (await h.OptionIdsAsync(s.AddressFormId, "address_kind"))["home"];

        string WithGivenLabel(string language, string text) => V3(s.AccusedLayout(), elements: new Dictionary<Guid, JsonObject> { [given] = new JsonObject { [language] = new JsonObject { ["label"] = Text(text) } } });
        string WithOptions(Guid field, JsonObject map) => V3(s.AccusedLayout(), optionTranslations: new Dictionary<Guid, JsonObject> { [field] = map });

        async Task<JsonElement> RefusedAsync(string layout, string reason)
        {
            var refused = await h.SaveDraftRawAsync(s.AccusedFormId, layout, revision);
            return AssertProblem(refused, HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID", reason);
        }

        // Bidirectional controls and every other format character (category Cf) are refused with the code point; so are C0 controls.
        foreach (var codePoint in new[] { 0x202E, 0x200F, 0x200E, 0x061C, 0x2066, 0x2069, 0x202A, 0x00AD, 0xFEFF, 0x2060, 0x0007 })
        {
            var problem = await RefusedAsync(WithGivenLabel("ar", "ا" + char.ConvertFromUtf32(codePoint) + "ب"), "TRANSLATION_FORMAT_CHARACTER");
            Assert.Equal(JsonValueKind.Number, ReasonParameter(problem, "codePoint").ValueKind);
            Assert.Equal(codePoint, ReasonParameter(problem, "codePoint").GetInt32());
            Assert.Equal(JsonValueKind.String, ReasonParameter(problem, "property").ValueKind);
        }

        await RefusedAsync(WithGivenLabel("fr", "<b>Prénom</b>"), "TRANSLATION_MARKUP");
        var sameAsSource = await RefusedAsync(WithGivenLabel("en", "First name"), "TRANSLATION_SAME_AS_SOURCE");
        Assert.Equal("en", ReasonParameter(sameAsSource, "languageCode").GetString());
        await RefusedAsync(WithGivenLabel("xx", "Unknown"), "TRANSLATION_LANGUAGE_UNSUPPORTED");
        await RefusedAsync(WithGivenLabel("fr-CA", "Prénom"), "TRANSLATION_LANGUAGE_UNSUPPORTED"); // the ten languages exactly, no regional tags
        await RefusedAsync(WithGivenLabel("FR", "Prénom"), "TRANSLATION_LANGUAGE_UNSUPPORTED");
        await RefusedAsync(WithGivenLabel("fr", string.Empty), "TRANSLATION_EMPTY");
        var tooLong = await RefusedAsync(WithGivenLabel("fr", new string('x', 201)), "TRANSLATION_TOO_LONG");
        Assert.Equal(200, ReasonParameter(tooLong, "maxLength").GetInt32());
        await RefusedAsync(V3(s.AccusedLayout(), elements: new Dictionary<Guid, JsonObject> { [given] = new JsonObject { ["fr"] = new JsonObject { ["label"] = Text("Prénom", "ABC") } } }), "TRANSLATION_SOURCE_DIGEST_INVALID");
        await RefusedAsync(V3(s.AccusedLayout(), elements: new Dictionary<Guid, JsonObject> { [given] = Labels(("fr", "Prénom")) }, alter: root => root["layoutSchemaVersion"] = 2), "TRANSLATIONS_REQUIRE_SCHEMA_3");

        // Option translations name options of that dropdown only, and only on a dropdown.
        var unknown = await RefusedAsync(WithOptions(s.AccusedFields["case_status"], OptionMap((Guid.CreateVersion7(), "fr", "Inconnu"))), "OPTION_TRANSLATION_UNKNOWN_OPTION");
        Assert.Equal("case_status", ReasonParameter(unknown, "fieldKey").GetString());
        await RefusedAsync(WithOptions(s.AccusedFields["case_status"], OptionMap((otherOption, "fr", "Domicile"))), "OPTION_TRANSLATION_UNKNOWN_OPTION"); // another form's option
        await RefusedAsync(WithOptions(given, OptionMap((status["open"], "fr", "Ouvert"))), "OPTION_TRANSLATIONS_NOT_DROPDOWN");
        await RefusedAsync(WithOptions(s.AccusedFields["case_status"], OptionMap((status["open"], "fr", "Ouv‮ert"))), "TRANSLATION_FORMAT_CHARACTER");

        // Nothing was stored by any refusal.
        Assert.Equal(revision, await s.CurrentDraftRevisionAsync(s.AccusedFormId));
        Assert.Equal("0", h.Business($"SELECT count(*) FROM form_drafts WHERE form_definition_id = '{s.AccusedFormId:D}' AND layout_json ? 'sourceLanguage' AND (layout_json::text LIKE '%Inconnu%' OR layout_json::text LIKE '%Unknown%');"));

        // ZWNJ (U+200C) and ZWJ (U+200D), which Arabic and Devanagari need, are accepted and kept.
        var accepted = await h.SaveDraftRawAsync(s.AccusedFormId, V3(s.AccusedLayout(), elements: new Dictionary<Guid, JsonObject> { [given] = Labels(("ar", ArabicWithZwnj), ("hi", HindiWithZwj)) }), revision);
        Assert.True(accepted.IsSuccess, accepted.Body);
        var draft = accepted.Root.GetProperty("layoutJson").GetString()!;
        Assert.Equal((ArabicWithZwnj, HindiWithZwj), (LabelText(draft, given, "ar"), LabelText(draft, given, "hi")));
    }

    [Fact]
    public async Task ARestoredVersionRepublishesByteForByteInEveryLanguageWithTheSameRegisteredDigest()
    {
        var (s, h, status) = await WorkspaceAsync("c14-restore");
        var caseStatus = s.AccusedFields["case_status"];

        var first = await h.SaveAndPublishAsync(s.AccusedFormId, Translated(s, status), "translations A");
        var firstLayout = first.GetProperty("layoutJson").GetString()!;
        var firstNumber = first.GetProperty("versionNumber").GetInt32();
        var firstStored = h.StoredLayout(first.GetProperty("formVersionId").GetGuid());
        var second = await h.SaveAndPublishAsync(s.AccusedFormId, V3(s.AccusedLayout(),
            elements: new Dictionary<Guid, JsonObject> { [s.AccusedFields["given_name"]] = Labels(("de", "Vorname")) },
            optionTranslations: new Dictionary<Guid, JsonObject> { [caseStatus] = OptionMap((status["open"], "de", "Offen")) }), "translations B");
        Assert.NotEqual(h.AuthorityDigest(s.AccusedFormId, firstNumber), h.AuthorityDigest(s.AccusedFormId, second.GetProperty("versionNumber").GetInt32()));

        // Restore rebuilds the draft's optionTranslations from the version's snapshot entries (one source per text in a draft).
        var restored = await h.RestoreToDraftAsync(s.AccusedFormId, first.GetProperty("formVersionId").GetGuid());
        Assert.True(restored.IsSuccess, restored.Body);
        var draft = restored.Root.GetProperty("layoutJson").GetString()!;
        var expected = new JsonObject();
        foreach (var option in Element(firstLayout, caseStatus)["options"]!.AsArray().Where(o => o!["translations"] is not null))
        {
            expected[(string)option!["fieldOptionId"]!] = option["translations"]!.DeepClone();
        }

        Assert.True(JsonNode.DeepEquals(expected, Element(draft, caseStatus)["optionTranslations"]), "restored option translations: " + Element(draft, caseStatus).ToJsonString());
        Assert.All(Element(draft, caseStatus)["options"]?.AsArray() ?? new JsonArray(), o => Assert.Null(o!["translations"]));
        Assert.Equal("Prénom", LabelText(draft, s.AccusedFields["given_name"], "fr"));

        // Publishing the restored draft reproduces the first version byte for byte, in every language, with the same Authority digest.
        var third = await s.PublishAsync(s.AccusedFormId, "restore translations A");
        Assert.Equal(firstLayout, third.GetProperty("layoutJson").GetString());
        Assert.Equal(first.GetProperty("formVersionId").GetGuid(), third.GetProperty("restoredFromFormVersionId").GetGuid());
        var thirdNumber = third.GetProperty("versionNumber").GetInt32();
        Assert.Equal(h.AuthorityDigest(s.AccusedFormId, firstNumber), h.AuthorityDigest(s.AccusedFormId, thirdNumber));
        Assert.Equal(Sha256Hex(firstLayout), h.AuthorityDigest(s.AccusedFormId, thirdNumber));
        Assert.Equal(firstStored, h.StoredLayout(first.GetProperty("formVersionId").GetGuid())); // the restored-from version itself is untouched
        Assert.True(third.GetProperty("authorityRegistered").GetBoolean(), third.GetRawText());
    }

    [Fact]
    public async Task AFormWithASpanishSourceRefusesTranslationsIntoSpanishAndAcceptsEnglishAndFrench()
    {
        var s = new StageBScenario(fixture, "c14-source-es");
        await s.BootstrapAsync();
        var h = new C14LocalizationHarness(s);
        var created = await fixture.Api.PostAsync("/api/v1/form-definitions/designer", s.Token(s.Designer), new { formDefinitionName = "Admisión " + s.Name, formDefinitionDescription = "sintético", formUserUserIds = new[] { s.Clerk.AuthorityUserId }, formUserTeamIds = Array.Empty<Guid>(), sourceLanguage = "es" });
        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        Assert.Equal("es", created.Root.GetProperty("summary").GetProperty("formNameSourceLanguage").GetString());
        var form = created.Root.GetProperty("summary").GetProperty("formDefinitionId").GetGuid();
        Assert.Equal("es|1", h.Business($"SELECT name_source_language_code || '|' || name_translations_revision FROM form_definitions WHERE form_definition_id = '{form:D}';"));
        var initialDraft = (await s.GetFormAsync(form)).GetProperty("draft").GetProperty("layoutJson").GetString()!;
        Assert.Equal("es", (string)JsonNode.Parse(initialDraft)!["sourceLanguage"]!);

        var name = await s.AddFieldAsync(form, "given_name", "Nombre", "String");
        var source = StageBScenario.Layout("Admisión", StageBScenario.Section("main", "Principal", StageBScenario.Field(name, "text", "Nombre", 4)));
        var spanish = await h.SaveDraftRawAsync(form, V3(source, sourceLanguage: "es", elements: new Dictionary<Guid, JsonObject> { [name] = Labels(("es", "Nombre de pila")) }));
        Assert.Equal("es", ReasonParameter(AssertProblem(spanish, HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID", "TRANSLATION_SAME_AS_SOURCE"), "languageCode").GetString());
        AssertProblem(await h.SaveDraftRawAsync(form, V3(source, sourceLanguage: "es-MX")), HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID", "SOURCE_LANGUAGE_UNSUPPORTED");

        var published = await h.SaveAndPublishAsync(form, V3(source, sourceLanguage: "es", titleTranslations: RootTitles(("en", "Intake")), elements: new Dictionary<Guid, JsonObject> { [name] = Labels(("en", "Given name"), ("fr", "Prénom")) }), "es v1");
        var layout = published.GetProperty("layoutJson").GetString()!;
        Assert.Equal("es", (string)JsonNode.Parse(layout)!["sourceLanguage"]!);
        Assert.Equal("Nombre", (string)Element(layout, name)["label"]!);
        Assert.Equal(["en", "fr"], TranslationLanguages(layout).Order(StringComparer.Ordinal));

        // An unsupported source language is refused at creation too.
        var refused = await fixture.Api.PostAsync("/api/v1/form-definitions/designer", s.Token(s.Designer), new { formDefinitionName = "X " + s.Name, formDefinitionDescription = string.Empty, formUserUserIds = Array.Empty<Guid>(), formUserTeamIds = Array.Empty<Guid>(), sourceLanguage = "xx" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        AssertNoExceptionText(refused.Body);
    }
}
