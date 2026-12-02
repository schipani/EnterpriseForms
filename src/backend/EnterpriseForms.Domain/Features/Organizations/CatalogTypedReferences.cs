namespace EnterpriseForms.Domain.Features.Organizations;

/// <summary>
/// A row that names one catalogue entry through typed reference columns (§4G "typed policy FKs"): <see cref="CatalogTypeKey"/> plus
/// exactly one non-null reference column, the one <see cref="CatalogTypeKeys.ReferenceColumns"/> assigns to the key.
/// </summary>
public interface ICatalogTypedReference
{
    string CatalogTypeKey { get; set; }

    Guid? GeographicRegionId { get; set; }

    Guid? CountryId { get; set; }

    Guid? AdministrativeDivisionId { get; set; }

    Guid? TimeZoneCatalogId { get; set; }

    Guid? SupportedLanguageId { get; set; }

    Guid? DateFormatPresetId { get; set; }

    Guid? NumberFormatPresetId { get; set; }

    Guid? OptionListItemId { get; set; }

    Guid? FieldOptionId { get; set; }
}

/// <summary>Pure rules over <see cref="ICatalogTypedReference"/> rows (mirrored by the database CHECK constraints).</summary>
public static class CatalogTypedReferences
{
    /// <summary>The reference a row carries, or null when the key is unknown or the row does not carry exactly the matching column.</summary>
    public static CatalogEntryReference? Read(ICatalogTypedReference row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var present = Columns(row).Where(c => c.Id is not null).ToList();
        if (present.Count != 1 || !CatalogTypeKeys.IsKnown(row.CatalogTypeKey) || present[0].Key != row.CatalogTypeKey || present[0].Id == Guid.Empty)
        {
            return null;
        }

        return new CatalogEntryReference(row.CatalogTypeKey, present[0].Id!.Value);
    }

    /// <summary>True when the row carries exactly one typed reference and it matches its key.</summary>
    public static bool HasExactlyOneMatchingReference(ICatalogTypedReference row) => Read(row) is not null;

    /// <summary>Sets the key and exactly the matching column; clears every other reference column.</summary>
    public static void Write(ICatalogTypedReference row, CatalogEntryReference reference)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!reference.IsValid)
        {
            throw new ArgumentException("unknown catalogue type key or empty entry id", nameof(reference));
        }

        row.CatalogTypeKey = reference.CatalogTypeKey;
        row.GeographicRegionId = Pick(CatalogTypeKeys.Region);
        row.CountryId = Pick(CatalogTypeKeys.Country);
        row.AdministrativeDivisionId = Pick(CatalogTypeKeys.AdministrativeDivision);
        row.TimeZoneCatalogId = Pick(CatalogTypeKeys.TimeZone);
        row.SupportedLanguageId = Pick(CatalogTypeKeys.Language);
        row.DateFormatPresetId = Pick(CatalogTypeKeys.DateFormat);
        row.NumberFormatPresetId = Pick(CatalogTypeKeys.NumberFormat);
        row.OptionListItemId = Pick(CatalogTypeKeys.ListOption);
        row.FieldOptionId = Pick(CatalogTypeKeys.FieldOption);

        Guid? Pick(string key) => key == reference.CatalogTypeKey ? reference.EntryId : null;
    }

    /// <summary>
    /// The SQL CHECK that the database applies to a table holding the reference columns of <paramref name="allowedKeys"/> (a table maps
    /// only those columns): the key is one of them, exactly one reference column is set, and it is the column of the key.
    /// </summary>
    public static string CheckConstraintSql(IReadOnlyList<string> allowedKeys)
    {
        ArgumentNullException.ThrowIfNull(allowedKeys);
        var keys = string.Join(",", allowedKeys.Select(k => $"'{k}'"));
        var columns = string.Join(", ", allowedKeys.Select(k => CatalogTypeKeys.ReferenceColumns[k]));
        var matches = string.Join(" AND ", allowedKeys.Select(k => $"(catalog_type_key = '{k}') = ({CatalogTypeKeys.ReferenceColumns[k]} IS NOT NULL)"));
        return $"catalog_type_key IN ({keys}) AND num_nonnulls({columns}) = 1 AND {matches}";
    }

    private static IEnumerable<(string Key, Guid? Id)> Columns(ICatalogTypedReference row) =>
    [
        (CatalogTypeKeys.Region, row.GeographicRegionId),
        (CatalogTypeKeys.Country, row.CountryId),
        (CatalogTypeKeys.AdministrativeDivision, row.AdministrativeDivisionId),
        (CatalogTypeKeys.TimeZone, row.TimeZoneCatalogId),
        (CatalogTypeKeys.Language, row.SupportedLanguageId),
        (CatalogTypeKeys.DateFormat, row.DateFormatPresetId),
        (CatalogTypeKeys.NumberFormat, row.NumberFormatPresetId),
        (CatalogTypeKeys.ListOption, row.OptionListItemId),
        (CatalogTypeKeys.FieldOption, row.FieldOptionId),
    ];
}
