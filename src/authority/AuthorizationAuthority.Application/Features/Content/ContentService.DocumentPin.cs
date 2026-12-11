using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sessions;

namespace AuthorizationAuthority.Application.Features.Content;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-254): PIN verification and document unlocks (§5.4, §5.10), the Protected rule of the release decision (§5.5) and
/// the caller's view of a document's protection. Order of every verification: permission (Download or Replace on the document; otherwise a
/// concealment-safe 404 and the PIN is never evaluated), the shared record gate (the record challenge included), then the durable throttle
/// (the attempt is reserved and counted as a failure before Argon2id runs, in a committed transaction), then the evaluation outside the
/// organization lock, then a second short transaction that converts the reservation. A crash between the two leaves a failure counted.
/// The PIN is never logged, journalled, returned or kept.
/// </summary>
public sealed partial class ContentService
{
    public const string DocumentUnlockIssuedEvent = "DocumentUnlockIssued";
    public const string DocumentPinVerificationFailedEvent = "DocumentPinVerificationFailed";
    public const string DocumentPinUserBlockedEvent = "DocumentPinUserBlocked";
    public const string DocumentPinGuessingAlertEvent = "DocumentPinGuessingAlert";

    /// <summary>
    /// DS-2a Minor: the organization PIN-creation ceiling was reached (once per window, non-sensitive: the organization and the window only,
    /// never a PIN or document content).
    /// </summary>
    public const string DocumentPinCreationCeilingAlertEvent = "DocumentPinCreationCeilingAlert";

    private const string CreationAlertDataKey = "document_pin_creation_alert_window";
    public const string DocumentPinVerifierRecomputedEvent = "DocumentPinVerifierRecomputed";
    public const string DocumentPinVerifierRecomputeFailedEvent = "DocumentPinVerifierRecomputeFailed";
    public const string DocumentPinKeyCheckFailedEvent = "DocumentPinKeyCheckFailed";

    /// <summary>The throttle table of §5.4.</summary>
    public static class PinLimits
    {
        public const int WindowFailures = 5;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan WindowLockout = TimeSpan.FromMinutes(15);
        public const int ConsecutiveFailuresToBlock = 10;
        public const int OrganizationFailures = 30;
        public static readonly TimeSpan OrganizationWindow = TimeSpan.FromHours(1);
        public static readonly TimeSpan OrganizationLockout = TimeSpan.FromHours(1);
        public const int AlertFailures = 20;
        public const int AlertDistinctUsers = 3;
        public static readonly TimeSpan AlertWindow = TimeSpan.FromHours(24);
        public const int CreationsPerUser = 20;

        /// <summary>Re-review N2: at least ten times <see cref="CreationsPerUser"/>, so a single user's cap always binds first.</summary>
        public const int CreationsPerOrganization = 200;
        public static readonly TimeSpan CreationWindow = TimeSpan.FromHours(1);
        public static readonly TimeSpan VerifyRequestWindow = TimeSpan.FromMinutes(1);

        /// <summary>The longest accepted PIN string; longer input is refused before anything else (the rules allow at most 12 digits).</summary>
        public const int MaximumInputLength = 64;

        /// <summary>
        /// AI review M-1: how long a reservation may stay in flight (Argon2id and the key provider between the two transactions). Within this
        /// bound a consecutive count at the block limit with a pending reservation is an evaluation in progress, never a crashed tenth attempt.
        /// </summary>
        public static readonly TimeSpan MaximumEvaluationTime = TimeSpan.FromMinutes(2);
    }

    private enum PinReservationOutcome
    {
        Reserved,
        Locked,
        Blocked,
        RateLimited,
        Busy,
    }

    private sealed record PinReservation(PinReservationOutcome Outcome, DateTimeOffset? RetryAt = null);

    /// <summary>What a PIN operation established about the caller and the document, inside one organization-locked snapshot.</summary>
    private sealed record DocumentPinTarget(RecordContentHead Head, AuthenticatedSession Session, DocumentSecurityRegistration? Registration, long RecordChallengePolicyVersion, byte[] RecordGateDigest);

    private DocumentPinCrypto PinCrypto => documentPinCrypto ?? throw DocumentPinCrypto.Unavailable();

    /// <summary>
    /// Verifies the document's PIN and issues a session-bound unlock (§5.4, §5.10). Refusals: 404 (no Download or Replace on the document, or
    /// unknown), the record gate's own errors, 409 <c>DOCUMENT_NOT_PROTECTED</c> / <c>DOCUMENT_PIN_RESET_REQUIRED</c>, 403
    /// <c>DOCUMENT_PIN_USER_BLOCKED</c>, 429 <c>DOCUMENT_PIN_LOCKED</c> (Retry-After), 429 <c>RATE_LIMITED</c>, 403 <c>DOCUMENT_PIN_FAILED</c>,
    /// 503 <c>DOCUMENT_PIN_SERVICE_BUSY</c> / <c>DOCUMENT_PIN_SERVICE_UNAVAILABLE</c>. Remaining attempts are never disclosed.
    /// </summary>
    public async Task<DocumentUnlockResult> VerifyDocumentPinAsync(VerifiedActor actor, VerifyDocumentPinRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var lifetimeMinutes = request.UnlockLifetimeMinutes ?? DocumentUnlockLifetimes.DefaultMinutes;
        if (!DocumentUnlockLifetimes.AllowedMinutes.Contains(lifetimeMinutes))
        {
            throw new AuthorityException(DocumentPinErrorCodes.UnlockLifetimeInvalid, 400, false, "the unlock lifetime must be 5, 15 or 30 minutes");
        }

        if (request.DocumentPin is { Length: > PinLimits.MaximumInputLength })
        {
            throw new AuthorityException(DocumentPinRuleCodes.Format, 400, false, "the PIN is not 6 to 12 digits");
        }

        var reservationId = Guid.CreateVersion7();
        DocumentPinVerifierMaterial stored;
        Domain.Features.Keys.IntegrityKeyRegistration key;
        long boundCredentialRevision, boundRegistrationRevision;
        Guid lineage;

        // Phase 1: authorization, then the reservation (committed before the PIN is evaluated).
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var (state, bound) = await OpenOrganizationAsync(scope, actor, request.OrganizationId, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            var target = await ResolvePinTargetAsync(scope, state, actor, bound, request.FormRecordId, request.FileAttachmentId, correlationId, cancellationToken).ConfigureAwait(false);
            var registration = RequireActiveProtection(target.Registration);
            if (string.IsNullOrEmpty(request.DocumentPin))
            {
                throw new AuthorityException(DocumentPinErrorCodes.PinMissing, 400, false, "a PIN is required");
            }

            key = await DocumentPinKeys.FindProvenAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw DocumentPinCrypto.Unavailable();
            stored = DocumentPinMaterial.Of(registration) ?? throw DocumentPinCrypto.Unavailable();
            lineage = stored.PinProtectionLineageId;
            boundCredentialRevision = registration.PinCredentialRevision;
            boundRegistrationRevision = registration.RegistrationRevision;
            // Deviation 5: a verifier below the key's minimum version can never be evaluated (409 DOCUMENT_PIN_RESET_REQUIRED, non-retryable);
            // refused before any attempt is reserved.
            DocumentPinCrypto.RequireEvaluable(stored, key);
            var reservation = await ReservePinVerificationAsync(scope, state, bound.AuthorityUserId, lineage, request.FormRecordId, request.FileAttachmentId, now, reservationId, correlationId, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            ThrowUnlessReserved(reservation, now);
        }

        // Phase 2: Argon2id and the key provider, outside the organization lock.
        DocumentPinEvaluation evaluation;
        try
        {
            evaluation = await PinCrypto.EvaluateAsync(request.OrganizationId, stored, request.DocumentPin!, key, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityException)
        {
            // Load, an unavailable key or an unevaluable verifier never locks anyone out: the reserved attempt is released.
            await ReleasePinReservationAsync(actor, request.OrganizationId, lineage, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        // Phase 3: convert the reservation and, on a match, issue the unlock.
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var (state, bound) = await OpenOrganizationAsync(scope, actor, request.OrganizationId, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            var current = (await scope.DocumentSecurity.GetRegistrationsAsync(state.OrganizationId, [request.FileAttachmentId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
            if (current is null || current.PinCredentialRevision != boundCredentialRevision || current.RegistrationRevision != boundRegistrationRevision
                || current.PinProtectionLineageId != lineage || current.PinProtectionStateName != DocumentPinProtectionStateNames.Active)
            {
                // The PIN or the protection changed while this attempt was evaluated: the attempt is released and the caller retries.
                await SettlePinReservationAsync(scope, state, bound.AuthorityUserId, lineage, success: false, now, cancellationToken).ConfigureAwait(false);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new AuthorityException(DocumentPinErrorCodes.PinChanged, 409, true, "the document's PIN changed; enter the current PIN");
            }

            if (evaluation.KeyCheckFailed)
            {
                // AI review m-3: the provider no longer reproduces the key check recorded at proof time (K_pin lost or recreated). A correct
                // PIN would fail too, so the attempt is never counted: the reservation is released and the caller is told the service is
                // unavailable. Re-review N1: this is decided for every PIN, matched or not, so the answer never reveals whether the PIN was
                // correct. Journalled (non-sensitive) for the operators.
                await SettlePinReservationAsync(scope, state, bound.AuthorityUserId, lineage, success: false, now, cancellationToken).ConfigureAwait(false);
                AuditJournal.Append(scope, state, DocumentPinKeyCheckFailedEvent, new
                {
                    form_record_id = request.FormRecordId,
                    file_attachment_id = request.FileAttachmentId,
                    pin_protection_lineage_id = lineage,
                    key_check_key_version = key.KeyCheckKeyVersion,
                    authorization_revision = state.AuthorizationRevision,
                    correlation_id = correlationId,
                }, clock);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw DocumentPinCrypto.Unavailable();
            }

            if (!evaluation.Matched)
            {
                await SettlePinFailureAsync(scope, state, bound.AuthorityUserId, lineage, request.FormRecordId, request.FileAttachmentId, now, correlationId, cancellationToken).ConfigureAwait(false);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new AuthorityException(DocumentPinErrorCodes.PinFailed, 403, false, "the PIN is not correct");
            }

            await SettlePinReservationAsync(scope, state, bound.AuthorityUserId, lineage, success: true, now, cancellationToken).ConfigureAwait(false);
            if (evaluation.RecomputeFailed)
            {
                // AI review m-5: the PIN matched but the re-computation under the current key version could not be signed. The attempt is a
                // success without re-computation; the failure leaves a non-sensitive trace (the next correct PIN tries again).
                AuditJournal.Append(scope, state, DocumentPinVerifierRecomputeFailedEvent, new
                {
                    form_record_id = current.FormRecordId,
                    file_attachment_id = current.FileAttachmentId,
                    pin_credential_revision = current.PinCredentialRevision,
                    registration_revision = current.RegistrationRevision,
                    pin_protection_key_version = stored.PinProtectionKeyVersion,
                    authorization_revision = state.AuthorizationRevision,
                    correlation_id = correlationId,
                }, clock);
            }

            if (evaluation.Recomputed is { } recomputed
                && await RecomputeStillAppliesAsync(scope, state.OrganizationId, current, stored, recomputed, cancellationToken).ConfigureAwait(false))
            {
                // §5.9.4: lazy re-computation under the current key version; replayable, non-advancing (the unlock bindings are unchanged).
                DocumentPinMaterial.Apply(current, recomputed);
                current.RegistrationModifiedOn = now;
                var recomputedEntry = AuditJournal.Append(scope, state, DocumentPinVerifierRecomputedEvent, new
                {
                    form_record_id = current.FormRecordId,
                    file_attachment_id = current.FileAttachmentId,
                    pin_credential_revision = current.PinCredentialRevision,
                    registration_revision = current.RegistrationRevision,
                    previous_pin_protection_key_version = stored.PinProtectionKeyVersion,
                    pin_material = DocumentPinMaterial.Body(recomputed),
                    authorization_revision = state.AuthorizationRevision,
                    correlation_id = correlationId,
                }, clock);
                current.ProtectionChangeSecurityJournalEntryId = recomputedEntry.SecurityJournalEntryId;
            }

            // Re-establish the caller's permission and the record gate at this snapshot; the unlock binds this snapshot's revisions.
            var target = await ResolvePinTargetAsync(scope, state, actor, bound, request.FormRecordId, request.FileAttachmentId, correlationId, cancellationToken).ConfigureAwait(false);
            var unlock = new DocumentAccessUnlock
            {
                DocumentAccessUnlockId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                FormRecordId = request.FormRecordId,
                FileAttachmentId = request.FileAttachmentId,
                AuthorityUserId = bound.AuthorityUserId,
                AuthenticatedSessionId = target.Session.AuthenticatedSessionId,
                UnlockAuthorizationRevision = state.AuthorizationRevision,
                UnlockPinCredentialRevision = current.PinCredentialRevision,
                UnlockRegistrationRevision = current.RegistrationRevision,
                UnlockRecordChallengePolicyVersion = target.RecordChallengePolicyVersion,
                UnlockRecordGateDigest = target.RecordGateDigest,
                UnlockCreatedOn = now,
                UnlockExpiresOn = now.AddMinutes(lifetimeMinutes),
            };
            var issued = AuditJournal.Append(scope, state, DocumentUnlockIssuedEvent, new
            {
                document_access_unlock_id = unlock.DocumentAccessUnlockId,
                form_record_id = unlock.FormRecordId,
                file_attachment_id = unlock.FileAttachmentId,
                authority_user_id = unlock.AuthorityUserId,
                authenticated_session_id = unlock.AuthenticatedSessionId,
                pin_protection_lineage_id = lineage,
                unlock_pin_credential_revision = unlock.UnlockPinCredentialRevision,
                unlock_registration_revision = unlock.UnlockRegistrationRevision,
                unlock_record_challenge_policy_version = unlock.UnlockRecordChallengePolicyVersion,
                unlock_record_gate_digest = Convert.ToHexStringLower(unlock.UnlockRecordGateDigest),
                unlock_expires_on = unlock.UnlockExpiresOn,
                authorization_revision = state.AuthorizationRevision,
                correlation_id = correlationId,
            }, clock);
            // AI review M-2 (G08): the unlock names the audit entry that issued it; a deferred database trigger refuses an unlock without it.
            unlock.IssuedBySecurityJournalEntryId = issued.SecurityJournalEntryId;
            scope.DocumentSecurity.AddUnlock(unlock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new DocumentUnlockResult(unlock.DocumentAccessUnlockId, unlock.UnlockExpiresOn, state.AuthorizationRevision);
        }
    }

    /// <summary>The caller's view of a document's protection (Download or Replace on it; otherwise 404). Counts are never shown.</summary>
    public async Task<DocumentPinState> GetDocumentPinStateAsync(VerifiedActor actor, Guid organizationId, Guid formRecordId, Guid fileAttachmentId, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound) = await OpenOrganizationAsync(scope, actor, organizationId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var target = await ResolvePinTargetAsync(scope, state, actor, bound, formRecordId, fileAttachmentId, correlationId, cancellationToken).ConfigureAwait(false);
        var level = (await AttachmentLevelsAsync(scope, state.OrganizationId, [fileAttachmentId], cancellationToken).ConfigureAwait(false))[fileAttachmentId];
        var registration = target.Registration;
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        DateTimeOffset? unlockExpires = null, lockedUntil = null;
        var blocked = false;
        if (registration is { PinProtectionLineageId: { } lineage })
        {
            unlockExpires = (await ValidDocumentUnlocksAsync(scope, state, bound.AuthorityUserId, target.Session, registration, target.RecordChallengePolicyVersion, target.RecordGateDigest, now, cancellationToken).ConfigureAwait(false))
                .Select(u => (DateTimeOffset?)u.UnlockExpiresOn).Max();
            var rows = await scope.DocumentSecurity.ReadAttemptsAsync(state.OrganizationId, bound.AuthorityUserId, lineage, cancellationToken).ConfigureAwait(false);
            var consecutive = rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && r.PinProtectionLineageId == lineage);
            blocked = consecutive is { UserDocumentBlockedOn: not null } || (consecutive is not null && IsInferredPinBlock(consecutive, now));
            lockedUntil = new[]
            {
                LockedUntil(rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentWindow && r.PinProtectionLineageId == lineage), PinLimits.WindowFailures, PinLimits.WindowLockout, now),
                LockedUntil(rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserOrganizationWindow && r.PinProtectionLineageId == Guid.Empty), PinLimits.OrganizationFailures, PinLimits.OrganizationLockout, now),
            }.Max();
        }

        return new DocumentPinState(state.OrganizationId, formRecordId, fileAttachmentId, level.RegistrationMissing ? DocumentSecurityLevels.Sealed : level.DocumentSecurityLevel,
            registration?.PinProtectionStateName, registration?.RegistrationRevision ?? 0, graph.IsRecordOwner(bound.AuthorityUserId, formRecordId), unlockExpires, lockedUntil, blocked, state.AuthorizationRevision);
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Shared pieces (verification, release decision, intents)
    // ------------------------------------------------------------------------------------------------------------------------------

    private static async Task<(OrganizationAuthorizationState State, BoundActor Bound)> OpenOrganizationAsync(IAuthorityScope scope, VerifiedActor actor, Guid organizationId, CancellationToken cancellationToken)
    {
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        return (state, bound);
    }

    /// <summary>
    /// The caller's live session, the shared record gate (permission to the record, purged, the record challenge, quarantine, archive receipt)
    /// and Download or Replace on this current document (full read, a live share binding that allows download, or an owner-granted replace
    /// share). Every permission failure is the concealment-safe 404, before any PIN is looked at.
    /// </summary>
    private async Task<DocumentPinTarget> ResolvePinTargetAsync(IAuthorityScope scope, OrganizationAuthorizationState state, VerifiedActor actor, BoundActor bound, Guid formRecordId, Guid fileAttachmentId,
        Guid correlationId, CancellationToken cancellationToken)
    {
        var snapshot = await verifier.PinAsync(scope, state, organizationLocked: true, correlationId, cancellationToken).ConfigureAwait(false);
        var session = await RecordChallenges.RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, actor.DelegatedSessionDigestBase64, snapshot.DecisionInstant, cancellationToken).ConfigureAwait(false)
                      ?? throw new AuthorityException(DocumentSecurityErrorCodes.ReleaseSessionRequired, 401, false, "PIN verification needs the caller's live session");
        var gate = await EvaluateRecordReadGateAsync(scope, state, snapshot, bound, formRecordId, RequestedAction.Read, null, cancellationToken).ConfigureAwait(false);
        if (gate.FailureReasonCode == RetentionErrorCodes.RecordPurged)
        {
            RequireNotPurged(gate.Head);
        }

        if (gate.FailureReasonCode is not null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        var currentLeaves = await scope.GetManifestLeavesAsync(gate.Head.CurrentRecordManifestCommitId!.Value, cancellationToken).ConfigureAwait(false);
        var leaf = currentLeaves.FirstOrDefault(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == fileAttachmentId)
                   ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        if (!gate.FullRead)
        {
            var (_, downloadable) = await ShareDocumentReadability.EvaluateAsync(checks => verifier.CheckBulkAsync(snapshot, checks, cancellationToken), snapshot.DecisionInstant, scope, state.OrganizationId, formRecordId, bound.AuthorityUserId, [leaf], cancellationToken).ConfigureAwait(false);
            var canDownload = downloadable.Any(d => d.ItemId == fileAttachmentId);
            var canReplace = !canDownload && contributorWrites.Enabled
                && (await ShareDocumentReadability.ReplaceableAsync(scope, state.OrganizationId, formRecordId, bound.AuthorityUserId, snapshot.DecisionInstant, currentLeaves, cancellationToken).ConfigureAwait(false))
                    .GetValueOrDefault(fileAttachmentId) is { Count: >= 1 };
            if (!canDownload && !canReplace)
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            }
        }

        var registration = (await scope.DocumentSecurity.GetRegistrationsAsync(state.OrganizationId, [fileAttachmentId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        var challenge = await scope.RecordChallenges.FindChallengeAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        var gateDigest = await RecordGateDigestAsync(scope, state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        // The decisive projection marker re-read before the permission decision is used (as every verified decision path).
        await verifier.CompleteAsync(snapshot, "document_pin_target", cancellationToken).ConfigureAwait(false);
        return new DocumentPinTarget(gate.Head, session, registration, challenge?.ChallengePolicyVersion ?? 0, gateDigest);
    }

    private static DocumentSecurityRegistration RequireActiveProtection(DocumentSecurityRegistration? registration)
    {
        if (registration is null || registration.DocumentSecurityLevel != DocumentSecurityLevels.Protected)
        {
            throw new AuthorityException(DocumentPinErrorCodes.NotProtected, 409, false, "the document is not Protected");
        }

        if (registration.PinProtectionStateName != DocumentPinProtectionStateNames.Active)
        {
            throw new AuthorityException(DocumentPinErrorCodes.PinResetRequired, 409, false, "a record owner must set a new PIN for this document");
        }

        return registration;
    }

    /// <summary>
    /// The validity predicate of §5.10 (with C-254's record challenge policy version), evaluated in the caller's locked snapshot: same
    /// organization, attachment, user and live session; the current authorization revision, credential revision and registration revision; an
    /// Active Protected registration; the record's current challenge policy version; the record gate binding (AI review m-1, m-2: every
    /// challenge of the record's ancestor chain and every record security policy revision); not expired, not revoked. Business input is never
    /// consulted.
    /// </summary>
    internal static bool IsDocumentUnlockValid(DocumentAccessUnlock unlock, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession session, DocumentSecurityRegistration registration,
        long recordChallengePolicyVersion, byte[] recordGateDigest, DateTimeOffset now) =>
        unlock.OrganizationId == state.OrganizationId
        && unlock.FileAttachmentId == registration.FileAttachmentId
        && unlock.FormRecordId == registration.FormRecordId
        && unlock.AuthorityUserId == authorityUserId
        && unlock.AuthenticatedSessionId == session.AuthenticatedSessionId
        && unlock.UnlockAuthorizationRevision == state.AuthorizationRevision
        && unlock.UnlockPinCredentialRevision == registration.PinCredentialRevision
        && unlock.UnlockRegistrationRevision == registration.RegistrationRevision
        && registration.DocumentSecurityLevel == DocumentSecurityLevels.Protected
        && registration.PinProtectionStateName == DocumentPinProtectionStateNames.Active
        && unlock.UnlockRecordChallengePolicyVersion == recordChallengePolicyVersion
        && unlock.UnlockRecordGateDigest is { Length: 32 } boundDigest && CryptographicOperations.FixedTimeEquals(boundDigest, recordGateDigest)
        && now < unlock.UnlockExpiresOn
        // Defence in depth against a hostile row (the database constraint bounds it too): never longer than the longest allowed lifetime.
        && unlock.UnlockExpiresOn <= unlock.UnlockCreatedOn.AddMinutes(DocumentUnlockLifetimes.AllowedMinutes.Max())
        && unlock.UnlockRevokedOn is null;

    private static async Task<List<DocumentAccessUnlock>> ValidDocumentUnlocksAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid authorityUserId, AuthenticatedSession session,
        DocumentSecurityRegistration registration, long recordChallengePolicyVersion, byte[] recordGateDigest, DateTimeOffset now, CancellationToken cancellationToken) =>
        [.. (await scope.DocumentSecurity.GetUnrevokedUnlocksAsync(state.OrganizationId, registration.FileAttachmentId, authorityUserId, session.AuthenticatedSessionId, cancellationToken).ConfigureAwait(false))
            .Where(u => IsDocumentUnlockValid(u, state, authorityUserId, session, registration, recordChallengePolicyVersion, recordGateDigest, now))];

    private static readonly byte[] RecordGateDomain = "EnterpriseForms/DocumentUnlockGateBinding/v1\n"u8.ToArray();

    /// <summary>
    /// AI review m-1, m-2: the record gate binding of a document unlock, SHA-256 over a domain label, the record's challenge chain (every
    /// enabled challenge of the record and its ancestors, nearest first: record id and challenge policy version; and whether the chain is
    /// indeterminate) and every record security policy of the organization (scope, form, policy revision, in a fixed order). Rotating or
    /// changing any ancestor's challenge, or changing any record security policy, changes the binding and ends the document's unlocks.
    /// </summary>
    internal static async Task<byte[]> RecordGateDigestAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
    {
        var chain = await RecordChallenges.RecordChallengeGate.ChainOfAsync(scope, organizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        var policies = await scope.RecordChallenges.GetSecurityPoliciesAsync(organizationId, cancellationToken).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[16];
        hash.AppendData(RecordGateDomain);
        void AppendGuid(Guid value)
        {
            value.TryWriteBytes(buffer, bigEndian: true, out _);
            hash.AppendData(buffer, 0, 16);
        }

        void AppendLong(long value)
        {
            BinaryPrimitives.WriteInt64BigEndian(buffer, value);
            hash.AppendData(buffer, 0, 8);
        }

        AppendGuid(formRecordId);
        AppendLong(chain.IsIndeterminate ? 1 : 0);
        AppendLong(chain.NearestFirst.Count);
        foreach (var challenge in chain.NearestFirst)
        {
            AppendGuid(challenge.FormRecordId);
            AppendLong(challenge.ChallengePolicyVersion);
        }

        var ordered = policies.OrderBy(p => p.PolicyScopeName, StringComparer.Ordinal).ThenBy(p => p.FormDefinitionId ?? Guid.Empty).ToList();
        AppendLong(ordered.Count);
        foreach (var policy in ordered)
        {
            var scopeName = Encoding.UTF8.GetBytes(policy.PolicyScopeName);
            AppendLong(scopeName.Length);
            hash.AppendData(scopeName);
            AppendGuid(policy.FormDefinitionId ?? Guid.Empty);
            AppendLong(policy.PolicyRevision);
        }

        return hash.GetHashAndReset();
    }

    /// <summary>
    /// AI review m-4: a lazy re-computation is applied only when the registration still holds exactly the verifier that was evaluated (same
    /// key version and verifier; the credential and registration revisions were checked by the caller), and the re-computed version is newer
    /// and still at or above the key's current minimum.
    /// </summary>
    private static async Task<bool> RecomputeStillAppliesAsync(IAuthorityScope scope, Guid organizationId, DocumentSecurityRegistration current, DocumentPinVerifierMaterial stored, DocumentPinVerifierMaterial recomputed,
        CancellationToken cancellationToken)
    {
        if (current.PinProtectionKeyVersion != stored.PinProtectionKeyVersion || current.PinSecretVerifier is not { Length: 32 } verifier
            || !CryptographicOperations.FixedTimeEquals(verifier, stored.PinSecretVerifier) || recomputed.PinProtectionKeyVersion <= stored.PinProtectionKeyVersion)
        {
            return false;
        }

        var key = await DocumentPinKeys.FindProvenAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        return key is not null && recomputed.PinProtectionKeyVersion >= key.MinimumVerificationKeyVersion && recomputed.PinProtectionKeyVersion <= key.CurrentSigningKeyVersion;
    }

    /// <summary>Whether the caller holds a valid unlock of this Protected document in the presented live session (replacement and restore intents).</summary>
    private static async Task<bool> HasValidDocumentUnlockAsync(IAuthorityScope scope, OrganizationAuthorizationState state, VerifiedActor actor, BoundActor bound, DocumentSecurityRegistration registration,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var session = await RecordChallenges.RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        var challenge = await scope.RecordChallenges.FindChallengeAsync(state.OrganizationId, registration.FormRecordId, cancellationToken).ConfigureAwait(false);
        var gateDigest = await RecordGateDigestAsync(scope, state.OrganizationId, registration.FormRecordId, cancellationToken).ConfigureAwait(false);
        return (await ValidDocumentUnlocksAsync(scope, state, bound.AuthorityUserId, session, registration, challenge?.ChallengePolicyVersion ?? 0, gateDigest, now, cancellationToken).ConfigureAwait(false)).Count > 0;
    }

    /// <summary>The same check by attachment: false when the attachment has no registration (the release decision of a Protected level).</summary>
    private static async Task<bool> HasValidDocumentUnlockAsync(IAuthorityScope scope, OrganizationAuthorizationState state, VerifiedActor actor, BoundActor bound, Guid fileAttachmentId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var registration = (await scope.DocumentSecurity.GetRegistrationsAsync(state.OrganizationId, [fileAttachmentId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        return registration is not null && await HasValidDocumentUnlockAsync(scope, state, actor, bound, registration, now, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Intents and Commit (§5.2, §5.3, §10.4, §11.2 rule 5)
    // ------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The PIN rules of an intent, after its level is settled: a PIN is accepted only for a new Protected document (rules, creation quota,
    /// proven K_pin, then a pending verifier under a new lineage); a replacement or same-attachment restore of a Protected document needs the
    /// caller's valid document unlock and binds the credential revision (rule 5 at Commit); a restore of a removed Protected document into a
    /// new attachment needs the caller's unlock of the source or record ownership and copies the source's verifier into the same lineage with a
    /// new credential revision (§10.4). Protected imports are not supported in DS-2a.
    /// </summary>
    private async Task ApplyIntentPinRulesAsync(IAuthorityScope scope, OrganizationAuthorizationState state, VerifiedActor actor, BoundActor bound, DesiredStateGraph graph, DocumentAttachmentIntent intent,
        RegisterDocumentIntentRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var protectedLevel = string.Equals(intent.IntendedDocumentSecurityLevel, DocumentSecurityLevels.Protected, StringComparison.Ordinal);
        var newDocument = intent.IntentKindName == DocumentIntentKinds.NewDocument;
        if (request.DocumentPin is not null && !(protectedLevel && newDocument))
        {
            throw new AuthorityException(DocumentPinErrorCodes.PinMissing, 400, false, "a PIN is accepted only for a new Protected document");
        }

        if (!protectedLevel)
        {
            return;
        }

        switch (intent.IntentKindName)
        {
            case DocumentIntentKinds.NewDocument:
            {
                if (request.DocumentPin is { Length: > PinLimits.MaximumInputLength })
                {
                    throw new AuthorityException(DocumentPinRuleCodes.Format, 400, false, "the PIN is not 6 to 12 digits");
                }

                RequireAcceptablePin(request.DocumentPin);
                var key = await DocumentPinKeys.FindProvenAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw DocumentPinCrypto.Unavailable();
                try
                {
                    await RequirePinCreationQuotaAsync(scope, state.OrganizationId, bound.AuthorityUserId, now, cancellationToken).ConfigureAwait(false);
                }
                catch (AuthorityException refusal) when (JournalCreationCeilingAlert(scope, state, refusal, clock))
                {
                    // The intent is not yet added: the alert and the counters are the only staged changes.
                    await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                    throw;
                }

                var material = await PinCrypto.CreateAsync(state.OrganizationId, Guid.CreateVersion7(), request.DocumentPin!, key, cancellationToken).ConfigureAwait(false);
                SetPendingPin(intent, material, null);
                return;
            }

            case DocumentIntentKinds.Import:
                throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, "Protected documents cannot be imported");

            case DocumentIntentKinds.Restore when request.RestoreIntoNewAttachment:
            {
                var source = (await scope.DocumentSecurity.GetRegistrationsAsync(state.OrganizationId, [intent.RestoreSourceFileAttachmentId!.Value], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
                var active = RequireActiveProtection(source);
                if (!graph.IsRecordOwner(bound.AuthorityUserId, intent.FormRecordId)
                    && !await HasValidDocumentUnlockAsync(scope, state, actor, bound, active, now, cancellationToken).ConfigureAwait(false))
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.PinRequired, 403, false, "unlock the document with its PIN before restoring it");
                }

                var material = DocumentPinMaterial.Of(active) ?? throw DocumentPinCrypto.Unavailable();
                var lineage = await scope.DocumentSecurity.GetLineageRegistrationsAsync(state.OrganizationId, material.PinProtectionLineageId, cancellationToken).ConfigureAwait(false);
                // A credential revision is never reused within the lineage (the source's and every earlier copy's included).
                var next = checked(lineage.Select(r => r.PinCredentialRevision).DefaultIfEmpty(active.PinCredentialRevision).Max() + 1);
                SetPendingPin(intent, material, next);
                return;
            }

            default:
            {
                // Replacement, or a restore as a new version of the same (current) attachment.
                var registration = (await scope.DocumentSecurity.GetRegistrationsAsync(state.OrganizationId, [intent.FileAttachmentId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
                var active = RequireActiveProtection(registration);
                if (!await HasValidDocumentUnlockAsync(scope, state, actor, bound, active, now, cancellationToken).ConfigureAwait(false))
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.PinRequired, 403, false, "unlock the document with its PIN before replacing it");
                }

                intent.BoundPinCredentialRevision = active.PinCredentialRevision;
                return;
            }
        }
    }

    /// <summary>
    /// Rule 5 at Commit (§11.2, DS-2a). An existing document: when it is Protected now, or the intent was bound to a credential, the
    /// registration must still be Active and Protected with exactly the bound credential revision; otherwise 409 <c>DOCUMENT_PIN_CHANGED</c>
    /// (a PIN change, an unprotect or a protect after the upload began). A new Protected document or restore copy must carry its complete
    /// pending verifier; a restore copy's source must still be Active in the same lineage below the copy's credential revision.
    /// </summary>
    private static async Task RequirePinRuleAtCommitAsync(IAuthorityScope scope, Guid organizationId, DocumentAttachmentIntent intent, bool isNew, DocumentSecurityRegistration? registration, string level,
        CancellationToken cancellationToken)
    {
        static AuthorityException Changed() => new(DocumentPinErrorCodes.PinChanged, 409, false, "the document's PIN or protection changed after the upload began; unlock it again and repeat the upload");
        if (!isNew)
        {
            var nowProtected = registration is { DocumentSecurityLevel: DocumentSecurityLevels.Protected };
            if ((nowProtected || intent.BoundPinCredentialRevision is not null)
                && (!nowProtected || registration!.PinProtectionStateName != DocumentPinProtectionStateNames.Active || intent.BoundPinCredentialRevision != registration.PinCredentialRevision))
            {
                throw Changed();
            }

            return;
        }

        if (!string.Equals(level, DocumentSecurityLevels.Protected, StringComparison.Ordinal))
        {
            return;
        }

        if (intent.PendingPinProtectionLineageId is not { } lineage || intent.PendingPinSecretVerifier is not { Length: 32 } || intent.PendingPinHashSalt is null
            || intent.PendingPinHashParametersVersion is null || intent.PendingPinProtectionKeyVersion is null)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentMismatch, 409, false, "the Protected intent carries no pending verifier");
        }

        if (intent.PendingPinCredentialRevision is { } copyRevision)
        {
            var lineageRegistrations = await scope.DocumentSecurity.GetLineageRegistrationsAsync(organizationId, lineage, cancellationToken).ConfigureAwait(false);
            var source = lineageRegistrations.FirstOrDefault(r => r.FileAttachmentId == intent.RestoreSourceFileAttachmentId);
            if (source is not { DocumentSecurityLevel: DocumentSecurityLevels.Protected, PinProtectionStateName: DocumentPinProtectionStateNames.Active }
                || lineageRegistrations.Any(r => r.PinCredentialRevision >= copyRevision)
                // The salt changes with every PIN change (a lazy re-computation keeps it), so a different salt means the source's PIN changed.
                || DocumentPinMaterial.Of(source) is not { } current || !current.PinHashSalt.AsSpan().SequenceEqual(intent.PendingPinHashSalt))
            {
                throw Changed();
            }
        }
    }

    /// <summary>Moves an intent's pending verifier onto the registration Commit creates; returns the <c>document_protection_established</c> body.</summary>
    private static object EstablishProtection(DocumentSecurityRegistration registration, DocumentAttachmentIntent intent, long authorizationRevision)
    {
        var material = new DocumentPinVerifierMaterial(intent.PendingPinProtectionLineageId!.Value, [.. intent.PendingPinSecretVerifier!], [.. intent.PendingPinHashSalt!], intent.PendingPinHashParametersVersion!.Value,
            intent.PendingPinProtectionKeyVersion!.Value, intent.PendingPinProtectionKeyVersionReference);
        DocumentPinMaterial.Apply(registration, material);
        registration.PinCredentialRevision = intent.PendingPinCredentialRevision ?? 1;
        registration.PinProtectionStateName = DocumentPinProtectionStateNames.Active;
        registration.RegistrationModifiedOn = registration.RegistrationCreatedOn;
        return new
        {
            pin_material = DocumentPinMaterial.Body(material),
            pin_credential_revision = registration.PinCredentialRevision,
            pin_protection_state_name = registration.PinProtectionStateName,
            restored_from_file_attachment_id = intent.PendingPinCredentialRevision is null ? (Guid?)null : intent.RestoreSourceFileAttachmentId,
            authorization_revision = authorizationRevision,
        };
    }

    private static void SetPendingPin(DocumentAttachmentIntent intent, DocumentPinVerifierMaterial material, long? credentialRevision)
    {
        intent.PendingPinProtectionLineageId = material.PinProtectionLineageId;
        intent.PendingPinSecretVerifier = [.. material.PinSecretVerifier];
        intent.PendingPinHashSalt = [.. material.PinHashSalt];
        intent.PendingPinHashParametersVersion = material.PinHashParametersVersion;
        intent.PendingPinProtectionKeyVersion = material.PinProtectionKeyVersion;
        intent.PendingPinProtectionKeyVersionReference = material.PinProtectionKeyVersionReference;
        intent.PendingPinCredentialRevision = credentialRevision;
    }

    /// <summary>Clears an intent's pending verifier (abandon, consume, purge; always in the update that closes the intent).</summary>
    internal static void PurgePendingPin(DocumentAttachmentIntent intent)
    {
        intent.PendingPinProtectionLineageId = null;
        intent.PendingPinSecretVerifier = null;
        intent.PendingPinHashSalt = null;
        intent.PendingPinHashParametersVersion = null;
        intent.PendingPinProtectionKeyVersion = null;
        intent.PendingPinProtectionKeyVersionReference = null;
        intent.PendingPinCredentialRevision = null;
    }

    /// <summary>The reason recorded on intents a record purge abandons.</summary>
    public const string RecordPurgedIntentReason = "RECORD_PURGED";

    public const string DocumentPinProtectionPurgedEvent = "DocumentPinProtectionPurged";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a purge cleanup (§10.4), in the purging transaction: every Protected registration of the record becomes a
    /// <c>Removed</c> tombstone without verifier material (both revisions advance; rows are never deleted), every unlock of its documents is
    /// revoked (<c>DocumentPurged</c>), every counter of its lineages is cleared and every Open intent is abandoned with its pending verifier
    /// purged. Journalled on the audit stream (non-advancing) when anything changed.
    /// </summary>
    internal static async Task ScrubRecordPinProtectionAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid formRecordId, DateTimeOffset now, Guid correlationId, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var organizationId = state.OrganizationId;
        var registrations = await scope.DocumentSecurity.GetRecordRegistrationsAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        var scrubbed = new List<DocumentSecurityRegistration>();
        var lineageMaximum = new Dictionary<Guid, long>();
        foreach (var registration in registrations.Where(r => r.DocumentSecurityLevel == DocumentSecurityLevels.Protected).OrderBy(r => r.FileAttachmentId))
        {
            // AI review m-7: the tombstone's credential revision is above every revision its lineage has used (copies in other records too).
            long next;
            if (registration.PinProtectionLineageId is { } scrubLineage)
            {
                if (!lineageMaximum.TryGetValue(scrubLineage, out var maximum))
                {
                    maximum = (await scope.DocumentSecurity.GetLineageRegistrationsAsync(organizationId, scrubLineage, cancellationToken).ConfigureAwait(false)).Select(r => r.PinCredentialRevision).DefaultIfEmpty(0).Max();
                }

                next = checked(Math.Max(maximum, registration.PinCredentialRevision) + 1);
                lineageMaximum[scrubLineage] = next;
            }
            else
            {
                next = checked(registration.PinCredentialRevision + 1);
            }

            registration.DocumentSecurityLevel = DocumentSecurityLevels.Secured;
            registration.PinProtectionStateName = DocumentPinProtectionStateNames.Removed;
            DocumentPinMaterial.Clear(registration);
            registration.RegistrationRevision = checked(registration.RegistrationRevision + 1);
            registration.PinCredentialRevision = next;
            registration.RegistrationModifiedOn = now;
            scrubbed.Add(registration);
        }

        var revoked = await RevokeDocumentUnlocksAsync(scope, organizationId, [.. registrations.Select(r => r.FileAttachmentId)], DocumentUnlockRevocationReasons.DocumentPurged, now, cancellationToken).ConfigureAwait(false);
        var lineages = registrations.Where(r => r.PinProtectionLineageId is not null).Select(r => r.PinProtectionLineageId!.Value).Distinct().Order().ToList();
        foreach (var lineage in lineages)
        {
            await scope.DocumentSecurity.ClearLineageAttemptsAsync(organizationId, lineage, now, cancellationToken).ConfigureAwait(false);
        }

        var intents = await scope.DocumentSecurity.GetRecordOpenIntentsAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        foreach (var intent in intents)
        {
            intent.IntentStateName = DocumentIntentStateNames.Abandoned;
            intent.IntentClosedOn = now;
            intent.IntentClosureReasonCode = RecordPurgedIntentReason;
            PurgePendingPin(intent);
        }

        if (scrubbed.Count + revoked + lineages.Count + intents.Count == 0)
        {
            return;
        }

        var purgedEntry = AuditJournal.Append(scope, state, DocumentPinProtectionPurgedEvent, new
        {
            form_record_id = formRecordId,
            // The resulting tombstones (replay sets exactly these values; idempotent by registration revision).
            removed_protections = scrubbed.OrderBy(r => r.FileAttachmentId).Select(r => new
            {
                file_attachment_id = r.FileAttachmentId,
                pin_protection_lineage_id = r.PinProtectionLineageId,
                registration_revision = r.RegistrationRevision,
                pin_credential_revision = r.PinCredentialRevision,
            }).ToArray(),
            revoked_unlock_count = revoked,
            cleared_pin_protection_lineage_ids = lineages,
            abandoned_document_attachment_intent_ids = intents.Select(i => i.DocumentAttachmentIntentId).Order().ToArray(),
            authorization_revision = state.AuthorizationRevision,
            correlation_id = correlationId,
        }, clock);
        foreach (var registration in scrubbed)
        {
            // AI review M-2 (G08): each tombstone names the purge entry that authorized it.
            registration.ProtectionChangeSecurityJournalEntryId = purgedEntry.SecurityJournalEntryId;
        }
    }

    /// <summary>Revokes every unrevoked unlock of the given attachments with a reason (owner commands, protection established, purge).</summary>
    internal static async Task<int> RevokeDocumentUnlocksAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var unlocks = await scope.DocumentSecurity.GetUnrevokedUnlocksForAttachmentsAsync(organizationId, fileAttachmentIds, cancellationToken).ConfigureAwait(false);
        foreach (var unlock in unlocks)
        {
            unlock.UnlockRevokedOn = now;
            unlock.UnlockRevocationReason = reason;
        }

        return unlocks.Count;
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Throttling (§5.4)
    // ------------------------------------------------------------------------------------------------------------------------------

    private static DateTimeOffset? LockedUntil(DocumentPinAttempt? row, int limit, TimeSpan lockout, DateTimeOffset now)
    {
        if (row is null)
        {
            return null;
        }

        if (row.AttemptLockoutUntil is { } until && until > now)
        {
            return until;
        }

        // Derived from the counts as well, so an attempt counted by a crash before its lockout was recorded still locks.
        return row.AttemptFailureCount >= limit && row.AttemptLastFailureOn is { } last && last + lockout > now ? last + lockout : null;
    }

    /// <summary>
    /// The atomic reservation: the verify-request rate (counted for every request), the block and lockout checks, then one failure counted in
    /// each verification scope (user and document window, user and document consecutive, user across the organization).
    /// </summary>
    private async Task<PinReservation> ReservePinVerificationAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid userId, Guid lineage, Guid formRecordId, Guid fileAttachmentId,
        DateTimeOffset now, Guid reservationId, Guid correlationId, CancellationToken cancellationToken)
    {
        var org = state.OrganizationId;
        var ds = scope.DocumentSecurity;
        var requests = await ds.IncrementAttemptAsync(org, DocumentPinAttemptScopes.UserOrganizationVerifyRequests, userId, Guid.Empty, now, PinLimits.VerifyRequestWindow, reservationId, cancellationToken).ConfigureAwait(false);
        if (requests.AttemptFailureCount > PinCrypto.VerifyRequestsPerMinute)
        {
            return new PinReservation(PinReservationOutcome.RateLimited, requests.AttemptWindowStartedOn + PinLimits.VerifyRequestWindow);
        }

        var rows = await ds.ReadAttemptsAsync(org, userId, lineage, cancellationToken).ConfigureAwait(false);
        var consecutive = rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && r.PinProtectionLineageId == lineage);
        if (consecutive is { UserDocumentBlockedOn: not null })
        {
            return new PinReservation(PinReservationOutcome.Blocked);
        }

        if (consecutive is { AttemptFailureCount: >= PinLimits.ConsecutiveFailuresToBlock })
        {
            if (!IsInferredPinBlock(consecutive, now))
            {
                // AI review M-1: the count reached the limit through a reservation that is still being evaluated (a double submit, or a
                // request racing one that will be released). Its outcome decides; this request is refused as busy and records nothing.
                return new PinReservation(PinReservationOutcome.Busy);
            }

            // A tenth failure counted by an attempt that crashed before its block was recorded: record it now (fail closed).
            await RecordPinBlockAsync(scope, state, userId, lineage, formRecordId, fileAttachmentId, now, correlationId, cancellationToken).ConfigureAwait(false);
            return new PinReservation(PinReservationOutcome.Blocked);
        }

        var locked = new[]
        {
            LockedUntil(rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentWindow && r.PinProtectionLineageId == lineage), PinLimits.WindowFailures, PinLimits.WindowLockout, now),
            LockedUntil(rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserOrganizationWindow && r.PinProtectionLineageId == Guid.Empty), PinLimits.OrganizationFailures, PinLimits.OrganizationLockout, now),
        }.Max();
        if (locked is { } until)
        {
            return new PinReservation(PinReservationOutcome.Locked, until);
        }

        await ds.IncrementAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentWindow, userId, lineage, now, PinLimits.Window, reservationId, cancellationToken).ConfigureAwait(false);
        await ds.IncrementAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, userId, lineage, now, null, reservationId, cancellationToken, evaluationBound: PinLimits.MaximumEvaluationTime).ConfigureAwait(false);
        await ds.IncrementAttemptAsync(org, DocumentPinAttemptScopes.UserOrganizationWindow, userId, Guid.Empty, now, PinLimits.OrganizationWindow, reservationId, cancellationToken).ConfigureAwait(false);
        return new PinReservation(PinReservationOutcome.Reserved);
    }

    /// <summary>
    /// AI review M-1: whether a consecutive row's count at the block limit (with no recorded block) is a crashed tenth failure: no reservation
    /// of it is in flight (none pending, or the newest is older than <see cref="PinLimits.MaximumEvaluationTime"/>, so it can no longer settle
    /// in time and is treated as crashed).
    /// </summary>
    internal static bool IsInferredPinBlock(DocumentPinAttempt row, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row is { UserDocumentBlockedOn: null, AttemptFailureCount: >= PinLimits.ConsecutiveFailuresToBlock }
            && !(row.AttemptPendingReservationCount > 0 && row.AttemptLastFailureOn is { } last && last > now - PinLimits.MaximumEvaluationTime);
    }

    private static void ThrowUnlessReserved(PinReservation reservation, DateTimeOffset now)
    {
        int RetryAfter() => reservation.RetryAt is { } at ? Math.Max(1, (int)Math.Ceiling((at - now).TotalSeconds)) : 60;
        switch (reservation.Outcome)
        {
            case PinReservationOutcome.Reserved:
                return;
            case PinReservationOutcome.Busy:
                throw DocumentPinHashingGate.Busy();
            case PinReservationOutcome.Blocked:
                throw new AuthorityException(DocumentPinErrorCodes.PinUserBlocked, 403, false, "ask a record owner to restore your access to this document");
            case PinReservationOutcome.Locked:
                throw new AuthorityException(DocumentPinErrorCodes.PinLocked, 429, true, "too many incorrect PINs; repeated failures will block your access to this document") { RetryAfterSeconds = RetryAfter() };
            default:
                throw new AuthorityException(AuthorityErrorCodes.RateLimited, 429, true, "too many PIN attempts; wait a moment and try again") { RetryAfterSeconds = RetryAfter() };
        }
    }

    /// <summary>Converts a reservation into a success (or releases it): the window counts lose the reserved failure; a success also clears the consecutive count.</summary>
    private static async Task SettlePinReservationAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid userId, Guid lineage, bool success, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var org = state.OrganizationId;
        var ds = scope.DocumentSecurity;
        await ds.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentWindow, userId, lineage, new DocumentPinAttemptChange(FailureCountDelta: -1), now, cancellationToken).ConfigureAwait(false);
        await ds.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserOrganizationWindow, userId, Guid.Empty, new DocumentPinAttemptChange(FailureCountDelta: -1), now, cancellationToken).ConfigureAwait(false);
        // AI review M-1: every settlement ends the reservation's in-flight mark.
        await ds.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, userId, lineage,
            success ? new DocumentPinAttemptChange(ResetFailureCount: true, PendingReservationDelta: -1) : new DocumentPinAttemptChange(FailureCountDelta: -1, PendingReservationDelta: -1), now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Releases a reservation whose evaluation could not run (limiter busy or key unavailable): nobody is locked out by load.</summary>
    private async Task ReleasePinReservationAsync(VerifiedActor actor, Guid organizationId, Guid lineage, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            return;
        }

        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        await SettlePinReservationAsync(scope, state, bound.AuthorityUserId, lineage, success: false, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The reserved failure stands: lockouts and the block when their limits are reached, and the document-wide alert (never a lockout).</summary>
    private async Task SettlePinFailureAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid userId, Guid lineage, Guid formRecordId, Guid fileAttachmentId, DateTimeOffset now, Guid correlationId,
        CancellationToken cancellationToken)
    {
        var org = state.OrganizationId;
        var ds = scope.DocumentSecurity;
        // AI review M-1: the reservation is settled (its failure stands); it is no longer in flight.
        await ds.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, userId, lineage, new DocumentPinAttemptChange(PendingReservationDelta: -1), now, cancellationToken).ConfigureAwait(false);
        var rows = await ds.ReadAttemptsAsync(org, userId, lineage, cancellationToken).ConfigureAwait(false);
        if (rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentWindow && r.PinProtectionLineageId == lineage) is { AttemptFailureCount: >= PinLimits.WindowFailures })
        {
            await ds.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentWindow, userId, lineage, new DocumentPinAttemptChange(SetLockoutUntil: now + PinLimits.WindowLockout), now, cancellationToken).ConfigureAwait(false);
        }

        if (rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserOrganizationWindow && r.PinProtectionLineageId == Guid.Empty) is { AttemptFailureCount: >= PinLimits.OrganizationFailures })
        {
            await ds.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserOrganizationWindow, userId, Guid.Empty, new DocumentPinAttemptChange(SetLockoutUntil: now + PinLimits.OrganizationLockout), now, cancellationToken).ConfigureAwait(false);
        }

        if (rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && r.PinProtectionLineageId == lineage) is { AttemptFailureCount: >= PinLimits.ConsecutiveFailuresToBlock, UserDocumentBlockedOn: null })
        {
            await RecordPinBlockAsync(scope, state, userId, lineage, formRecordId, fileAttachmentId, now, correlationId, cancellationToken).ConfigureAwait(false);
        }

        AuditJournal.Append(scope, state, DocumentPinVerificationFailedEvent, new
        {
            form_record_id = formRecordId,
            file_attachment_id = fileAttachmentId,
            pin_protection_lineage_id = lineage,
            authority_user_id = userId,
            authorization_revision = state.AuthorizationRevision,
            correlation_id = correlationId,
        }, clock);

        // Document, all users: alert only (at most once per 24 h), never a lockout.
        var reservation = Guid.CreateVersion7();
        await ds.IncrementAttemptAsync(org, DocumentPinAttemptScopes.DocumentAllUsersAlert, userId, lineage, now, PinLimits.AlertWindow, reservation, cancellationToken).ConfigureAwait(false);
        var total = await ds.IncrementAttemptAsync(org, DocumentPinAttemptScopes.DocumentAllUsersAlert, Guid.Empty, lineage, now, PinLimits.AlertWindow, reservation, cancellationToken).ConfigureAwait(false);
        if (total.AttemptFailureCount >= PinLimits.AlertFailures && (total.AlertLastRaisedOn is null || total.AlertLastRaisedOn <= now - PinLimits.AlertWindow))
        {
            var users = (await ds.ReadLineageAttemptsAsync(org, lineage, cancellationToken).ConfigureAwait(false))
                .Count(r => r.AttemptScopeName == DocumentPinAttemptScopes.DocumentAllUsersAlert && r.AuthorityUserId != Guid.Empty && r.AttemptFailureCount > 0 && r.AttemptWindowStartedOn > now - PinLimits.AlertWindow);
            if (users >= PinLimits.AlertDistinctUsers)
            {
                await ds.ChangeAttemptAsync(org, DocumentPinAttemptScopes.DocumentAllUsersAlert, Guid.Empty, lineage, new DocumentPinAttemptChange(SetAlertRaisedOn: now), now, cancellationToken).ConfigureAwait(false);
                AuditJournal.Append(scope, state, DocumentPinGuessingAlertEvent, new
                {
                    form_record_id = formRecordId,
                    file_attachment_id = fileAttachmentId,
                    pin_protection_lineage_id = lineage,
                    alert_window_hours = (int)PinLimits.AlertWindow.TotalHours,
                    authorization_revision = state.AuthorizationRevision,
                    correlation_id = correlationId,
                }, clock);
            }
        }
    }

    /// <summary>Records a per-user block (lifted only by owner re-admission) and journals it: replayable, non-advancing (§5.8).</summary>
    private async Task RecordPinBlockAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid userId, Guid lineage, Guid formRecordId, Guid fileAttachmentId, DateTimeOffset now, Guid correlationId,
        CancellationToken cancellationToken)
    {
        await scope.DocumentSecurity.ChangeAttemptAsync(state.OrganizationId, DocumentPinAttemptScopes.UserDocumentConsecutive, userId, lineage, new DocumentPinAttemptChange(SetBlockedOn: now), now, cancellationToken).ConfigureAwait(false);
        AuditJournal.Append(scope, state, DocumentPinUserBlockedEvent, new
        {
            form_record_id = formRecordId,
            file_attachment_id = fileAttachmentId,
            pin_protection_lineage_id = lineage,
            authority_user_id = userId,
            user_document_blocked_on = now,
            authorization_revision = state.AuthorizationRevision,
            correlation_id = correlationId,
        }, clock);
    }

    /// <summary>
    /// The creation quotas (§5.4 "Hashing-cost abuse"): 20 verifier creations per user and 200 per organization per hour, counted in the
    /// caller's transaction (a rolled-back creation is not counted; a rejected owner command and a refused replay commit their counts).
    /// The user's cap is checked first and only a creation within it counts against the organization ceiling, so one user's refused requests
    /// never consume the organization's budget. The user's window follows the organization's (a user row whose window start differs from the
    /// organization's has its start moved to the organization's, keeping its count, so a concurrent increment is never lost and the organization's
    /// start only moves forward). Guaranteed: the organization is admitted at most <see cref="PinLimits.CreationsPerOrganization"/> times and a user
    /// at most <see cref="PinLimits.CreationsPerUser"/> times per user window, which ends with the organization's window once aligned (a user
    /// whose earlier window expired inside an organization window is counted afresh, so at most twice the cap in one organization window), so one
    /// user consumes at most a fifth of the ceiling in any window and a tenth in steady state. The first organization-ceiling
    /// refusal in a window marks the exception for <see cref="JournalCreationCeilingAlert"/> (the caller journals it in its transaction and
    /// commits). Refusal: 429 <c>DOCUMENT_PIN_CREATION_LIMIT</c>.
    /// </summary>
    internal static async Task RequirePinCreationQuotaAsync(IAuthorityScope scope, Guid organizationId, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        static AuthorityException Limited(DocumentPinAttempt counter, DateTimeOffset now) =>
            new(DocumentPinErrorCodes.PinCreationLimit, 429, true, "too many PINs set in the last hour; try again later")
            {
                RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling((counter.AttemptWindowStartedOn + PinLimits.CreationWindow - now).TotalSeconds)),
            };

        var reservation = Guid.CreateVersion7();
        var user = await scope.DocumentSecurity.IncrementAttemptAsync(organizationId, DocumentPinAttemptScopes.UserPinCreationWindow, userId, Guid.Empty, now, PinLimits.CreationWindow, reservation, cancellationToken).ConfigureAwait(false);
        if (user.AttemptFailureCount > PinLimits.CreationsPerUser)
        {
            throw Limited(user, now);
        }

        var organization = await scope.DocumentSecurity.IncrementAttemptAsync(organizationId, DocumentPinAttemptScopes.OrganizationPinCreationWindow, Guid.Empty, Guid.Empty, now, PinLimits.CreationWindow, reservation, cancellationToken).ConfigureAwait(false);
        if (user.AttemptWindowStartedOn != organization.AttemptWindowStartedOn)
        {
            await scope.DocumentSecurity.ChangeAttemptAsync(organizationId, DocumentPinAttemptScopes.UserPinCreationWindow, userId, Guid.Empty, new DocumentPinAttemptChange(AlignWindowOn: organization.AttemptWindowStartedOn), now, cancellationToken).ConfigureAwait(false);
        }

        if (organization.AttemptFailureCount > PinLimits.CreationsPerOrganization)
        {
            var refusal = Limited(organization, now);
            // The alert marker of this row is its lockout column (the creation scopes never lock out): the end of the window whose ceiling alert was raised.
            // (alert_last_raised_on is restricted to the document alert scope by ck_document_pin_attempt_alert; no migration for this.)
            var windowEnd = organization.AttemptWindowStartedOn + PinLimits.CreationWindow;
            if (organization.AttemptLockoutUntil is null || organization.AttemptLockoutUntil < windowEnd)
            {
                await scope.DocumentSecurity.ChangeAttemptAsync(organizationId, DocumentPinAttemptScopes.OrganizationPinCreationWindow, Guid.Empty, Guid.Empty, new DocumentPinAttemptChange(SetLockoutUntil: windowEnd), now, cancellationToken).ConfigureAwait(false);
                refusal.Data[CreationAlertDataKey] = organization.AttemptWindowStartedOn;
            }

            throw refusal;
        }
    }

    /// <summary>
    /// Journals the organization-ceiling alert when <paramref name="refusal"/> is the first ceiling refusal of its window (non-sensitive: the
    /// organization and the window). The caller commits (the refusal itself commits nothing). True when an alert was journaled.
    /// </summary>
    internal static bool JournalCreationCeilingAlert(IAuthorityScope scope, OrganizationAuthorizationState state, AuthorityException refusal, TimeProvider clock)
    {
        if (refusal.ErrorCode != DocumentPinErrorCodes.PinCreationLimit || refusal.Data[CreationAlertDataKey] is not DateTimeOffset windowStartedOn)
        {
            return false;
        }

        refusal.Data.Remove(CreationAlertDataKey);
        AuditJournal.Append(scope, state, DocumentPinCreationCeilingAlertEvent, new
        {
            organization_id = state.OrganizationId,
            creation_window_started_on = windowStartedOn,
            creation_window_minutes = (int)PinLimits.CreationWindow.TotalMinutes,
            creation_ceiling = PinLimits.CreationsPerOrganization,
            authorization_revision = state.AuthorizationRevision,
        }, clock);
        return true;
    }

    /// <summary>The PIN rules (§5.4 "Format"), each with its own 400 reason code.</summary>
    internal static void RequireAcceptablePin(string? pin)
    {
        if (string.IsNullOrEmpty(pin))
        {
            throw new AuthorityException(DocumentPinErrorCodes.PinMissing, 400, false, "a PIN is required for a Protected document");
        }

        if (DocumentPinRules.Validate(pin) is { } reason)
        {
            throw new AuthorityException(reason, 400, false, "the PIN does not satisfy the PIN rules");
        }
    }
}
