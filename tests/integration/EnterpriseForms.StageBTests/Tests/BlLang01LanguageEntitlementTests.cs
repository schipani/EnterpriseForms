using System.Net;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// BL-LANG-01 (C-245) focused Stage B on the real stack (business API, independent Authority, both PostgreSQL databases): the platform
/// operator permits languages for an organization, the organization manager enables them, and the pickers, writes and preferences follow.
/// An organization without an entitlement row is unchanged. Stored translations survive withdrawal and re-enabling. Development/Test only.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class BlLang01LanguageEntitlementTests(StageBFixture fixture)
{
    private static readonly string[] Ten = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

    private static string Route(Guid organization) => $"/internal/v1/platform/organizations/{organization:D}/language-entitlement";

    private static async Task<HttpResult> SetAsync(StageBFixture fixture, Guid organization, long expected, params string[] permitted) =>
        await fixture.Authority.PlatformAsync(HttpMethod.Put, Route(organization), await PlatformConsoleHarness.OperatorAssertionAsync(fixture),
            new { permitted_language_codes = permitted, expected_entitlement_revision = expected, justification = "Stage B BL-LANG-01 entitlement test" });

    private static string[] Codes(HttpResult r, string property) => r.Root.GetProperty(property).EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static Dictionary<string, string> PolicyStatuses(HttpResult r) =>
        r.Root.GetProperty("policies").EnumerateArray().ToDictionary(p => p.GetProperty("optionKey").GetString()!, p => p.GetProperty("availabilityStatus").GetString()!, StringComparer.Ordinal);

    [Fact]
    public async Task PermittingNeverEnablesTheOrganizationEnablesSubsetsAndTheDefaultAndFallbackStayProtected()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "bl-lang-01-entitlement");
        var org = c.S.OrganizationId;

        // 10: an existing organization (no row) is unrestricted and unchanged.
        Assert.Equal(Ten.OrderBy(x => x, StringComparer.Ordinal), (await c.LookupKeysAsync(c.S.Clerk, "catalog/languages")).OrderBy(x => x, StringComparer.Ordinal));
        var view = await fixture.Authority.PlatformAsync(HttpMethod.Get, Route(org), await PlatformConsoleHarness.OperatorAssertionAsync(fixture), null);
        Assert.True(view.IsSuccess, view.Body);
        Assert.False(view.Root.GetProperty("is_restricted").GetBoolean());

        // 1, 2: the platform permits English, French, Spanish and Italian only (withdrawal never creates awaiting languages).
        var set = await SetAsync(fixture, org, 0, "en", "fr", "es", "it");
        Assert.True(set.IsSuccess, set.Body);
        Assert.Equal(["en", "fr", "es", "it"], Codes(set, "permitted_language_codes"));
        Assert.Empty(Codes(set, "awaiting_enablement_language_codes"));
        Assert.Equal(1, set.Root.GetProperty("entitlement_revision").GetInt64());
        Assert.Equal(["en", "es", "fr", "it"], (await c.LookupKeysAsync(c.S.Clerk, "catalog/languages")).OrderBy(x => x, StringComparer.Ordinal));

        // 3: the organization enables a subset (disables Spanish and Italian); users see English and French only.
        var heads = c.HeadRevisions();
        var disabled = await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("es"), false), (c.LanguageId("it"), false)], heads["LANGUAGE"]);
        Assert.True(disabled.IsSuccess, disabled.Body);
        Assert.Equal(["en", "fr"], (await c.LookupKeysAsync(c.S.Clerk, "catalog/languages")).OrderBy(x => x, StringComparer.Ordinal));
        C14LocalizationHarness.AssertProblem(await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(language: "Explicit", languageCode: "es")), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED", "PREFERENCE_VALUE_DISABLED");

        // 5: an unpermitted language can never be enabled by the organization, through the API.
        var policies = await c.GetPoliciesAsync(c.S.Designer, "LANGUAGE");
        Assert.True(policies.IsSuccess, policies.Body);
        var listed = PolicyStatuses(policies);
        Assert.Equal(["en", "es", "fr", "it"], listed.Keys.OrderBy(x => x, StringComparer.Ordinal));
        C14bCatalogue.AssertRefused(await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("ru"), true)], await c.PolicyRevisionAsync("LANGUAGE")), HttpStatusCode.UnprocessableEntity, "LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION");
        Assert.DoesNotContain("ru", await c.LookupKeysAsync(c.S.Clerk, "catalog/languages"));

        // 7: permitting an additional language does not enable it; it awaits the organization.
        var more = await SetAsync(fixture, org, 1, "en", "fr", "es", "it", "de");
        Assert.True(more.IsSuccess, more.Body);
        Assert.Equal(["de"], Codes(more, "awaiting_enablement_language_codes"));
        Assert.DoesNotContain("de", await c.LookupKeysAsync(c.S.Clerk, "catalog/languages"));
        Assert.Equal("AwaitingEnablement", PolicyStatuses(await c.GetPoliciesAsync(c.S.Designer, "LANGUAGE"))["de"]);
        C14LocalizationHarness.AssertProblem(await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(language: "Explicit", languageCode: "de")), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED", "PREFERENCE_VALUE_DISABLED");

        // 4: the organization enables the awaiting language (and the others again); all permitted languages are then selectable.
        var enable = await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("de"), true), (c.LanguageId("es"), true), (c.LanguageId("it"), true)], await c.PolicyRevisionAsync("LANGUAGE"));
        Assert.True(enable.IsSuccess, enable.Body);
        Assert.Equal(["de", "en", "es", "fr", "it"], (await c.LookupKeysAsync(c.S.Clerk, "catalog/languages")).OrderBy(x => x, StringComparer.Ordinal));
        Assert.True((await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(language: "Explicit", languageCode: "de"))).IsSuccess);

        // 8, 11 (the accepted language moved the entitlement to revision 3): withdrawing the default language, or English, is refused; nothing changes. A stale revision is a conflict.
        Assert.True((await c.PutSettingsAsync(c.S.Designer, language: "fr")).IsSuccess);
        var withdrawDefault = await SetAsync(fixture, org, 3, "en", "es");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, withdrawDefault.Status);
        Assert.Contains("LANGUAGE_ENTITLEMENT_DEFAULT_REQUIRED", withdrawDefault.Body, StringComparison.Ordinal);
        var withoutEnglish = await SetAsync(fixture, org, 3, "fr", "es");
        Assert.Contains("LANGUAGE_ENTITLEMENT_INVALID", withoutEnglish.Body, StringComparison.Ordinal);
        var stale = await SetAsync(fixture, org, 1, "en", "fr");
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Contains("LANGUAGE_ENTITLEMENT_REVISION_STALE", stale.Body, StringComparison.Ordinal);
        Assert.Equal(3, (await fixture.Authority.PlatformAsync(HttpMethod.Get, Route(org), await PlatformConsoleHarness.OperatorAssertionAsync(fixture), null)).Root.GetProperty("entitlement_revision").GetInt64());

        // The settings default language must be effective: a language awaiting enablement or not permitted cannot become the default.
        C14bCatalogue.AssertRefused(await c.PutSettingsAsync(c.S.Designer, language: "ru"), HttpStatusCode.UnprocessableEntity, "LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION");

        // 12: another organization's manager cannot enable languages here, and the platform route needs the operator credential.
        var other = await C14bCatalogue.NewAsync(fixture, "bl-lang-01-other");
        var cross = await c.AuthorityCatalogAsync("/language-entitlement/enable", new { organization_id = org, language_codes = new[] { "de" }, expected_entitlement_revision = 3 }, other.S.Designer);
        Assert.False(cross.IsSuccess, cross.Body);
        var noAssertion = await fixture.Authority.PlatformAsync(HttpMethod.Put, Route(org), null, new { permitted_language_codes = new[] { "en" }, expected_entitlement_revision = 3, justification = "no operator" });
        Assert.False(noAssertion.IsSuccess, noAssertion.Body);
        Assert.Equal(Ten.Length, (await other.LookupKeysAsync(other.S.Clerk, "catalog/languages")).Count);
    }

    [Fact]
    public async Task WithdrawingALanguagePreservesItsTranslationsAndRestoringItBringsThemBack()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "bl-lang-01-translations", workspace: true);
        var org = c.S.OrganizationId;
        var h = new C14LocalizationHarness(c.S);
        await h.SetNameTranslationsAsync(c.S.AccusedFormId, "en", ("it", "Imputato", null), ("fr", "Accusé", null));
        var before = await h.GetNameTranslationsAsync(c.S.AccusedFormId, c.S.Designer);
        Assert.Contains("Imputato", before.Body, StringComparison.Ordinal);

        Assert.True((await SetAsync(fixture, org, 0, "en", "fr")).IsSuccess);
        Assert.DoesNotContain("it", await c.LookupKeysAsync(c.S.Clerk, "catalog/languages"));
        var withdrawn = await h.GetNameTranslationsAsync(c.S.AccusedFormId, c.S.Designer);
        Assert.True(withdrawn.IsSuccess, withdrawn.Body);
        Assert.Contains("Imputato", withdrawn.Body, StringComparison.Ordinal); // retained, shown read-only; never deleted

        // Re-permitting awaits the organization; accepting it restores normal use of the preserved translation.
        Assert.True((await SetAsync(fixture, org, 1, "en", "fr", "it")).IsSuccess);
        Assert.DoesNotContain("it", await c.LookupKeysAsync(c.S.Clerk, "catalog/languages"));
        Assert.True((await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("it"), true)], await c.PolicyRevisionAsync("LANGUAGE"))).IsSuccess);
        Assert.Contains("it", await c.LookupKeysAsync(c.S.Clerk, "catalog/languages"));
        Assert.Contains("Imputato", (await h.GetNameTranslationsAsync(c.S.AccusedFormId, c.S.Designer)).Body, StringComparison.Ordinal);
    }
}
