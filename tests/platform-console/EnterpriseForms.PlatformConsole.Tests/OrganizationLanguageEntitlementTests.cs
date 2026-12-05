using System.Net;
using System.Text.Json;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace EnterpriseForms.PlatformConsole.Tests;

/// <summary>
/// BL-LANG-01 (C-245): the console reads and replaces one organization's permitted language set through the Authority's platform plane,
/// under the same session, CSRF and operator-assertion rules as every other organization operation; refusals keep the Authority's code.
/// </summary>
public sealed class OrganizationLanguageEntitlementTests
{
    private static readonly string[] EnglishOnly = ["en"];

    private static string Path(Guid organization) => $"/console-api/v1/organizations/{organization:D}/language-entitlement";

    private static object Set(string[] codes, long revision = 0, string justification = "The contract covers English and French only.") =>
        new { permittedLanguageCodes = codes, expectedEntitlementRevision = revision, justification };

    [Fact]
    public async Task AnOrganizationWithoutARowReadsAsUnrestrictedAndRequiresASession()
    {
        using var factory = new ConsoleFactory();
        using var browser = factory.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SendAsync(HttpMethod.Get, Path(FakeAuthority.Organization))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), Set(["en"]))).Status);

        await browser.SignInAsync(ConsoleFactory.Operators[0].Subject);
        var read = await browser.SendAsync(HttpMethod.Get, Path(FakeAuthority.Organization));
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.False(read.Body.GetProperty("isRestricted").GetBoolean());
        Assert.Equal(10, read.Body.GetProperty("permittedLanguageCodes").GetArrayLength());
        Assert.Equal(0, read.Body.GetProperty("awaitingEnablementLanguageCodes").GetArrayLength());
        Assert.Equal(0, read.Body.GetProperty("entitlementRevision").GetInt64());
    }

    [Fact]
    public async Task ReplacingThePermittedSetForwardsTheOperatorAssertionAndReportsNewlyPermittedLanguagesAsAwaiting()
    {
        using var factory = new ConsoleFactory();
        using var browser = factory.Browser();
        var operatorSubject = ConsoleFactory.Operators[0].Subject;
        await browser.SignInAsync(operatorSubject);

        var narrowed = await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), Set(["en", "fr"]));
        Assert.Equal(HttpStatusCode.OK, narrowed.Status);
        Assert.Equal(["en", "fr"], narrowed.Body.GetProperty("permittedLanguageCodes").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(1, narrowed.Body.GetProperty("entitlementRevision").GetInt64());
        Assert.True(narrowed.Body.GetProperty("isRestricted").GetBoolean());
        Assert.True(factory.Authority.LanguageEntitlementPuts.TryDequeue(out var sent));
        var wire = JsonDocument.Parse(sent!).RootElement;
        Assert.Equal(["en", "fr"], wire.GetProperty("permitted_language_codes").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal((0, "The contract covers English and French only."), (wire.GetProperty("expected_entitlement_revision").GetInt64(), wire.GetProperty("justification").GetString()));
        Assert.Contains(factory.Authority.Calls, c => c is { Method: "PUT", Subject: { } subject } && subject == operatorSubject && c.Path.EndsWith("/language-entitlement", StringComparison.Ordinal));

        var widened = await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), Set(["en", "fr", "es"], revision: 1));
        Assert.Equal(["es"], widened.Body.GetProperty("awaitingEnablementLanguageCodes").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task AuthorityRefusalsKeepTheirCodeAndStatusAndAStaleRevisionIsAConflict()
    {
        using var factory = new ConsoleFactory();
        using var browser = factory.Browser();
        await browser.SignInAsync(ConsoleFactory.Operators[0].Subject);

        var stale = await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), Set(["en", "fr"], revision: 7));
        Assert.Equal((HttpStatusCode.Conflict, OrganizationLanguageEntitlementErrorCodes.RevisionStale), (stale.Status, stale.Body.Code()));
        var invalid = await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), Set(["fr"]));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid), (invalid.Status, invalid.Body.Code()));

        factory.Authority.LanguageRefusal = (HttpStatusCode.UnprocessableEntity, OrganizationLanguageEntitlementErrorCodes.DefaultLanguageWithdrawn);
        var required = await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), Set(["en"]));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, OrganizationLanguageEntitlementErrorCodes.DefaultLanguageWithdrawn), (required.Status, required.Body.Code()));
    }

    [Fact]
    public async Task TheReplacementNeedsTheSessionCsrfTokenAndRefusesUnknownMembers()
    {
        using var factory = new ConsoleFactory();
        using var browser = factory.Browser();
        await browser.SignInAsync(ConsoleFactory.Operators[0].Subject);

        Assert.Equal("CSRF_TOKEN_INVALID", (await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), Set(["en"]), csrf: "wrong")).Body.Code());
        var smuggled = await browser.SendAsync(HttpMethod.Put, Path(FakeAuthority.Organization), new { permittedLanguageCodes = EnglishOnly, expectedEntitlementRevision = 0, justification = "x", operatorSubject = "someone-else" });
        Assert.Equal((HttpStatusCode.BadRequest, "INVALID_REQUEST"), (smuggled.Status, smuggled.Body.Code()));
        Assert.Empty(factory.Authority.LanguageEntitlementPuts);
    }
}
