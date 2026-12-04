using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Features.Sharing.RecordSecurity;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Organizations;

/// <summary>
/// Phase C15 outstanding (OD-AI-1): the organization's record security minimum (passphrase Optional/Required; discovery
/// AuthorizedListing/Concealed), held by the Authorization Authority. Every member reads it; organization owners change it with step-up and an
/// Idempotency-Key. Responses are <c>no-store</c>. The use case lives in the Sharing record-security slice (one Authority port).
/// </summary>
internal static class OrganizationRecordSecurityEndpoints
{
    public static void MapOrganizationRecordSecurityEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/organizations/current").WithTags(OrganizationEndpoints.OwnerName).WithFeatureOwner(OrganizationEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        group.MapGet("/record-security-policy", static async Task<Ok<OrganizationRecordSecurityPolicyResponse>> (HttpContext http, RecordSecurityPolicyHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.GetOrganizationPolicyAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetOrganizationRecordSecurityPolicy")
            .WithSummary("The organization's record security minimum. canManagePolicy for organization owners.");

        group.MapPut("/record-security-policy", static async Task<Ok<OrganizationRecordSecurityPolicyResponse>> (UpdateRecordSecurityPolicyRequest request, HttpContext http, RecordSecurityPolicyHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var context = BusinessAuthentication.RequireContext(http);
                return TypedResults.Ok(await handler.UpdateOrganizationPolicyAsync(context, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("UpdateOrganizationRecordSecurityPolicy")
            .WithSummary("Sets the organization's record security minimum (organization owner; step-up; Idempotency-Key). RECORD_SECURITY_POLICY_VERSION_CONFLICT 409 on a stale expectedPolicyRevision.");
    }
}
