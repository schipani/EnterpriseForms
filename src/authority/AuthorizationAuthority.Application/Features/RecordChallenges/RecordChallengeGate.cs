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
    /// Phase C15 outstanding (OD-AI-2): the denial reason / error code of a record whose effective requirement is Required while no enabled
    /// challenge protects it (its own or an ancestor's), for every caller except a holder of <c>transfer_ownership</c> in the record's chain
    /// (who keeps access to set it up) — and for every caller on a bulk path without a session (403).
    /// </summary>
    public const string SetupRequired = "RECORD_CHALLENGE_SETUP_REQUIRED";

    public static AuthorityException SetupRequiredError() => new(SetupRequired, 403, false, "the record requires an access challenge that its owner has not set up yet");

    /// <summary>The exception of a lock reason (<see cref="ChallengeRequired"/> or <see cref="SetupRequired"/>).</summary>
    public static AuthorityException Denial(string reasonCode) => reasonCode == SetupRequired ? SetupRequiredError() : Required();

    /// <summary>Whether a denial reason is one of the record-protection locks (never a permission denial).</summary>
    public static bool IsLockReason(string? reasonCode) => reasonCode is ChallengeRequired or SetupRequired;

    /// <summary>
    /// Phase C15 outstanding: one record's lock for the caller. <c>IsConcealed</c> (OD-AI-3): the record's effective discovery mode — the
    /// strictest over its chain — is Concealed, so every enumerating surface omits it as if it were not discoverable. Metadata per mode:
    /// AuthorizedListing — id, form name, owner and lock state are listed; Concealed — nothing is listed, and by a known id only the lock
    /// prompt (no form name, title or owner) until unlocked.
    /// </summary>
    public sealed record RecordLock(string ReasonCode, bool IsConcealed);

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
    /// every protected record is locked). C15 review B1 (§4C.5, §4S.4): SpiceDB gives a parent's effective owner every child
    /// (<c>effective_owner = owner + parent-&gt;effective_owner</c>), so a record is locked when IT OR ANY ANCESTOR (the Authority's active
    /// parent edges) has an enabled challenge that the caller has not unlocked: each challenged record of the chain needs its own unlock (an
    /// ancestor's unlock covers its descendants; a child's own challenge still needs the child's unlock). Phase C15 outstanding (OD-AI-2): or
    /// when a record of its chain must be protected (effective requirement Required) and no enabled challenge protects it yet. Nothing is
    /// queried beyond one existence check and one policy read while the organization has no enabled challenge and no Required policy.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> LockedRecordsAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset now, CancellationToken cancellationToken) =>
        (await EvaluateLocksAsync(scope, state, authorityUserId, session, formRecordIds, now, cancellationToken).ConfigureAwait(false)).Keys.ToHashSet();

    /// <summary>
    /// Whether any of the records is protected on a bulk path without an unlock session (e.g. exports, which refuse such records): it or an
    /// ancestor has an enabled challenge, or its chain requires one that is not set up.
    /// </summary>
    public static async Task<bool> AnyChallengedAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        var state = new OrganizationAuthorizationState { OrganizationId = organizationId };
        return (await EvaluateLocksAsync(scope, state, Guid.Empty, null, formRecordIds, DateTimeOffset.MinValue, cancellationToken).ConfigureAwait(false)).Count > 0;
    }

    /// <summary>
    /// Phase C15 outstanding (OD-AI-3): the records among <paramref name="formRecordIds"/> that every ENUMERATING surface must omit for the
    /// caller — locked for the caller in <paramref name="session"/> (null: bulk path, every protected record is locked) and concealed. One
    /// policy read and nothing else while the organization has no Concealed policy.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ConcealedLockedAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        if (formRecordIds.Count == 0 || !(await RecordSecurityPolicySet.LoadAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false)).AnyConcealed)
        {
            return new HashSet<Guid>();
        }

        var locks = await EvaluateLocksAsync(scope, state, authorityUserId, session, formRecordIds, now, cancellationToken).ConfigureAwait(false);
        return locks.Where(l => l.Value.IsConcealed).Select(l => l.Key).ToHashSet();
    }

    /// <summary><see cref="ConcealedLockedAsync"/> for the actor in the session named by its delegated session digest.</summary>
    public static async Task<IReadOnlySet<Guid>> ConcealedLockedForActorAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyCollection<Guid> formRecordIds,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(bound);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        if (formRecordIds.Count == 0 || !(await RecordSecurityPolicySet.LoadAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false)).AnyConcealed)
        {
            return new HashSet<Guid>();
        }

        var session = await ResolveSessionAsync(scope, state.OrganizationId, bound, bound.Actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
        return await ConcealedLockedAsync(scope, state, bound.AuthorityUserId, session, formRecordIds, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Phase C15 outstanding (review m-3): the locks of the records among <paramref name="formRecordIds"/> that are Concealed and locked for the
    /// actor in its session (by-id surfaces that show only the lock prompt until unlocked). One policy read while nothing is Concealed.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, RecordLock>> ConcealedLocksForActorAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound,
        IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(bound);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        if (formRecordIds.Count == 0 || !(await RecordSecurityPolicySet.LoadAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false)).AnyConcealed)
        {
            return new Dictionary<Guid, RecordLock>();
        }

        var locks = await LocksForActorAsync(scope, state, bound, formRecordIds, now, cancellationToken).ConfigureAwait(false);
        return locks.Where(l => l.Value.IsConcealed).ToDictionary(l => l.Key, l => l.Value);
    }

    /// <summary>
    /// The single lock evaluation (Phase C15 + outstanding OD-AI-2/3): for each locked record its reason and concealment; released records are
    /// absent. Order of reasons: a chain that requires a challenge nobody set up locks with <see cref="SetupRequired"/> unless the caller
    /// (with a live session) owns a record of the chain; otherwise a challenged level the caller has not unlocked locks with
    /// <see cref="ChallengeRequired"/>. A chain beyond <see cref="MaximumAncestorDepth"/> is locked (fail closed).
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, RecordLock>> EvaluateLocksAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(formRecordIds);
        var result = new Dictionary<Guid, RecordLock>();
        if (formRecordIds.Count == 0)
        {
            return result;
        }

        var organizationId = state.OrganizationId;
        var hasChallenges = await scope.RecordChallenges.OrganizationHasEnabledChallengesAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var policies = await RecordSecurityPolicySet.LoadAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        if (!hasChallenges && !policies.AnyRequired)
        {
            return result;
        }

        var walk = await WalkCoreAsync(scope, organizationId, formRecordIds, hasChallenges, cancellationToken).ConfigureAwait(false);
        var forms = policies.HasFormPolicies
            ? await scope.RecordChallenges.GetRecordFormDefinitionsAsync(organizationId, walk.Nodes.ToList(), cancellationToken).ConfigureAwait(false)
            : [];
        string RequirementOf(Guid node) => policies.EffectiveFor(forms.TryGetValue(node, out var form) ? form : null).Requirement;
        string DiscoveryOf(Guid node) => policies.EffectiveFor(forms.TryGetValue(node, out var form) ? form : null).Discovery;

        var chains = formRecordIds.Distinct().ToDictionary(r => r, walk.ChainOf);
        var challenged = chains.Values.SelectMany(c => c.NearestFirst).ToList();
        var unlocked = await ValidUnlocksAsync(scope, state, authorityUserId, session, challenged, now, cancellationToken).ConfigureAwait(false);
        var setup = chains.Where(c => policies.AnyRequired && c.Value.Nodes.Any(n => RequirementOf(n) == RecordChallengeRequirements.Required && !walk.IsCovered(n))).Select(c => c.Key).ToHashSet();
        var exempt = session is null || setup.Count == 0 ? new HashSet<Guid>()
            : await OwnedChainsAsync(scope, organizationId, authorityUserId, setup.ToDictionary(r => r, r => chains[r].Nodes), cancellationToken).ConfigureAwait(false);
        foreach (var (record, chain) in chains)
        {
            string? reason = setup.Contains(record) && !exempt.Contains(record) ? SetupRequired
                : chain.IsIndeterminate || chain.NearestFirst.Any(c => !unlocked.ContainsKey(c.FormRecordId)) ? ChallengeRequired
                : null;
            if (reason is not null)
            {
                result[record] = new RecordLock(reason, policies.AnyConcealed && chain.Nodes.Any(n => DiscoveryOf(n) == RecordDiscoveryModes.Concealed));
            }
        }

        return result;
    }

    /// <summary>The records whose chain holds a record the user owns (directly or through an active team): the holders who set a challenge up.</summary>
    private static async Task<HashSet<Guid>> OwnedChainsAsync(IAuthorityScope scope, Guid organizationId, Guid authorityUserId, Dictionary<Guid, IReadOnlyList<Guid>> chains, CancellationToken cancellationToken)
    {
        var owners = await scope.RecordChallenges.GetActiveOwnerEdgesAsync(organizationId, chains.Values.SelectMany(n => n).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
        var teams = owners.Any(o => o.SubjectTypeName == ResourceTypeNames.Team)
            ? await scope.RecordChallenges.GetActiveTeamsOfUserAsync(organizationId, authorityUserId, cancellationToken).ConfigureAwait(false)
            : [];
        var owned = owners.Where(o => (o.SubjectTypeName == ResourceTypeNames.User && o.SubjectEntityId == authorityUserId) || (o.SubjectTypeName == ResourceTypeNames.Team && teams.Contains(o.SubjectEntityId)))
            .Select(o => o.FormRecordId).ToHashSet();
        return chains.Where(c => c.Value.Any(owned.Contains)).Select(c => c.Key).ToHashSet();
    }

    /// <summary>
    /// Phase C15 outstanding (OD-AI-2): whether the record's chain requires a challenge that no enabled challenge provides yet (independent of
    /// the caller), and the record's own effective requirement and discovery mode.
    /// </summary>
    public static async Task<(bool IsSetupRequired, string Requirement, string Discovery)> ProtectionOfAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var policies = await RecordSecurityPolicySet.LoadAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var ownForm = (await scope.RecordChallenges.GetRecordFormDefinitionsAsync(organizationId, [formRecordId], cancellationToken).ConfigureAwait(false)).TryGetValue(formRecordId, out var f) ? f : (Guid?)null;
        var own = policies.EffectiveFor(ownForm);
        if (!policies.AnyRequired)
        {
            return (false, own.Requirement, own.Discovery);
        }

        var hasChallenges = await scope.RecordChallenges.OrganizationHasEnabledChallengesAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var walk = await WalkCoreAsync(scope, organizationId, [formRecordId], hasChallenges, cancellationToken).ConfigureAwait(false);
        var forms = policies.HasFormPolicies ? await scope.RecordChallenges.GetRecordFormDefinitionsAsync(organizationId, walk.Nodes.ToList(), cancellationToken).ConfigureAwait(false) : [];
        var setup = walk.ChainOf(formRecordId).Nodes.Any(n => policies.EffectiveFor(forms.TryGetValue(n, out var form) ? form : null).Requirement == RecordChallengeRequirements.Required && !walk.IsCovered(n));
        return (setup, own.Requirement, own.Discovery);
    }

    /// <summary>
    /// The parent walk of <paramref name="formRecordIds"/> (breadth-first over the active parent edges, one batched query per level, at
    /// most <see cref="MaximumAncestorDepth"/> levels) and the enabled challenges of every record reached; null (nothing queried beyond one
    /// existence check) while the organization has no enabled challenge.
    /// </summary>
    private static async Task<ChainWalk?> WalkAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        if (formRecordIds.Count == 0 || !await scope.RecordChallenges.OrganizationHasEnabledChallengesAsync(organizationId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return await WalkCoreAsync(scope, organizationId, formRecordIds, includeChallenges: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The bounded parent walk; the enabled challenges of every record reached are read only when <paramref name="includeChallenges"/>.</summary>
    private static async Task<ChainWalk> WalkCoreAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, bool includeChallenges, CancellationToken cancellationToken)
    {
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
        var challenges = includeChallenges
            ? (await scope.RecordChallenges.GetEnabledChallengesAsync(organizationId, walked.Concat(unresolved).ToList(), cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.FormRecordId)
            : [];
        return new ChainWalk(parents, challenges, unresolved, walked);
    }

    /// <summary>One record's challenged chain: its enabled challenges nearest first (the record's own, then by ancestor distance).</summary>
    public sealed record ChallengeChain(IReadOnlyList<RecordAccessChallenge> NearestFirst, bool IsIndeterminate)
    {
        public static readonly ChallengeChain None = new([], false);

        /// <summary>Every record of the chain (the record first, then its ancestors by distance); empty for <see cref="None"/>.</summary>
        public IReadOnlyList<Guid> Nodes { get; init; } = [];
    }

    private sealed record ChainWalk(Dictionary<Guid, List<Guid>> Parents, Dictionary<Guid, RecordAccessChallenge> Challenges, HashSet<Guid> Unresolved, HashSet<Guid> Walked)
    {
        private readonly Dictionary<Guid, bool> covered = [];

        /// <summary>Every record reached by the walk (the starting records and their resolved ancestors).</summary>
        public IEnumerable<Guid> Nodes => Walked.Concat(Unresolved).Distinct();

        /// <summary>Whether the record or an ancestor has an enabled challenge (OD-AI-2: a Required record so covered is set up).</summary>
        public bool IsCovered(Guid record) => IsCovered(record, []);

        private bool IsCovered(Guid record, HashSet<Guid> visiting)
        {
            if (covered.TryGetValue(record, out var known))
            {
                return known;
            }

            if (!visiting.Add(record))
            {
                return false;
            }

            var result = Challenges.ContainsKey(record) || (Parents.GetValueOrDefault(record) ?? []).Any(p => IsCovered(p, visiting));
            covered[record] = result;
            return result;
        }

        /// <summary>Breadth-first from the record (deterministic: parents in id order), so the list is ordered by distance.</summary>
        public ChallengeChain ChainOf(Guid record)
        {
            var applicable = new List<RecordAccessChallenge>();
            var indeterminate = false;
            var seen = new HashSet<Guid> { record };
            var queue = new Queue<Guid>([record]);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (Challenges.TryGetValue(current, out var challenge))
                {
                    applicable.Add(challenge);
                }

                if (Unresolved.Contains(current))
                {
                    indeterminate = true;
                }

                foreach (var parent in (Parents.GetValueOrDefault(current) ?? []).Order())
                {
                    if (seen.Add(parent))
                    {
                        queue.Enqueue(parent);
                    }
                }
            }

            return new ChallengeChain(applicable, indeterminate) { Nodes = Order(record) };
        }

        /// <summary>The record and its ancestors, breadth-first (deterministic: parents in id order).</summary>
        private List<Guid> Order(Guid record)
        {
            var order = new List<Guid> { record };
            var seen = new HashSet<Guid> { record };
            for (var i = 0; i < order.Count; i++)
            {
                foreach (var parent in (Parents.GetValueOrDefault(order[i]) ?? []).Order())
                {
                    if (seen.Add(parent))
                    {
                        order.Add(parent);
                    }
                }
            }

            return order;
        }
    }

    /// <summary>The record's challenged chain (<see cref="ChallengeChain.None"/> while the organization has no enabled challenge).</summary>
    public static async Task<ChallengeChain> ChainOfAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var walk = await WalkAsync(scope, organizationId, [formRecordId], cancellationToken).ConfigureAwait(false);
        return walk?.ChainOf(formRecordId) ?? ChallengeChain.None;
    }

    /// <summary>
    /// The valid unlock (not revoked, not expired, same user and live session, current policy version and authorization revision) of each
    /// challenge the caller holds in <paramref name="session"/>, as the latest expiry per challenged record; empty without a session.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ValidUnlocksAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId,
        AuthenticatedSession? session, IReadOnlyCollection<RecordAccessChallenge> challenges, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(challenges);
        var result = new Dictionary<Guid, DateTimeOffset>();
        if (session is null || challenges.Count == 0)
        {
            return result;
        }

        var distinct = challenges.DistinctBy(c => c.FormRecordId).ToList();
        var unlocks = await scope.RecordChallenges.GetUnrevokedUnlocksAsync(state.OrganizationId, authorityUserId, session.AuthenticatedSessionId, distinct.Select(c => c.FormRecordId).ToList(), cancellationToken).ConfigureAwait(false);
        foreach (var challenge in distinct)
        {
            var valid = unlocks.Where(u => u.FormRecordId == challenge.FormRecordId && u.AuthorityUserId == authorityUserId && u.AuthenticatedSessionId == session.AuthenticatedSessionId
                    && u.UnlockRevokedOn is null && now < u.UnlockExpiresOn && u.ChallengePolicyVersion == challenge.ChallengePolicyVersion
                    && u.UnlockAuthorizationRevision == state.AuthorizationRevision)
                .Select(u => (DateTimeOffset?)u.UnlockExpiresOn).Max();
            if (valid is { } expiresOn)
            {
                result[challenge.FormRecordId] = expiresOn;
            }
        }

        return result;
    }

    /// <summary>
    /// C15 review (ancestor unlock): the challenge a verify on <paramref name="formRecordId"/> evaluates — the NEAREST challenge of the
    /// record's chain (its own first, then by ancestor distance) that the caller has not validly unlocked in <paramref name="session"/>;
    /// when every level is unlocked, the record's own enabled challenge (a renewal, as before); otherwise null (nothing to verify). A
    /// chain beyond <see cref="MaximumAncestorDepth"/> yields only the levels the walk resolved (the gate keeps such a record locked). The
    /// caller of this method has already been allowed on <paramref name="formRecordId"/>; an unlock it issues for an ancestor never
    /// grants anything on the ancestor itself, because the gate runs only after the ancestor's own permission was allowed.
    /// </summary>
    public static async Task<RecordAccessChallenge?> UnlockTargetAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        Guid formRecordId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        var chain = await ChainOfAsync(scope, state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        return await UnlockTargetAsync(scope, state, authorityUserId, session, formRecordId, chain, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><see cref="UnlockTargetAsync(IAuthorityScope, OrganizationAuthorizationState, Guid, AuthenticatedSession?, Guid, DateTimeOffset, CancellationToken)"/> over an already walked chain.</summary>
    public static async Task<RecordAccessChallenge?> UnlockTargetAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession? session,
        Guid formRecordId, ChallengeChain chain, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.NearestFirst.Count == 0)
        {
            return null;
        }

        var unlocked = await ValidUnlocksAsync(scope, state, authorityUserId, session, chain.NearestFirst, now, cancellationToken).ConfigureAwait(false);
        return chain.NearestFirst.FirstOrDefault(c => !unlocked.ContainsKey(c.FormRecordId))
               ?? (chain.NearestFirst[0].FormRecordId == formRecordId ? chain.NearestFirst[0] : null);
    }

    /// <summary>
    /// Resolves the caller's session from the actor's delegated session digest, then <see cref="EvaluateLocksAsync"/>: each locked record of
    /// <paramref name="formRecordIds"/> with its reason.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, RecordLock>> LocksForActorAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyCollection<Guid> formRecordIds,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(bound);
        ArgumentNullException.ThrowIfNull(formRecordIds);

        // Fast path: nothing is challenged and nothing is required in the organization, so no session lookup is needed.
        if (!await IsActiveAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false))
        {
            return new Dictionary<Guid, RecordLock>();
        }

        var session = await ResolveSessionAsync(scope, state.OrganizationId, bound, bound.Actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
        return await EvaluateLocksAsync(scope, state, bound.AuthorityUserId, session, formRecordIds, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The records locked for the actor (<see cref="LocksForActorAsync"/> without the reasons).</summary>
    public static async Task<IReadOnlySet<Guid>> LockedRecordsForActorAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyCollection<Guid> formRecordIds,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        (await LocksForActorAsync(scope, state, bound, formRecordIds, now, cancellationToken).ConfigureAwait(false)).Keys.ToHashSet();

    /// <summary>
    /// Whether the gate can lock anything in the organization: an enabled challenge exists or a policy requires one (the cheap condition
    /// under which content checks resolve items to records at all).
    /// </summary>
    public static async Task<bool> IsActiveAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return await scope.RecordChallenges.OrganizationHasEnabledChallengesAsync(organizationId, cancellationToken).ConfigureAwait(false)
               || (await RecordSecurityPolicySet.LoadAsync(scope, organizationId, cancellationToken).ConfigureAwait(false)).AnyRequired;
    }

    /// <summary>Throws the lock's exception (<see cref="ChallengeRequired"/> or <see cref="SetupRequired"/>) when the record is locked for the actor in its session.</summary>
    public static async Task RequireUnlockedAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, Guid formRecordId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if ((await LocksForActorAsync(scope, state, bound, [formRecordId], now, cancellationToken).ConfigureAwait(false)).TryGetValue(formRecordId, out var locked))
        {
            throw Denial(locked.ReasonCode);
        }
    }
}
