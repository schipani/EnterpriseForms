using System.Text.Json.Serialization;

namespace EnterpriseForms.Application.Common.Authority;

// Phase C15 (CLAUDE.md §4C.5, SEC-16): record access challenges (passphrase unlock). The challenge, its Argon2id hash, the unlocks
// and the attempt throttling are Authority-held state only; the business API forwards the caller's command with the delegated
// assertion and session digest and never stores, logs or returns the secret. Wire shapes mirror the private Authority contract
// (snake_case). The Authority decides everything: who may manage, the secret rules, throttling, the step-up and the unlock binding.

/// <summary>The challenge actions of the configure route.</summary>
public static class RecordChallengeActions
{
    public const string Enable = "Enable";
    public const string Rotate = "Rotate";
    public const string Disable = "Disable";

    public static bool IsKnown(string? action) => action is Enable or Rotate or Disable;
}

/// <summary>The Authority's error codes of the record challenge routes (and the content-check denial reason).</summary>
public static class RecordChallengeErrorCodes
{
    /// <summary>A content action on a challenged record without a valid unlock (403; also the <c>/check</c> denial reason).</summary>
    public const string Required = "RECORD_CHALLENGE_REQUIRED";

    /// <summary>Generic verification failure (403): wrong secret, no challenge, or not permitted; never says which.</summary>
    public const string Failed = "RECORD_CHALLENGE_FAILED";

    /// <summary>Too many failed attempts (429, with the time to retry).</summary>
    public const string Locked = "RECORD_CHALLENGE_LOCKED";

    /// <summary>The new passphrase breaks the secret rule (422, enable and rotate).</summary>
    public const string SecretInvalid = "RECORD_CHALLENGE_SECRET_INVALID";

    /// <summary>The expected challenge policy version is stale (409).</summary>
    public const string VersionConflict = "RECORD_CHALLENGE_VERSION_CONFLICT";

    /// <summary>Phase C15 outstanding (OD-AI-2): the record requires a passphrase that its owner has not set up yet (403; also a <c>/check</c> denial reason).</summary>
    public const string SetupRequired = "RECORD_CHALLENGE_SETUP_REQUIRED";

    /// <summary>OD-AI-4: rotating or disabling needs the caller's own unlock of the record in this session (403).</summary>
    public const string UnlockRequired = "RECORD_CHALLENGE_UNLOCK_REQUIRED";

    /// <summary>OD-AI-2: the challenge is mandatory and cannot be disabled (409).</summary>
    public const string Mandatory = "RECORD_CHALLENGE_MANDATORY";

    /// <summary>OD-AI-5: the recovery action is not allowed for the caller, e.g. approving one's own request (403).</summary>
    public const string RecoveryNotAllowed = "RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED";

    /// <summary>OD-AI-5: an open request exists, or the request is in the wrong state or expired (409).</summary>
    public const string RecoveryConflict = "RECORD_CHALLENGE_RECOVERY_CONFLICT";

    /// <summary>OD-AI-1: the expected record security policy revision is stale (409).</summary>
    public const string PolicyVersionConflict = "RECORD_SECURITY_POLICY_VERSION_CONFLICT";

    /// <summary>The two content-denial reasons of record protection (never a permission denial).</summary>
    public static bool IsLockReason(string? code) => code is Required or SetupRequired;
}

/// <summary>Phase C15: the documented lockout (5 failures per user and record, or 20 per record and hour), used when the Authority gives no end.</summary>
public static class RecordChallengeLockout
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromMinutes(15);
}

/// <summary>A record's challenge state as the caller may see it (requires <c>discover</c>; otherwise the Authority answers 404).</summary>
public sealed record RecordChallengeState(
    Guid OrganizationId,
    Guid FormRecordId,
    bool IsChallengeEnabled,
    string? ChallengeTypeName,
    long ChallengePolicyVersion,
    int? UnlockLifetimeMinutes,
    bool CanManageChallenge,
    DateTimeOffset? CallerUnlockExpiresOn = null,
    DateTimeOffset? CallerLockedOutUntil = null,
    bool IsProtectedByAncestor = false,
    string? EffectiveChallengeRequirement = null,
    string? EffectiveDiscoveryMode = null,
    bool IsSetupRequired = false,
    RecordChallengeRecoverySummary? RecoveryRequest = null,
    DateTimeOffset? CallerOwnUnlockExpiresOn = null);

/// <summary>Phase C15 outstanding (OD-AI-5): the record's live recovery request (managers only).</summary>
public sealed record RecordChallengeRecoverySummary(Guid RecordChallengeRecoveryRequestId, string RecoveryStatusName, DateTimeOffset RecoveryRequestExpiresOn, DateTimeOffset? RecoveryCompletionDeadline, bool IsCallerRequester);

/// <summary>A successful unlock: bound by the Authority to the caller, the session, the record and the current policy and authorization revisions.</summary>
public sealed record RecordUnlockResult(DateTimeOffset UnlockExpiresOn);

/// <summary>
/// The configure command (enable, rotate, disable). <c>ChallengeSecret</c> is present only for enable and rotate; it is never logged,
/// stored or echoed (<see cref="ToString"/> redacts it).
/// </summary>
public sealed record ConfigureRecordChallengeCommand(
    Guid OrganizationId,
    string ChallengeAction,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChallengeSecret = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? UnlockLifetimeMinutes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ExpectedChallengePolicyVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StepUpEvidence = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? RecoveryRequestId = null)
{
    public override string ToString() =>
        $"ConfigureRecordChallengeCommand {{ OrganizationId = {OrganizationId}, ChallengeAction = {ChallengeAction}, ChallengeSecret = {(ChallengeSecret is null ? "null" : "[redacted]")}, UnlockLifetimeMinutes = {UnlockLifetimeMinutes}, ExpectedChallengePolicyVersion = {ExpectedChallengePolicyVersion}, RecoveryRequestId = {RecoveryRequestId} }}";
}

/// <summary>The unlock attempt. The secret is never logged, stored or echoed (<see cref="ToString"/> redacts it).</summary>
public sealed record VerifyRecordChallengeCommand(Guid OrganizationId, string ChallengeSecret)
{
    public override string ToString() => $"VerifyRecordChallengeCommand {{ OrganizationId = {OrganizationId}, ChallengeSecret = [redacted] }}";
}

/// <summary>Revokes every current unlock of the record (owner; step-up).</summary>
public sealed record RevokeRecordUnlocksCommand(Guid OrganizationId, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StepUpEvidence = null);

/// <summary>Phase C15: the Authority's record challenge routes (<c>/internal/v1/records/{formRecordId}/challenge…</c>).</summary>
public interface IRecordChallengeAuthority
{
    Task<RecordChallengeState> GetRecordChallengeStateAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken);

    Task<RecordChallengeState> ConfigureRecordChallengeAsync(DelegatedUserContext user, Guid formRecordId, ConfigureRecordChallengeCommand command, string idempotencyKey, CancellationToken cancellationToken);

    Task<RecordUnlockResult> VerifyRecordChallengeAsync(DelegatedUserContext user, Guid formRecordId, VerifyRecordChallengeCommand command, CancellationToken cancellationToken);

    Task<RecordChallengeState> RevokeRecordUnlocksAsync(DelegatedUserContext user, Guid formRecordId, RevokeRecordUnlocksCommand command, CancellationToken cancellationToken);

    // ---- Phase C15 outstanding (OD-AI-1, OD-AI-5) ----

    Task<FormRecordSecurityPolicyState> GetFormRecordSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken);

    Task<FormRecordSecurityPolicyState> UpdateFormRecordSecurityPolicyAsync(DelegatedUserContext user, Guid formDefinitionId, UpdateRecordSecurityPolicyCommand command, string idempotencyKey, CancellationToken cancellationToken);

    Task<OrganizationRecordSecurityPolicyState> GetOrganizationRecordSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken);

    Task<OrganizationRecordSecurityPolicyState> UpdateOrganizationRecordSecurityPolicyAsync(DelegatedUserContext user, UpdateRecordSecurityPolicyCommand command, string idempotencyKey, CancellationToken cancellationToken);

    Task<RecordChallengeRecoveryRequestState> RequestRecordChallengeRecoveryAsync(DelegatedUserContext user, Guid formRecordId, CreateRecordChallengeRecoveryCommand command, string idempotencyKey, CancellationToken cancellationToken);

    Task<RecordChallengeRecoveryRequestList> ListRecordChallengeRecoveryRequestsAsync(DelegatedUserContext user, Guid organizationId, string? status, CancellationToken cancellationToken);

    /// <param name="decision">approve, reject or withdraw.</param>
    Task<RecordChallengeRecoveryRequestState> DecideRecordChallengeRecoveryAsync(DelegatedUserContext user, Guid recoveryRequestId, string decision, DecideRecordChallengeRecoveryCommand command, string idempotencyKey, CancellationToken cancellationToken);
}

/// <summary>Phase C15 outstanding (OD-AI-1): a form's record security policy, the organization minimum and the effective values.</summary>
public sealed record FormRecordSecurityPolicyState(Guid OrganizationId, Guid FormDefinitionId, string FormChallengeRequirement, string FormDiscoveryMode, string OrganizationChallengeRequirement,
    string OrganizationDiscoveryMode, string EffectiveChallengeRequirement, string EffectiveDiscoveryMode, long FormPolicyRevision, bool CanManagePolicy);

public sealed record OrganizationRecordSecurityPolicyState(Guid OrganizationId, string ChallengeRequirement, string DiscoveryMode, long PolicyRevision, bool CanManagePolicy);

public sealed record UpdateRecordSecurityPolicyCommand(Guid OrganizationId, string ChallengeRequirement, string DiscoveryMode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ExpectedPolicyRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StepUpEvidence = null);

public sealed record CreateRecordChallengeRecoveryCommand(Guid OrganizationId, string RecoveryRequestReason);

public sealed record DecideRecordChallengeRecoveryCommand(Guid OrganizationId, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StepUpEvidence = null);

/// <summary>Phase C15 outstanding (OD-AI-5): a recovery request (identifiers, reason and times; never record content).</summary>
public sealed record RecordChallengeRecoveryRequestState(Guid RecordChallengeRecoveryRequestId, Guid OrganizationId, Guid FormRecordId, Guid RequestedByUserId, string RecoveryRequestReason,
    DateTimeOffset RecoveryRequestedOn, DateTimeOffset RecoveryRequestExpiresOn, string RecoveryStatusName, Guid? DecidedByUserId, DateTimeOffset? RecoveryDecidedOn,
    DateTimeOffset? RecoveryCompletionDeadline, DateTimeOffset? RecoveryCompletedOn, bool IsCallerRequester);

public sealed record RecordChallengeRecoveryRequestList(IReadOnlyList<RecordChallengeRecoveryRequestState> Items);

/// <summary>
/// Phase C15: the single business mapping of the Authority's content-check denial <c>RECORD_CHALLENGE_REQUIRED</c> to Problem 403
/// <c>RECORD_CHALLENGE_REQUIRED</c> (never the concealing 404: the caller may read the record once it is unlocked). Every other denial
/// keeps its existing mapping.
/// </summary>
public static class RecordChallengeDenial
{
    /// <summary>Whether the Authority denied only because the record is locked (Phase C15 outstanding: including a required challenge not set up).</summary>
    public static bool IsChallengeRequired(PermissionDecision decision) =>
        decision is { Allowed: false } && RecordChallengeErrorCodes.IsLockReason(decision.DenialReasonCode);

    public static bool IsChallengeRequired(AuthorityClientException exception) =>
        exception is not null && RecordChallengeErrorCodes.IsLockReason(exception.ErrorCode);

    public static BusinessException Exception() => new("RECORD_CHALLENGE_REQUIRED", 403, "this record is protected by an access challenge; unlock it to continue");

    /// <summary>The 403 of a lock reason: <c>RECORD_CHALLENGE_REQUIRED</c>, or (OD-AI-2) <c>RECORD_CHALLENGE_SETUP_REQUIRED</c>.</summary>
    public static BusinessException Exception(string? reasonCode) => reasonCode == RecordChallengeErrorCodes.SetupRequired
        ? new(RecordChallengeErrorCodes.SetupRequired, 403, "this record must be protected by a passphrase that its owner has not set up yet")
        : Exception();

    /// <summary>Throws the 403 when the Authority denied <paramref name="decision"/> only because the record is locked.</summary>
    public static void ThrowIfChallengeRequired(PermissionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (IsChallengeRequired(decision))
        {
            throw Exception(decision.DenialReasonCode);
        }
    }
}
