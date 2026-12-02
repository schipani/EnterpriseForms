using EnterpriseForms.Application.Common;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

// Phase C14b (WP-0 §3.1, §3.5, §5): picker lookups. One interface per route (use case). Every implementation serves the verified
// in-memory reference snapshot (never the live reference tables) filtered to globally active AND organization-enabled AND authorized AND
// parent-compatible entries, ordered by (context priority, database sort order, stable key), with the organization's catalogue head
// revision verified against the Authority; a mismatch fails closed for the affected type (CATALOG_INTEGRITY_UNVERIFIED, 503). Any member
// may look up; nothing about another organization is ever served. Legacy response fields keep their pre-C14b meaning.

/// <summary><c>GET /api/v1/catalog/regions</c>: geographic regions (Europe is a region, never a country).</summary>
public interface IGetRegionCatalogHandler
{
    Task<CatalogOptionsResponse> HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/catalog/countries</c>: legacy global list plus the organization's effective options.</summary>
public interface IGetCountryCatalogHandler
{
    Task<CountryCatalogResponse> HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/catalog/administrative-divisions?countryCode=</c>: ISO 3166-2 subdivisions of one country (parent-filtered).</summary>
public interface IGetAdministrativeDivisionCatalogHandler
{
    Task<CatalogOptionsResponse> HandleAsync(RequestContext context, string? countryCode, CatalogLookupQuery query, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/catalog/time-zones</c>: legacy list (<c>organizationContext</c> kept) plus the effective options, each zone once.</summary>
public interface IGetTimeZoneCatalogHandler
{
    Task<TimeZoneCatalogResponse> HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/catalog/languages</c>: the ten languages; <c>en</c> is always enabled (translation fallback).</summary>
public interface IGetLanguageCatalogHandler
{
    Task<LanguageCatalogResponse> HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/catalog/date-formats</c>.</summary>
public interface IGetDateFormatCatalogHandler
{
    Task<DateFormatCatalogResponse> HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken);
}

/// <summary><c>GET /api/v1/catalog/number-formats</c>.</summary>
public interface IGetNumberFormatCatalogHandler
{
    Task<NumberFormatCatalogResponse> HandleAsync(RequestContext context, CatalogLookupQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// <c>GET /api/v1/lists/{optionListId}/options?parentOptionId=</c>: items of a global list or of the caller's organization list
/// (a list of another organization is NOT_FOUND), filtered to the children of <paramref name="parentOptionId"/> when given
/// (global plus organization dependencies, minus disabled ones).
/// </summary>
public interface IGetListOptionsHandler
{
    Task<CatalogOptionsResponse> HandleAsync(RequestContext context, Guid optionListId, Guid? parentOptionId, CatalogLookupQuery query, CancellationToken cancellationToken);
}
