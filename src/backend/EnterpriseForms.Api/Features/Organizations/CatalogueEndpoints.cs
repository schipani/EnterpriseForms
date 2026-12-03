using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace EnterpriseForms.Api.Features.Organizations;

/// <summary>
/// Phase C14b (WP-0 §3.1–§3.8, §5): organization catalogues. Picker lookups (<c>/catalog/*</c>, <c>/lists/{optionListId}/options</c>; any
/// member) and the OrganizationOwner's availability policies, list dependencies and affinity overrides (<c>/organization/…</c>). Feature
/// owner <c>Organizations</c> (the <c>/catalog/*</c> routes moved here from <c>UserPreferences</c> with their paths and fields unchanged).
/// Endpoints only bind and delegate to the use-case interfaces of <c>Application/Features/Organizations/Catalogues/Abstractions</c>; every
/// decision (Authority permission, head verification, ordering, availability) is the handler's.
/// </summary>
public static class CatalogueEndpoints
{
    /// <summary>Query string of every picker lookup (bound with <c>[AsParameters]</c>).</summary>
    public sealed record CatalogLookupParameters(
        [property: FromQuery(Name = "languageCode")] string? LanguageCode,
        [property: FromQuery(Name = "includeUnavailable")] bool? IncludeUnavailable,
        [property: FromQuery(Name = "cursor")] string? Cursor,
        [property: FromQuery(Name = "pageSize")] int? PageSize)
    {
        public CatalogLookupQuery ToQuery(bool organizationContext = true) => new(LanguageCode, organizationContext, IncludeUnavailable == true, Cursor, PageSize);
    }

    public static IEndpointRouteBuilder MapCatalogueEndpoints(this IEndpointRouteBuilder endpoints)
    {
        const string owner = OrganizationEndpoints.OwnerName;
        const string lookupNote = " Effective options of the caller's organization: globally active AND organization-enabled AND parent-compatible, ordered by (context priority, database sort order, key); includeUnavailable=true adds the organization-disabled entries as a separate group (record search pickers only). 503 CATALOG_INTEGRITY_UNVERIFIED when the catalogue cannot be verified (fails closed for that type only).";

        var catalog = endpoints.MapGroup(ApiVersions.V1Prefix + "/catalog").WithTags(owner).WithFeatureOwner(owner).RequireAuthorization(BusinessAuthentication.Policy);
        catalog.MapGet("/regions", static async Task<Ok<CatalogOptionsResponse>> ([AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetRegionCatalogHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), parameters.ToQuery(), cancellationToken).ConfigureAwait(false)))
            .WithName("GetRegionCatalog")
            .WithSummary("Geographic regions (Europe is a region, never a country)." + lookupNote)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalog.MapGet("/countries", static async Task<Ok<CountryCatalogResponse>> ([AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetCountryCatalogHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), parameters.ToQuery(), cancellationToken).ConfigureAwait(false)))
            .WithName("GetCountryCatalog")
            .WithSummary("Countries: the legacy global list (unchanged) plus effectiveOptions." + lookupNote)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalog.MapGet("/administrative-divisions", static async Task<Ok<CatalogOptionsResponse>> (string? countryCode, [AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetAdministrativeDivisionCatalogHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), countryCode, parameters.ToQuery(), cancellationToken).ConfigureAwait(false)))
            .WithName("GetAdministrativeDivisionCatalog")
            .WithSummary("ISO 3166-2 provinces, territories and states of one country (countryCode, ISO 3166-1 alpha-2)." + lookupNote)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalog.MapGet("/time-zones", static async Task<Ok<TimeZoneCatalogResponse>> (bool? organizationContext, [AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetTimeZoneCatalogHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), parameters.ToQuery(organizationContext == true), cancellationToken).ConfigureAwait(false)))
            .WithName("GetTimeZoneCatalog")
            .WithSummary("IANA zones, each once: the legacy list (organization-country zones first when organizationContext=true, then the persisted order) plus effectiveOptions." + lookupNote)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalog.MapGet("/languages", static async Task<Ok<LanguageCatalogResponse>> ([AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetLanguageCatalogHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), parameters.ToQuery(), cancellationToken).ConfigureAwait(false)))
            .WithName("GetLanguageCatalog")
            .WithSummary("The ten form languages (English is always enabled as the translation fallback): legacy list plus effectiveOptions." + lookupNote)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalog.MapGet("/date-formats", static async Task<Ok<DateFormatCatalogResponse>> ([AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetDateFormatCatalogHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), parameters.ToQuery(), cancellationToken).ConfigureAwait(false)))
            .WithName("GetDateFormatCatalog")
            .WithSummary("Date and time presets: legacy list plus effectiveOptions." + lookupNote)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalog.MapGet("/number-formats", static async Task<Ok<NumberFormatCatalogResponse>> ([AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetNumberFormatCatalogHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), parameters.ToQuery(), cancellationToken).ConfigureAwait(false)))
            .WithName("GetNumberFormatCatalog")
            .WithSummary("Number presets: legacy list plus effectiveOptions." + lookupNote)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var lists = endpoints.MapGroup(ApiVersions.V1Prefix + "/lists").WithTags(owner).WithFeatureOwner(owner).RequireAuthorization(BusinessAuthentication.Policy);
        lists.MapGet("/{optionListId:guid}/options", static async Task<Ok<CatalogOptionsResponse>> (Guid optionListId, Guid? parentOptionId, [AsParameters] CatalogLookupParameters parameters, HttpContext http, IGetListOptionsHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), optionListId, parentOptionId, parameters.ToQuery(), cancellationToken).ConfigureAwait(false)))
            .WithName("GetListOptions")
            .WithSummary("Items of a global list or of the caller's organization list (another organization's list is 404), filtered to the children of parentOptionId when given (global plus organization dependencies, minus disabled ones)." + lookupNote)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var policies = endpoints.MapGroup(ApiVersions.V1Prefix + "/organization/catalog-options").WithTags(owner).WithFeatureOwner(owner).RequireAuthorization(BusinessAuthentication.Policy);
        policies.MapGet("/{catalogTypeKey}/policies", static async Task<Ok<CatalogOptionPoliciesResponse>> (string catalogTypeKey, string? search, string? parentKey, Guid? optionListId, Guid? formDefinitionId, string? status, string? languageCode, string? cursor, int? pageSize, HttpContext http, IGetCatalogOptionPoliciesHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), catalogTypeKey, new CatalogPolicyQuery(search, parentKey, optionListId, formDefinitionId, status, languageCode, cursor, pageSize), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = RevisionEtag(response.PolicyRevision);
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithName("GetCatalogOptionPolicies")
            .WithSummary("The organization's availability policy of one catalogue type (REGION, COUNTRY, ADMINISTRATIVE_DIVISION, TIME_ZONE, LANGUAGE, DATE_FORMAT, NUMBER_FORMAT, LIST_OPTION with optionListId, FIELD_OPTION). OrganizationOwner only (Authority manage_organization_catalog; LANGUAGE: manage_organization_localization); FIELD_OPTION covers only forms the caller may already read and adds the count of restrictions on unreadable forms. Impact counts follow D9-4. ETag = head revision. Filters: search (key or label, case-insensitive), parentKey (region code for COUNTRY, country code for ADMINISTRATIVE_DIVISION), optionListId (required for LIST_OPTION), formDefinitionId (FIELD_OPTION; an unreadable form is 404 like a nonexistent one), status = Enabled | Disabled (omitted: all; any other value is 422 INVALID_REQUEST reason CATALOG_STATUS_FILTER_INVALID), languageCode (label language), cursor/pageSize (1..1000, default 500). FIELD_OPTION lists only options of the current published version (draft-only options cannot be restricted).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        policies.MapPut("/{catalogTypeKey}/policies", static async Task<Ok<CatalogPolicyUpdateResponse>> (string catalogTypeKey, UpdateCatalogOptionPoliciesRequest request, HttpContext http, IUpdateCatalogOptionPoliciesHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), catalogTypeKey, request, RequireIfMatch(http), FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                if (response.HeadRevisions.TryGetValue(catalogTypeKey, out var revision))
                {
                    http.Response.Headers.ETag = RevisionEtag(revision);
                }

                return TypedResults.Ok(response);
            })
            .WithName("UpdateCatalogOptionPolicies")
            .WithSummary("Enables or disables entries of one type for the organization (disabling is never deleting; stored values and snapshots are untouched). If-Match with the type's head revision (428 missing, 412 stale); Idempotency-Key required; reason required; other validated heads in expectedHeadRevisions. A configured default can be disabled only with its replacement (ORGANIZATION_DEFAULT_DISABLED); mandatory catalogues never become empty and English stays enabled (CATALOG_WOULD_BE_EMPTY); a required field may not be left without an option (REQUIRED_FIELD_WOULD_HAVE_NO_OPTION). Authority-anchored, atomic, audited.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        policies.MapPost("/bulk-update", static async Task<Ok<CatalogPolicyUpdateResponse>> (CatalogPolicyBulkUpdateRequest request, HttpContext http, IBulkUpdateCatalogOptionPoliciesHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(BusinessAuthentication.RequireContext(http), request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false)))
            .WithName("BulkUpdateCatalogOptionPolicies")
            .WithSummary("One atomic command over several catalogue types and defaults: a list of {catalogTypeKey, entryId, isOptionEnabled}, a reason, the expected revision of every moved or validated head (expectedHeadRevisions; a stale head is 412) and optional default replacements. Idempotency-Key required. All or nothing; same refusals as the single-type update.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var catalogLists = endpoints.MapGroup(ApiVersions.V1Prefix + "/organization").WithTags(owner).WithFeatureOwner(owner).RequireAuthorization(BusinessAuthentication.Policy);
        catalogLists.MapGet("/catalog-lists", static async Task<Ok<CatalogListsResponse>> (HttpContext http, IGetCatalogListsHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = RevisionEtag(response.PolicyRevision);
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithName("GetCatalogLists")
            .WithSummary("The lists the OrganizationOwner governs: global (seeded) lists and the organization's own lists, each with its organization configuration (list enablement, default item; no configuration = enabled, no default) and counts. OrganizationOwner only (manage_organization_catalog). ETag = ORGANIZATION_DEFAULTS head revision (the If-Match of PUT /organization/list-configurations); listOptionPolicyRevision = LIST_OPTION head.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalogLists.MapPut("/list-configurations", static async Task<Ok<CatalogListsResponse>> (UpdateListConfigurationRequest request, HttpContext http, IUpdateListConfigurationHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), request, RequireIfMatch(http), FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = RevisionEtag(response.PolicyRevision);
                return TypedResults.Ok(response);
            })
            .WithName("UpdateListConfiguration")
            .WithSummary("Sets one list's organization configuration: enablement and default item (an available item of an enabled list, or none). Disabling never erases item policies or changes bound fields; new bindings of a disabled list are refused. If-Match with the ORGANIZATION_DEFAULTS head revision (428/412); Idempotency-Key required; optional reason; LIST_OPTION in expectedHeadRevisions. Authority-anchored, audited (ORGANIZATION_LIST_DEFAULT_CHANGED).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var dependencies = endpoints.MapGroup(ApiVersions.V1Prefix + "/organization/list-dependencies").WithTags(owner).WithFeatureOwner(owner).RequireAuthorization(BusinessAuthentication.Policy);
        dependencies.MapGet("/", static async Task<Ok<ListDependenciesResponse>> (Guid? parentOptionListId, Guid? childOptionListId, string? languageCode, string? cursor, int? pageSize, HttpContext http, IGetListDependenciesHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), new ListDependencyQuery(parentOptionListId, childOptionListId, languageCode, cursor, pageSize), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = RevisionEtag(response.PolicyRevision);
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithName("GetListDependencies")
            .WithSummary("Dependent-list maps (without list ids) or one map's parent → child associations (with parentOptionListId and childOptionListId): global rows read-only, the organization's own editable. OrganizationOwner only. ETag = LIST_DEPENDENCY head revision.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        dependencies.MapPut("/", static async Task<Ok<ListDependenciesResponse>> (UpdateListDependenciesRequest request, HttpContext http, IUpdateListDependenciesHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), request, RequireIfMatch(http), FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = RevisionEtag(response.PolicyRevision);
                return TypedResults.Ok(response);
            })
            .WithName("UpdateListDependencies")
            .WithSummary("Replaces the organization's own associations of one map (global rows unaffected). If-Match with the LIST_DEPENDENCY head revision (428/412); Idempotency-Key and reason required. Cycles (DEPENDENCY_CYCLE) and items of other lists or scopes (DEPENDENCY_SCOPE_INVALID) are refused; stored record values are never changed. Authority-anchored, audited.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var affinities = endpoints.MapGroup(ApiVersions.V1Prefix + "/organization/option-affinities").WithTags(owner).WithFeatureOwner(owner).RequireAuthorization(BusinessAuthentication.Policy);
        affinities.MapGet("/", static async Task<Ok<OptionAffinitiesResponse>> (string catalogTypeKey, string? cursor, int? pageSize, HttpContext http, IGetOptionAffinitiesHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), new OptionAffinityQuery(catalogTypeKey, cursor, pageSize), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = RevisionEtag(response.PolicyRevision);
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithName("GetOptionAffinities")
            .WithSummary("Geographic affinities of one catalogue type: global (seeded, read-only) and the organization's overrides. OrganizationOwner only. ETag = OPTION_AFFINITY head revision. Affinities affect ordering only.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        affinities.MapPut("/", static async Task<Ok<OptionAffinitiesResponse>> (UpdateOptionAffinitiesRequest request, HttpContext http, IUpdateOptionAffinitiesHandler handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.HandleAsync(BusinessAuthentication.RequireContext(http), request, RequireIfMatch(http), FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = RevisionEtag(response.PolicyRevision);
                return TypedResults.Ok(response);
            })
            .WithName("UpdateOptionAffinities")
            .WithSummary("Replaces the organization's affinity overrides of one type (canonical codes and global rows never change). If-Match with the OPTION_AFFINITY head revision (428/412); Idempotency-Key and reason required. Authority-anchored, audited.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static string RevisionEtag(long revision) => "\"" + revision.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";

    private static long RequireIfMatch(HttpContext http)
    {
        var header = http.Request.Headers.IfMatch.ToString().Trim().Trim('"');
        if (header.Length == 0)
        {
            throw new Application.Common.BusinessException("PRECONDITION_REQUIRED", 428, "If-Match with the current revision ETag is required");
        }

        return long.TryParse(header, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new Application.Common.BusinessException("PRECONDITION_FAILED", 412, "If-Match must carry the current revision ETag");
    }
}
