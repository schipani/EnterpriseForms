namespace EnterpriseForms.Contracts.Features;

/// <summary>Organization regional defaults (C8 M3, PG-043). Presentation configuration only.</summary>
/// <remarks>
/// Phase C14b (additive, WP-0 §3.1): <c>DefaultRegionId</c>/<c>DefaultRegionCode</c> — the optional organization region (§4F "Europe as the
/// selected organization geography"; a concrete country stays required for country-specific rules). <c>HeadRevisions</c> — the current
/// Authority head revisions a settings save validates against (head key -> revision: ORGANIZATION_DEFAULTS and the REGION, COUNTRY,
/// TIME_ZONE, LANGUAGE, DATE_FORMAT and NUMBER_FORMAT heads), to send back as <c>ExpectedHeadRevisions</c> (multi-head CAS, WP-0 §3.7).
/// </remarks>
public sealed record OrganizationSettingsResponse(
    string DefaultCountryCode,
    string DefaultIanaTimeZoneId,
    string DefaultLanguageCode,
    string DefaultDateFormatPresetKey,
    string DefaultNumberFormatPresetKey,
    long OrganizationSettingRevision,
    bool IsSystemDefault,
    string CatalogVersion,
    Guid? DefaultRegionId = null,
    string? DefaultRegionCode = null,
    IReadOnlyDictionary<string, long>? HeadRevisions = null);

/// <summary>
/// Phase C14b (additive): <c>DefaultRegionId</c> is optional; when present it must be an enabled region that contains the default country.
/// <c>ReasonText</c> is optional plain text (delta review m11), audited as Internal. <c>ExpectedHeadRevisions</c> (head key -> revision) carries
/// the revision of every head the save validates against besides ORGANIZATION_DEFAULTS, which If-Match carries (WP-0 §3.6, §3.7.3).
/// </summary>
public sealed record UpdateOrganizationSettingsRequest(
    string DefaultCountryCode,
    string DefaultIanaTimeZoneId,
    string DefaultLanguageCode,
    string DefaultDateFormatPresetKey,
    string DefaultNumberFormatPresetKey,
    Guid? DefaultRegionId = null,
    string? ReasonText = null,
    IReadOnlyDictionary<string, long>? ExpectedHeadRevisions = null);

/// <summary>Personal preferences (C8 M3, PG-007). Each mode is OrganizationDefault | BrowserDefault | Explicit; the value is present exactly when Explicit.</summary>
/// <remarks>
/// Phase C14b (additive, WP-0 §3.6): each <c>…AvailabilityStatus</c> is the current availability (<c>OptionAvailabilityStatuses</c>) of the
/// stored Explicit value, null when the mode is not Explicit. A value disabled by the organization stays stored (shown as "Disabled by
/// organization"; formatting uses the organization default meanwhile) and blocks the next save until it is replaced.
/// </remarks>
public sealed record UserPreferencesResponse(
    string TimeZonePreferenceMode,
    string? IanaTimeZoneId,
    string DateFormatPreferenceMode,
    string? DateFormatPresetKey,
    string NumberFormatPreferenceMode,
    string? NumberFormatPresetKey,
    string LanguagePreferenceMode,
    string? LanguageCode,
    long PreferenceRevision,
    OrganizationSettingsResponse OrganizationDefaults,
    string? TimeZoneAvailabilityStatus = null,
    string? DateFormatAvailabilityStatus = null,
    string? NumberFormatAvailabilityStatus = null,
    string? LanguageAvailabilityStatus = null);

public sealed record UpdateUserPreferencesRequest(
    string TimeZonePreferenceMode,
    string? IanaTimeZoneId,
    string DateFormatPreferenceMode,
    string? DateFormatPresetKey,
    string NumberFormatPreferenceMode,
    string? NumberFormatPresetKey,
    string LanguagePreferenceMode,
    string? LanguageCode);

// Phase C14b (additive, WP-0 §3.5, §5): the legacy catalogue responses keep every existing field; with organization policies they also
// carry the organization's effective options (EffectiveOptions: disabled entries excluded, server-ordered by context priority, database
// sort order and key), the catalogue head PolicyRevision and an opaque NextCursor. Absent from servers before C14b.

/// <summary>Phase C14b (additive, delta review m8): <c>TopLevelChoiceSortOrder</c>, the persisted order of the §4F top-level geography choices (null when not one).</summary>
public sealed record CountryCatalogEntry(string CountryCode, string CountryDisplayName, string GeographicRegionCode, int DisplaySortOrder, int? TopLevelChoiceSortOrder = null);

public sealed record CountryCatalogResponse(string CatalogVersion, IReadOnlyList<CountryCatalogEntry> Countries, long? PolicyRevision = null, IReadOnlyList<CatalogOptionResponse>? EffectiveOptions = null, string? NextCursor = null);

/// <summary>An IANA zone; ContextPriority is 0 for the organization's country, else 1. Order is (priority, persisted order, id).</summary>
public sealed record TimeZoneCatalogEntry(string IanaTimeZoneId, string TimeZoneDisplayName, IReadOnlyList<string> CountryCodes, int TimeZoneSortOrder, int ContextPriority);

public sealed record TimeZoneCatalogResponse(string CatalogVersion, string? OrganizationCountryCode, IReadOnlyList<TimeZoneCatalogEntry> TimeZones, long? PolicyRevision = null, IReadOnlyList<CatalogOptionResponse>? EffectiveOptions = null, string? NextCursor = null);

public sealed record LanguageCatalogEntry(string LanguageCode, string LanguageDisplayName, string NativeLanguageName, int DisplaySortOrder);

public sealed record LanguageCatalogResponse(string CatalogVersion, IReadOnlyList<LanguageCatalogEntry> Languages, long? PolicyRevision = null, IReadOnlyList<CatalogOptionResponse>? EffectiveOptions = null, string? NextCursor = null);

/// <summary>A date/time preset: IntlLocaleTag plus structured options so every client formats identically (never a free-form pattern).</summary>
public sealed record DateFormatPresetEntry(string DateFormatPresetKey, string PresetDisplayName, string IntlLocaleTag, string MonthStyle, string HourCycle, int DisplaySortOrder);

public sealed record DateFormatCatalogResponse(string CatalogVersion, IReadOnlyList<DateFormatPresetEntry> Presets, long? PolicyRevision = null, IReadOnlyList<CatalogOptionResponse>? EffectiveOptions = null, string? NextCursor = null);

public sealed record NumberFormatPresetEntry(string NumberFormatPresetKey, string PresetDisplayName, string IntlLocaleTag, string ExampleText, int DisplaySortOrder);

public sealed record NumberFormatCatalogResponse(string CatalogVersion, IReadOnlyList<NumberFormatPresetEntry> Presets, long? PolicyRevision = null, IReadOnlyList<CatalogOptionResponse>? EffectiveOptions = null, string? NextCursor = null);
