using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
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
    /// Upper bound of the parent walk (levels of <c>form_record#parent</c> followed). Related-form nesting is bounded far below it (imports:
    /// 8); a chain that does not end within it is treated as challenged and locked (fail closed), never as unchallenged.
    /// </summary>
    public const int MaximumAncestorDepth = 16;

    /// <summary>
    /// The records among <paramref name="formRecordIds"/> that are locked for the caller in <paramref name="session"/> (null: no session, so
    /// every challenged record is locked). C15 review B1 (§4C.5, §4S.4): SpiceDB gives a parent's effective owner every child
    /// (<c>effective_owner = owner + parent-&gt;effective_owner</c>), so a record is locked when IT OR ANY ANCESTOR (the Authority's active
    /// parent edges) has an enabled challenge that the caller has not unlocked: each challenged record of the chain needs its own unlock (an
    /// ancestor's unlock covers its descendants; a child's own challenge still needs the child's unlock). Records with no challenged record
    /// in their chain are never returned. Nothing is queried beyond one existence check while the organization has no enabled challenge.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> LockedRecordsAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        var chains = await ChallengedChainsAsync(scope, state.OrganizationId, formRecordIds, cancellationToken).ConfigureAwait(false);
        return await LockedAmongAsync(scope, state, authorityUserId, session, chains, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether any of the records, or any of their ancestors, has an enabled challenge (bulk paths without an unlock session, e.g. exports,
    /// refuse such records).
    /// </summary>
    public static async Task<bool> AnyChallengedAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        return (await ChallengedChainsAsync(scope, organizationId, formRecordIds, cancellationToken).ConfigureAwait(false)).Count > 0;
    }

    /// <summary>
    /// For each record whose chain (the record and its ancestors) holds an enabled challenge: those challenges; a null list when the chain
    /// could not be resolved within <see cref="MaximumAncestorDepth"/> (locked, fail closed). Records without one are absent. Queries: one
    /// existence check; then one parent-edge query per level of the deepest chain and one challenge query.
    /// </summary>
    private static async Task<Dictionary<Guid, List<RecordAccessChallenge>?>> ChallengedChainsAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyCollection<Guid> formRecordIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, List<RecordAccessChallenge>?>();
        if (formRecordIds.Count == 0 || !await scope.RecordChallenges.OrganizationHasEnabledChallengesAsync(organizationId, cancellationToken).ConfigureAwait(false))
        {
            return result;
        }

        // Breadth-first over the active parent edges, one batched query per level.
        var parents = new Dictionary<Guid, List<Guid>>();
        var walked = new HashSet<Guid>();
        var frontier = formRecordIds.Distinct().ToList();
        for (var level = 0; level < MaximumAncestorDepth && frontier.Count > 0; level++)
        {
            walked.UnionWith(frontier);
            var edges = await scope.RecordChallenges.GetActiveParentEdgesAsync(organizationId, frontier, cancellationToken).ConfigureAwait(false);
            foreach (var (child, parent) in edges)
            {
                if (!parents.TryGetValue(child, out var list))
                {
                    parents[child] = list = [];
                }

                list.Add(parent);
            }

            frontier = edges.Select(e => e.ParentFormRecordId).Where(p => !walked.Contains(p)).Distinct().ToList();
        }

        // Records reached but never walked (the bound was hit) leave their chain undetermined.
        var unresolved = frontier.ToHashSet();
        var challenges = (await scope.RecordChallenges.GetEnabledChallengesAsync(organizationId, walked.Concat(unresolved).ToList(), cancellationToken).ConfigureAwait(false))
            .ToDictionary(c => c.FormRecordId);
        foreach (var record in formRecordIds.Distinct())
        {
            var applicable = new List<RecordAccessChallenge>();
            var indeterminate = false;
            var seen = new HashSet<Guid> { record };
            var stack = new Stack<Guid>([record]);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (challenges.TryGetValue(current, out var challenge))
                {
                    applicable.Add(challenge);
                }

                if (unresolved.Contains(current))
                {
                    indeterminate = true;
                }

                foreach (var parent in parents.GetValueOrDefault(current) ?? [])
                {
                    if (seen.Add(parent))
                    {
                        stack.Push(parent);
                    }
                }
            }

            if (indeterminate)
            {
                result[record] = null;
            }
            else if (applicable.Count > 0)
            {
                result[record] = applicable;
            }
        }

        return result;
    }

    private static async Task<IReadOnlySet<Guid>> LockedAmongAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        Dictionary<Guid, List<RecordAccessChallenge>?> chains, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (chains.Count == 0)
        {
            return new HashSet<Guid>();
        }

        if (session is null)
        {
            return chains.Keys.ToHashSet();
        }

        var challenged = chains.Values.OfType<List<RecordAccessChallenge>>().SelectMany(c => c).DistinctBy(c => c.FormRecordId).ToList();
        var unlocks = await scope.RecordChallenges.GetUnrevokedUnlocksAsync(state.OrganizationId, authorityUserId, session.AuthenticatedSessionId, challenged.Select(c => c.FormRecordId).ToList(), cancellationToken).ConfigureAwait(false);
        var unlocked = challenged.Where(challenge => unlocks.Any(u => u.FormRecordId == challenge.FormRecordId && u.AuthorityUserId == authorityUserId && u.AuthenticatedSessionId == session.AuthenticatedSessionId
                && u.UnlockRevokedOn is null && now < u.UnlockExpiresOn && u.ChallengePolicyVersion == challenge.ChallengePolicyVersion
                && u.UnlockAuthorizationRevision == state.AuthorizationRevision))
            .Select(c => c.FormRecordId).ToHashSet();
        return chains.Where(chain => chain.Value is null || chain.Value.Any(c => !unlocked.Contains(c.FormRecordId))).Select(chain => chain.Key).ToHashSet();
    }

    /// <summary>Resolves the caller's session from the actor's delegated session digest, then <see cref="LockedRecordsAsync"/>.</summary>
    public static async Task<IReadOnlySet<Guid>> LockedRecordsForActorAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyCollection<Guid> formRecordIds,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(bound);
        ArgumentNullException.ThrowIfNull(formRecordIds);

        // Fast path: nothing in the records' chains is challenged, so no session lookup is needed.
        var chains = await ChallengedChainsAsync(scope, state.OrganizationId, formRecordIds, cancellationToken).ConfigureAwait(false);
        if (chains.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var session = await ResolveSessionAsync(scope, state.OrganizationId, bound, bound.Actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
        return await LockedAmongAsync(scope, state, bound.AuthorityUserId, session, chains, now, cancellationToken).ConfigureAwait(false);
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
