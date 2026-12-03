using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.State;

/// <summary>
/// Phase C14b (WP-0 §3.7.1): builds the canonical <c>organization-catalog/v1</c> body of one head from the organization's business rows,
/// exactly as the Authority journals it (complete body, never a delta). Reference-type policy rows carry the entry's natural key from the
/// VERIFIED reference snapshot; FIELD_OPTION rows carry the option's form. A row that cannot be encoded (unknown entry, missing form) makes
/// the digest unavailable, which every caller treats as a mismatch (fail closed). Keyed rows carry their canonical identifier (review B-3: a
/// rebuilt row version has a fresh id and carries the body's identifier as its canonical id).
/// </summary>
public static class OrganizationCatalogBodyBuilder
{
    public static OrganizationCatalogBodyV1 Build(string headKey, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(reference);
        return headKey switch
        {
            CatalogHeadKeys.OrganizationDefaults => new OrganizationCatalogBodyV1(headKey,
                ListConfigurations: [.. rows.ListConfigurations.Select(c => new CatalogListConfigurationRowV1(c.DigestOrganizationListConfigurationId, c.OptionListId, c.IsListEnabled, c.DefaultOptionListItemId))],
                OrganizationDefaults: rows.Setting is { } s ? new CatalogOrganizationDefaultsRowV1(s.DefaultCountryCode, s.DefaultRegionId, s.DefaultIanaTimeZoneId, s.DefaultLanguageCode, s.DefaultDateFormatPresetKey, s.DefaultNumberFormatPresetKey) : null),
            CatalogHeadKeys.ListDependency => new OrganizationCatalogBodyV1(headKey,
                ListDependencies: [.. rows.Dependencies.Select(d => new CatalogListDependencyRowV1(d.DigestListOptionDependencyId, d.ParentOptionListItemId, d.ChildOptionListItemId, d.DependencySortOrder))]),
            CatalogHeadKeys.OptionAffinity => new OrganizationCatalogBodyV1(headKey,
                OptionAffinities: [.. rows.Affinities.Select(a => new CatalogOptionAffinityRowV1(a.DigestOptionGeographicAffinityId, a.CatalogTypeKey, CatalogTypedReferences.Read(a)?.EntryId ?? Guid.Empty, a.AffinityCountryId, a.AffinityGeographicRegionId, a.AffinityPriority))]),
            _ when CatalogTypeKeys.IsKnown(headKey) => new OrganizationCatalogBodyV1(headKey,
                OptionPolicies: [.. rows.Policies.Where(p => p.CatalogTypeKey == headKey).Select(p => PolicyRow(headKey, p, rows, reference))]),
            _ => throw new ArgumentException("unknown head key", nameof(headKey)),
        };
    }

    /// <summary>The digest of the body (lower-case hex), or null when the rows cannot be encoded (treated as a mismatch).</summary>
    public static string? TryDigestHex(Guid organizationId, OrganizationCatalogBodyV1 body)
    {
        try
        {
            return OrganizationCatalogDigestV1.DigestHex(organizationId, body);
        }
        catch (IntegrityFormatException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static string? TryDigestHex(string headKey, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference) =>
        TryDigestHex(rows.OrganizationId, Build(headKey, rows, reference));

    private static CatalogOptionPolicyRowV1 PolicyRow(string headKey, OrganizationCatalogOptionPolicy policy, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference)
    {
        var id = CatalogTypedReferences.Read(policy)?.EntryId ?? Guid.Empty;
        if (headKey == CatalogTypeKeys.FieldOption)
        {
            return new CatalogOptionPolicyRowV1(id, policy.IsOptionEnabled, null, rows.PolicyFieldOptions.TryGetValue(id, out var option) ? option.FormDefinitionId : Guid.Empty);
        }

        var key = OrganizationCatalogTypeKeys.ReferenceTypes.Contains(headKey, StringComparer.Ordinal) ? reference.Find(headKey, id)?.Key ?? string.Empty : null;
        return new CatalogOptionPolicyRowV1(id, policy.IsOptionEnabled, key);
    }
}
