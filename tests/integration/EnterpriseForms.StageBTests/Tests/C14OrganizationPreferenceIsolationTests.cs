using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.6; AC-C14-25 server side, complementing <see cref="C14LanguagePreferenceTests"/>): one person in two
/// organizations whose defaults differ in every regional setting, in OrganizationDefault mode. Interleaved reads of
/// <c>/api/v1/me/preferences</c> always resolve the active organization's own language, time zone, date and number presets (no stale or
/// cross-organization value), each response is <c>Cache-Control: no-store</c> (no intermediary or browser cache may serve one organization's
/// preferences in another) and carries that organization's own revision as its ETag; a revision obtained in one organization is never
/// accepted as the precondition of a write in the other (412), so a client's cached state of one organization cannot overwrite the other's.
/// Release-testing only (C-131): the orchestrator runs this class.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14OrganizationPreferenceIsolationTests(StageBFixture fixture) : IDisposable
{
    private readonly HttpClient http = new() { BaseAddress = new Uri(StageBFixture.ApiBaseAddress), Timeout = TimeSpan.FromMinutes(1) };

    public void Dispose() => http.Dispose();

    private sealed record Read(string Language, string TimeZone, string DatePreset, string NumberPreset, string Mode, string? Code, long Revision, string? CacheControl, string? ETag);

    private async Task<Read> PreferencesAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me/preferences");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var root = JsonDocument.Parse(body).RootElement;
        var defaults = root.GetProperty("organizationDefaults");
        return new Read(defaults.GetProperty("defaultLanguageCode").GetString()!, defaults.GetProperty("defaultIanaTimeZoneId").GetString()!, defaults.GetProperty("defaultDateFormatPresetKey").GetString()!,
            defaults.GetProperty("defaultNumberFormatPresetKey").GetString()!, root.GetProperty("languagePreferenceMode").GetString()!, root.GetProperty("languageCode").GetString(),
            root.GetProperty("preferenceRevision").GetInt64(), response.Headers.CacheControl?.ToString(), response.Headers.ETag?.ToString());
    }

    private async Task SettingsAsync(string token, string country, string timeZone, string language, string date, string number)
    {
        var current = await fixture.Api.GetAsync("/api/v1/organization/settings", token);
        Assert.True(current.IsSuccess, current.Body);
        var revision = current.Root.GetProperty("organizationSettingRevision").GetInt64().ToString(CultureInfo.InvariantCulture);
        var saved = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/settings", token,
            new { defaultCountryCode = country, defaultIanaTimeZoneId = timeZone, defaultLanguageCode = language, defaultDateFormatPresetKey = date, defaultNumberFormatPresetKey = number },
            Guid.NewGuid().ToString("N"), "\"" + revision + "\"");
        Assert.True(saved.IsSuccess, saved.Body);
    }

    private static object Explicit(string language) =>
        new { timeZonePreferenceMode = "OrganizationDefault", ianaTimeZoneId = (string?)null, dateFormatPreferenceMode = "OrganizationDefault", dateFormatPresetKey = (string?)null, numberFormatPreferenceMode = "OrganizationDefault", numberFormatPresetKey = (string?)null, languagePreferenceMode = "Explicit", languageCode = language };

    [Fact]
    public async Task EachOrganizationResolvesOnlyItsOwnDefaultsUncachedAndAnotherOrganizationsRevisionIsNeverAccepted()
    {
        var a = new StageBScenario(fixture, "c14-isolation-a");
        await a.BootstrapAsync();
        var b = new StageBScenario(fixture, "c14-isolation-b");
        var person = a.Clerk;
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

        // Every regional default differs between the two organizations.
        await SettingsAsync(a.Token(a.Designer), "CA", "America/Winnipeg", "fr", "dmy-24h", "fr-ca");
        await SettingsAsync(b.Token(b.Designer), "CA", "America/Vancouver", "de", "iso-12h", "en-ca");
        var expectedA = ("fr", "America/Winnipeg", "dmy-24h", "fr-ca");
        var expectedB = ("de", "America/Vancouver", "iso-12h", "en-ca");

        // Interleaved reads (as a person switching organizations would cause): each read is the active organization's, never cached.
        foreach (var (token, expected) in new[] { (inA, expectedA), (inB, expectedB), (inA, expectedA), (inB, expectedB), (inB, expectedB), (inA, expectedA) })
        {
            var read = await PreferencesAsync(token);
            Assert.Equal(expected, (read.Language, read.TimeZone, read.DatePreset, read.NumberPreset));
            Assert.Equal(("OrganizationDefault", (string?)null, 0L), (read.Mode, read.Code, read.Revision));
            Assert.Equal("no-store", read.CacheControl);
            Assert.Equal("\"0\"", read.ETag);
        }

        // An explicit choice in A advances A's revision only; B's state is untouched and still resolves to B's default.
        var chosen = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", inA, Explicit("ar"), Guid.NewGuid().ToString("N"), "\"0\"");
        Assert.True(chosen.IsSuccess, chosen.Body);
        var afterA = await PreferencesAsync(inA);
        Assert.Equal(("Explicit", "ar", 1L, "\"1\""), (afterA.Mode, afterA.Code, afterA.Revision, afterA.ETag));
        var stillB = await PreferencesAsync(inB);
        Assert.Equal(("OrganizationDefault", (string?)null, 0L, "\"0\"", "de"), (stillB.Mode, stillB.Code, stillB.Revision, stillB.ETag, stillB.Language));

        // A's ETag ("1") presented in B, where the revision is 0, is stale: 412, and B is unchanged.
        var crossed = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", inB, Explicit("ru"), Guid.NewGuid().ToString("N"), afterA.ETag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, crossed.Status);
        var unchangedB = await PreferencesAsync(inB);
        Assert.Equal(("OrganizationDefault", (string?)null, 0L, "de"), (unchangedB.Mode, unchangedB.Code, unchangedB.Revision, unchangedB.Language));

        // B's owner changing B's default re-resolves B only; A keeps its explicit choice and its own default.
        await SettingsAsync(b.Token(b.Designer), "CA", "America/Halifax", "it", "dmy-text-24h", "fr-ca");
        var rereadB = await PreferencesAsync(inB);
        Assert.Equal(("it", "America/Halifax", "dmy-text-24h", "fr-ca"), (rereadB.Language, rereadB.TimeZone, rereadB.DatePreset, rereadB.NumberPreset));
        var rereadA = await PreferencesAsync(inA);
        Assert.Equal(("Explicit", "ar", expectedA), (rereadA.Mode, rereadA.Code, (rereadA.Language, rereadA.TimeZone, rereadA.DatePreset, rereadA.NumberPreset)));
    }
}
