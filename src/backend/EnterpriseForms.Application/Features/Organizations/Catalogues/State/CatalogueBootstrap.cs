using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.State;

/// <summary>The outcome of one bootstrap attempt.</summary>
public enum CatalogueBootstrapOutcome
{
    /// <summary>The Authority registered the heads now.</summary>
    Bootstrapped,

    /// <summary>Another replica (or the worker sweep) bootstrapped the organization first: success (idempotent).</summary>
    AlreadyBootstrapped,

    /// <summary>Refused (production <c>CATALOG_BOOTSTRAP_NOT_PERMITTED</c>, an unregistered organization) or unavailable: stay fail closed.</summary>
    Refused,
}

/// <summary>
/// Phase C14b (WP-0 §3.7.6; re-review CM-2): <c>BootstrapOrganizationCatalogueHeads</c> as the business workload. The request carries the
/// organization's ORGANIZATION_DEFAULTS body (settings row and list configurations; a null defaults row when none exists) and, only when
/// organization rows exist, LIST_DEPENDENCY / OPTION_AFFINITY bodies; the nine policy heads are registered empty by the Authority without
/// reading BusinessDb. Shared by the on-demand path of the state provider and the worker sweep.
/// </summary>
public static class CatalogueBootstrap
{
    public static BootstrapOrganizationCatalogueHeadsRequest Request(Guid organizationId, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(reference);
        return new BootstrapOrganizationCatalogueHeadsRequest(organizationId,
            OrganizationCatalogBodyBuilder.Build(CatalogHeadKeys.OrganizationDefaults, rows, reference),
            rows.Dependencies.Count > 0 ? OrganizationCatalogBodyBuilder.Build(CatalogHeadKeys.ListDependency, rows, reference) : null,
            rows.Affinities.Count > 0 ? OrganizationCatalogBodyBuilder.Build(CatalogHeadKeys.OptionAffinity, rows, reference) : null);
    }

    public static async Task<CatalogueBootstrapOutcome> TryBootstrapAsync(IOrganizationCatalogAuthority authority, Guid organizationId, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authority);
        try
        {
            await authority.BootstrapHeadsAsync(Request(organizationId, rows, reference), cancellationToken).ConfigureAwait(false);
            return CatalogueBootstrapOutcome.Bootstrapped;
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == OrganizationCatalogErrorCodes.AlreadyBootstrapped)
        {
            return CatalogueBootstrapOutcome.AlreadyBootstrapped;
        }
        catch (AuthorityClientException)
        {
            return CatalogueBootstrapOutcome.Refused;
        }
        catch (HttpRequestException)
        {
            return CatalogueBootstrapOutcome.Refused;
        }
    }
}
