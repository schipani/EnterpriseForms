using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Features.Sharing.RecordSecurity;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Sharing;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, §4C.8; PG-024): record access challenges, owned by Sharing. Every response is <c>no-store</c>. The
/// Authorization Authority decides everything; its refusals pass through as Problem Details (<c>RECORD_CHALLENGE_FAILED</c> 403,
/// <c>RECORD_CHALLENGE_LOCKED</c> 429 with <c>Retry-After</c>, <c>RECORD_CHALLENGE_SECRET_INVALID</c> 422,
/// <c>RECORD_CHALLENGE_VERSION_CONFLICT</c> 409, <c>STEP_UP_REQUIRED</c>); an undiscoverable record is <c>RECORD_NOT_FOUND</c> 404.
/// Session-cookie callers need the CSRF token on the unsafe methods, as for every other command.
/// </summary>
internal static class RecordSecurityEndpoints
{
    public static void MapRecordSecurityEndpoints(IEndpointRouteBuilder endpoints)
    {
        var record = endpoints.MapGroup(ApiVersions.V1Prefix + "/form-records/{formRecordId:guid}").WithTags(SharingEndpoints.OwnerName).WithFeatureOwner(SharingEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        record.MapGet("/security", static async Task<Ok<RecordSecurityResponse>> (Guid formRecordId, HttpContext http, RecordSecurityHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.GetAsync(BusinessAuthentication.RequireContext(http), formRecordId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRecordSecurity")
            .WithSummary("The record's access challenge as the Authority reports it to the caller: whether a passphrase challenge is enabled, its policy version and unlock lifetime, whether the caller may manage it, and the caller's own unlock expiry or lockout. Requires discover; others 404.");

        record.MapPut("/security/challenge", static async Task<Ok<RecordSecurityResponse>> (Guid formRecordId, ConfigureRecordChallengeRequest request, HttpContext http, RecordSecurityHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var context = BusinessAuthentication.RequireContext(http);
                return TypedResults.Ok(await handler.ConfigureAsync(context, formRecordId, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ConfigureRecordChallenge")
            .WithSummary("Enables, rotates or disables the record's passphrase challenge (owner or owning-team member; step-up; Idempotency-Key). Each change revokes every current unlock. The passphrase (12 to 256 characters) is never stored in plaintext, logged or returned.");

        record.MapPost("/challenge/verify", static async Task<Ok<RecordUnlockResponse>> (Guid formRecordId, VerifyRecordChallengeRequest request, HttpContext http, RecordSecurityHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.VerifyAsync(BusinessAuthentication.RequireContext(http), formRecordId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("VerifyRecordChallenge")
            .WithSummary("Unlocks the record for the caller in this session after the passphrase is verified (requires read; otherwise 404 without evaluating the passphrase). Failures are the generic RECORD_CHALLENGE_FAILED; repeated failures lock attempts out (429 with Retry-After).");

        record.MapPost("/challenge/revoke-unlocks", static async Task<Ok<RecordSecurityResponse>> (Guid formRecordId, RevokeRecordUnlocksRequest request, HttpContext http, RecordSecurityHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.RevokeUnlocksAsync(BusinessAuthentication.RequireContext(http), formRecordId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("RevokeRecordUnlocks")
            .WithSummary("Revokes every current unlock of the record, for every user and session (owner or owning-team member; step-up).");
    }
}
