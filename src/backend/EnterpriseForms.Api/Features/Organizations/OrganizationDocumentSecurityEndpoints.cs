using System.Globalization;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Organizations;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Organizations;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.4): the organization's document security policy, held by the Authorization Authority (organization owners only;
/// no user interface in DS-1). The ETag is the policy revision (<c>"0"</c> for the default policy). A change needs <c>If-Match</c> (412 when
/// stale, 428 when missing), an <c>Idempotency-Key</c> and step-up; it runs as the Authority's <c>UpdateDocumentSecurityPolicy</c> security
/// command. The impact preview changes nothing and returns counts only. Responses are <c>no-store</c>.
/// </summary>
internal static class OrganizationDocumentSecurityEndpoints
{
    public static void MapOrganizationDocumentSecurityEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/organizations/current/document-security-policy").WithTags(OrganizationEndpoints.OwnerName).WithFeatureOwner(OrganizationEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        group.MapGet("/", static async Task<Ok<DocumentSecurityPolicyResponse>> (HttpContext http, DocumentSecurityPolicyHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.GetAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.ETag = Etag(response.DocumentSecurityPolicyRevision);
                return TypedResults.Ok(response);
            })
            .WithName("GetOrganizationDocumentSecurityPolicy")
            .WithSummary("The organization's document security policy (organization owner). ETag carries the policy revision.");

        group.MapPut("/", static async Task<Ok<DocumentSecurityPolicyResponse>> (UpdateDocumentSecurityPolicyRequest request, HttpContext http, DocumentSecurityPolicyHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var context = BusinessAuthentication.RequireContext(http);
                var expected = RequireIfMatch(http);
                var response = await handlers.UpdateAsync(context, request, expected, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = Etag(response.DocumentSecurityPolicyRevision);
                return TypedResults.Ok(response);
            })
            .WithName("UpdateOrganizationDocumentSecurityPolicy")
            .WithSummary("Changes the organization's document security policy through the UpdateDocumentSecurityPolicy security command (organization owner; step-up; Idempotency-Key; If-Match with the policy ETag: 412 stale, 428 missing).");

        group.MapPost("/impact-preview", static async Task<Ok<DocumentSecurityPolicyImpactResponse>> (PreviewDocumentSecurityPolicyImpactRequest request, HttpContext http, DocumentSecurityPolicyHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.PreviewImpactAsync(BusinessAuthentication.RequireContext(http), request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("PreviewOrganizationDocumentSecurityPolicyImpact")
            .WithSummary("Counts what a proposed document security policy would affect (organization owner); changes nothing.");
    }

    private static string Etag(long revision) => "\"" + revision.ToString(CultureInfo.InvariantCulture) + "\"";

    /// <summary>The policy revision named by <c>If-Match</c>: 428 when absent, 412 when it is not a revision ETag.</summary>
    internal static long RequireIfMatch(HttpContext http)
    {
        var header = http.Request.Headers.IfMatch.ToString().Trim();
        if (header.Length == 0)
        {
            throw new BusinessException("PRECONDITION_REQUIRED", 428, "If-Match with the current document security policy ETag is required");
        }

        var value = header.Trim('"');
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            ? revision
            : throw new BusinessException("PRECONDITION_FAILED", 412, "If-Match must carry the current document security policy ETag");
    }
}
