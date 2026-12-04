using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5): the record access challenge routes of the private Authority contract. Every call carries the delegated
/// assertion and, for a browser session, <c>X-Delegated-Session-Digest</c>; the Authority decides permission, secret rules, throttling,
/// step-up and unlock binding. The secret travels only in the request body over the authenticated internal channel; nothing here logs it.
/// </summary>
public sealed partial class AuthorityHttpClient
{
    private static string ChallengePath(Guid formRecordId) => $"internal/v1/records/{formRecordId:D}/challenge";

    public Task<RecordChallengeState> GetRecordChallengeStateAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<RecordChallengeState>(HttpMethod.Get, $"{ChallengePath(formRecordId)}?organization_id={organizationId:D}", user, null, null, cancellationToken);
    }

    public Task<RecordChallengeState> ConfigureRecordChallengeAsync(DelegatedUserContext user, Guid formRecordId, ConfigureRecordChallengeCommand command, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return SendAsync<RecordChallengeState>(HttpMethod.Post, ChallengePath(formRecordId) + "/configure", user, command, idempotencyKey, cancellationToken);
    }

    public Task<RecordUnlockResult> VerifyRecordChallengeAsync(DelegatedUserContext user, Guid formRecordId, VerifyRecordChallengeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        return SendAsync<RecordUnlockResult>(HttpMethod.Post, ChallengePath(formRecordId) + "/verify", user, command, null, cancellationToken);
    }

    public Task<RecordChallengeState> RevokeRecordUnlocksAsync(DelegatedUserContext user, Guid formRecordId, RevokeRecordUnlocksCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        return SendAsync<RecordChallengeState>(HttpMethod.Post, ChallengePath(formRecordId) + "/revoke-unlocks", user, command, null, cancellationToken);
    }

    // ---- Phase C15 outstanding (OD-AI-1, OD-AI-5) ----

    public Task<FormRecordSecurityPolicyState> GetFormRecordSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<FormRecordSecurityPolicyState>(HttpMethod.Get, $"internal/v1/forms/{formDefinitionId:D}/record-security-policy?organization_id={organizationId:D}", user, null, null, cancellationToken);
    }

    public Task<FormRecordSecurityPolicyState> UpdateFormRecordSecurityPolicyAsync(DelegatedUserContext user, Guid formDefinitionId, UpdateRecordSecurityPolicyCommand command, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return SendAsync<FormRecordSecurityPolicyState>(HttpMethod.Put, $"internal/v1/forms/{formDefinitionId:D}/record-security-policy", user, command, idempotencyKey, cancellationToken);
    }

    public Task<OrganizationRecordSecurityPolicyState> GetOrganizationRecordSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<OrganizationRecordSecurityPolicyState>(HttpMethod.Get, $"internal/v1/organization/record-security-policy?organization_id={organizationId:D}", user, null, null, cancellationToken);
    }

    public Task<OrganizationRecordSecurityPolicyState> UpdateOrganizationRecordSecurityPolicyAsync(DelegatedUserContext user, UpdateRecordSecurityPolicyCommand command, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return SendAsync<OrganizationRecordSecurityPolicyState>(HttpMethod.Put, "internal/v1/organization/record-security-policy", user, command, idempotencyKey, cancellationToken);
    }

    public Task<RecordChallengeRecoveryRequestState> RequestRecordChallengeRecoveryAsync(DelegatedUserContext user, Guid formRecordId, CreateRecordChallengeRecoveryCommand command, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return SendAsync<RecordChallengeRecoveryRequestState>(HttpMethod.Post, ChallengePath(formRecordId) + "/recovery-requests", user, command, idempotencyKey, cancellationToken);
    }

    public Task<RecordChallengeRecoveryRequestList> ListRecordChallengeRecoveryRequestsAsync(DelegatedUserContext user, Guid organizationId, string? status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var query = status is null ? string.Empty : "&status=" + Uri.EscapeDataString(status);
        return SendAsync<RecordChallengeRecoveryRequestList>(HttpMethod.Get, $"internal/v1/organization/record-challenge-recovery-requests?organization_id={organizationId:D}{query}", user, null, null, cancellationToken);
    }

    public Task<RecordChallengeRecoveryRequestState> DecideRecordChallengeRecoveryAsync(DelegatedUserContext user, Guid recoveryRequestId, string decision, DecideRecordChallengeRecoveryCommand command, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (decision is not ("approve" or "reject" or "withdraw"))
        {
            throw new ArgumentOutOfRangeException(nameof(decision), decision, "approve, reject or withdraw");
        }

        return SendAsync<RecordChallengeRecoveryRequestState>(HttpMethod.Post, $"internal/v1/record-challenge-recovery-requests/{recoveryRequestId:D}/{decision}", user, command, idempotencyKey, cancellationToken);
    }
}
