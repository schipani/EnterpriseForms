using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

/// <summary>
/// The complete global reference catalogue as loaded (or seeded): the nine reference tables plus the global rows of the list, dependency and
/// affinity tables. A loader selects the global rows exactly as <see cref="ReferenceCatalogDigests"/> documents (global lists: scope
/// <c>Global</c>; items: of a global list; dependencies and affinities: null tenant) and passes them here.
/// </summary>
public sealed record ReferenceCatalogData(
    IReadOnlyList<GeographicRegion> GeographicRegions,
    IReadOnlyList<Country> Countries,
    IReadOnlyList<AdministrativeDivision> AdministrativeDivisions,
    IReadOnlyList<SupportedLanguage> SupportedLanguages,
    IReadOnlyList<TimeZoneCatalogEntry> TimeZones,
    IReadOnlyList<TimeZoneGeographicMapping> TimeZoneGeographicMappings,
    IReadOnlyList<DateFormatPreset> DateFormatPresets,
    IReadOnlyList<NumberFormatPreset> NumberFormatPresets,
    IReadOnlyList<ReferenceCatalogName> Names,
    IReadOnlyList<OptionGeographicAffinity> GlobalAffinities,
    IReadOnlyList<OptionList> GlobalLists,
    IReadOnlyList<OptionListItem> GlobalListItems,
    IReadOnlyList<ListOptionDependency> GlobalDependencies);

/// <summary>
/// Phase C14b: the designated columns of every <c>reference-catalog/v1</c> table digest (column names exactly as persisted; the primary key
/// is encoded as the row key, not as a column; audit columns are excluded). One digest per table, the names digest being the digest of
/// <c>reference_catalog_names</c>. The build compiles the expected digests (<c>ReferenceCatalogSeed.Digests</c>); the server recomputes them
/// over the rows it loaded and fails closed on any difference.
/// </summary>
public static class ReferenceCatalogDigests
{
    public const string GeographicRegionsTable = "geographic_regions";
    public const string CountriesTable = "countries";
    public const string AdministrativeDivisionsTable = "administrative_divisions";
    public const string SupportedLanguagesTable = "supported_languages";
    public const string TimeZoneCatalogTable = "time_zone_catalog";
    public const string TimeZoneGeographicMappingsTable = "time_zone_geographic_mappings";
    public const string DateFormatPresetsTable = "date_format_presets";
    public const string NumberFormatPresetsTable = "number_format_presets";
    public const string ReferenceCatalogNamesTable = "reference_catalog_names";
    public const string OptionGeographicAffinitiesTable = "option_geographic_affinities";
    public const string OptionListsTable = "option_lists";
    public const string OptionListItemsTable = "option_list_items";
    public const string ListOptionDependenciesTable = "list_option_dependencies";

    /// <summary>Every digested table (ordinal order).</summary>
    public static readonly IReadOnlyList<string> Tables =
    [
        AdministrativeDivisionsTable, CountriesTable, DateFormatPresetsTable, GeographicRegionsTable, ListOptionDependenciesTable, NumberFormatPresetsTable,
        OptionGeographicAffinitiesTable, OptionListItemsTable, OptionListsTable, ReferenceCatalogNamesTable, SupportedLanguagesTable, TimeZoneCatalogTable,
        TimeZoneGeographicMappingsTable,
    ];

    /// <summary>Table → lower-case hex digest of the data.</summary>
    public static IReadOnlyDictionary<string, string> Compute(ReferenceCatalogData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return CanonicalRows(data).ToDictionary(t => t.Key, t => ReferenceCatalogCanonicalV1.TableDigestHex(t.Key, t.Value), StringComparer.Ordinal);
    }

    /// <summary>The canonical rows of every table (exposed for vectors and diagnostics).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<ReferenceCatalogCanonicalRow>> CanonicalRows(ReferenceCatalogData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new Dictionary<string, IReadOnlyList<ReferenceCatalogCanonicalRow>>(StringComparer.Ordinal)
        {
            [GeographicRegionsTable] = [.. data.GeographicRegions.Select(r => Row(r.GeographicRegionId,
                ("display_sort_order", V.Of(r.DisplaySortOrder)), ("is_region_active", V.Of(r.IsRegionActive)), ("legacy_region_code", V.Of(r.LegacyRegionCode)),
                ("region_code", V.Of(r.RegionCode)), ("top_level_choice_sort_order", V.Of(r.TopLevelChoiceSortOrder))))],
            [CountriesTable] = [.. data.Countries.Select(c => Row(c.CountryId,
                ("country_code", V.Of(c.CountryCode)), ("display_sort_order", V.Of(c.DisplaySortOrder)), ("geographic_region_id", V.Of(c.GeographicRegionId)),
                ("is_country_active", V.Of(c.IsCountryActive)), ("top_level_choice_sort_order", V.Of(c.TopLevelChoiceSortOrder))))],
            [AdministrativeDivisionsTable] = [.. data.AdministrativeDivisions.Select(d => Row(d.AdministrativeDivisionId,
                ("country_id", V.Of(d.CountryId)), ("display_sort_order", V.Of(d.DisplaySortOrder)), ("division_code", V.Of(d.DivisionCode)),
                ("division_type_name", V.Of(d.DivisionTypeName)), ("is_division_active", V.Of(d.IsDivisionActive))))],
            [SupportedLanguagesTable] = [.. data.SupportedLanguages.Select(l => Row(l.SupportedLanguageId,
                ("display_sort_order", V.Of(l.DisplaySortOrder)), ("is_interface_language", V.Of(l.IsInterfaceLanguage)), ("is_language_active", V.Of(l.IsLanguageActive)),
                ("language_code", V.Of(l.LanguageCode)), ("native_language_name", V.Of(l.NativeLanguageName))))],
            [TimeZoneCatalogTable] = [.. data.TimeZones.Select(z => Row(z.TimeZoneCatalogId,
                ("iana_time_zone_id", V.Of(z.IanaTimeZoneId)), ("is_time_zone_active", V.Of(z.IsTimeZoneActive)), ("time_zone_sort_order", V.Of(z.TimeZoneSortOrder))))],
            [TimeZoneGeographicMappingsTable] = [.. data.TimeZoneGeographicMappings.Select(m => Row(m.TimeZoneGeographicMappingId,
                ("country_id", V.Of(m.CountryId)), ("geographic_region_id", V.Of(m.GeographicRegionId)), ("mapping_sort_order", V.Of(m.MappingSortOrder)),
                ("mapping_source_name", V.Of(m.MappingSourceName)), ("time_zone_catalog_id", V.Of(m.TimeZoneCatalogId))))],
            [DateFormatPresetsTable] = [.. data.DateFormatPresets.Select(p => Row(p.DateFormatPresetId,
                ("date_format_preset_key", V.Of(p.DateFormatPresetKey)), ("date_hour_cycle_code", V.Of(p.DateHourCycleCode)), ("date_month_style_name", V.Of(p.DateMonthStyleName)),
                ("display_sort_order", V.Of(p.DisplaySortOrder)), ("intl_locale_tag", V.Of(p.IntlLocaleTag)), ("is_preset_active", V.Of(p.IsPresetActive))))],
            [NumberFormatPresetsTable] = [.. data.NumberFormatPresets.Select(p => Row(p.NumberFormatPresetId,
                ("display_sort_order", V.Of(p.DisplaySortOrder)), ("intl_locale_tag", V.Of(p.IntlLocaleTag)), ("is_preset_active", V.Of(p.IsPresetActive)),
                ("number_example_text", V.Of(p.NumberExampleText)), ("number_format_preset_key", V.Of(p.NumberFormatPresetKey))))],
            [ReferenceCatalogNamesTable] = [.. data.Names.Select(n => Row(n.ReferenceCatalogNameId,
                [.. TypedReferenceColumns(n, includeListAndField: false), ("language_code", V.Of(n.LanguageCode)), ("localized_display_name", V.Of(n.LocalizedDisplayName))]))],
            [OptionGeographicAffinitiesTable] = [.. data.GlobalAffinities.Select(a => Row(a.OptionGeographicAffinityId,
                [.. TypedReferenceColumns(a, includeListAndField: true), ("affinity_basis_text", V.Of(a.AffinityBasisText)), ("affinity_country_id", V.Of(a.AffinityCountryId)),
                    ("affinity_geographic_region_id", V.Of(a.AffinityGeographicRegionId)), ("affinity_priority", V.Of(a.AffinityPriority)), ("affinity_revision", V.Of(a.AffinityRevision)),
                    ("tenant_id", V.Of(a.TenantId))]))],
            [OptionListsTable] = [.. data.GlobalLists.Select(l => Row(l.OptionListId,
                ("global_list_key", V.Of(l.GlobalListKey)), ("lifecycle_status", V.Of(l.LifecycleStatus)), ("list_scope_name", V.Of(l.ListScopeName)),
                ("option_list_description", V.Of(l.OptionListDescription)), ("option_list_name", V.Of(l.OptionListName)), ("option_list_revision", V.Of(l.OptionListRevision)),
                ("tenant_id", V.Of(l.TenantId))))],
            [OptionListItemsTable] = [.. data.GlobalListItems.Select(i => Row(i.OptionListItemId,
                ("administrative_division_id", V.Of(i.AdministrativeDivisionId)), ("country_id", V.Of(i.CountryId)), ("is_active", V.Of(i.IsActive)),
                ("option_display_text", V.Of(i.OptionDisplayText)), ("option_key", V.Of(i.OptionKey)), ("option_list_id", V.Of(i.OptionListId)),
                ("option_sort_order", V.Of(i.OptionSortOrder))))],
            [ListOptionDependenciesTable] = [.. data.GlobalDependencies.Select(d => Row(d.ListOptionDependencyId,
                ("child_option_list_item_id", V.Of(d.ChildOptionListItemId)), ("dependency_revision", V.Of(d.DependencyRevision)),
                ("dependency_sort_order", V.Of(d.DependencySortOrder)), ("parent_option_list_item_id", V.Of(d.ParentOptionListItemId)),
                ("row_version_state_name", V.Of(d.RowVersionStateName)), ("tenant_id", V.Of(d.TenantId))))],
        };
    }

    private static (string, ReferenceCatalogValue)[] TypedReferenceColumns(ICatalogTypedReference row, bool includeListAndField)
    {
        var columns = new List<(string, ReferenceCatalogValue)>
        {
            ("administrative_division_id", V.Of(row.AdministrativeDivisionId)),
            ("catalog_type_key", V.Of(row.CatalogTypeKey)),
            ("country_id", V.Of(row.CountryId)),
            ("date_format_preset_id", V.Of(row.DateFormatPresetId)),
            ("geographic_region_id", V.Of(row.GeographicRegionId)),
            ("number_format_preset_id", V.Of(row.NumberFormatPresetId)),
            ("supported_language_id", V.Of(row.SupportedLanguageId)),
            ("time_zone_catalog_id", V.Of(row.TimeZoneCatalogId)),
        };
        if (includeListAndField)
        {
            columns.Add(("option_list_item_id", V.Of(row.OptionListItemId)));
        }

        return [.. columns];
    }

    private static ReferenceCatalogCanonicalRow Row(Guid primaryKey, params (string Name, ReferenceCatalogValue Value)[] columns) =>
        new(primaryKey, columns.ToDictionary(c => c.Name, c => c.Value, StringComparer.Ordinal));

    private static class V
    {
        public static ReferenceCatalogValue Of(bool value) => ReferenceCatalogValue.Of(value);

        public static ReferenceCatalogValue Of(int value) => ReferenceCatalogValue.Of((int?)value);

        public static ReferenceCatalogValue Of(int? value) => ReferenceCatalogValue.Of(value);

        public static ReferenceCatalogValue Of(long value) => ReferenceCatalogValue.Of(value);

        public static ReferenceCatalogValue Of(Guid value) => ReferenceCatalogValue.Of((Guid?)value);

        public static ReferenceCatalogValue Of(Guid? value) => ReferenceCatalogValue.Of(value);

        public static ReferenceCatalogValue Of(string? value) => ReferenceCatalogValue.Of(value);
    }
}
