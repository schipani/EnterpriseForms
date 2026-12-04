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

        // ---- Phase C15 outstanding (OD-AI-1, OD-AI-5): form record security policy and lost-passphrase recovery (owner Sharing) ----
        var forms = endpoints.MapGroup(ApiVersions.V1Prefix + "/form-definitions/{formDefinitionId:guid}").WithTags(SharingEndpoints.OwnerName).WithFeatureOwner(SharingEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        forms.MapGet("/security-policy", static async Task<Ok<FormSecurityPolicyResponse>> (Guid formDefinitionId, HttpContext http, RecordSecurityPolicyHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.GetFormPolicyAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetFormSecurityPolicy")
            .WithSummary("The form's record security policy (passphrase Optional/Required; discovery AuthorizedListing/Concealed), the organization minimum and the effective (strictest) values, held by the Authority. Designers, record creators of the form and organization owners; others 404.");

        forms.MapPut("/security-policy", static async Task<Ok<FormSecurityPolicyResponse>> (Guid formDefinitionId, UpdateRecordSecurityPolicyRequest request, HttpContext http, RecordSecurityPolicyHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var context = BusinessAuthentication.RequireContext(http);
                return TypedResults.Ok(await handler.UpdateFormPolicyAsync(context, formDefinitionId, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("UpdateFormSecurityPolicy")
            .WithSummary("Sets the form's record security policy (designer of the form; step-up; Idempotency-Key). RECORD_SECURITY_POLICY_VERSION_CONFLICT 409 on a stale expectedPolicyRevision. The effective policy never falls below the organization minimum.");

        record.MapPost("/challenge/recovery-requests", static async Task<Ok<RecordChallengeRecoveryRequestSummary>> (Guid formRecordId, CreateRecordChallengeRecoveryRequest request, HttpContext http, RecordSecurityPolicyHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var context = BusinessAuthentication.RequireContext(http);
                return TypedResults.Ok(await handler.RequestRecoveryAsync(context, formRecordId, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("RequestRecordChallengeRecovery")
            .WithSummary("The record owner asks for a dual-control recovery of a lost passphrase (reason 10 to 500 characters; one open request per record; expires after 24 hours). RECORD_CHALLENGE_RECOVERY_CONFLICT 409.");

        var organization = endpoints.MapGroup(ApiVersions.V1Prefix + "/organizations/current").WithTags(SharingEndpoints.OwnerName).WithFeatureOwner(SharingEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        organization.MapGet("/record-challenge-recovery-requests", static async Task<Ok<RecordChallengeRecoveryRequestListResponse>> (string? status, HttpContext http, RecordSecurityPolicyHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.ListRecoveryRequestsAsync(BusinessAuthentication.RequireContext(http), status, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListRecordChallengeRecoveryRequests")
            .WithSummary("Passphrase recovery requests for approvers (organization owners and security administrators): record id, requester, reason and times only, never record content. RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED 403 for others.");

        var recovery = endpoints.MapGroup(ApiVersions.V1Prefix + "/record-challenge-recovery-requests/{recoveryRequestId:guid}").WithTags(SharingEndpoints.OwnerName).WithFeatureOwner(SharingEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        foreach (var (decision, name, summary) in new[]
        {
            ("approve", "ApproveRecordChallengeRecovery", "Approves a passphrase recovery (an organization owner or security administrator other than the requester; step-up). The requester then has 30 minutes to set a new passphrase once; the approver gains no record access."),
            ("reject", "RejectRecordChallengeRecovery", "Rejects a passphrase recovery (an organization owner or security administrator other than the requester; step-up)."),
            ("withdraw", "WithdrawRecordChallengeRecovery", "The requester withdraws an open or approved, unused passphrase recovery request."),
        })
        {
            recovery.MapPost("/" + decision, async Task<Ok<RecordChallengeRecoveryRequestSummary>> (Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, HttpContext http, RecordSecurityPolicyHandlers handler, CancellationToken cancellationToken) =>
                {
                    http.Response.Headers.CacheControl = "no-store";
                    var context = BusinessAuthentication.RequireContext(http);
                    return TypedResults.Ok(await handler.DecideRecoveryAsync(context, recoveryRequestId, decision, request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false));
                })
                .WithName(name)
                .WithSummary(summary);
        }
    }
}
