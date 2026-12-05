using AuthorizationAuthority.Contracts.V1;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.PlatformConsole.Composition;

namespace EnterpriseForms.PlatformConsole.Features.OrganizationOnboarding;

/// <summary>
/// The defaults as the browser may send them (OD-C14b-8 A): an explicit country, an optional region and the confirmed values.
/// BL-LANG-01: <c>PermittedLanguageCodes</c> is the languages the platform permits for the organization (omitted: unrestricted).
/// </summary>
public sealed record OnboardingDefaultsInput(string CountryCode, Guid? RegionId, string IanaTimeZoneId, string LanguageCode, string DateFormatPresetKey, string NumberFormatPresetKey, IReadOnlyList<string>? PermittedLanguageCodes = null);

/// <summary>A reference entry with its English and Canadian French display names (the interface picks one; both are the seed's pinned names).</summary>
public sealed record OnboardingReferenceName(string English, string French);

public sealed record OnboardingCountryOption(string CountryCode, Guid CountryId, Guid? RegionId, int? TopLevelSortOrder, int DisplaySortOrder, OnboardingReferenceName Name);

public sealed record OnboardingRegionOption(Guid RegionId, string RegionCode, int DisplaySortOrder, OnboardingReferenceName Name);

public sealed record OnboardingLanguageOption(string LanguageCode, string NativeName, int DisplaySortOrder, OnboardingReferenceName Name);

public sealed record OnboardingPresetOption(string PresetKey, string LocaleTag, string? Example, int DisplaySortOrder, OnboardingReferenceName Name);

public sealed record OnboardingZoneOption(string IanaTimeZoneId, int SortOrder, OnboardingReferenceName Name);

/// <summary>The verified reference snapshot the preview offers: identity and digest first, so the operator can see what was verified.</summary>
public sealed record OnboardingDefaultsReference(string CatalogVersion, string TzdbVersion, string CombinedDigest, IReadOnlyList<OnboardingCountryOption> Countries, IReadOnlyList<OnboardingRegionOption> Regions,
    IReadOnlyList<OnboardingLanguageOption> Languages, IReadOnlyList<OnboardingPresetOption> DatePresets, IReadOnlyList<OnboardingPresetOption> NumberPresets, IReadOnlyList<OnboardingZoneOption> Zones);

/// <summary><c>Tier</c>: <c>Country</c> (a zone of the chosen country, <c>zone.tab</c> only) or <c>Other</c>.</summary>
public sealed record OnboardingZoneChoice(string IanaTimeZoneId, string Tier);

/// <summary>What the preview proposes for a country; every value stays editable and is validated again when submitted.</summary>
public sealed record OnboardingDefaultsSuggestion(string CountryCode, Guid? RegionId, string IanaTimeZoneId, string LanguageCode, string DateFormatPresetKey, string NumberFormatPresetKey, IReadOnlyList<OnboardingZoneChoice> ZoneOrder);

/// <summary>
/// C14b (OD-C14b-8 A, design §3.12): derives and validates an organization's initial regional defaults against the reference catalogue
/// compiled into this build. The compiled rows are recomputed against the build's <c>reference-catalog/v1</c> digests before first use and every
/// answer fails closed (<c>CATALOG_INTEGRITY_UNVERIFIED</c>) when they differ. Suggestions are a convenience, never an authority: the values the
/// operator confirms are the ones validated, frozen in the statement both approving operators sign, and registered by the Authority.
/// Only global reference facts are read; no organization, record or credential data is involved.
/// </summary>
public sealed class OnboardingDefaultsService
{
    public const string DefaultsInvalidCode = "ORGANIZATION_DEFAULTS_INVALID";
    public const string IntegrityUnverifiedCode = "CATALOG_INTEGRITY_UNVERIFIED";

    private static readonly IReadOnlyDictionary<string, string> LanguageByCountry = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["MX"] = "es", ["ES"] = "es", ["FR"] = "fr", ["DE"] = "de", ["AT"] = "de", ["IT"] = "it", ["PT"] = "pt",
    };

    private static readonly IReadOnlyDictionary<string, string> DatePresetByCountry = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["US"] = "mdy-12h",
    };

    private static readonly IReadOnlyDictionary<string, string> NumberPresetByCountry = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["US"] = "en-us", ["MX"] = "es-mx", ["DE"] = "de-de", ["AT"] = "de-de", ["FR"] = "fr-fr", ["BE"] = "fr-fr",
    };

    private readonly Lazy<Verified> verified;

    public OnboardingDefaultsService()
        : this(ReferenceCatalogSeed.Data, ReferenceCatalogSeed.Digests)
    {
    }

    /// <summary>For tests: the data to serve and the digests it must reproduce.</summary>
    public OnboardingDefaultsService(ReferenceCatalogData data, IReadOnlyDictionary<string, string> expectedDigests, string catalogVersion = ReferenceCatalogSeed.CatalogVersion, string tzdbVersion = ReferenceCatalogSeed.TzdbVersion,
        string combinedDigest = ReferenceCatalogSeed.CombinedDigest) =>
        verified = new Lazy<Verified>(() => Verify(data, expectedDigests, catalogVersion, tzdbVersion, combinedDigest), LazyThreadSafetyMode.ExecutionAndPublication);

    private sealed record Verified(ReferenceCatalogData Data, string CatalogVersion, string TzdbVersion, string CombinedDigest);

    private static Verified Verify(ReferenceCatalogData data, IReadOnlyDictionary<string, string> expected, string catalogVersion, string tzdbVersion, string combinedDigest)
    {
        var actual = ReferenceCatalogDigests.Compute(data);
        foreach (var (table, digest) in expected)
        {
            if (!actual.TryGetValue(table, out var computed) || !string.Equals(computed, digest, StringComparison.Ordinal))
            {
                throw new ConsoleException(IntegrityUnverifiedCode, 503, "the reference catalogue of this build does not reproduce its compiled digests", retryable: false);
            }
        }

        return new Verified(data, catalogVersion, tzdbVersion, combinedDigest);
    }

    private Verified Snapshot => verified.Value;

    public OnboardingDefaultsReference Reference()
    {
        var s = Snapshot;
        var d = s.Data;
        var names = Names(d);
        return new OnboardingDefaultsReference(s.CatalogVersion, s.TzdbVersion, s.CombinedDigest,
            d.Countries.Where(c => c.IsCountryActive).OrderBy(c => c.TopLevelChoiceSortOrder ?? int.MaxValue).ThenBy(c => c.DisplaySortOrder)
                .Select(c => new OnboardingCountryOption(c.CountryCode, c.CountryId, c.GeographicRegionId, c.TopLevelChoiceSortOrder, c.DisplaySortOrder, names("COUNTRY", c.CountryId, c.CountryCode))).ToList(),
            d.GeographicRegions.Where(r => r.IsRegionActive).OrderBy(r => r.DisplaySortOrder).Select(r => new OnboardingRegionOption(r.GeographicRegionId, r.RegionCode, r.DisplaySortOrder, names("REGION", r.GeographicRegionId, r.RegionCode))).ToList(),
            d.SupportedLanguages.Where(l => l.IsLanguageActive).OrderBy(l => l.DisplaySortOrder).Select(l => new OnboardingLanguageOption(l.LanguageCode, l.NativeLanguageName, l.DisplaySortOrder, names("LANGUAGE", l.SupportedLanguageId, l.NativeLanguageName))).ToList(),
            d.DateFormatPresets.Where(p => p.IsPresetActive).OrderBy(p => p.DisplaySortOrder).Select(p => new OnboardingPresetOption(p.DateFormatPresetKey, p.IntlLocaleTag, null, p.DisplaySortOrder, names("DATE_FORMAT", p.DateFormatPresetId, p.DateFormatPresetKey))).ToList(),
            d.NumberFormatPresets.Where(p => p.IsPresetActive).OrderBy(p => p.DisplaySortOrder).Select(p => new OnboardingPresetOption(p.NumberFormatPresetKey, p.IntlLocaleTag, p.NumberExampleText, p.DisplaySortOrder, names("NUMBER_FORMAT", p.NumberFormatPresetId, p.NumberFormatPresetKey))).ToList(),
            d.TimeZones.Where(z => z.IsTimeZoneActive).OrderBy(z => z.TimeZoneSortOrder).Select(z => new OnboardingZoneOption(z.IanaTimeZoneId, z.TimeZoneSortOrder, names("TIME_ZONE", z.TimeZoneCatalogId, z.IanaTimeZoneId))).ToList());
    }

    private static Func<string, Guid, string, OnboardingReferenceName> Names(ReferenceCatalogData data)
    {
        var lookup = new Dictionary<(string Type, Guid Id, string Language), string>();
        foreach (var n in data.Names)
        {
            var id = n.CatalogTypeKey switch
            {
                "COUNTRY" => n.CountryId,
                "REGION" => n.GeographicRegionId,
                "LANGUAGE" => n.SupportedLanguageId,
                "DATE_FORMAT" => n.DateFormatPresetId,
                "NUMBER_FORMAT" => n.NumberFormatPresetId,
                "TIME_ZONE" => n.TimeZoneCatalogId,
                _ => null,
            };
            if (id is { } value)
            {
                lookup[(n.CatalogTypeKey, value, n.LanguageCode)] = n.LocalizedDisplayName;
            }
        }

        return (type, id, fallback) =>
        {
            var en = lookup.GetValueOrDefault((type, id, "en"), fallback);
            return new OnboardingReferenceName(en, lookup.GetValueOrDefault((type, id, "fr"), en));
        };
    }

    /// <summary>The proposal for an active country (§4F: Canada proposes <c>CA</c>, <c>America/Toronto</c>, <c>en</c> and the <c>en-CA</c> date and number presets).</summary>
    public OnboardingDefaultsSuggestion Suggest(string? countryCode)
    {
        var d = Snapshot.Data;
        var country = ActiveCountry(d, countryCode);
        var zones = d.TimeZones.Where(z => z.IsTimeZoneActive).OrderBy(z => z.TimeZoneSortOrder).ToList();
        var own = d.TimeZoneGeographicMappings.Where(m => m.CountryId == country.CountryId && TimeZoneMappingSources.CreatesAffinity(m.MappingSourceName)).Select(m => m.TimeZoneCatalogId).ToHashSet();
        var ordered = zones.Where(z => own.Contains(z.TimeZoneCatalogId)).Select(z => new OnboardingZoneChoice(z.IanaTimeZoneId, "Country"))
            .Concat(zones.Where(z => !own.Contains(z.TimeZoneCatalogId)).Select(z => new OnboardingZoneChoice(z.IanaTimeZoneId, "Other"))).ToList();
        var zone = ordered.Count == 0 ? throw new ConsoleException(IntegrityUnverifiedCode, 503, "the reference catalogue has no active time zone") : ordered[0].IanaTimeZoneId;
        var language = LanguageByCountry.GetValueOrDefault(country.CountryCode, "en");
        language = d.SupportedLanguages.Any(l => l.IsLanguageActive && l.LanguageCode == language) ? language : "en";
        var date = Preset(d.DateFormatPresets.Where(p => p.IsPresetActive).Select(p => p.DateFormatPresetKey), DatePresetByCountry.GetValueOrDefault(country.CountryCode, "iso-24h"), "iso-24h");
        var number = Preset(d.NumberFormatPresets.Where(p => p.IsPresetActive).Select(p => p.NumberFormatPresetKey), NumberPresetByCountry.GetValueOrDefault(country.CountryCode, "en-ca"), "en-ca");
        return new OnboardingDefaultsSuggestion(country.CountryCode, null, zone, language, date, number, ordered);
    }

    private static string Preset(IEnumerable<string> active, string wanted, string fallback)
    {
        var keys = active.ToHashSet(StringComparer.Ordinal);
        return keys.Contains(wanted) ? wanted : keys.Contains(fallback) ? fallback : keys.OrderBy(k => k, StringComparer.Ordinal).First();
    }

    private static Country ActiveCountry(ReferenceCatalogData data, string? code) =>
        data.Countries.FirstOrDefault(c => c.IsCountryActive && string.Equals(c.CountryCode, code?.Trim(), StringComparison.Ordinal)) ?? throw Invalid("the country is not an active country of the reference catalogue");

    private static ConsoleException Invalid(string detail) => new(DefaultsInvalidCode, 400, detail);

    /// <summary>
    /// Validates the confirmed defaults against the verified snapshot: every value must be an active catalogue entry (an unknown or inactive
    /// value is refused, never replaced) and a region, when given, must be the country's region.
    /// </summary>
    public OrganizationOnboardingInitialDefaults Validate(OnboardingDefaultsInput? input)
    {
        if (input is null)
        {
            throw Invalid("an explicit country and the initial regional defaults are required");
        }

        var d = Snapshot.Data;
        var country = ActiveCountry(d, input.CountryCode);
        if (input.RegionId is { } regionId && (country.GeographicRegionId != regionId || !d.GeographicRegions.Any(r => r.IsRegionActive && r.GeographicRegionId == regionId)))
        {
            throw Invalid("the region is not an active region of the chosen country");
        }

        if (!d.TimeZones.Any(z => z.IsTimeZoneActive && string.Equals(z.IanaTimeZoneId, input.IanaTimeZoneId, StringComparison.Ordinal)))
        {
            throw Invalid("the time zone is not an active time zone of the reference catalogue");
        }

        if (!d.SupportedLanguages.Any(l => l.IsLanguageActive && string.Equals(l.LanguageCode, input.LanguageCode, StringComparison.Ordinal)))
        {
            throw Invalid("the language is not an active supported language");
        }

        if (!d.DateFormatPresets.Any(p => p.IsPresetActive && string.Equals(p.DateFormatPresetKey, input.DateFormatPresetKey, StringComparison.Ordinal)))
        {
            throw Invalid("the date format is not an active preset");
        }

        if (!d.NumberFormatPresets.Any(p => p.IsPresetActive && string.Equals(p.NumberFormatPresetKey, input.NumberFormatPresetKey, StringComparison.Ordinal)))
        {
            throw Invalid("the number format is not an active preset");
        }

        return new OrganizationOnboardingInitialDefaults(country.CountryCode, input.RegionId, input.IanaTimeZoneId, input.LanguageCode, input.DateFormatPresetKey, input.NumberFormatPresetKey, ValidatePermittedLanguages(d, input));
    }

    /// <summary>
    /// BL-LANG-01: the permitted language set must be a duplicate-free subset of the active supported languages that contains the fallback
    /// language <c>en</c> and the organization's default language. Null (omitted) keeps the organization unrestricted. The Authority validates again.
    /// </summary>
    private static List<string>? ValidatePermittedLanguages(ReferenceCatalogData data, OnboardingDefaultsInput input)
    {
        if (input.PermittedLanguageCodes is not { } permitted)
        {
            return null;
        }

        var active = data.SupportedLanguages.Where(l => l.IsLanguageActive).Select(l => l.LanguageCode).ToHashSet(StringComparer.Ordinal);
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in permitted)
        {
            if (code is null || !active.Contains(code))
            {
                throw Invalid("a permitted language is not an active supported language");
            }

            if (!distinct.Add(code))
            {
                throw Invalid("a permitted language is listed more than once");
            }
        }

        if (!distinct.Contains("en") || !distinct.Contains(input.LanguageCode))
        {
            throw Invalid("the permitted languages must contain English and the organization's default language");
        }

        return [.. permitted];
    }
}
