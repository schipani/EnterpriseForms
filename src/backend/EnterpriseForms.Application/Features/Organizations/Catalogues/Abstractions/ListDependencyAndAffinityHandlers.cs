using EnterpriseForms.Application.Common;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

// Phase C14b (WP-0 §3.3, §3.5, §3.7): organization list dependencies (PG-045) and geographic affinity overrides. OrganizationOwner only
// (manage_organization_catalog), Authority-anchored head commands like the policies, audited (ORGANIZATION_LIST_DEPENDENCY_UPDATED,
// ORGANIZATION_OPTION_AFFINITY_UPDATED). Global (seeded) rows and canonical codes are never changed; cycles, self references, items of
// other lists or scopes and cross-organization links are refused; stored record values are never changed.

/// <summary><c>GET /api/v1/organization/list-dependencies</c> (ETag = <c>LIST_DEPENDENCY</c> head revision).</summary>
public interface IGetListDependenciesHandler
{
    Task<ListDependenciesResponse> HandleAsync(RequestContext context, ListDependencyQuery query, CancellationToken cancellationToken);
}

/// <summary><c>PUT /api/v1/organization/list-dependencies</c>: replaces the organization's own associations of one map (If-Match: LIST_DEPENDENCY head; other validated heads in the body).</summary>
public interface IUpdateListDependenciesHandler
{
    Task<ListDependenciesResponse> HandleAsync(RequestContext context, UpdateListDependenciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/organization/option-affinities?catalogTypeKey=</c> (ETag = <c>OPTION_AFFINITY</c> head revision).</summary>
public interface IGetOptionAffinitiesHandler
{
    Task<OptionAffinitiesResponse> HandleAsync(RequestContext context, OptionAffinityQuery query, CancellationToken cancellationToken);
}

/// <summary><c>PUT /api/v1/organization/option-affinities</c>: replaces the organization's overrides for one type (If-Match: OPTION_AFFINITY head).</summary>
public interface IUpdateOptionAffinitiesHandler
{
    Task<OptionAffinitiesResponse> HandleAsync(RequestContext context, UpdateOptionAffinitiesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/organization/catalog-lists</c>: the global and organization lists with their configuration (ETag = ORGANIZATION_DEFAULTS head revision).</summary>
public interface IGetCatalogListsHandler
{
    Task<CatalogListsResponse> HandleAsync(RequestContext context, CancellationToken cancellationToken);
}

/// <summary><c>PUT /api/v1/organization/list-configurations</c>: one list's enablement and default item (If-Match: ORGANIZATION_DEFAULTS head).</summary>
public interface IUpdateListConfigurationHandler
{
    Task<CatalogListsResponse> HandleAsync(RequestContext context, UpdateListConfigurationRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken);
}
