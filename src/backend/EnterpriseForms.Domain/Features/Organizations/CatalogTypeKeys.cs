namespace EnterpriseForms.Domain.Features.Organizations;

/// <summary>
/// Phase C14b (WP-0 §3.2): the closed set of organization-governed catalogue types (<c>catalog_type_key</c>). Stable technical
/// identifiers (C-229: never respelled). Each key selects exactly one typed reference column of a policy, affinity or name row, so no
/// polymorphic identifier can point at a nonexistent entry. <see cref="FieldOption"/> rows are the OD-C14b-9 C organization overlay over
/// field-bound dropdown options: they can only narrow availability and never change a form definition or a published version.
/// </summary>
public static class CatalogTypeKeys
{
    public const string Region = "REGION";
    public const string Country = "COUNTRY";
    public const string AdministrativeDivision = "ADMINISTRATIVE_DIVISION";
    public const string TimeZone = "TIME_ZONE";
    public const string Language = "LANGUAGE";
    public const string DateFormat = "DATE_FORMAT";
    public const string NumberFormat = "NUMBER_FORMAT";
    public const string ListOption = "LIST_OPTION";
    public const string FieldOption = "FIELD_OPTION";

    /// <summary>Every key, in the order the CHECK constraints list them.</summary>
    public static readonly IReadOnlyList<string> All = [Region, Country, AdministrativeDivision, TimeZone, Language, DateFormat, NumberFormat, ListOption, FieldOption];

    /// <summary>Catalogues that must keep at least one enabled entry per organization (§3.2; §4G "require at least one usable option").</summary>
    public static readonly IReadOnlyList<string> Mandatory = [Country, TimeZone, Language, DateFormat, NumberFormat];

    /// <summary>Reference-catalogue types that carry localized names in <c>reference_catalog_names</c>.</summary>
    public static readonly IReadOnlyList<string> Named = [Region, Country, AdministrativeDivision, TimeZone, Language, DateFormat, NumberFormat];

    /// <summary>Types an affinity row may describe (field options have no geographic affinity).</summary>
    public static readonly IReadOnlyList<string> AffinityEntries = [Region, Country, AdministrativeDivision, TimeZone, Language, DateFormat, NumberFormat, ListOption];

    /// <summary>
    /// The typed reference column each key selects (snake_case column names; the same names on policy, affinity and name rows).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ReferenceColumns = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Region] = "geographic_region_id",
        [Country] = "country_id",
        [AdministrativeDivision] = "administrative_division_id",
        [TimeZone] = "time_zone_catalog_id",
        [Language] = "supported_language_id",
        [DateFormat] = "date_format_preset_id",
        [NumberFormat] = "number_format_preset_id",
        [ListOption] = "option_list_item_id",
        [FieldOption] = "field_option_id",
    };

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);

    public static bool IsMandatory(string? key) => key is not null && Mandatory.Contains(key, StringComparer.Ordinal);
}

/// <summary>
/// Phase C14b (WP-0 §3.7; delta review M5): the Authority head keys of an organization: one per policy catalogue type, plus
/// <see cref="OrganizationDefaults"/> (organization settings defaults and organization list configurations), <see cref="ListDependency"/>
/// (organization-scoped list option dependencies) and <see cref="OptionAffinity"/> (organization affinity overrides; ordering only).
/// </summary>
public static class CatalogHeadKeys
{
    public const string OrganizationDefaults = "ORGANIZATION_DEFAULTS";
    public const string ListDependency = "LIST_DEPENDENCY";
    public const string OptionAffinity = "OPTION_AFFINITY";

    public static readonly IReadOnlyList<string> All = [.. CatalogTypeKeys.All, OrganizationDefaults, ListDependency, OptionAffinity];

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}

/// <summary>
/// A typed reference to one catalogue entry: the key and the id of the entry in the table that key selects. Exactly one typed column of a
/// persisted row carries <see cref="EntryId"/>; the others are null.
/// </summary>
public readonly record struct CatalogEntryReference(string CatalogTypeKey, Guid EntryId)
{
    public bool IsValid => CatalogTypeKeys.IsKnown(CatalogTypeKey) && EntryId != Guid.Empty;
}
