using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using EnterpriseForms.Integrity.Catalogs;

namespace AuthorizationAuthority.Application.Features.OrganizationCatalogs;

/// <summary>
/// Phase C14b (design §3.8; CLAUDE.md §4F keys): which Authority permission a change to each head needs. The permissions are the SpiceDB
/// <c>organization</c> permissions of the same names and all derive from <c>organization_owner</c> only, exactly like
/// <c>manage_configuration</c>; the command path evaluates them from the desired-state graph under the organization lock (the same
/// source the SpiceDB projection is built from). System administrators, designers and security auditors hold none of them.
/// </summary>
public static class OrganizationCatalogPermissions
{
    public const string ManageSettings = "manage_organization_settings";
    public const string ManageCatalog = "manage_organization_catalog";
    public const string ManageLocalization = "manage_organization_localization";

    /// <summary>The heads whose bodies the cross-head invariants read (a move of any of them re-checks the invariants).</summary>
    public static readonly IReadOnlyList<string> InvariantHeads =
    [
        OrganizationCatalogTypeKeys.Region, OrganizationCatalogTypeKeys.Country, OrganizationCatalogTypeKeys.TimeZone, OrganizationCatalogTypeKeys.Language,
        OrganizationCatalogTypeKeys.DateFormat, OrganizationCatalogTypeKeys.NumberFormat, OrganizationCatalogTypeKeys.ListOption,
        OrganizationCatalogTypeKeys.OrganizationDefaults, OrganizationCatalogTypeKeys.ListDependency,
    ];

    public static bool AffectsInvariants(string key) => InvariantHeads.Contains(key, StringComparer.Ordinal);

    /// <summary>
    /// LANGUAGE policies need <c>manage_organization_localization</c>; ORGANIZATION_DEFAULTS needs <c>manage_organization_settings</c> for
    /// its settings defaults, additionally <c>…localization</c> when the default language changes and <c>…catalog</c> when the list
    /// configurations change; every other head needs <c>manage_organization_catalog</c>.
    /// </summary>
    public static IReadOnlyList<string> Required(string key, OrganizationCatalogBodyV1? previous, OrganizationCatalogBodyV1 candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        switch (key)
        {
            case OrganizationCatalogTypeKeys.Language:
                return [ManageLocalization];
            case OrganizationCatalogTypeKeys.OrganizationDefaults:
                var required = new List<string>();
                var before = previous?.OrganizationDefaults ?? OrganizationCatalogBodies.SystemDefaults;
                var after = candidate.OrganizationDefaults ?? OrganizationCatalogBodies.SystemDefaults;
                if (before with { DefaultLanguageCode = after.DefaultLanguageCode } != after || (previous?.OrganizationDefaults is null) != (candidate.OrganizationDefaults is null))
                {
                    required.Add(ManageSettings);
                }

                if (!string.Equals(before.DefaultLanguageCode, after.DefaultLanguageCode, StringComparison.Ordinal))
                {
                    required.Add(ManageLocalization);
                }

                if (!SameRows(previous?.ListConfigurations, candidate.ListConfigurations))
                {
                    required.Add(ManageCatalog);
                }

                return required.Count == 0 ? [ManageSettings] : required;
            default:
                return [ManageCatalog];
        }
    }

    /// <summary>Review m-3: the permission whose holders (besides the business workload) may read a head's body.</summary>
    public static string ReadPermission(string key) => key switch
    {
        OrganizationCatalogTypeKeys.Language => ManageLocalization,
        OrganizationCatalogTypeKeys.OrganizationDefaults => ManageSettings,
        _ => ManageCatalog,
    };

    /// <summary>Evaluates one catalogue permission from the desired-state graph (organization owners only; see the class remarks).</summary>
    public static bool Holds(DesiredStateGraph graph, Guid organizationId, Guid userId, string permission)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return permission switch
        {
            ManageSettings or ManageCatalog or ManageLocalization => graph.HasOrganizationRole(organizationId, userId, OrganizationRoleNames.OrganizationOwner),
            _ => false,
        };
    }

    private static bool SameRows<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) => (a ?? []).ToHashSet().SetEquals(b ?? []);
}
