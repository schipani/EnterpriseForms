using EnterpriseForms.Application.Common;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

// Phase C14b (WP-0 §3.2, §3.7, §3.8; OD-C14b-4, OD-C14b-9): organization availability policies (PG-044). Every call decides with the
// Authority on every request: manage_organization_catalog (every type except LANGUAGE) or manage_organization_localization (LANGUAGE and
// the default language); FIELD_OPTION additionally only for forms the caller may already read, and it can only narrow. Every change is an
// Authority-anchored head command (prepare -> stage invisible candidate rows -> commit with the expected head revision(s) and candidate
// digest -> resolve), atomic, idempotent and audited (ORGANIZATION_CATALOG_OPTION_DISABLED/_ENABLED, ORGANIZATION_OPTION_POLICY_UPDATED);
// refusals are audited too. Stored record values, published snapshots and option ids are never touched.

/// <summary><c>GET /api/v1/organization/catalog-options/{catalogTypeKey}/policies</c> (OrganizationOwner; ETag = head revision).</summary>
public interface IGetCatalogOptionPoliciesHandler
{
    Task<CatalogOptionPoliciesResponse> HandleAsync(RequestContext context, string catalogTypeKey, CatalogPolicyQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// <c>PUT /api/v1/organization/catalog-options/{catalogTypeKey}/policies</c>: one type's changes against <paramref name="expectedPolicyRevision"/>
/// (If-Match). Refuses CATALOG_WOULD_BE_EMPTY, ORGANIZATION_DEFAULT_DISABLED, a stale head (412) and CATALOG_INTEGRITY_UNVERIFIED (503).
/// </summary>
public interface IUpdateCatalogOptionPoliciesHandler
{
    Task<CatalogPolicyUpdateResponse> HandleAsync(RequestContext context, string catalogTypeKey, UpdateCatalogOptionPoliciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken);
}

/// <summary><c>POST /api/v1/organization/catalog-options/bulk-update</c>: one atomic command over several heads (expected revision of every moved or validated head in the body, M6). Also refuses REQUIRED_FIELD_WOULD_HAVE_NO_OPTION (M10).</summary>
public interface IBulkUpdateCatalogOptionPoliciesHandler
{
    Task<CatalogPolicyUpdateResponse> HandleAsync(RequestContext context, CatalogPolicyBulkUpdateRequest request, string idempotencyKey, CancellationToken cancellationToken);
}
