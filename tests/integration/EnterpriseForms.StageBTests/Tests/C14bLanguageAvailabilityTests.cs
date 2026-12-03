using System.Net;
using System.Text.Json.Nodes;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.10, M9, OD-C14b-6; AC-C14b-17): organization language availability for form languages. A disabled
/// language disappears from new pickers; existing translations in it are retained unchanged, never block a draft save or a publication and are
/// never dropped by publishing; adding or editing a translation in it, and setting a source language to it, are refused server-side
/// (<c>LANGUAGE_DISABLED_BY_ORGANIZATION</c>); a form whose source language is already disabled keeps it and can still be published; English
/// cannot be disabled and the organization's default language cannot be disabled; re-enabling restores everything. Release-testing only
/// (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bLanguageAvailabilityTests(StageBFixture fixture)
{
    private const string Disabled = "LANGUAGE_DISABLED_BY_ORGANIZATION";

    [Fact]
    public async Task ADisabledFormLanguageKeepsExistingTranslationsButRefusesNewOnesAndNewSourceLanguagesUntilReEnabled()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-language", workspace: true);
        var s = c.S;
        var h = new C14LocalizationHarness(s);
        var given = s.AccusedFields["given_name"];
        var family = s.AccusedFields["family_name"];
        string Layout(JsonObject givenLabels, JsonObject? familyLabels = null, string source = "en")
        {
            var elements = new Dictionary<Guid, JsonObject> { [given] = givenLabels };
            if (familyLabels is not null)
            {
                elements[family] = familyLabels;
            }

            return C14LocalizationHarness.V3(s.AccusedLayout(), sourceLanguage: source, elements: elements);
        }

        // Before: German translations of the layout and of the form name; a second form whose source language is German.
        await h.SaveAndPublishAsync(s.AccusedFormId, Layout(C14LocalizationHarness.Labels(("fr", "Prénom"), ("de", "Vorname"))), "German labels");
        await h.SetNameTranslationsAsync(s.AccusedFormId, "en", ("fr", "Accusé", null), ("de", "Beschuldigter", null));
        var german = await c.OptionFormAsync("Deutsch", ["titel"], []);
        await h.SaveAndPublishAsync(german.FormId, C14LocalizationHarness.V3(StageBScenario.Layout("Deutsch", StageBScenario.Section("main", "Main", StageBScenario.Field(german.Fields["titel"], "text", "Titel", 4))), sourceLanguage: "de"), "German source");

        await c.SetPoliciesAsync("LANGUAGE", (c.LanguageId("de"), false));

        // OD-C14b-6: the language disappears from new selections (pickers); English is always offered.
        var languages = await c.LookupKeysAsync(s.Clerk, "catalog/languages");
        Assert.DoesNotContain("de", languages);
        Assert.Contains("en", languages);

        // Retained translations never block a draft save or a publication and are never dropped by publishing.
        var retained = Layout(C14LocalizationHarness.Labels(("fr", "Prénom (modifié)"), ("de", "Vorname")));
        var published = await h.SaveAndPublishAsync(s.AccusedFormId, retained, "edit French, keep German");
        Assert.Contains("de", C14LocalizationHarness.TranslationLanguages(h.StoredLayout(published.GetProperty("formVersionId").GetGuid())));

        // Adding a translation in the disabled language, or editing an existing one, is refused server-side.
        C14LocalizationHarness.AssertProblem(await h.SaveDraftRawAsync(s.AccusedFormId, Layout(C14LocalizationHarness.Labels(("fr", "Prénom (modifié)"), ("de", "Vorname")), C14LocalizationHarness.Labels(("de", "Nachname")))), HttpStatusCode.UnprocessableEntity, Disabled, null);
        C14LocalizationHarness.AssertProblem(await h.SaveDraftRawAsync(s.AccusedFormId, Layout(C14LocalizationHarness.Labels(("fr", "Prénom (modifié)"), ("de", "Vorname geändert")))), HttpStatusCode.UnprocessableEntity, Disabled, null);
        var names = await h.GetNameTranslationsAsync(s.AccusedFormId, s.Designer);
        Assert.True(names.IsSuccess, names.Body);
        var keepGerman = await h.PutNameTranslationsAsync(s.AccusedFormId, s.Designer, C14LocalizationHarness.NameETag(names), "en", ("fr", "Accusé (modifié)", null), ("de", "Beschuldigter", null));
        Assert.True(keepGerman.IsSuccess, keepGerman.Body);
        var editGerman = await h.PutNameTranslationsAsync(s.AccusedFormId, s.Designer, C14LocalizationHarness.NameETag(keepGerman), "en", ("fr", "Accusé (modifié)", null), ("de", "Angeklagter", null));
        Assert.Equal(Disabled, editGerman.ErrorCode);

        // A source language cannot be SET to the disabled language (layout or form name) ... (the layout carries no German translation: a
        // translation in the layout's own source language is a structural error, TRANSLATION_SAME_AS_SOURCE, checked before availability)
        Assert.Equal(Disabled, (await h.SaveDraftRawAsync(s.AccusedFormId, Layout(C14LocalizationHarness.Labels(("fr", "Prénom (modifié)")), source: "de"))).ErrorCode);
        var current = await h.GetNameTranslationsAsync(s.AccusedFormId, s.Designer);
        Assert.Equal(Disabled, (await h.PutNameTranslationsAsync(s.AccusedFormId, s.Designer, C14LocalizationHarness.NameETag(current), "de", ("en", "Accused", null))).ErrorCode);
        // ... but a form whose source language is already German keeps it and can still be published.
        await h.SaveAndPublishAsync(german.FormId, C14LocalizationHarness.V3(StageBScenario.Layout("Deutsch 2", StageBScenario.Section("main", "Main", StageBScenario.Field(german.Fields["titel"], "text", "Titel", 4))), sourceLanguage: "de"), "German source kept");

        // A personal explicit display language in the disabled language is refused too.
        C14LocalizationHarness.AssertProblem(await c.PutPreferencesAsync(s.Clerk, C14bCatalogue.Prefs(language: "Explicit", languageCode: "de")), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED", "PREFERENCE_VALUE_DISABLED");

        // Re-enabling restores normal use.
        await c.SetPoliciesAsync("LANGUAGE", (c.LanguageId("de"), true));
        Assert.Contains("de", await c.LookupKeysAsync(s.Clerk, "catalog/languages"));
        var added = await h.SaveDraftRawAsync(s.AccusedFormId, Layout(C14LocalizationHarness.Labels(("fr", "Prénom (modifié)"), ("de", "Vorname")), C14LocalizationHarness.Labels(("de", "Nachname"))));
        Assert.True(added.IsSuccess, added.Body);
    }

    [Fact]
    public async Task TheOrganizationDefaultLanguageAndEnglishCannotBeDisabled()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-language-default");
        Assert.True((await c.PutSettingsAsync(c.S.Designer, language: "fr")).IsSuccess);
        var heads = c.HeadRevisions();
        C14bCatalogue.AssertRefused(await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("fr"), false)], heads["LANGUAGE"]), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_DEFAULT_DISABLED");
        C14bCatalogue.AssertRefused(await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("en"), false)], heads["LANGUAGE"]), HttpStatusCode.UnprocessableEntity, "FALLBACK_LANGUAGE_REQUIRED");
        // A Designer without OrganizationOwner (manage_organization_localization) cannot change language availability.
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutPoliciesAsync(c.S.DesignerOnly, "LANGUAGE", [(c.LanguageId("it"), false)], heads["LANGUAGE"])).Status);
        Assert.Equal(heads, c.HeadRevisions());
        Assert.True((await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("it"), false)], heads["LANGUAGE"])).IsSuccess);
    }
}
