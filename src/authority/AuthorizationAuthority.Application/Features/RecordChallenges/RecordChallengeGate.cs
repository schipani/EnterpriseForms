using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sessions;

namespace AuthorizationAuthority.Application.Features.RecordChallenges;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, §4C.6): the single record-challenge enforcement rule, applied by every Authority path that releases
/// record content (permission checks, projection verification, history, indexed search, exports). It is evaluated only AFTER the
/// caller's permission was allowed, so it never reveals challenge state to an unauthorized caller, and it never grants anything.
/// <para>A record with an enabled challenge is released only with a valid unlock: not revoked, not expired, of the same user, in the same
/// live Authority session (named by <c>X-Delegated-Session-Digest</c>), at the challenge's current policy version and at the organization's
/// current authorization revision. Calls without a session (workers, jobs, exports, imports) never satisfy it: challenged records are
/// refused or excluded. Discover is never gated.</para>
/// </summary>
public static class RecordChallengeGate
{
    /// <summary>The denial reason / error code of a challenged record without a valid unlock (403).</summary>
    public const string ChallengeRequired = "RECORD_CHALLENGE_REQUIRED";

    /// <summary>The content actions the gate applies to (on a record, or on a field or document item of a record).</summary>
    public static bool IsGatedAction(ResourceKind kind, RequestedAction action) =>
        kind is ResourceKind.FormRecord or ResourceKind.FieldItem or ResourceKind.DocumentItem
        && action is RequestedAction.Read or RequestedAction.Edit or RequestedAction.Download or RequestedAction.Replace;

    public static AuthorityException Required() => new(ChallengeRequired, 403, false, "the record requires its access challenge to be unlocked in this session");

    /// <summary>
    /// The live Authority session of <paramref name="bound"/> named by the digest (base64 SHA-256 of the session secret), or null when the
    /// digest is absent, malformed, unknown, of another identity or organization, revoked, expired or idle. Never throws on a bad digest.
    /// </summary>
    public static async Task<AuthenticatedSession?> ResolveSessionAsync(IAuthorityScope scope, Guid organizationId, BoundActor bound, string? sessionDigestBase64, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(bound);
        if (string.IsNullOrWhiteSpace(sessionDigestBase64))
        {
            return null;
        }

        var digest = new byte[32];
        if (!Convert.TryFromBase64String(sessionDigestBase64, digest, out var written) || written != 32)
        {
            return null;
        }

        var session = await scope.FindSessionByDigestAsync(digest, cancellationToken).ConfigureAwait(false);
        return IsLive(session, organizationId, bound.Binding.IdentityBindingId, now) ? session : null;
    }

    public static bool IsLive(AuthenticatedSession? session, Guid organizationId, Guid identityBindingId, DateTimeOffset now) =>
        session is not null && session.OrganizationId == organizationId && session.IdentityBindingId == identityBindingId && session.SessionRevokedOn is null
        && now < session.SessionExpiresOn && now - session.SessionLastSeenOn <= TimeSpan.FromSeconds(session.SessionIdleTimeoutSeconds);

    /// <summary>
    /// The records among <paramref name="formRecordIds"/> that have an enabled challenge and no valid unlock of the caller in
    /// <paramref name="session"/> (null: no session, so every challenged record is locked). Records without an enabled challenge are
    /// never returned. One query for the challenges; a second only when at least one record is challenged and a session is present.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> LockedRecordsAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        if (formRecordIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var challenges = await scope.RecordChallenges.GetEnabledChallengesAsync(state.OrganizationId, formRecordIds, cancellationToken).ConfigureAwait(false);
        return await LockedAmongAsync(scope, state, authorityUserId, session, challenges, now, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlySet<Guid>> LockedAmongAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        List<Domain.Features.RecordChallenges.RecordAccessChallenge> challenges, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (challenges.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var locked = challenges.Select(c => c.FormRecordId).ToHashSet();
        if (session is null)
        {
            return locked;
        }

        var unlocks = await scope.RecordChallenges.GetUnrevokedUnlocksAsync(state.OrganizationId, authorityUserId, session.AuthenticatedSessionId, locked, cancellationToken).ConfigureAwait(false);
        foreach (var challenge in challenges)
        {
            if (unlocks.Any(u => u.FormRecordId == challenge.FormRecordId && u.AuthorityUserId == authorityUserId && u.AuthenticatedSessionId == session.AuthenticatedSessionId
                && u.UnlockRevokedOn is null && now < u.UnlockExpiresOn && u.ChallengePolicyVersion == challenge.ChallengePolicyVersion
                && u.UnlockAuthorizationRevision == state.AuthorizationRevision))
            {
                locked.Remove(challenge.FormRecordId);
            }
        }

        return locked;
    }

    /// <summary>Resolves the caller's session from the actor's delegated session digest, then <see cref="LockedRecordsAsync"/>.</summary>
    public static async Task<IReadOnlySet<Guid>> LockedRecordsForActorAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyCollection<Guid> formRecordIds,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bound);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        if (formRecordIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        // Fast path: nothing is challenged, so no session lookup is needed.
        var challenged = await scope.RecordChallenges.GetEnabledChallengesAsync(state.OrganizationId, formRecordIds, cancellationToken).ConfigureAwait(false);
        if (challenged.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var session = await ResolveSessionAsync(scope, state.OrganizationId, bound, bound.Actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
        return await LockedAmongAsync(scope, state, bound.AuthorityUserId, session, challenged, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Throws <see cref="Required"/> when the record is challenged and not unlocked for the actor in its session.</summary>
    public static async Task RequireUnlockedAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, Guid formRecordId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if ((await LockedRecordsForActorAsync(scope, state, bound, [formRecordId], now, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            throw Required();
        }
    }
}
