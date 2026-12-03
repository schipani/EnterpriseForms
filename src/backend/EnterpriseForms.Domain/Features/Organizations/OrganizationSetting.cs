namespace EnterpriseForms.Domain.Features.Organizations;

/// <summary>
/// Organization regional defaults (C8 M3, PG-043): country, IANA time zone, language, date and number presets. Presentation
/// configuration only: it never changes stored instants, authorization, encryption, integrity or search. One row per tenant;
/// optimistic concurrency by <see cref="OrganizationSettingRevision"/>. Keys are validated against the typed code catalog.
/// </summary>
public sealed class OrganizationSetting
{
    public Guid OrganizationSettingId { get; set; }

    public Guid TenantId { get; set; }

    public string DefaultCountryCode { get; set; } = "CA";

    /// <summary>
    /// Phase C14b (§4F, WP-0 §3.1): optional organization region (for example Europe) when the organization wants a region as its
    /// geography; a concrete country is still required for country-specific rules. Null for every existing organization.
    /// </summary>
    public Guid? DefaultRegionId { get; set; }

    public string DefaultIanaTimeZoneId { get; set; } = "America/Toronto";

    public string DefaultLanguageCode { get; set; } = "en";

    public string DefaultDateFormatPresetKey { get; set; } = "iso-24h";

    public string DefaultNumberFormatPresetKey { get; set; } = "en-ca";

    public long OrganizationSettingRevision { get; set; } = 1;

    /// <summary>
    /// Phase C14b (WP-0 §3.7): the registered <c>ORGANIZATION_DEFAULTS</c> change whose candidate this row now holds; null for rows written
    /// before the organization's defaults head was registered.
    /// </summary>
    public Guid? EffectiveOrganizationCatalogChangeId { get; set; }

    public DateTimeOffset SettingCreatedOn { get; set; }

    public Guid SettingCreatedByUserId { get; set; }

    public DateTimeOffset SettingModifiedOn { get; set; }

    public Guid SettingModifiedByUserId { get; set; }
}
