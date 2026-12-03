using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;

/// <summary>One reference entry as every picker and validator sees it (type, typed id, stable key, persisted sort order, global activity).</summary>
public sealed record ReferenceEntry(string CatalogTypeKey, Guid EntryId, string Key, int DatabaseSortOrder, bool IsGloballyActive, string? ParentKey = null, int? TopLevelChoiceSortOrder = null);

/// <summary>
/// Phase C14b (WP-0 §3.1, OD-C14b-1 A): the immutable, verified in-memory reference catalogue. Built once from the rows the server loaded;
/// every table digest is recomputed and compared with the build-compiled <c>ReferenceCatalogSeed.Digests</c>. A table that does not match
/// makes every catalogue type that depends on it unverified (fail closed for that type only, <c>CATALOG_INTEGRITY_UNVERIFIED</c>); its rows are
/// never served. No decision ever reads the live reference tables: consumers use this snapshot only.
/// </summary>
public sealed class ReferenceCatalogSnapshot
{
    // Tables each type's availability depends on (names are labels; affinities only order lookups, see LookupTablesOf).
    private static readonly Dictionary<string, string[]> AvailabilityTables = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [CatalogTypeKeys.Region] = [ReferenceCatalogDigests.GeographicRegionsTable],
        [CatalogTypeKeys.Country] = [ReferenceCatalogDigests.CountriesTable, ReferenceCatalogDigests.GeographicRegionsTable],
        [CatalogTypeKeys.AdministrativeDivision] = [ReferenceCatalogDigests.AdministrativeDivisionsTable, ReferenceCatalogDigests.CountriesTable],
        [CatalogTypeKeys.TimeZone] = [ReferenceCatalogDigests.TimeZoneCatalogTable],
        [CatalogTypeKeys.Language] = [ReferenceCatalogDigests.SupportedLanguagesTable],
        [CatalogTypeKeys.DateFormat] = [ReferenceCatalogDigests.DateFormatPresetsTable],
        [CatalogTypeKeys.NumberFormat] = [ReferenceCatalogDigests.NumberFormatPresetsTable],
        [CatalogTypeKeys.ListOption] = [ReferenceCatalogDigests.OptionListsTable, ReferenceCatalogDigests.OptionListItemsTable],
        [CatalogTypeKeys.FieldOption] = [],
        [CatalogHeadKeys.ListDependency] = [ReferenceCatalogDigests.ListOptionDependenciesTable, ReferenceCatalogDigests.OptionListItemsTable],
        [CatalogHeadKeys.OrganizationDefaults] = [],
        [CatalogHeadKeys.OptionAffinity] = [ReferenceCatalogDigests.OptionGeographicAffinitiesTable],
    };

    private readonly HashSet<string> unverifiedTables;
    private readonly Dictionary<(string Type, Guid Id), ReferenceEntry> entriesById = [];
    private readonly Dictionary<(string Type, string Key), ReferenceEntry> entriesByKey = [];
    private readonly Dictionary<(string Type, Guid Id, string Language), string> names = [];

    public ReferenceCatalogSnapshot(ReferenceCatalogData data, IReadOnlyDictionary<string, string> expectedDigests, string catalogVersion)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(expectedDigests);
        CatalogVersion = catalogVersion;
        IReadOnlyDictionary<string, string> actual;
        try
        {
            actual = ReferenceCatalogDigests.Compute(data);
        }
        catch (ReferenceCatalogFormatException)
        {
            // A row that cannot even be encoded (non-NFC text, duplicate key) taints the whole snapshot.
            actual = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        unverifiedTables = [.. ReferenceCatalogDigests.Tables.Where(t => !actual.TryGetValue(t, out var a) || !expectedDigests.TryGetValue(t, out var e) || !string.Equals(a, e, StringComparison.Ordinal))];
        ComputedDigests = actual;

        // Only verified tables contribute rows (a tampered row is never served).
        bool Ok(string table) => !unverifiedTables.Contains(table);
        var regionCodes = Ok(ReferenceCatalogDigests.GeographicRegionsTable) ? data.GeographicRegions.ToDictionary(r => r.GeographicRegionId, r => r.RegionCode) : [];
        var countryCodes = Ok(ReferenceCatalogDigests.CountriesTable) ? data.Countries.ToDictionary(c => c.CountryId, c => c.CountryCode) : [];
        if (Ok(ReferenceCatalogDigests.GeographicRegionsTable))
        {
            Regions = data.GeographicRegions;
            foreach (var r in data.GeographicRegions)
            {
                Add(new ReferenceEntry(CatalogTypeKeys.Region, r.GeographicRegionId, r.RegionCode, r.DisplaySortOrder, r.IsRegionActive, null, r.TopLevelChoiceSortOrder));
            }
        }

        if (Ok(ReferenceCatalogDigests.CountriesTable))
        {
            Countries = data.Countries;
            foreach (var c in data.Countries)
            {
                Add(new ReferenceEntry(CatalogTypeKeys.Country, c.CountryId, c.CountryCode, c.DisplaySortOrder, c.IsCountryActive, c.GeographicRegionId is { } region && regionCodes.TryGetValue(region, out var code) ? code : null, c.TopLevelChoiceSortOrder));
            }
        }

        if (Ok(ReferenceCatalogDigests.AdministrativeDivisionsTable))
        {
            AdministrativeDivisions = data.AdministrativeDivisions;
            foreach (var d in data.AdministrativeDivisions)
            {
                Add(new ReferenceEntry(CatalogTypeKeys.AdministrativeDivision, d.AdministrativeDivisionId, d.DivisionCode, d.DisplaySortOrder, d.IsDivisionActive, countryCodes.GetValueOrDefault(d.CountryId)));
            }
        }

        if (Ok(ReferenceCatalogDigests.TimeZoneCatalogTable))
        {
            TimeZones = data.TimeZones;
            foreach (var z in data.TimeZones)
            {
                Add(new ReferenceEntry(CatalogTypeKeys.TimeZone, z.TimeZoneCatalogId, z.IanaTimeZoneId, z.TimeZoneSortOrder, z.IsTimeZoneActive));
            }
        }

        if (Ok(ReferenceCatalogDigests.TimeZoneGeographicMappingsTable))
        {
            TimeZoneMappings = data.TimeZoneGeographicMappings;
        }

        if (Ok(ReferenceCatalogDigests.SupportedLanguagesTable))
        {
            Languages = data.SupportedLanguages;
            foreach (var l in data.SupportedLanguages)
            {
                Add(new ReferenceEntry(CatalogTypeKeys.Language, l.SupportedLanguageId, l.LanguageCode, l.DisplaySortOrder, l.IsLanguageActive));
            }
        }

        if (Ok(ReferenceCatalogDigests.DateFormatPresetsTable))
        {
            DatePresets = data.DateFormatPresets;
            foreach (var p in data.DateFormatPresets)
            {
                Add(new ReferenceEntry(CatalogTypeKeys.DateFormat, p.DateFormatPresetId, p.DateFormatPresetKey, p.DisplaySortOrder, p.IsPresetActive));
            }
        }

        if (Ok(ReferenceCatalogDigests.NumberFormatPresetsTable))
        {
            NumberPresets = data.NumberFormatPresets;
            foreach (var p in data.NumberFormatPresets)
            {
                Add(new ReferenceEntry(CatalogTypeKeys.NumberFormat, p.NumberFormatPresetId, p.NumberFormatPresetKey, p.DisplaySortOrder, p.IsPresetActive));
            }
        }

        if (Ok(ReferenceCatalogDigests.ReferenceCatalogNamesTable))
        {
            foreach (var n in data.Names)
            {
                if (CatalogTypedReferences.Read(n) is { } reference)
                {
                    names[(reference.CatalogTypeKey, reference.EntryId, n.LanguageCode)] = n.LocalizedDisplayName;
                }
            }
        }

        if (Ok(ReferenceCatalogDigests.OptionGeographicAffinitiesTable))
        {
            GlobalAffinities = data.GlobalAffinities;
        }

        if (Ok(ReferenceCatalogDigests.OptionListsTable) && Ok(ReferenceCatalogDigests.OptionListItemsTable))
        {
            GlobalLists = data.GlobalLists;
            GlobalListItems = data.GlobalListItems;
        }

        if (Ok(ReferenceCatalogDigests.ListOptionDependenciesTable) && Ok(ReferenceCatalogDigests.OptionListItemsTable))
        {
            GlobalDependencies = data.GlobalDependencies;
        }

        GlobalListItemsById = GlobalListItems.ToDictionary(i => i.OptionListItemId);
        GlobalListsById = GlobalLists.ToDictionary(l => l.OptionListId);
    }

    public string CatalogVersion { get; }

    /// <summary>The digests the server recomputed (diagnostics only).</summary>
    public IReadOnlyDictionary<string, string> ComputedDigests { get; }

    /// <summary>Tables whose recomputed digest did not equal the compiled one.</summary>
    public IReadOnlyCollection<string> UnverifiedTables => unverifiedTables;

    public bool IsFullyVerified => unverifiedTables.Count == 0;

    public IReadOnlyList<GeographicRegion> Regions { get; } = [];

    public IReadOnlyList<Country> Countries { get; } = [];

    public IReadOnlyList<AdministrativeDivision> AdministrativeDivisions { get; } = [];

    public IReadOnlyList<CatalogTimeZone> TimeZones { get; } = [];

    public IReadOnlyList<TimeZoneGeographicMapping> TimeZoneMappings { get; } = [];

    public IReadOnlyList<SupportedLanguage> Languages { get; } = [];

    public IReadOnlyList<DateFormatPreset> DatePresets { get; } = [];

    public IReadOnlyList<NumberFormatPreset> NumberPresets { get; } = [];

    public IReadOnlyList<OptionGeographicAffinity> GlobalAffinities { get; } = [];

    public IReadOnlyList<OptionList> GlobalLists { get; } = [];

    public IReadOnlyList<OptionListItem> GlobalListItems { get; } = [];

    public IReadOnlyList<ListOptionDependency> GlobalDependencies { get; } = [];

    public IReadOnlyDictionary<Guid, OptionListItem> GlobalListItemsById { get; }

    public IReadOnlyDictionary<Guid, OptionList> GlobalListsById { get; }

    /// <summary>True when every table the type's AVAILABILITY depends on verified (labels and ordering are separate, see <see cref="IsLookupVerified"/>).</summary>
    public bool IsTypeVerified(string catalogTypeKey) =>
        AvailabilityTables.TryGetValue(catalogTypeKey, out var tables) && tables.All(t => !unverifiedTables.Contains(t));

    /// <summary>A picker lookup additionally needs verified names (labels), affinities (ordering) and, for zones, the geographic mappings.</summary>
    public bool IsLookupVerified(string catalogTypeKey)
    {
        if (!IsTypeVerified(catalogTypeKey) || unverifiedTables.Contains(ReferenceCatalogDigests.OptionGeographicAffinitiesTable))
        {
            return false;
        }

        if (CatalogTypeKeys.Named.Contains(catalogTypeKey, StringComparer.Ordinal) && unverifiedTables.Contains(ReferenceCatalogDigests.ReferenceCatalogNamesTable))
        {
            return false;
        }

        return catalogTypeKey != CatalogTypeKeys.TimeZone || !unverifiedTables.Contains(ReferenceCatalogDigests.TimeZoneGeographicMappingsTable);
    }

    public ReferenceEntry? Find(string catalogTypeKey, Guid entryId) => entriesById.GetValueOrDefault((catalogTypeKey, entryId));

    public ReferenceEntry? FindByKey(string catalogTypeKey, string? key) => key is null ? null : entriesByKey.GetValueOrDefault((catalogTypeKey, key));

    /// <summary>Every entry of a reference type (any global activity).</summary>
    public IEnumerable<ReferenceEntry> EntriesOf(string catalogTypeKey) => entriesById.Values.Where(e => e.CatalogTypeKey == catalogTypeKey);

    /// <summary>
    /// The localized display name in <paramref name="languageCode"/>, following the §4F chain: the exact tag, its base language, English,
    /// then the stable key. Returns the label and the language it is in (null for the key fallback).
    /// </summary>
    public (string Label, string? LanguageCode) Label(string catalogTypeKey, Guid entryId, string? languageCode, string fallbackKey)
    {
        foreach (var candidate in LanguageChain(languageCode))
        {
            if (names.TryGetValue((catalogTypeKey, entryId, candidate), out var name))
            {
                return (name, candidate);
            }
        }

        return (fallbackKey, null);
    }

    /// <summary>Countries whose OWN zones include the zone (tzdb zone.tab; zone1970-only mappings create no affinity, m9).</summary>
    public IEnumerable<Guid> AffinityCountriesOfZone(Guid timeZoneCatalogId) =>
        TimeZoneMappings.Where(m => m.TimeZoneCatalogId == timeZoneCatalogId && m.CountryId is not null && TimeZoneMappingSources.CreatesAffinity(m.MappingSourceName)).Select(m => m.CountryId!.Value);

    /// <summary>Every country a zone maps to (any source), for display.</summary>
    public IEnumerable<string> CountryCodesOfZone(Guid timeZoneCatalogId) =>
        TimeZoneMappings.Where(m => m.TimeZoneCatalogId == timeZoneCatalogId && m.CountryId is not null)
            .OrderBy(m => m.MappingSortOrder).ThenBy(m => m.CountryId)
            .Select(m => Find(CatalogTypeKeys.Country, m.CountryId!.Value)?.Key).OfType<string>().Distinct(StringComparer.Ordinal);

    public static IEnumerable<string> LanguageChain(string? languageCode)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(languageCode))
        {
            if (seen.Add(languageCode))
            {
                yield return languageCode;
            }

            var dash = languageCode.IndexOf('-', StringComparison.Ordinal);
            if (dash > 0 && seen.Add(languageCode[..dash]))
            {
                yield return languageCode[..dash];
            }
        }

        if (seen.Add("en"))
        {
            yield return "en";
        }
    }

    private void Add(ReferenceEntry entry)
    {
        entriesById[(entry.CatalogTypeKey, entry.EntryId)] = entry;
        entriesByKey[(entry.CatalogTypeKey, entry.Key)] = entry;
    }
}
