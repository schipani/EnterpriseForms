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
}
