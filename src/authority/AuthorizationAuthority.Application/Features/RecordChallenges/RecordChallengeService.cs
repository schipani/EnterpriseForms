using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;

namespace AuthorizationAuthority.Application.Features.RecordChallenges;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, §4C.8; SEC-03, SEC-16; SIM-31/32): the record access challenge (passphrase) — state, owner management and
/// verification. Everything lives in the Authority; nothing is a security command and nothing advances the authorization revision.
/// <list type="bullet">
/// <item><b>GetState</b>: discover on the record, else the concealment 404.</item>
/// <item><b>Configure</b> (Enable, Rotate, Disable) and <b>RevokeUnlocks</b>: <c>transfer_ownership</c> on the record (the owner user or an
/// active owning-team member) and step-up. Enable, Rotate and Disable increment the policy version and revoke every unlock. Phase C15
/// outstanding: Rotate and Disable need the caller's own unlock of the record (OD-AI-4) unless a Rotate completes an approved recovery
/// (OD-AI-5); Disable is refused while the record's effective requirement is Required (OD-AI-2).</item>
/// <item><b>Verify</b>: the caller's own access to the record first (else the concealment 404, and the passphrase is never evaluated),
/// then the durable throttle (counted before hashing), then Argon2id outside any lock, then an unlock bound to the user, the live session,
/// the policy version and the authorization revision. Every failure is the same generic <c>RECORD_CHALLENGE_FAILED</c>. C15 review
/// (ancestor unlock): the challenge verified is the nearest one of the record's chain that the caller has not unlocked
/// (<see cref="RecordChallengeGate.UnlockTargetAsync(IAuthorityScope, OrganizationAuthorizationState, Guid, Domain.Features.Sessions.AuthenticatedSession?, Guid, DateTimeOffset, CancellationToken)"/>):
/// the record's own, otherwise its nearest challenged ancestor's, so a record locked by an ancestor can be unlocked from the record
/// itself. The throttle counts and the unlock binds to that target record; its id is never returned.</item>
/// </list>
/// Passphrases, hashes and salts never appear in a response, a journal body, an exception message or a log.
/// </summary>
public sealed class RecordChallengeService(
    IAuthorityStore store,
    PermissionCheckService permissions,
    HumanCommandStepUpGate stepUp,
    IChallengeSecretHasher hasher,
    RecordChallengeHashingLimiter hashing,
    IRecordChallengeVerifyRateLimiter verifyRateLimiter,
    TimeProvider clock)
{
    public const int UserRecordFailureLimit = 5;
    public const int RecordFailureLimit = 20;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan UserRecordWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RecordWindow = TimeSpan.FromHours(1);
    public const int DefaultUnlockLifetimeMinutes = 15;
    public const int MaximumUnlockLifetimeMinutes = 60;

    /// <summary>PostgreSQL timestamptz keeps microseconds; the verify response must equal what a later state read returns.</summary>
    private static DateTimeOffset ToStoredPrecision(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));
    private static readonly int[] AllowedUnlockLifetimes = [5, 15, 30];

    public async Task<RecordChallengeState> GetStateAsync(VerifiedActor actor, Guid organizationId, Guid formRecordId, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (discover, manage, _) = await DecideAsync(actor, organizationId, formRecordId, correlationId, cancellationToken).ConfigureAwait(false);
        if (!discover)
        {
            throw NotFound();
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, organizationId, actor, cancellationToken).ConfigureAwait(false);
        return await ToStateAsync(scope, state, bound, formRecordId, manage, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RecordChallengeState> ConfigureAsync(VerifiedActor actor, Guid formRecordId, ConfigureRecordChallengeRequest request, string idempotencyKey, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200)
        {
            throw AuthorityException.Invalid("Idempotency-Key must be 1..200 characters");
        }

        var action = request.ChallengeAction;
        if (action is not (RecordChallengeActions.Enable or RecordChallengeActions.Rotate or RecordChallengeActions.Disable))
        {
            throw AuthorityException.Invalid("challenge_action must be Enable, Rotate or Disable");
        }

        if (request.RecoveryRequestId is not null && action != RecordChallengeActions.Rotate)
        {
            throw AuthorityException.Invalid("recovery_request_id is accepted with Rotate only");
        }

        await RequireManagerAsync(actor, request.OrganizationId, formRecordId, request.StepUpEvidence, correlationId, cancellationToken).ConfigureAwait(false);

        string? secret = null;
        if (action is RecordChallengeActions.Enable or RecordChallengeActions.Rotate)
        {
            secret = RecordChallengeSecretRules.NormalizeValid(request.ChallengeSecret)
                     ?? throw new AuthorityException(RecordChallengeErrorCodes.SecretInvalid, 422, false,
                         $"the passphrase must be {RecordChallengeSecretRules.MinimumLength}..{RecordChallengeSecretRules.MaximumLength} characters");
        }
        else if (!string.IsNullOrEmpty(request.ChallengeSecret))
        {
            throw AuthorityException.Invalid("Disable takes no passphrase");
        }

        if (request.UnlockLifetimeMinutes is { } lifetime && (action == RecordChallengeActions.Disable || !AllowedUnlockLifetimes.Contains(lifetime)))
        {
            throw AuthorityException.Invalid("unlock_lifetime_minutes must be 5, 15 or 30 (Enable or Rotate only)");
        }

        var digest = RequestDigest(request.OrganizationId, formRecordId, action, request.UnlockLifetimeMinutes, request.ExpectedChallengePolicyVersion, request.RecoveryRequestId);

        // The new hash is computed before the organization lock (a refused command wastes one hash, never holds the lock for it).
        var hashed = secret is null ? null : await hashing.RunAsync(() => hasher.Hash(secret), cancellationToken).ConfigureAwait(false);

        // C15 review M2: a replay's passphrase check (Argon2id) also runs before the lock, against the stored hash read without it; under
        // the lock the stored hash must still be the one that was checked. Two passes at most (a concurrent first execution of the same
        // key can commit between the read and the lock; the second pass then checks its hash).
        ReplayCheck? replayCheck = null;
        if (secret is not null)
        {
            RecordAccessChallenge? stored;
            await using (var read = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                stored = await read.RecordChallenges.FindChallengeAsync(request.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
            }

            if (stored is { IsChallengeEnabled: true } && string.Equals(stored.LastConfigureIdempotencyKey, idempotencyKey, StringComparison.Ordinal))
            {
                replayCheck = await CheckReplayAsync(secret, stored, cancellationToken).ConfigureAwait(false);
            }
        }

        for (var pass = 1; ; pass++)
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
            // C17: an offboarding organization accepts no challenge change (verification stays allowed: it is a read gate).
            OrganizationOffboarding.OrganizationWriteFence.Require(state);
            var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
            var now = clock.GetUtcNow();
            var challenge = await scope.RecordChallenges.FindChallengeAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);

            // Deterministic replay of the last configure command (same key and same request): its result is the current state. The
            // passphrase is not part of the digest; a replayed Enable or Rotate must present the passphrase now in effect.
            if (challenge is not null && string.Equals(challenge.LastConfigureIdempotencyKey, idempotencyKey, StringComparison.Ordinal))
            {
                var sameDigest = challenge.LastConfigureRequestDigest is { } last && CryptographicOperations.FixedTimeEquals(last, digest);
                if (sameDigest && secret is not null && challenge.IsChallengeEnabled && (replayCheck is null || !replayCheck.Matches(challenge)))
                {
                    if (pass >= 2)
                    {
                        throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "the Idempotency-Key was used for another challenge command");
                    }

                    // Rare: the stored hash changed after the read above. Leave the lock, evaluate against this hash, decide again.
                    replayCheck = await CheckReplayAsync(secret, challenge, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var sameRequest = sameDigest && (secret is null ? !challenge.IsChallengeEnabled : challenge.IsChallengeEnabled && replayCheck!.Verified);
                if (!sameRequest)
                {
                    throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "the Idempotency-Key was used for another challenge command");
                }

                return await ToStateAsync(scope, state, bound, formRecordId, true, cancellationToken).ConfigureAwait(false);
            }

            return await ApplyConfigureAsync(scope, state, bound, challenge, action, hashed, request, idempotencyKey, digest, now, formRecordId, correlationId, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<ReplayCheck> CheckReplayAsync(string secret, RecordAccessChallenge challenge, CancellationToken cancellationToken)
    {
        var storedHash = challenge.ChallengeSecretHash.ToArray();
        var storedSalt = challenge.ChallengeHashSalt.ToArray();
        var version = challenge.ChallengeHashParametersVersion;
        var verified = await hashing.RunAsync(() => hasher.Verify(secret, storedHash, storedSalt, version), cancellationToken).ConfigureAwait(false);
        return new ReplayCheck(storedHash, storedSalt, version, verified);
    }

    private async Task<RecordChallengeState> ApplyConfigureAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, RecordAccessChallenge? challenge, string action,
        ChallengeSecretHash? hashed, ConfigureRecordChallengeRequest request, string idempotencyKey, byte[] digest, DateTimeOffset now, Guid formRecordId, Guid correlationId, CancellationToken cancellationToken)
    {
        var currentVersion = challenge?.ChallengePolicyVersion ?? 0;
        var enabled = challenge?.IsChallengeEnabled ?? false;
        if ((request.ExpectedChallengePolicyVersion is { } expected && expected != currentVersion)
            || (action == RecordChallengeActions.Enable && enabled) || (action != RecordChallengeActions.Enable && !enabled))
        {
            throw new AuthorityException(RecordChallengeErrorCodes.VersionConflict, 409, false, "the record's challenge changed; reload it");
        }

        if (action == RecordChallengeActions.Disable && await IsChallengeMandatoryAsync(scope, state, formRecordId, cancellationToken).ConfigureAwait(false))
        {
            throw new AuthorityException(RecordChallengeErrorCodes.Mandatory, 409, false, "the record's challenge is mandatory and cannot be disabled");
        }

        // OD-AI-4: changing or removing an enabled passphrase needs knowledge of it — the caller's own valid unlock of THIS record's challenge
        // in this session — unless (OD-AI-5) a Rotate completes the caller's approved lost-passphrase recovery within its window.
        RecordChallengeRecoveryRequest? recovery = null;
        if (request.RecoveryRequestId is { } recoveryId)
        {
            recovery = await scope.RecordChallenges.FindRecoveryRequestAsync(state.OrganizationId, recoveryId, cancellationToken).ConfigureAwait(false);
            if (recovery is null || recovery.FormRecordId != formRecordId || recovery.RequestedByUserId != bound.AuthorityUserId)
            {
                throw new AuthorityException(RecordChallengeErrorCodes.RecoveryNotAllowed, 403, false, "the recovery request does not allow this change");
            }

            if (RecordChallengeRecoveryService.EffectiveStatus(recovery, now) != RecordChallengeRecoveryStatuses.Approved)
            {
                throw new AuthorityException(RecordChallengeErrorCodes.RecoveryConflict, 409, false, "the recovery request is not approved or its window has passed");
            }
        }
        else if (action != RecordChallengeActions.Enable && challenge is not null)
        {
            var session = await RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, bound.Actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
            if (!(await RecordChallengeGate.ValidUnlocksAsync(scope, state, bound.AuthorityUserId, session, [challenge], now, cancellationToken).ConfigureAwait(false)).ContainsKey(formRecordId))
            {
                throw new AuthorityException(RecordChallengeErrorCodes.UnlockRequired, 403, false, "unlock the record with its current passphrase before changing or removing it");
            }
        }

        if (challenge is null)
        {
            challenge = new RecordAccessChallenge
            {
                RecordAccessChallengeId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                FormRecordId = formRecordId,
                ChallengeCreatedOn = now,
                ChallengeCreatedByUserId = bound.AuthorityUserId,
            };
            scope.RecordChallenges.AddChallenge(challenge);
        }

        string journalKind;
        string revocationReason;
        switch (action)
        {
            case RecordChallengeActions.Enable:
                Apply(challenge, hashed!, request.UnlockLifetimeMinutes ?? (challenge.UnlockLifetimeMinutes is >= 1 and <= MaximumUnlockLifetimeMinutes ? challenge.UnlockLifetimeMinutes : DefaultUnlockLifetimeMinutes));
                challenge.IsChallengeEnabled = true;
                challenge.ChallengeRevokedOn = null;
                journalKind = RecordChallengeJournalKinds.Enabled;
                revocationReason = RecordUnlockRevocationReasons.ChallengeEnabled;
                break;
            case RecordChallengeActions.Rotate:
                Apply(challenge, hashed!, request.UnlockLifetimeMinutes ?? challenge.UnlockLifetimeMinutes);
                journalKind = RecordChallengeJournalKinds.Rotated;
                revocationReason = RecordUnlockRevocationReasons.ChallengeRotated;
                break;
            default:
                challenge.IsChallengeEnabled = false;
                challenge.ChallengeSecretHash = [];
                challenge.ChallengeHashSalt = [];
                challenge.ChallengeRevokedOn = now;
                journalKind = RecordChallengeJournalKinds.Disabled;
                revocationReason = RecordUnlockRevocationReasons.ChallengeDisabled;
                break;
        }

        challenge.ChallengePolicyVersion = currentVersion + 1;
        challenge.ChallengeModifiedOn = now;
        challenge.ChallengeModifiedByUserId = bound.AuthorityUserId;
        challenge.LastConfigureIdempotencyKey = idempotencyKey;
        challenge.LastConfigureRequestDigest = digest;
        if (recovery is not null)
        {
            // OD-AI-5: the approved recovery is used once; completion revokes every unlock and resets every attempt counter (below).
            recovery.RecoveryStatusName = RecordChallengeRecoveryStatuses.Completed;
            recovery.RecoveryCompletedOn = now;
            RecordChallengeRecoveryRules.Require(recovery, RecordChallengeRecoveryStatuses.Approved);
            revocationReason = RecordUnlockRevocationReasons.RecoveryCompleted;
        }

        var revoked = await RevokeUnlocksAsync(scope, state.OrganizationId, formRecordId, revocationReason, now, cancellationToken).ConfigureAwait(false);

        // C15 review minor 3: a new (or no) passphrase restarts every attempt counter of the record, so the owner can end a lockout that
        // another user (e.g. a share recipient guessing on purpose) caused.
        foreach (var attempt in await scope.RecordChallenges.GetAttemptsOfRecordAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false))
        {
            attempt.FailedAttemptCount = 0;
            attempt.LockedOutUntil = null;
            attempt.AttemptWindowStartedOn = now;
        }

        AuditJournal.Append(scope, state, journalKind, new ChallengeChangedBody(formRecordId, bound.AuthorityUserId, challenge.ChallengePolicyVersion, challenge.IsChallengeEnabled,
            challenge.IsChallengeEnabled ? challenge.UnlockLifetimeMinutes : null, revoked, correlationId), clock);
        if (recovery is not null)
        {
            AuditJournal.Append(scope, state, RecordChallengeJournalKinds.RecoveryCompleted, new RecordChallengeRecoveryService.RecoveryTransitionBody(recovery.RecordChallengeRecoveryRequestId, formRecordId,
                bound.AuthorityUserId, RecordChallengeRecoveryStatuses.Completed, correlationId), clock);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await ToStateAsync(scope, state, bound, formRecordId, true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RecordChallengeState> RevokeUnlocksAsync(VerifiedActor actor, Guid formRecordId, RevokeRecordUnlocksRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        await RequireManagerAsync(actor, request.OrganizationId, formRecordId, request.StepUpEvidence, correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationOffboarding.OrganizationWriteFence.Require(state); // C17
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var now = clock.GetUtcNow();
        var revoked = await RevokeUnlocksAsync(scope, state.OrganizationId, formRecordId, RecordUnlockRevocationReasons.UnlocksRevoked, now, cancellationToken).ConfigureAwait(false);
        var challenge = await scope.RecordChallenges.FindChallengeAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        AuditJournal.Append(scope, state, RecordChallengeJournalKinds.UnlocksRevoked, new UnlocksRevokedBody(formRecordId, bound.AuthorityUserId, challenge?.ChallengePolicyVersion ?? 0, revoked, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await ToStateAsync(scope, state, bound, formRecordId, true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RecordUnlockResult> VerifyAsync(VerifiedActor actor, Guid formRecordId, VerifyRecordChallengeRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);

        // C15 review M2: per verified identity and organization, before anything else (the answer does not depend on the record).
        if (!verifyRateLimiter.TryAcquire(request.OrganizationId, actor))
        {
            throw RecordChallengeVerifyRateLimit.Limited();
        }

        // SIM-31: the caller's own access first. Without it the answer is the concealment 404 and the passphrase is never looked at.
        var (_, _, access) = await DecideAsync(actor, request.OrganizationId, formRecordId, correlationId, cancellationToken).ConfigureAwait(false);
        if (!access)
        {
            throw NotFound();
        }

        var presented = RecordChallengeSecretRules.NormalizePresented(request.ChallengeSecret);

        // C15 review minor 4: an attempt that is never counted (no live session, or no enabled challenge) is refused from a plain read,
        // without the organization lock and without a journal entry: no side effect at all, the same generic answer.
        await using (var read = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await read.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
            var bound = await ActorResolver.BindAsync(read, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            var session = await RecordChallengeGate.ResolveSessionAsync(read, state.OrganizationId, bound, actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
            if (session is null || await RecordChallengeGate.UnlockTargetAsync(read, state, bound.AuthorityUserId, session, formRecordId, now, cancellationToken).ConfigureAwait(false) is null)
            {
                throw Failed();
            }
        }

        // C15 review M2: the Argon2id slot is reserved before the attempt is counted, so a busy refusal (503) never costs an attempt; it
        // is released as soon as the evaluation ends (memory stays bounded by the process-wide limit).
        using var hashingSlot = await hashing.AcquireAsync(cancellationToken).ConfigureAwait(false);

        // Phase 1 (organization lock): session, challenge, throttle; the attempt is counted before the passphrase is evaluated.
        ChallengeSnapshot snapshot;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
            var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
            var now = clock.GetUtcNow();
            var session = await RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
            var challenge = session is null ? null : await RecordChallengeGate.UnlockTargetAsync(scope, state, bound.AuthorityUserId, session, formRecordId, now, cancellationToken).ConfigureAwait(false);
            if (session is null || challenge is not { IsChallengeEnabled: true })
            {
                // Changed since the read above (session ended, challenge disabled): still uncounted and without side effects.
                throw Failed();
            }

            // The attempt counts against the target record (the record itself, or the ancestor whose challenge is evaluated).
            var target = challenge.FormRecordId;
            var userRecord = await AttemptAsync(scope, state.OrganizationId, target, RecordChallengeAttemptScopes.UserRecord, bound.AuthorityUserId, now, cancellationToken).ConfigureAwait(false);
            var record = await AttemptAsync(scope, state.OrganizationId, target, RecordChallengeAttemptScopes.Record, null, now, cancellationToken).ConfigureAwait(false);
            var lockedUntil = Max(userRecord.LockedOutUntil, record.LockedOutUntil);
            if (lockedUntil is { } until && until > now)
            {
                AuditJournal.Append(scope, state, RecordChallengeJournalKinds.LockedOut, new LockedOutBody(target, bound.AuthorityUserId,
                    record.LockedOutUntil is { } r && r > now ? RecordChallengeAttemptScopes.Record : RecordChallengeAttemptScopes.UserRecord, until, correlationId), clock);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw Locked(until - now);
            }

            Count(userRecord, UserRecordFailureLimit, now);
            Count(record, RecordFailureLimit, now);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            snapshot = new ChallengeSnapshot(target, challenge.ChallengePolicyVersion, challenge.ChallengeSecretHash, challenge.ChallengeHashSalt, challenge.ChallengeHashParametersVersion, session.AuthenticatedSessionId);
        }

        // Argon2id outside any lock and transaction, in the reserved slot.
        var verified = presented is not null && hasher.Verify(presented, snapshot.SecretHash, snapshot.HashSalt, snapshot.ParametersVersion);
        hashingSlot.Dispose();

        // Phase 2 (organization lock): settle the counted attempt and issue the unlock.
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
            var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            var session = await RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
            var target = snapshot.TargetFormRecordId;
            var challenge = await scope.RecordChallenges.FindChallengeAsync(state.OrganizationId, target, cancellationToken).ConfigureAwait(false);

            // The target must still be in the record's chain (a parent edge removed meanwhile ends the attempt; nothing is issued).
            var inChain = target == formRecordId
                || (await RecordChallengeGate.ChainOfAsync(scope, state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false)).NearestFirst.Any(c => c.FormRecordId == target);
            var userRecord = await AttemptAsync(scope, state.OrganizationId, target, RecordChallengeAttemptScopes.UserRecord, bound.AuthorityUserId, now, cancellationToken).ConfigureAwait(false);
            var record = await AttemptAsync(scope, state.OrganizationId, target, RecordChallengeAttemptScopes.Record, null, now, cancellationToken).ConfigureAwait(false);
            var success = verified && inChain && challenge is { IsChallengeEnabled: true } && challenge.ChallengePolicyVersion == snapshot.PolicyVersion
                && session is not null && session.AuthenticatedSessionId == snapshot.AuthenticatedSessionId;
            if (!success)
            {
                var lockoutInEffect = Max(userRecord.LockedOutUntil, record.LockedOutUntil) is { } until && until > now;
                AuditJournal.Append(scope, state, RecordChallengeJournalKinds.UnlockFailed, new UnlockFailedBody(target, bound.AuthorityUserId, verified ? "STATE_CHANGED" : "SECRET_MISMATCH", lockoutInEffect, correlationId), clock);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw Failed();
            }

            // A success returns its counted attempt: the user's counter restarts; the record-wide counter gives back this attempt.
            userRecord.FailedAttemptCount = 0;
            userRecord.LockedOutUntil = null;
            userRecord.AttemptWindowStartedOn = now;
            record.FailedAttemptCount = Math.Max(0, record.FailedAttemptCount - 1);
            if (record.FailedAttemptCount < RecordFailureLimit)
            {
                record.LockedOutUntil = null;
            }

            var lifetime = Math.Clamp(challenge!.UnlockLifetimeMinutes, 1, MaximumUnlockLifetimeMinutes);
            var issuedOn = ToStoredPrecision(now);
            var unlock = new RecordAccessUnlock
            {
                RecordAccessUnlockId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                FormRecordId = target,
                AuthorityUserId = bound.AuthorityUserId,
                AuthenticatedSessionId = session!.AuthenticatedSessionId,
                ChallengePolicyVersion = challenge.ChallengePolicyVersion,
                UnlockAuthorizationRevision = state.AuthorizationRevision,
                UnlockIssuedOn = issuedOn,
                UnlockExpiresOn = issuedOn.AddMinutes(lifetime),
            };
            scope.RecordChallenges.AddUnlock(unlock);
            AuditJournal.Append(scope, state, RecordChallengeJournalKinds.UnlockSucceeded, new UnlockSucceededBody(target, bound.AuthorityUserId, unlock.RecordAccessUnlockId,
                unlock.ChallengePolicyVersion, unlock.UnlockAuthorizationRevision, unlock.UnlockExpiresOn, correlationId), clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new RecordUnlockResult(unlock.UnlockExpiresOn);
        }
    }

    /// <summary>
    /// The single hook for a mandatory challenge minimum (Phase C15 outstanding, OD-AI-2): true when the record's effective requirement — the
    /// strictest of its organization's and its form's Authority-held policy — is Required; Disable is then refused.
    /// </summary>
    internal static async Task<bool> IsChallengeMandatoryAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid formRecordId, CancellationToken cancellationToken) =>
        (await RecordChallengeGate.ProtectionOfAsync(scope, state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false)).Requirement == RecordChallengeRequirements.Required;

    /// <summary>(discover, manage = transfer_ownership, access = read or discover) at one projection-verified decision, without the challenge gate.</summary>
    private async Task<(bool Discover, bool Manage, bool Access)> DecideAsync(VerifiedActor actor, Guid organizationId, Guid formRecordId, Guid correlationId, CancellationToken cancellationToken)
    {
        var record = new ResourceRef(ResourceKind.FormRecord, formRecordId);
        var decisions = await permissions.CheckBatchWithoutChallengeGateAsync(actor,
        [
            new PermissionCheckRequest(organizationId, record, RequestedAction.Discover),
            new PermissionCheckRequest(organizationId, record, RequestedAction.TransferOwnership),
            new PermissionCheckRequest(organizationId, record, RequestedAction.Read),
        ], correlationId, cancellationToken).ConfigureAwait(false);

        // form_record#read is the effective owner; a share recipient reaches the record through discover (= effective owner + shared
        // read). Either is the caller's own access to the record, which is what verification requires before a passphrase is evaluated.
        return (decisions[0].Allowed, decisions[1].Allowed, decisions[2].Allowed || decisions[0].Allowed);
    }

    private async Task RequireManagerAsync(VerifiedActor actor, Guid organizationId, Guid formRecordId, string? stepUpEvidence, Guid correlationId, CancellationToken cancellationToken)
    {
        var (discover, manage, _) = await DecideAsync(actor, organizationId, formRecordId, correlationId, cancellationToken).ConfigureAwait(false);
        if (!discover)
        {
            throw NotFound();
        }

        if (!manage)
        {
            throw AuthorityException.Forbidden("only the record owner may manage its access challenge");
        }

        stepUp.RequireStepUp(stepUpEvidence);
    }

    /// <summary>
    /// The caller's view of the record's challenge. C15 review (ancestor unlock): <c>IsProtectedByAncestor</c> is true when the record has
    /// no enabled challenge of its own but a challenged ancestor (or a chain beyond the walk bound) locks it. <c>CallerUnlockExpiresOn</c> is
    /// set only while the record's content is unlocked for the caller in this session at EVERY challenged level of its chain, and is then
    /// the earliest of those unlocks' expiries (when the content locks again); for a record challenged only by itself that is its own unlock,
    /// as before. <c>CallerLockedOutUntil</c> is the lockout of the challenge a verify on this record would evaluate (its nearest locked
    /// level, else its own challenge).
    /// </summary>
    private async Task<RecordChallengeState> ToStateAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, Guid formRecordId, bool manage, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var challenge = await scope.RecordChallenges.FindChallengeAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        var chain = await RecordChallengeGate.ChainOfAsync(scope, state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        var ownEnabled = challenge is { IsChallengeEnabled: true };
        var protectedByAncestor = !ownEnabled && (chain.IsIndeterminate || chain.NearestFirst.Any(c => c.FormRecordId != formRecordId));
        DateTimeOffset? unlockExpiresOn = null;
        DateTimeOffset? ownUnlockExpiresOn = null;
        DateTimeOffset? lockedOutUntil = null;
        if (chain.NearestFirst.Count > 0)
        {
            var session = await RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, bound.Actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
            var unlocked = await RecordChallengeGate.ValidUnlocksAsync(scope, state, bound.AuthorityUserId, session, chain.NearestFirst, now, cancellationToken).ConfigureAwait(false);
            // Review m-12: the caller's unlock of THIS record's own challenge (what Rotate and Disable require, OD-AI-4).
            ownUnlockExpiresOn = ownEnabled && unlocked.TryGetValue(formRecordId, out var own) ? own : null;
            if (!chain.IsIndeterminate && chain.NearestFirst.All(c => unlocked.ContainsKey(c.FormRecordId)))
            {
                unlockExpiresOn = chain.NearestFirst.Min(c => unlocked[c.FormRecordId]);
            }

            if (await RecordChallengeGate.UnlockTargetAsync(scope, state, bound.AuthorityUserId, session, formRecordId, chain, now, cancellationToken).ConfigureAwait(false) is { } target)
            {
                var userRecord = await scope.RecordChallenges.FindAttemptAsync(state.OrganizationId, target.FormRecordId, RecordChallengeAttemptScopes.UserRecord, bound.AuthorityUserId, cancellationToken).ConfigureAwait(false);
                var record = await scope.RecordChallenges.FindAttemptAsync(state.OrganizationId, target.FormRecordId, RecordChallengeAttemptScopes.Record, null, cancellationToken).ConfigureAwait(false);
                lockedOutUntil = Max(userRecord?.LockedOutUntil, record?.LockedOutUntil) is { } until && until > now ? until : null;
            }
        }

        // Phase C15 outstanding: the effective policy, whether the record still needs its required challenge, and (for managers) the
        // record's live recovery request.
        var protection = await RecordChallengeGate.ProtectionOfAsync(scope, state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        RecordChallengeRecoverySummary? recovery = null;
        if (manage)
        {
            var live = (await scope.RecordChallenges.GetRecoveryRequestsOfRecordAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(r => RecordChallengeRecoveryService.EffectiveStatus(r, now) is RecordChallengeRecoveryStatuses.Requested or RecordChallengeRecoveryStatuses.Approved);
            recovery = live is null ? null : new RecordChallengeRecoverySummary(live.RecordChallengeRecoveryRequestId, RecordChallengeRecoveryService.EffectiveStatus(live, now),
                live.RecoveryRequestExpiresOn, live.RecoveryCompletionDeadline, live.RequestedByUserId == bound.AuthorityUserId);
        }

        return new RecordChallengeState(state.OrganizationId, formRecordId, challenge?.IsChallengeEnabled ?? false, challenge?.ChallengeTypeName ?? RecordChallengeTypes.Passphrase,
            challenge?.ChallengePolicyVersion ?? 0, challenge?.UnlockLifetimeMinutes ?? DefaultUnlockLifetimeMinutes, manage, unlockExpiresOn, lockedOutUntil, protectedByAncestor,
            protection.Requirement, protection.Discovery, protection.IsSetupRequired, recovery, ownUnlockExpiresOn);
    }

    private static void Apply(RecordAccessChallenge challenge, ChallengeSecretHash hashed, int unlockLifetimeMinutes)
    {
        challenge.ChallengeTypeName = RecordChallengeTypes.Passphrase;
        challenge.ChallengeSecretHash = hashed.SecretHash;
        challenge.ChallengeHashSalt = hashed.HashSalt;
        challenge.ChallengeHashParametersVersion = hashed.ParametersVersion;
        challenge.UnlockLifetimeMinutes = unlockLifetimeMinutes;
    }

    private static async Task<int> RevokeUnlocksAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var unlocks = await scope.RecordChallenges.GetUnrevokedUnlocksOfRecordAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        foreach (var unlock in unlocks)
        {
            unlock.UnlockRevokedOn = now;
            unlock.UnlockRevocationReason = reason;
        }

        return unlocks.Count;
    }

    /// <summary>The counter row of one scope, created when absent; an elapsed lockout or window restarts it.</summary>
    private static async Task<RecordChallengeAttempt> AttemptAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, string scopeName, Guid? userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var attempt = await scope.RecordChallenges.FindAttemptAsync(organizationId, formRecordId, scopeName, userId, cancellationToken).ConfigureAwait(false);
        if (attempt is null)
        {
            attempt = new RecordChallengeAttempt
            {
                RecordChallengeAttemptId = Guid.CreateVersion7(),
                OrganizationId = organizationId,
                FormRecordId = formRecordId,
                AttemptScopeName = scopeName,
                AuthorityUserId = userId,
                AttemptWindowStartedOn = now,
                LastAttemptOn = now,
            };
            scope.RecordChallenges.AddAttempt(attempt);
            return attempt;
        }

        var window = scopeName == RecordChallengeAttemptScopes.Record ? RecordWindow : UserRecordWindow;
        if (attempt.LockedOutUntil is { } until ? until <= now : now - attempt.AttemptWindowStartedOn >= window)
        {
            attempt.FailedAttemptCount = 0;
            attempt.LockedOutUntil = null;
            attempt.AttemptWindowStartedOn = now;
        }

        return attempt;
    }

    /// <summary>Counts one attempt; reaching the limit starts the lockout at once (a later success of this attempt lifts it again).</summary>
    private static void Count(RecordChallengeAttempt attempt, int limit, DateTimeOffset now)
    {
        attempt.FailedAttemptCount++;
        attempt.LastAttemptOn = now;
        if (attempt.FailedAttemptCount >= limit)
        {
            attempt.LockedOutUntil = now + LockoutDuration;
        }
    }

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a > b ? a : b;

    /// <summary>SHA-256 over the canonical configure request WITHOUT the passphrase (never a fast hash of the secret).</summary>
    private static byte[] RequestDigest(Guid organizationId, Guid formRecordId, string action, int? lifetime, long? expectedVersion, Guid? recoveryRequestId) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"RecordChallengeConfigure/v1|{organizationId:D}|{formRecordId:D}|{action}|{lifetime?.ToString(CultureInfo.InvariantCulture) ?? "-"}|{expectedVersion?.ToString(CultureInfo.InvariantCulture) ?? "-"}")
            + (recoveryRequestId is { } recovery ? string.Create(CultureInfo.InvariantCulture, $"|recovery:{recovery:D}") : string.Empty)));

    private static AuthorityException NotFound() => new(AuthorityErrorCodes.NotFound, 404, false);

    private static AuthorityException Failed() => new(RecordChallengeErrorCodes.Failed, 403, false, "the record could not be unlocked");

    private static AuthorityException Locked(TimeSpan retryAfter) =>
        new(RecordChallengeErrorCodes.Locked, 429, true, "too many unlock attempts; try again later") { RetryAfterSeconds = (int)Math.Ceiling(Math.Max(1, retryAfter.TotalSeconds)) };

    /// <summary>A passphrase check of a replayed Enable or Rotate, against the stored hash it was made with.</summary>
    private sealed record ReplayCheck(byte[] SecretHash, byte[] HashSalt, int ParametersVersion, bool Verified)
    {
        public bool Matches(RecordAccessChallenge challenge) => challenge.ChallengeHashParametersVersion == ParametersVersion
            && CryptographicOperations.FixedTimeEquals(challenge.ChallengeSecretHash, SecretHash) && CryptographicOperations.FixedTimeEquals(challenge.ChallengeHashSalt, HashSalt);
    }

    private sealed record ChallengeSnapshot(Guid TargetFormRecordId, long PolicyVersion, byte[] SecretHash, byte[] HashSalt, int ParametersVersion, Guid AuthenticatedSessionId);

    private sealed record ChallengeChangedBody(Guid FormRecordId, Guid AuthorityUserId, long ChallengePolicyVersion, bool IsChallengeEnabled, int? UnlockLifetimeMinutes, int RevokedUnlockCount, Guid CorrelationId);

    private sealed record UnlocksRevokedBody(Guid FormRecordId, Guid AuthorityUserId, long ChallengePolicyVersion, int RevokedUnlockCount, Guid CorrelationId);

    private sealed record UnlockSucceededBody(Guid FormRecordId, Guid AuthorityUserId, Guid RecordAccessUnlockId, long ChallengePolicyVersion, long AuthorizationRevision, DateTimeOffset UnlockExpiresOn, Guid CorrelationId);

    private sealed record UnlockFailedBody(Guid FormRecordId, Guid AuthorityUserId, string FailureCode, bool LockoutInEffect, Guid CorrelationId);

    private sealed record LockedOutBody(Guid FormRecordId, Guid AuthorityUserId, string LockoutScope, DateTimeOffset LockedOutUntil, Guid CorrelationId);
}

/// <summary>Phase C15: the challenge error codes (stable; never carrying a passphrase, a hash or record content).</summary>
public static class RecordChallengeErrorCodes
{
    /// <summary>403: the challenged record is not unlocked for the caller in this session (a permission-check denial reason too).</summary>
    public const string Required = RecordChallengeGate.ChallengeRequired;

    /// <summary>403: generic verification failure (wrong passphrase, no live session, no challenge, state changed).</summary>
    public const string Failed = "RECORD_CHALLENGE_FAILED";

    /// <summary>429 (retryable, Retry-After): too many failed attempts for the caller on this record, or on the record overall.</summary>
    public const string Locked = "RECORD_CHALLENGE_LOCKED";

    /// <summary>422: the new passphrase violates the rules (Enable, Rotate).</summary>
    public const string SecretInvalid = "RECORD_CHALLENGE_SECRET_INVALID";

    /// <summary>409: the expected policy version or the enabled state does not match (reload the state).</summary>
    public const string VersionConflict = "RECORD_CHALLENGE_VERSION_CONFLICT";

    /// <summary>409: the challenge is mandatory (the record's effective requirement is Required) and cannot be disabled.</summary>
    public const string Mandatory = "RECORD_CHALLENGE_MANDATORY";

    /// <summary>403 (Phase C15 outstanding, OD-AI-2): the record requires a challenge that is not set up yet (a content denial reason).</summary>
    public const string SetupRequired = RecordChallengeGate.SetupRequired;

    /// <summary>403 (OD-AI-4): Rotate and Disable need the caller's own valid unlock of the record's challenge in this session.</summary>
    public const string UnlockRequired = "RECORD_CHALLENGE_UNLOCK_REQUIRED";

    /// <summary>403 (OD-AI-5): the recovery action is not allowed for the caller (e.g. approving one's own request).</summary>
    public const string RecoveryNotAllowed = "RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED";

    /// <summary>409 (OD-AI-5): an open request exists, or the request is in the wrong state or expired.</summary>
    public const string RecoveryConflict = "RECORD_CHALLENGE_RECOVERY_CONFLICT";

    /// <summary>409: the expected record security policy revision does not match (reload the policy).</summary>
    public const string PolicyVersionConflict = "RECORD_SECURITY_POLICY_VERSION_CONFLICT";
}

/// <summary>Phase C15: audit-stream event kinds of record challenges (identifiers, codes, counts and times only).</summary>
public static class RecordChallengeJournalKinds
{
    public const string Enabled = "RecordChallengeEnabled";
    public const string Rotated = "RecordChallengeRotated";
    public const string Disabled = "RecordChallengeDisabled";
    public const string UnlocksRevoked = "RecordUnlocksRevoked";
    public const string UnlockSucceeded = "RecordUnlockSucceeded";
    public const string UnlockFailed = "RecordUnlockFailed";
    public const string LockedOut = "RecordChallengeLockedOut";

    // Phase C15 outstanding (OD-AI-1, OD-AI-5)
    public const string SecurityPolicyChanged = "RecordSecurityPolicyChanged";
    public const string RecoveryRequested = "RecordChallengeRecoveryRequested";
    public const string RecoveryApproved = "RecordChallengeRecoveryApproved";
    public const string RecoveryRejected = "RecordChallengeRecoveryRejected";
    public const string RecoveryWithdrawn = "RecordChallengeRecoveryWithdrawn";
    public const string RecoveryCompleted = "RecordChallengeRecoveryCompleted";
}
