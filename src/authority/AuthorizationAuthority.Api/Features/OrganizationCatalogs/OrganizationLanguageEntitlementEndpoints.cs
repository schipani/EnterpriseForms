using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Features.OrganizationCatalogs;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.OrganizationCatalogs;

/// <summary>
/// BL-LANG-01 (C-245): the platform plane of the organization language pack entitlement (Platform Console credential plus an active
/// operator's assertion; the same plane as the organizations directory). The permitted set is written here and nowhere else; the
/// organization accepts languages through <c>POST /organization-catalogs/language-entitlement/enable</c>.
/// </summary>
public static class OrganizationLanguageEntitlementEndpoints
{
    public static IEndpointRouteBuilder MapOrganizationLanguageEntitlementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix + "/platform").WithTags("Platform").RequireAuthorization(InternalAuthentication.PlatformConsolePolicy);

        group.MapGet("/organizations/{organizationId:guid}/language-entitlement", static async Task<Ok<OrganizationLanguageEntitlementView>> (Guid organizationId, HttpContext context, PlatformOperatorAssertionValidator assertions, OrganizationLanguageEntitlementService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetAsync(InternalAuthentication.RequireOperator(context, assertions), organizationId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("GetOrganizationLanguageEntitlement")
            .WithSummary("BL-LANG-01: the organization's permitted and awaiting-enablement languages, its default language and the entitlement revision (no row = unrestricted: all ten supported languages permitted, none awaiting). Read-only; not audited (configuration, not personal data).");

        group.MapPut("/organizations/{organizationId:guid}/language-entitlement", static async Task<Ok<OrganizationLanguageEntitlementView>> (Guid organizationId, SetOrganizationLanguageEntitlementRequest request, HttpContext context, PlatformOperatorAssertionValidator assertions, OrganizationLanguageEntitlementService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.SetAsync(InternalAuthentication.RequireOperator(context, assertions), organizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("SetOrganizationLanguageEntitlement")
            .WithSummary("BL-LANG-01: replaces the permitted languages (must contain en and the organization's default language; 422 LANGUAGE_ENTITLEMENT_INVALID / LANGUAGE_ENTITLEMENT_DEFAULT_REQUIRED). Newly permitted languages start awaiting enablement; withdrawn ones leave the awaiting set; stored translations, form versions and preferences are untouched. CAS on expected_entitlement_revision (0 without a row; 409 LANGUAGE_ENTITLEMENT_REVISION_STALE). Refused while the organization is offboarding (423). Journalled on the organization's audit stream and committed before the response.");

        return endpoints;
    }
}
