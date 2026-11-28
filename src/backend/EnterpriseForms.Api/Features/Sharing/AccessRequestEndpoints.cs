using System.Globalization;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Sharing.AccessRequests;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Primitives;

namespace EnterpriseForms.Api.Features.Sharing;

/// <summary>
/// C11 WP1 (WP-0 Section 3.1, PG-065): access requests, owned by Sharing. Submit answers a record the caller cannot discover with the record endpoints'
/// <c>RECORD_NOT_FOUND</c> 404; request ids the caller may not see answer <c>ACCESS_REQUEST_NOT_FOUND</c> 404 (R-3). Approval delegates to the C10 share
/// commands. Request ETags are <c>"{recordAccessRequestId}:{requestRevision}"</c>; decline and cancel require <c>If-Match</c> (428 missing, 412 stale).
/// </summary>
internal static class AccessRequestEndpoints
{
    public static void MapAccessRequestEndpoints(IEndpointRouteBuilder endpoints)
    {
        var records = endpoints.MapGroup(ApiVersions.V1Prefix + "/form-records/{formRecordId:guid}/access-requests").WithTags(SharingEndpoints.OwnerName).WithFeatureOwner(SharingEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        records.MapPost("/", static async Task<Created<AccessRequestResponse>> (Guid formRecordId, SubmitAccessRequestRequest request, HttpContext http, AccessRequestHandlers handler, CancellationToken cancellationToken) =>
            {
                var context = BusinessAuthentication.RequireContext(http);
                var response = await handler.SubmitAsync(context, formRecordId, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = Format(response.RecordAccessRequestId, response.RequestRevision);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/access-requests/{response.RecordAccessRequestId:D}", response);
            })
            .WithName("SubmitAccessRequest")
            .WithSummary("Asks for more access to a record the caller can discover (Idempotency-Key). An undiscoverable or unknown record is the record endpoints' 404. The reason is an optional allowlisted code.");

        var me = endpoints.MapGroup(ApiVersions.V1Prefix + "/me/access-requests").WithTags(SharingEndpoints.OwnerName).WithFeatureOwner(SharingEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        me.MapGet("/", static async Task<Ok<AccessRequestPageResponse>> (HttpContext http, AccessRequestHandlers handler, CancellationToken cancellationToken, string? cursor = null) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.ListMineAsync(BusinessAuthentication.RequireContext(http), cursor, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListMyAccessRequests")
            .WithSummary("The caller's own access requests (365 days), newest first; a request whose record the caller can no longer reach is shown collapsed as Closed.");

        var requests = endpoints.MapGroup(ApiVersions.V1Prefix + "/access-requests").WithTags(SharingEndpoints.OwnerName).WithFeatureOwner(SharingEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        requests.MapGet("/approvable", static async Task<Ok<AccessRequestPageResponse>> (HttpContext http, AccessRequestHandlers handler, CancellationToken cancellationToken, string? cursor = null) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.ListApprovableAsync(BusinessAuthentication.RequireContext(http), cursor, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListApprovableAccessRequests")
            .WithSummary("Open requests on records the caller may manage (re-checked at the authority per record; never the caller's own). Incomplete is true when the authority's enumeration was truncated.");

        requests.MapGet("/{recordAccessRequestId:guid}", static async Task<Ok<AccessRequestResponse>> (Guid recordAccessRequestId, HttpContext http, AccessRequestHandlers handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.GetAsync(BusinessAuthentication.RequireContext(http), recordAccessRequestId, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                if (response.TargetAvailable)
                {
                    http.Response.Headers.ETag = Format(response.RecordAccessRequestId, response.RequestRevision);
                }

                return TypedResults.Ok(response);
            })
            .WithName("GetAccessRequest")
            .WithSummary("One request, for its requester or an approver with manage authority on its record (others 404).");

        requests.MapPost("/{recordAccessRequestId:guid}/approve", static async Task<Ok<ApproveAccessRequestResponse>> (Guid recordAccessRequestId, ApproveAccessRequestRequest request, HttpContext http, AccessRequestHandlers handler, CancellationToken cancellationToken) =>
            {
                var context = BusinessAuthentication.RequireContext(http);
                long? shareRevision = request.ExistingRecordShareId is { } shareId && http.Request.Headers.IfMatch.Count > 0 ? ShareRevisionPrecondition.Require(http.Request.Headers.IfMatch, shareId) : null;
                var response = await handler.ApproveAsync(context, recordAccessRequestId, request, shareRevision, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = Format(response.Request.RecordAccessRequestId, response.Request.RequestRevision);
                return TypedResults.Ok(response);
            })
            .WithName("ApproveAccessRequest")
            .WithSummary("Grants through the C10 share commands with the recipient fixed to the requester (Idempotency-Key; If-Match with the share ETag when updating the requester's existing share). Step-up, scope, delegation and revisions are C10's; a pending command is 202 COMMAND_PENDING.");

        requests.MapPost("/{recordAccessRequestId:guid}/decline", static async Task<Ok<AccessRequestResponse>> (Guid recordAccessRequestId, HttpContext http, AccessRequestHandlers handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.DeclineAsync(BusinessAuthentication.RequireContext(http), recordAccessRequestId, Require(http.Request.Headers.IfMatch, recordAccessRequestId), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = Format(response.RecordAccessRequestId, response.RequestRevision);
                return TypedResults.Ok(response);
            })
            .WithName("DeclineAccessRequest")
            .WithSummary("Declines an open request (manage authority on its record, not the requester; If-Match). Grants and removes nothing.");

        requests.MapPost("/{recordAccessRequestId:guid}/cancel", static async Task<Ok<AccessRequestResponse>> (Guid recordAccessRequestId, HttpContext http, AccessRequestHandlers handler, CancellationToken cancellationToken) =>
            {
                var response = await handler.CancelAsync(BusinessAuthentication.RequireContext(http), recordAccessRequestId, Require(http.Request.Headers.IfMatch, recordAccessRequestId), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = Format(response.RecordAccessRequestId, response.RequestRevision);
                return TypedResults.Ok(response);
            })
            .WithName("CancelAccessRequest")
            .WithSummary("The requester cancels their own open request (If-Match).");
    }

    internal static string Format(Guid recordAccessRequestId, long revision) => string.Create(CultureInfo.InvariantCulture, $"\"{recordAccessRequestId:D}:{revision}\"");

    internal static long Require(StringValues ifMatch, Guid recordAccessRequestId)
    {
        if (ifMatch.Count == 0)
        {
            throw new BusinessException("PRECONDITION_REQUIRED", StatusCodes.Status428PreconditionRequired, "If-Match with the current access request ETag is required");
        }

        var tag = ifMatch.Count == 1 ? ifMatch[0]?.Trim(' ', '\t') : null;
        var prefix = string.Create(CultureInfo.InvariantCulture, $"\"{recordAccessRequestId:D}:");
        if (tag is null || !tag.StartsWith(prefix, StringComparison.Ordinal) || tag.Length <= prefix.Length + 1 || tag[^1] != '"'
            || !long.TryParse(tag.AsSpan(prefix.Length, tag.Length - prefix.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision <= 0)
        {
            throw new BusinessException("PRECONDITION_FAILED", StatusCodes.Status412PreconditionFailed, "If-Match must carry a single strong revision ETag for this access request");
        }

        return revision;
    }
}
