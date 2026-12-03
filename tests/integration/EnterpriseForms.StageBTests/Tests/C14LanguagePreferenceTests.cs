using System.Net;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.6, §11 "language preference persistence; active-organization re-resolution (two organizations)";
/// AC-C14-25, CLAUDE.md §4E/§4F): one person who is a member of two organizations, through the existing preferences API
/// (<c>/api/v1/me/preferences</c>) and organization settings (<c>/api/v1/organization/settings</c>). The language preference is persisted
/// per organization with its own revision; in OrganizationDefault mode each organization resolves to its own default language; an
/// organization changing its default never overwrites an Explicit choice; a change in one organization never touches the other; every one of
/// the ten form languages is a valid preference while regional tags are refused. The client side (cross-tab propagation, no stale formatting
/// after switching, rendered interface language) is covered by Playwright (Tests/C14_STAGE_B_COVERAGE.md). Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14LanguagePreferenceTests(StageBFixture fixture)
{
    private static object Settings(string language) =>
        new { defaultCountryCode = "CA", defaultIanaTimeZoneId = "America/Winnipeg", defaultLanguageCode = language, defaultDateFormatPresetKey = "dmy-24h", defaultNumberFormatPresetKey = "fr-ca" };

    private static object Prefs(string language, string? languageCode) =>
        new { timeZonePreferenceMode = "OrganizationDefault", ianaTimeZoneId = (string?)null, dateFormatPreferenceMode = "OrganizationDefault", dateFormatPresetKey = (string?)null, numberFormatPreferenceMode = "OrganizationDefault", numberFormatPresetKey = (string?)null, languagePreferenceMode = language, languageCode };

    private async Task<JsonElement> SettingsAsync(string token, string language)
    {
        var current = await fixture.Api.GetAsync("/api/v1/organization/settings", token);
        Assert.True(current.IsSuccess, current.Body);
        // Phase C14b: If-Match is the served ETag (the ORGANIZATION_DEFAULTS catalogue head revision), not the settings revision.
        var saved = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/settings", token, Settings(language), Guid.NewGuid().ToString("N"), await C14bCatalogue.SettingsETagAsync(token));
        Assert.True(saved.IsSuccess, saved.Body);
        return saved.Root.Clone();
    }

    private async Task<JsonElement> PreferencesAsync(string token)
    {
        var read = await fixture.Api.GetAsync("/api/v1/me/preferences", token);
        Assert.True(read.IsSuccess, read.Body);
        return read.Root.Clone();
    }

    private Task<HttpResult> PutAsync(string token, object body, long revision) =>
        fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", token, body, Guid.NewGuid().ToString("N"), "\"" + revision.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"");

    private static (string Mode, string? Code, long Revision, string OrganizationLanguage) Language(JsonElement preferences) =>
        (preferences.GetProperty("languagePreferenceMode").GetString()!, preferences.GetProperty("languageCode").GetString(), preferences.GetProperty("preferenceRevision").GetInt64(),
            preferences.GetProperty("organizationDefaults").GetProperty("defaultLanguageCode").GetString()!);

    [Fact]
    public async Task OnePersonInTwoOrganizationsResolvesEachOrganizationsLanguageAndAnExplicitChoiceIsNeverOverwritten()
    {
        var a = new StageBScenario(fixture, "c14-language-a");
        await a.BootstrapAsync();
        var b = new StageBScenario(fixture, "c14-language-b");
        var person = a.Clerk;

        // Organization B: its own owner, and the same person (same issuer and subject) as a member.
        var bootstrap = await fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/organizations", new
        {
            organization_id = b.OrganizationId,
            organization_display_name = "Stage B " + b.Name,
            identities = new object[]
            {
                new { authority_user_id = b.Designer.AuthorityUserId, issuer_uri = TestIdentity.Issuer, subject_identifier = b.Designer.Subject, organization_roles = new[] { "organization_owner", "designer" } },
                new { authority_user_id = person.AuthorityUserId, issuer_uri = TestIdentity.Issuer, subject_identifier = person.Subject, organization_roles = Array.Empty<string>() },
            },
        });
        Assert.True(bootstrap.IsSuccess, "bootstrap of the second organization failed: " + bootstrap.Body);
        await b.WaitGateReadyAsync();
        var inA = a.Token(person);
        var inB = StageBScenario.TokenFor(person, b.OrganizationId);
        foreach (var token in new[] { b.Token(b.Designer), inB })
        {
            var me = await fixture.Api.GetAsync("/api/v1/users/me", token);
            Assert.True(me.IsSuccess, me.Body);
        }

        // Each organization has its own default language; the person resolves to it in OrganizationDefault mode (no preference row yet).
        await SettingsAsync(a.Token(a.Designer), "fr");
        await SettingsAsync(b.Token(b.Designer), "de");
        Assert.Equal(("OrganizationDefault", (string?)null, 0L, "fr"), Language(await PreferencesAsync(inA)));
        Assert.Equal(("OrganizationDefault", (string?)null, 0L, "de"), Language(await PreferencesAsync(inB)));

        // An Explicit choice in A (any of the ten form languages) is persisted with A's revision only.
        var explicitA = await PutAsync(inA, Prefs("Explicit", "ar"), 0);
        Assert.True(explicitA.IsSuccess, explicitA.Body);
        Assert.Equal(("Explicit", "ar", 1L, "fr"), Language(explicitA.Root));
        Assert.Equal(("OrganizationDefault", (string?)null, 0L, "de"), Language(await PreferencesAsync(inB)));

        // A's owner changes the default language: the explicit choice stays; A's new default is reported; B is untouched.
        await SettingsAsync(a.Token(a.Designer), "es");
        Assert.Equal(("Explicit", "ar", 1L, "es"), Language(await PreferencesAsync(inA)));
        Assert.Equal(("OrganizationDefault", (string?)null, 0L, "de"), Language(await PreferencesAsync(inB)));

        // In B the same person chooses the browser; A keeps its explicit choice. B's default change re-resolves B only.
        var browserB = await PutAsync(inB, Prefs("BrowserDefault", null), 0);
        Assert.True(browserB.IsSuccess, browserB.Body);
        Assert.Equal(("BrowserDefault", (string?)null, 1L, "de"), Language(browserB.Root));
        await SettingsAsync(b.Token(b.Designer), "it");
        Assert.Equal(("BrowserDefault", (string?)null, 1L, "it"), Language(await PreferencesAsync(inB)));
        Assert.Equal(("Explicit", "ar", 1L, "es"), Language(await PreferencesAsync(inA)));

        // Back to OrganizationDefault in A: the explicit code is cleared and A's current default applies.
        var backA = await PutAsync(inA, Prefs("OrganizationDefault", null), 1);
        Assert.True(backA.IsSuccess, backA.Body);
        Assert.Equal(("OrganizationDefault", (string?)null, 2L, "es"), Language(backA.Root));

        // Stale revisions, regional tags, unknown codes and a missing explicit value are refused; nothing changes.
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await PutAsync(inA, Prefs("Explicit", "fr"), 1)).Status);
        foreach (var code in new[] { "fr-CA", "zh", "ZH-HANS", "tlh" })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(inA, Prefs("Explicit", code), 2)).Status);
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(inA, Prefs("Explicit", null), 2)).Status);
        Assert.Equal(("OrganizationDefault", (string?)null, 2L, "es"), Language(await PreferencesAsync(inA)));

        // Every one of the ten form languages is a valid explicit preference (interface rendering falls back to English beyond en/fr).
        var revision = 2L;
        foreach (var code in C14LocalizationHarness.FormLanguages)
        {
            var saved = await PutAsync(inA, Prefs("Explicit", code), revision);
            Assert.True(saved.IsSuccess, code + ": " + saved.Body);
            revision = saved.Root.GetProperty("preferenceRevision").GetInt64();
            Assert.Equal(code, saved.Root.GetProperty("languageCode").GetString());
        }

        // One row per organization, each with its own revision; the language catalog lists the ten languages with native names.
        Assert.Equal($"{a.OrganizationId:D}:Explicit:ru:{revision}|{b.OrganizationId:D}:BrowserDefault::1", fixture.Stack.AttackerSqlStdin(
            $"SELECT string_agg(tenant_id || ':' || language_preference_mode || ':' || coalesce(language_code, '') || ':' || preference_revision, '|' ORDER BY tenant_id = '{b.OrganizationId:D}') FROM user_preferences WHERE user_id = '{person.AuthorityUserId:D}';").Trim());
        var languages = await fixture.Api.GetAsync("/api/v1/catalog/languages", inB);
        Assert.True(languages.IsSuccess, languages.Body);
        var codes = languages.Root.GetProperty("languages").EnumerateArray().Select(l => l.GetProperty("languageCode").GetString()).ToList();
        Assert.Equal(C14LocalizationHarness.FormLanguages.Order(StringComparer.Ordinal), codes.Order(StringComparer.Ordinal));
        Assert.Equal(10, languages.Root.GetProperty("languages").EnumerateArray().Select(l => l.GetProperty("nativeLanguageName").GetString()).Distinct().Count());
    }
}
