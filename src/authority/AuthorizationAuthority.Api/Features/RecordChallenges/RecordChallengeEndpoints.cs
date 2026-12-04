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

        // ---- Phase C15 outstanding (OD-AI-1, OD-AI-5): record security policies and lost-passphrase recovery ----
        var root = endpoints.MapGroup(InternalApi.Prefix).WithTags("RecordChallenges").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        root.MapGet("/forms/{formDefinitionId:guid}/record-security-policy", static async Task<Ok<FormRecordSecurityPolicyState>> (Guid formDefinitionId, [FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RecordSecurityPolicyService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetFormPolicyAsync(InternalAuthentication.RequireActor(context, validator), organizationId, formDefinitionId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetFormRecordSecurityPolicy")
            .WithSummary("Phase C15 outstanding: the form's record security policy (passphrase Optional/Required, discovery AuthorizedListing/Concealed), the organization minimum and the effective (strictest) values. Requires design or create_record on the form, or organization management; otherwise 404.");

        root.MapPut("/forms/{formDefinitionId:guid}/record-security-policy", static async Task<Ok<FormRecordSecurityPolicyState>> (Guid formDefinitionId, UpdateRecordSecurityPolicyRequest request, HttpContext context, RecordSecurityPolicyService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var key = SecurityCommandEndpoints.RequireIdempotencyKey(context);
                return TypedResults.Ok(await service.UpdateFormPolicyAsync(InternalAuthentication.RequireActor(context, validator), formDefinitionId, request, key, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("UpdateFormRecordSecurityPolicy")
            .WithSummary("Phase C15 outstanding: sets the form's record security policy (design on the form, step-up, Idempotency-Key). 409 RECORD_SECURITY_POLICY_VERSION_CONFLICT on a stale expected_policy_revision. The effective policy never falls below the organization minimum.");

        root.MapGet("/organization/record-security-policy", static async Task<Ok<OrganizationRecordSecurityPolicyState>> ([FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RecordSecurityPolicyService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetOrganizationPolicyAsync(InternalAuthentication.RequireActor(context, validator), organizationId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetOrganizationRecordSecurityPolicy")
            .WithSummary("Phase C15 outstanding: the organization's record security minimum (any member); can_manage_policy for organization owners.");

        root.MapPut("/organization/record-security-policy", static async Task<Ok<OrganizationRecordSecurityPolicyState>> (UpdateRecordSecurityPolicyRequest request, HttpContext context, RecordSecurityPolicyService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var key = SecurityCommandEndpoints.RequireIdempotencyKey(context);
                return TypedResults.Ok(await service.UpdateOrganizationPolicyAsync(InternalAuthentication.RequireActor(context, validator), request, key, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("UpdateOrganizationRecordSecurityPolicy")
            .WithSummary("Phase C15 outstanding: sets the organization's record security minimum (organization owner, step-up, Idempotency-Key).");

        group.MapPost("/{formRecordId:guid}/challenge/recovery-requests", static async Task<Ok<RecordChallengeRecoveryRequestState>> (Guid formRecordId, CreateRecordChallengeRecoveryRequest request, HttpContext context, RecordChallengeRecoveryService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var key = SecurityCommandEndpoints.RequireIdempotencyKey(context);
                return TypedResults.Ok(await service.RequestAsync(InternalAuthentication.RequireActor(context, validator), formRecordId, request, key, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("RequestRecordChallengeRecovery")
            .WithSummary("Phase C15 outstanding: the record owner requests a lost-passphrase recovery (reason 10..500 characters; one open request per record; expires after 24 hours; Idempotency-Key). 409 RECORD_CHALLENGE_RECOVERY_CONFLICT.");

        root.MapGet("/organization/record-challenge-recovery-requests", static async Task<Ok<RecordChallengeRecoveryRequestList>> ([FromQuery(Name = "organization_id")] Guid organizationId, [FromQuery(Name = "status")] string? status, HttpContext context, RecordChallengeRecoveryService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.ListAsync(InternalAuthentication.RequireActor(context, validator), organizationId, status, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListRecordChallengeRecoveryRequests")
            .WithSummary("Phase C15 outstanding: the organization's passphrase recovery requests for approvers (organization owners and security administrators): record id, requester, reason and times only.");

        root.MapPost("/record-challenge-recovery-requests/{recoveryRequestId:guid}/approve", static async Task<Ok<RecordChallengeRecoveryRequestState>> (Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, HttpContext context, RecordChallengeRecoveryService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var key = SecurityCommandEndpoints.RequireIdempotencyKey(context);
                return TypedResults.Ok(await service.ApproveAsync(InternalAuthentication.RequireActor(context, validator), recoveryRequestId, request, key, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ApproveRecordChallengeRecovery")
            .WithSummary("Phase C15 outstanding: an organization owner or security administrator other than the requester approves (step-up); the requester then has 30 minutes to set a new passphrase once. The approver gains no record access.");

        root.MapPost("/record-challenge-recovery-requests/{recoveryRequestId:guid}/reject", static async Task<Ok<RecordChallengeRecoveryRequestState>> (Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, HttpContext context, RecordChallengeRecoveryService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var key = SecurityCommandEndpoints.RequireIdempotencyKey(context);
                return TypedResults.Ok(await service.RejectAsync(InternalAuthentication.RequireActor(context, validator), recoveryRequestId, request, key, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("RejectRecordChallengeRecovery")
            .WithSummary("Phase C15 outstanding: an organization owner or security administrator other than the requester rejects (step-up).");

        root.MapPost("/record-challenge-recovery-requests/{recoveryRequestId:guid}/withdraw", static async Task<Ok<RecordChallengeRecoveryRequestState>> (Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, HttpContext context, RecordChallengeRecoveryService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var key = SecurityCommandEndpoints.RequireIdempotencyKey(context);
                return TypedResults.Ok(await service.WithdrawAsync(InternalAuthentication.RequireActor(context, validator), recoveryRequestId, request, key, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("WithdrawRecordChallengeRecovery")
            .WithSummary("Phase C15 outstanding: the requester withdraws an open or approved, unused recovery request.");

        return endpoints;
    }
}
