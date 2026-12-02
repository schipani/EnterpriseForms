namespace EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

// Phase C14b (WP-0 §3.1, OD-C14b-1 A): the built-in global reference catalogues. Global facts, identical for every organization,
// seeded by migration from the reviewed ReferenceData sources and changed only by a release. The runtime role may only read them
// (BusinessRuntimeGrants); no decision reads them live: consumers use the in-memory snapshot verified against the build-compiled
// reference-catalog/v1 digests (ReferenceCatalogSeed.Digests). Organizations never edit them; availability is the separate per-organization
// policy (OrganizationCatalogOptionPolicy).

/// <summary>A geographic region (for example Europe): a region, never an ISO country.</summary>
public sealed class GeographicRegion
{
    public Guid GeographicRegionId { get; set; }

    /// <summary>Stable code (<c>NORTH_AMERICA</c>, <c>EUROPE</c>).</summary>
    public string RegionCode { get; set; } = string.Empty;

    /// <summary>The pre-C14b code catalogue value (<c>NorthAmerica</c>, <c>Europe</c>) kept for wire compatibility.</summary>
    public string LegacyRegionCode { get; set; } = string.Empty;

    public int DisplaySortOrder { get; set; }

    /// <summary>§4F top-level geography order (Canada, Europe region, Mexico, United States); null when not a top-level choice.</summary>
    public int? TopLevelChoiceSortOrder { get; set; }

    public bool IsRegionActive { get; set; } = true;
}

/// <summary>An ISO 3166-1 alpha-2 country.</summary>
public sealed class Country
{
    public Guid CountryId { get; set; }

    public string CountryCode { get; set; } = string.Empty;

    public Guid? GeographicRegionId { get; set; }

    /// <summary>The persisted catalogue order (unchanged from the C8 M3 code catalogue).</summary>
    public int DisplaySortOrder { get; set; }

    /// <summary>§4F top-level geography order; null when the country is reached through its region.</summary>
    public int? TopLevelChoiceSortOrder { get; set; }

    public bool IsCountryActive { get; set; } = true;
}

/// <summary>An ISO 3166-2 subdivision (province, territory, state, …) of a country.</summary>
public sealed class AdministrativeDivision
{
    public Guid AdministrativeDivisionId { get; set; }

    public Guid CountryId { get; set; }

    /// <summary>ISO 3166-2 code, for example <c>CA-ON</c>.</summary>
    public string DivisionCode { get; set; } = string.Empty;

    public string DivisionTypeName { get; set; } = string.Empty;

    public int DisplaySortOrder { get; set; }

    public bool IsDivisionActive { get; set; } = true;
}

/// <summary>The division types of <see cref="AdministrativeDivision.DivisionTypeName"/> (closed set; extend by migration).</summary>
public static class AdministrativeDivisionTypes
{
    public static readonly IReadOnlyList<string> All = ["Province", "Territory", "State", "FederalDistrict", "FederalEntity", "OutlyingArea", "Region"];
}

/// <summary>One of the supported BCP 47 languages (form languages; <c>en</c> and <c>fr</c> are interface languages).</summary>
public sealed class SupportedLanguage
{
    public Guid SupportedLanguageId { get; set; }

    public string LanguageCode { get; set; } = string.Empty;

    public string NativeLanguageName { get; set; } = string.Empty;

    public int DisplaySortOrder { get; set; }

    public bool IsInterfaceLanguage { get; set; }

    public bool IsLanguageActive { get; set; } = true;
}

/// <summary>An IANA time zone of the catalogue (table <c>time_zone_catalog</c>). Offsets and abbreviations are computed at read time.</summary>
public sealed class TimeZoneCatalogEntry
{
    public Guid TimeZoneCatalogId { get; set; }

    public string IanaTimeZoneId { get; set; } = string.Empty;

    public int TimeZoneSortOrder { get; set; }

    public bool IsTimeZoneActive { get; set; } = true;
}

/// <summary>A tzdb-derived affiliation of a zone with exactly one country or region; a zone may map to several.</summary>
public sealed class TimeZoneGeographicMapping
{
    public Guid TimeZoneGeographicMappingId { get; set; }

    public Guid TimeZoneCatalogId { get; set; }

    public Guid? CountryId { get; set; }

    public Guid? GeographicRegionId { get; set; }

    public int MappingSortOrder { get; set; }

    /// <summary>
    /// The tzdb table the mapping comes from: <c>zone.tab</c>, <c>zone1970.tab</c> or <c>zone.tab+zone1970.tab</c>. Context tiers use only
    /// mappings that include <c>zone.tab</c> (each country's own zones); zone1970-only multi-country mappings are stored but create no
    /// affinity (delta review m9).
    /// </summary>
    public string MappingSourceName { get; set; } = string.Empty;
}

/// <summary>The tzdb source names of a <see cref="TimeZoneGeographicMapping"/>.</summary>
public static class TimeZoneMappingSources
{
    public const string ZoneTab = "zone.tab";
    public const string Zone1970Tab = "zone1970.tab";
    public const string Both = "zone.tab+zone1970.tab";

    public static readonly IReadOnlyList<string> All = [ZoneTab, Zone1970Tab, Both];

    /// <summary>True when the mapping is one of the country's own zones (it appears in <c>zone.tab</c>).</summary>
    public static bool CreatesAffinity(string sourceName) => sourceName is ZoneTab or Both;
}

/// <summary>A date/time presentation preset; keys are stable server-validated identifiers (§4E).</summary>
public sealed class DateFormatPreset
{
    public Guid DateFormatPresetId { get; set; }

    public string DateFormatPresetKey { get; set; } = string.Empty;

    public string IntlLocaleTag { get; set; } = string.Empty;

    /// <summary><c>Intl.DateTimeFormat</c> month style (<c>2-digit</c> or <c>short</c>).</summary>
    public string DateMonthStyleName { get; set; } = string.Empty;

    /// <summary><c>Intl.DateTimeFormat</c> hour cycle (<c>h23</c> or <c>h12</c>).</summary>
    public string DateHourCycleCode { get; set; } = string.Empty;

    public int DisplaySortOrder { get; set; }

    public bool IsPresetActive { get; set; } = true;
}

/// <summary>A number presentation preset.</summary>
public sealed class NumberFormatPreset
{
    public Guid NumberFormatPresetId { get; set; }

    public string NumberFormatPresetKey { get; set; } = string.Empty;

    public string IntlLocaleTag { get; set; } = string.Empty;

    /// <summary>A sample rendering of 1234.56 (display only).</summary>
    public string NumberExampleText { get; set; } = string.Empty;

    public int DisplaySortOrder { get; set; }

    public bool IsPresetActive { get; set; } = true;
}

/// <summary>A localized display name of a reference-catalogue entry (one typed reference, one language).</summary>
public sealed class ReferenceCatalogName : ICatalogTypedReference
{
    public Guid ReferenceCatalogNameId { get; set; }

    public string CatalogTypeKey { get; set; } = string.Empty;

    public Guid? GeographicRegionId { get; set; }

    public Guid? CountryId { get; set; }

    public Guid? AdministrativeDivisionId { get; set; }

    public Guid? TimeZoneCatalogId { get; set; }

    public Guid? SupportedLanguageId { get; set; }

    public Guid? DateFormatPresetId { get; set; }

    public Guid? NumberFormatPresetId { get; set; }

    /// <summary>Never set on a name row (lists carry their own labels).</summary>
    public Guid? OptionListItemId { get; set; }

    /// <summary>Never set on a name row.</summary>
    public Guid? FieldOptionId { get; set; }

    public string LanguageCode { get; set; } = string.Empty;

    public string LocalizedDisplayName { get; set; } = string.Empty;
}
