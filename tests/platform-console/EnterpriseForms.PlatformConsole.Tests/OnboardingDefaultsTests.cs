using System.Net;
using System.Text.Json;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.PlatformConsole.Composition;
using EnterpriseForms.PlatformConsole.Features.OrganizationOnboarding;
using Xunit;

namespace EnterpriseForms.PlatformConsole.Tests;

/// <summary>
/// C14b (OD-C14b-8 A, design §3.12, AC-C14b-23): the new-organization preview derives its suggestions from the verified reference
/// snapshot, refuses unknown or inactive values, fails closed when the snapshot does not reproduce its compiled digests, and the create
/// endpoint forwards only validated defaults to the Authority.
/// </summary>
public sealed class OnboardingDefaultsTests
{
    private static readonly OnboardingDefaultsService Service = new();

    private static OnboardingDefaultsInput Canada(Func<OnboardingDefaultsSuggestion, OnboardingDefaultsInput>? edit = null)
    {
        var s = Service.Suggest("CA");
        return edit?.Invoke(s) ?? new OnboardingDefaultsInput(s.CountryCode, s.RegionId, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey);
    }

    [Fact]
    public void CanadaProposesTorontoEnglishAndTheCanadianPresetsWithCanadianZonesFirst()
    {
        var s = Service.Suggest("CA");
        Assert.Equal(("CA", "America/Toronto", "en", "iso-24h", "en-ca"), (s.CountryCode, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey));
        var canadian = s.ZoneOrder.TakeWhile(z => z.Tier == "Country").Select(z => z.IanaTimeZoneId).ToList();
        Assert.Equal("America/Toronto", canadian[0]);
        Assert.Contains("America/Vancouver", canadian);
        Assert.Contains("America/St_Johns", canadian);
        Assert.DoesNotContain(s.ZoneOrder.Where(z => z.Tier == "Other"), z => canadian.Contains(z.IanaTimeZoneId));
        Assert.Equal(s.ZoneOrder.Count, s.ZoneOrder.Select(z => z.IanaTimeZoneId).Distinct().Count());
    }

    [Theory]
    [InlineData("US", "en", "mdy-12h", "en-us")]
    [InlineData("MX", "es", "iso-24h", "es-mx")]
    [InlineData("DE", "de", "iso-24h", "de-de")]
    [InlineData("FR", "fr", "iso-24h", "fr-fr")]
    public void OtherCountriesProposeTheirSeededAffinitiesAndStayValid(string country, string language, string date, string number)
    {
        var s = Service.Suggest(country);
        Assert.Equal((language, date, number), (s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey));
        Assert.Equal("Country", s.ZoneOrder[0].Tier);
        _ = Service.Validate(new OnboardingDefaultsInput(s.CountryCode, s.RegionId, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey));
    }

    [Fact]
    public void TheReferenceKeepsTheFourTopLevelChoicesFirstAndCarriesBothLanguages()
    {
        var r = Service.Reference();
        Assert.Equal(["CA", "MX", "US"], r.Countries.Take(3).Select(c => c.CountryCode));
        Assert.Contains(r.Regions, x => x.RegionCode == "EUROPE");
        Assert.Equal(("Canada", "Canada"), (r.Countries[0].Name.English, r.Countries[0].Name.French));
        Assert.Equal("Mexico", r.Countries.Single(c => c.CountryCode == "MX").Name.English);
        Assert.Equal("Mexique", r.Countries.Single(c => c.CountryCode == "MX").Name.French);
        Assert.Contains(r.Zones, z => z.IanaTimeZoneId == "America/Toronto" && z.Name.French.StartsWith("Heure de l", StringComparison.Ordinal));
        Assert.Equal(ReferenceCatalogSeed.CombinedDigest, r.CombinedDigest);
        Assert.Equal(ReferenceCatalogSeed.CatalogVersion, r.CatalogVersion);
    }

    [Fact]
    public void AValidSelectionIsAcceptedAndAnyOtherCanadianZoneIsSelectable()
    {
        var chosen = Service.Validate(Canada(s => new OnboardingDefaultsInput("CA", null, "America/Vancouver", "fr", "dmy-24h", "fr-ca")));
        Assert.Equal(("CA", null, "America/Vancouver", "fr", "dmy-24h", "fr-ca"), (chosen.DefaultCountryCode, chosen.DefaultRegionId, chosen.DefaultIanaTimeZoneId, chosen.DefaultLanguageCode, chosen.DefaultDateFormatPresetKey, chosen.DefaultNumberFormatPresetKey));
        var region = Service.Reference().Countries.Single(c => c.CountryCode == "CA").RegionId;
        Assert.Equal(region, Service.Validate(Canada(s => new OnboardingDefaultsInput("CA", region, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey))).DefaultRegionId);
    }

    [Theory]
    [InlineData("country-unknown")]
    [InlineData("country-lowercase")]
    [InlineData("country-empty")]
    [InlineData("zone-unknown")]
    [InlineData("zone-offset")]
    [InlineData("language-unknown")]
    [InlineData("date-unknown")]
    [InlineData("number-unknown")]
    [InlineData("region-foreign")]
    public void UnknownOrInactiveValuesAreRefusedNeverReplaced(string scenario)
    {
        var s = Service.Suggest("CA");
        var europe = Service.Reference().Regions.Single(r => r.RegionCode == "EUROPE").RegionId;
        var input = scenario switch
        {
            "country-unknown" => new OnboardingDefaultsInput("ZZ", null, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey),
            "country-lowercase" => new OnboardingDefaultsInput("ca", null, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey),
            "country-empty" => new OnboardingDefaultsInput("", null, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey),
            "zone-unknown" => new OnboardingDefaultsInput("CA", null, "Mars/Olympus_Mons", s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey),
            "zone-offset" => new OnboardingDefaultsInput("CA", null, "UTC-05:00", s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey),
            "language-unknown" => new OnboardingDefaultsInput("CA", null, s.IanaTimeZoneId, "tlh", s.DateFormatPresetKey, s.NumberFormatPresetKey),
            "date-unknown" => new OnboardingDefaultsInput("CA", null, s.IanaTimeZoneId, s.LanguageCode, "yyyy-dd-MM", s.NumberFormatPresetKey),
            "number-unknown" => new OnboardingDefaultsInput("CA", null, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, "1.234,56"),
            _ => new OnboardingDefaultsInput("CA", europe, s.IanaTimeZoneId, s.LanguageCode, s.DateFormatPresetKey, s.NumberFormatPresetKey),
        };
        var ex = Assert.Throws<ConsoleException>(() => Service.Validate(input));
        Assert.Equal((OnboardingDefaultsService.DefaultsInvalidCode, 400), (ex.ErrorCode, ex.Status));
        Assert.Throws<ConsoleException>(() => Service.Validate(null));
        Assert.Throws<ConsoleException>(() => Service.Suggest("ZZ"));
    }

    [Fact]
    public void AnInactiveEntryOfAVerifiedSnapshotIsRefused()
    {
        var zones = ReferenceCatalogSeed.TimeZones.Select(z => z.IanaTimeZoneId == "America/Toronto"
            ? new CatalogTimeZone { TimeZoneCatalogId = z.TimeZoneCatalogId, IanaTimeZoneId = z.IanaTimeZoneId, TimeZoneSortOrder = z.TimeZoneSortOrder, IsTimeZoneActive = false }
            : z).ToList();
        var data = ReferenceCatalogSeed.Data with { TimeZones = zones };
        var service = new OnboardingDefaultsService(data, ReferenceCatalogDigests.Compute(data));
        var toronto = new OnboardingDefaultsInput("CA", null, "America/Toronto", "en", "iso-24h", "en-ca");
        Assert.Equal(OnboardingDefaultsService.DefaultsInvalidCode, Assert.Throws<ConsoleException>(() => service.Validate(toronto)).ErrorCode);
        Assert.NotEqual("America/Toronto", service.Suggest("CA").IanaTimeZoneId);
        Assert.DoesNotContain(service.Reference().Zones, z => z.IanaTimeZoneId == "America/Toronto");
    }

    [Fact]
    public void ASnapshotThatDoesNotReproduceItsDigestsFailsClosedForEveryAnswer()
    {
        var tampered = ReferenceCatalogSeed.Data with { Countries = [.. ReferenceCatalogSeed.Countries.Where(c => c.CountryCode != "MX")] };
        var service = new OnboardingDefaultsService(tampered, ReferenceCatalogSeed.Digests);
        foreach (var action in new Action[] { () => service.Reference(), () => service.Suggest("CA"), () => service.Validate(Canada()) })
        {
            var ex = Assert.Throws<ConsoleException>(action);
            Assert.Equal((OnboardingDefaultsService.IntegrityUnverifiedCode, 503), (ex.ErrorCode, ex.Status));
        }
    }

    private static object Create(object? defaults, bool dryRun = true) => new
    {
        idempotencyKey = "onb-c14b-defaults-0001",
        organizationDisplayName = "Harbour Legal Aid",
        initialOwners = new[]
        {
            new { issuerUri = "https://issuer.example.invalid/", subjectIdentifier = "11111111-1111-4111-8111-111111111111", displayNameHint = "Owner One", verificationMethod = "SupportCallback", verificationReference = "CASE-1" },
            new { issuerUri = "https://issuer.example.invalid/", subjectIdentifier = "22222222-2222-4222-8222-222222222222", displayNameHint = "Owner Two", verificationMethod = "SupportCallback", verificationReference = "CASE-2" },
        },
        justification = "New customer confirmed by the account manager.",
        dryRun,
        defaults,
    };

    [Fact]
    public async Task TheCreateEndpointForwardsOnlyValidatedDefaultsAndRefusesTheRest()
    {
        using var factory = new ConsoleFactory();
        using var browser = factory.Browser();
        await browser.SignInAsync(ConsoleFactory.Operators[0].Subject);

        var reference = await browser.SendAsync(HttpMethod.Get, "/console-api/v1/organization-onboarding/defaults-reference");
        Assert.Equal(HttpStatusCode.OK, reference.Status);
        Assert.Equal("CA", reference.Body.GetProperty("countries")[0].GetProperty("countryCode").GetString());
        var suggestion = await browser.SendAsync(HttpMethod.Get, "/console-api/v1/organization-onboarding/defaults-suggestion?countryCode=CA");
        Assert.Equal("America/Toronto", suggestion.Body.GetProperty("ianaTimeZoneId").GetString());
        Assert.Equal("ORGANIZATION_DEFAULTS_INVALID", (await browser.SendAsync(HttpMethod.Get, "/console-api/v1/organization-onboarding/defaults-suggestion?countryCode=ZZ")).Body.Code());

        var good = new { countryCode = "CA", regionId = (Guid?)null, ianaTimeZoneId = "America/Toronto", languageCode = "en", dateFormatPresetKey = "iso-24h", numberFormatPresetKey = "en-ca" };
        var ok = await browser.SendAsync(HttpMethod.Post, "/console-api/v1/organization-onboarding", Create(good));
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.True(factory.Authority.OnboardingCreates.TryDequeue(out var forwarded));
        var defaults = JsonDocument.Parse(forwarded!).RootElement.GetProperty("initial_organization_defaults");
        Assert.Equal(("CA", "America/Toronto", "en", "iso-24h", "en-ca"), (defaults.GetProperty("default_country_code").GetString(), defaults.GetProperty("default_iana_time_zone_id").GetString(), defaults.GetProperty("default_language_code").GetString(),
            defaults.GetProperty("default_date_format_preset_key").GetString(), defaults.GetProperty("default_number_format_preset_key").GetString()));

        // Missing, unknown and inactive values never reach the Authority.
        Assert.Equal("ORGANIZATION_DEFAULTS_INVALID", (await browser.SendAsync(HttpMethod.Post, "/console-api/v1/organization-onboarding", Create(null))).Body.Code());
        Assert.Equal("ORGANIZATION_DEFAULTS_INVALID", (await browser.SendAsync(HttpMethod.Post, "/console-api/v1/organization-onboarding", Create(new { countryCode = "CA", regionId = (Guid?)null, ianaTimeZoneId = "Mars/Olympus_Mons", languageCode = "en", dateFormatPresetKey = "iso-24h", numberFormatPresetKey = "en-ca" }))).Body.Code());
        Assert.Equal("ORGANIZATION_DEFAULTS_INVALID", (await browser.SendAsync(HttpMethod.Post, "/console-api/v1/organization-onboarding", Create(new { countryCode = "", regionId = (Guid?)null, ianaTimeZoneId = "America/Toronto", languageCode = "en", dateFormatPresetKey = "iso-24h", numberFormatPresetKey = "en-ca" }, false))).Body.Code());
        Assert.Empty(factory.Authority.OnboardingCreates);
    }

    private static readonly string[] AllTen = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

    private static OnboardingDefaultsInput WithLanguages(string defaultLanguage, IReadOnlyList<string>? permitted)
    {
        var s = Service.Suggest("CA");
        return new OnboardingDefaultsInput(s.CountryCode, s.RegionId, s.IanaTimeZoneId, defaultLanguage, s.DateFormatPresetKey, s.NumberFormatPresetKey, permitted);
    }

    [Fact]
    public void AnOmittedPermittedSetKeepsTheOrganizationUnrestricted()
    {
        Assert.Null(Service.Validate(Canada()).PermittedLanguageCodes);
    }

    [Fact]
    public void AValidPermittedSetIsForwardedExactlyAsChosen()
    {
        Assert.Equal(AllTen, Service.Validate(WithLanguages("en", AllTen)).PermittedLanguageCodes);
        Assert.Equal(["en", "fr"], Service.Validate(WithLanguages("fr", ["en", "fr"])).PermittedLanguageCodes);
        Assert.Equal(["en"], Service.Validate(WithLanguages("en", ["en"])).PermittedLanguageCodes);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("without-english")]
    [InlineData("without-default")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("wrong-case")]
    public void AnInvalidPermittedSetIsRefusedNeverRepaired(string scenario)
    {
        var input = scenario switch
        {
            "empty" => WithLanguages("en", []),
            "without-english" => WithLanguages("fr", ["fr", "es"]),
            "without-default" => WithLanguages("fr", ["en", "es"]),
            "duplicate" => WithLanguages("en", ["en", "fr", "fr"]),
            "unknown" => WithLanguages("en", ["en", "tlh"]),
            _ => WithLanguages("en", ["en", "FR"]),
        };
        var ex = Assert.Throws<ConsoleException>(() => Service.Validate(input));
        Assert.Equal((OnboardingDefaultsService.DefaultsInvalidCode, 400), (ex.ErrorCode, ex.Status));
    }

    [Fact]
    public async Task TheCreateEndpointForwardsTheValidatedPermittedSetAndRefusesAnInvalidOne()
    {
        using var factory = new ConsoleFactory();
        using var browser = factory.Browser();
        await browser.SignInAsync(ConsoleFactory.Operators[0].Subject);

        object Defaults(string[] permitted) => new { countryCode = "CA", regionId = (Guid?)null, ianaTimeZoneId = "America/Toronto", languageCode = "en", dateFormatPresetKey = "iso-24h", numberFormatPresetKey = "en-ca", permittedLanguageCodes = permitted };
        Assert.Equal(HttpStatusCode.OK, (await browser.SendAsync(HttpMethod.Post, "/console-api/v1/organization-onboarding", Create(Defaults(["en", "fr"])))).Status);
        Assert.True(factory.Authority.OnboardingCreates.TryDequeue(out var forwarded));
        var sent = JsonDocument.Parse(forwarded!).RootElement.GetProperty("initial_organization_defaults").GetProperty("permitted_language_codes");
        Assert.Equal(["en", "fr"], sent.EnumerateArray().Select(e => e.GetString()));

        Assert.Equal("ORGANIZATION_DEFAULTS_INVALID", (await browser.SendAsync(HttpMethod.Post, "/console-api/v1/organization-onboarding", Create(Defaults(["fr"])))).Body.Code());
        Assert.Empty(factory.Authority.OnboardingCreates);
    }
}
