using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Api.Features.SecurityCommands;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace AuthorizationAuthority.Api.Features.RecordChallenges;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, §4C.8): record access challenges. Business workload credential plus the delegated user assertion; the
/// session an unlock binds to is named by <c>X-Delegated-Session-Digest</c>. Every response is <c>Cache-Control: no-store</c>. No route
/// returns a passphrase, a hash or a salt, and none is a security command (the authorization revision never moves).
/// </summary>
public static class RecordChallengeEndpoints
{
    public static IEndpointRouteBuilder MapRecordChallengeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix + "/records").WithTags("RecordChallenges").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapGet("/{formRecordId:guid}/challenge", static async Task<Ok<RecordChallengeState>> (Guid formRecordId, [FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RecordChallengeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetStateAsync(InternalAuthentication.RequireActor(context, validator), organizationId, formRecordId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRecordChallengeState")
            .WithSummary("Phase C15: the record's challenge state (enabled, type, policy version, unlock lifetime), whether the caller may manage it, and the caller's own unlock expiry and lockout in the presented session. Requires discover (concealment 404 otherwise).");

        group.MapPost("/{formRecordId:guid}/challenge/configure", static async Task<Ok<RecordChallengeState>> (Guid formRecordId, ConfigureRecordChallengeRequest request, HttpContext context, RecordChallengeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var key = SecurityCommandEndpoints.RequireIdempotencyKey(context);
                return TypedResults.Ok(await service.ConfigureAsync(InternalAuthentication.RequireActor(context, validator), formRecordId, request, key, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ConfigureRecordChallenge")
            .WithSummary("Phase C15: Enable, Rotate or Disable the record's passphrase challenge (record owner or owning-team member, step-up, Idempotency-Key). Increments the policy version and revokes every unlock. 422 RECORD_CHALLENGE_SECRET_INVALID, 409 RECORD_CHALLENGE_VERSION_CONFLICT.");

        group.MapPost("/{formRecordId:guid}/challenge/verify", static async Task<Ok<RecordUnlockResult>> (Guid formRecordId, VerifyRecordChallengeRequest request, HttpContext context, RecordChallengeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.VerifyAsync(InternalAuthentication.RequireActor(context, validator), formRecordId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("VerifyRecordChallenge")
            .WithSummary("Phase C15: verifies the passphrase after the caller's own access to the record (concealment 404 otherwise) and issues an unlock bound to the user, the live session, the policy version and the authorization revision. Generic 403 RECORD_CHALLENGE_FAILED; 429 RECORD_CHALLENGE_LOCKED with Retry-After; 429 RATE_LIMITED (per-user verify rate) and 503 RATE_LIMITED (passphrase hashing saturated), both retryable.");

        group.MapPost("/{formRecordId:guid}/challenge/revoke-unlocks", static async Task<Ok<RecordChallengeState>> (Guid formRecordId, RevokeRecordUnlocksRequest request, HttpContext context, RecordChallengeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.RevokeUnlocksAsync(InternalAuthentication.RequireActor(context, validator), formRecordId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("RevokeRecordUnlocks")
            .WithSummary("Phase C15: revokes every live unlock of the record (record owner or owning-team member, step-up).");

        return endpoints;
    }
}
