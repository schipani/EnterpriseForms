using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Contracts.V1;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Catalogs;

namespace AuthorizationAuthority.Application.Features.OrganizationCatalogs;

/// <summary>
/// Phase C14b: maps wire bodies to the shared organization-catalog/v1 model, computes the Authority's own digest and holds the
/// cross-head invariants the Authority can check from bodies alone (design §3.2, delta-review M6; orchestrator protocol item 3).
/// </summary>
public static class OrganizationCatalogBodies
{
    /// <summary>The business system defaults applied when an organization has no settings row (design §1.1).</summary>
    public static readonly CatalogOrganizationDefaultsRowV1 SystemDefaults = new("CA", null, "America/Toronto", "en", "iso-24h", "en-ca");

    /// <summary>The translation fallback language that can never be disabled (§4G, design §3.10).</summary>
    public const string FallbackLanguageCode = "en";

    public static OrganizationCatalogBodyV1 ToModel(OrganizationCatalogBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return new OrganizationCatalogBodyV1(
            body.CatalogTypeKey,
            body.OptionPolicies?.Select(p => p is null ? null! : new CatalogOptionPolicyRowV1(p.CatalogOptionId, p.IsOptionEnabled, p.CatalogOptionKey, p.FormDefinitionId)).ToList(),
            body.OptionAffinities?.Select(a => a is null ? null! : new CatalogOptionAffinityRowV1(a.OptionGeographicAffinityId, a.CatalogTypeKey, a.CatalogOptionId, a.CountryId, a.GeographicRegionId, a.AffinityPriority)).ToList(),
            body.ListConfigurations?.Select(c => c is null ? null! : new CatalogListConfigurationRowV1(c.OrganizationListConfigurationId, c.OptionListId, c.IsListEnabled, c.DefaultOptionListItemId)).ToList(),
            body.ListDependencies?.Select(d => d is null ? null! : new CatalogListDependencyRowV1(d.ListOptionDependencyId, d.ParentOptionListItemId, d.ChildOptionListItemId, d.DependencySortOrder)).ToList(),
            body.OrganizationDefaults is { } d
                ? new CatalogOrganizationDefaultsRowV1(d.DefaultCountryCode, d.DefaultRegionId, d.DefaultIanaTimeZoneId, d.DefaultLanguageCode, d.DefaultDateFormatPresetKey, d.DefaultNumberFormatPresetKey)
                : null);
    }

    /// <summary>The canonical stored and journalled form of a body: sorted rows, empty sections as empty arrays (the wire shape).</summary>
    public static OrganizationCatalogBody Normalize(OrganizationCatalogBodyV1 model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OrganizationCatalogBody(
            model.CatalogTypeKey,
            (model.OptionPolicies ?? []).OrderBy(p => p.CatalogOptionId.ToString("D"), StringComparer.Ordinal).Select(p => new CatalogOptionPolicyRow(p.CatalogOptionId, p.IsOptionEnabled, p.CatalogOptionKey, p.FormDefinitionId)).ToList(),
            (model.OptionAffinities ?? []).OrderBy(a => a.OptionGeographicAffinityId.ToString("D"), StringComparer.Ordinal).Select(a => new CatalogOptionAffinityRow(a.OptionGeographicAffinityId, a.CatalogTypeKey, a.CatalogOptionId, a.CountryId, a.GeographicRegionId, a.AffinityPriority)).ToList(),
            (model.ListConfigurations ?? []).OrderBy(c => c.OrganizationListConfigurationId.ToString("D"), StringComparer.Ordinal).Select(c => new CatalogListConfigurationRow(c.OrganizationListConfigurationId, c.OptionListId, c.IsListEnabled, c.DefaultOptionListItemId)).ToList(),
            (model.ListDependencies ?? []).OrderBy(d => d.ListOptionDependencyId.ToString("D"), StringComparer.Ordinal).Select(d => new CatalogListDependencyRow(d.ListOptionDependencyId, d.ParentOptionListItemId, d.ChildOptionListItemId, d.DependencySortOrder)).ToList(),
            model.OrganizationDefaults is { } d
                ? new CatalogOrganizationDefaultsRow(d.DefaultCountryCode, d.DefaultRegionId, d.DefaultIanaTimeZoneId, d.DefaultLanguageCode, d.DefaultDateFormatPresetKey, d.DefaultNumberFormatPresetKey)
                : null);
    }

    /// <summary>Validates and digests a body; a malformed body is 422 <c>CATALOG_BODY_INVALID</c> (never normalized into validity).</summary>
    public static byte[] Digest(Guid organizationId, OrganizationCatalogBodyV1 model)
    {
        try
        {
            return OrganizationCatalogDigestV1.Digest(organizationId, model);
        }
        catch (IntegrityFormatException ex)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.BodyInvalid, 422, false, ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.BodyInvalid, 422, false, ex.Message);
        }
    }

    public static OrganizationCatalogBodyV1 Parse(string bodyJson) =>
        ToModel(System.Text.Json.JsonSerializer.Deserialize<OrganizationCatalogBody>(bodyJson, CanonicalJson.Options) ?? throw new InvalidOperationException("stored catalogue body is empty"));

    /// <summary>
    /// The cross-head invariants checkable from the effective bodies (candidate if moved, else the in-force body): every organization
    /// default (settings defaults, or the system defaults without a settings row) is not disabled in its type; <c>en</c> is not disabled;
    /// every list configuration default item is not disabled; organization list dependencies are acyclic. Mandatory catalogues (country,
    /// zone, date and number presets) therefore always keep at least their enabled default.
    /// </summary>
    public static void RequireInvariants(IReadOnlyDictionary<string, OrganizationCatalogBodyV1> effective, IReadOnlyList<ReferenceListDependency>? referenceDependencies = null)
    {
        ArgumentNullException.ThrowIfNull(effective);
        IEnumerable<CatalogOptionPolicyRowV1> Disabled(string type) => effective.TryGetValue(type, out var body) ? (body.OptionPolicies ?? []).Where(p => !p.IsOptionEnabled) : [];
        bool KeyDisabled(string type, string key) => Disabled(type).Any(p => string.Equals(p.CatalogOptionKey, key, StringComparison.Ordinal));

        if (KeyDisabled(OrganizationCatalogTypeKeys.Language, FallbackLanguageCode))
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.FallbackLanguageRequired, 422, false, "en is the translation fallback and stays enabled");
        }

        if (effective.TryGetValue(OrganizationCatalogTypeKeys.OrganizationDefaults, out var defaultsBody))
        {
            var defaults = defaultsBody.OrganizationDefaults ?? SystemDefaults;
            if (KeyDisabled(OrganizationCatalogTypeKeys.Country, defaults.DefaultCountryCode)
                || KeyDisabled(OrganizationCatalogTypeKeys.TimeZone, defaults.DefaultIanaTimeZoneId)
                || KeyDisabled(OrganizationCatalogTypeKeys.Language, defaults.DefaultLanguageCode)
                || KeyDisabled(OrganizationCatalogTypeKeys.DateFormat, defaults.DefaultDateFormatPresetKey)
                || KeyDisabled(OrganizationCatalogTypeKeys.NumberFormat, defaults.DefaultNumberFormatPresetKey)
                || (defaults.DefaultRegionId is { } region && Disabled(OrganizationCatalogTypeKeys.Region).Any(p => p.CatalogOptionId == region)))
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.DefaultDisabled, 422, false, "an organization default would be disabled; replace it in the same command");
            }

            var disabledItems = Disabled(OrganizationCatalogTypeKeys.ListOption).Select(p => p.CatalogOptionId).ToHashSet();
            if ((defaultsBody.ListConfigurations ?? []).Any(c => c.DefaultOptionListItemId is { } item && disabledItems.Contains(item)))
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.DefaultDisabled, 422, false, "a list default would be disabled; replace it in the same command");
            }
        }

        // Review m-12: the cycle check includes the global (reference) edges the business supplied from the verified reference snapshot.
        var edges = (effective.TryGetValue(OrganizationCatalogTypeKeys.ListDependency, out var dependencies) ? dependencies.ListDependencies ?? [] : [])
            .Select(d => (d.ParentOptionListItemId, d.ChildOptionListItemId))
            .Concat((referenceDependencies ?? []).Where(r => r is not null).Select(r => (r.ParentOptionListItemId, r.ChildOptionListItemId)))
            .ToList();
        if (HasCycle(edges))
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.DependencyCycle, 422, false, "organization list dependencies form a cycle");
        }
    }

    private static bool HasCycle(List<(Guid Parent, Guid Child)> dependencies)
    {
        var children = dependencies.GroupBy(d => d.Parent).ToDictionary(g => g.Key, g => g.Select(d => d.Child).ToList());
        var state = new Dictionary<Guid, int>(); // 1 = on the path, 2 = done
        foreach (var start in children.Keys)
        {
            if (state.ContainsKey(start))
            {
                continue;
            }

            var stack = new Stack<(Guid Node, int Next)>();
            stack.Push((start, 0));
            state[start] = 1;
            while (stack.Count > 0)
            {
                var (node, next) = stack.Pop();
                var list = children.TryGetValue(node, out var c) ? c : [];
                if (next < list.Count)
                {
                    stack.Push((node, next + 1));
                    var child = list[next];
                    if (state.TryGetValue(child, out var s))
                    {
                        if (s == 1)
                        {
                            return true;
                        }

                        continue;
                    }

                    state[child] = 1;
                    stack.Push((child, 0));
                }
                else
                {
                    state[node] = 2;
                }
            }
        }

        return false;
    }
}
