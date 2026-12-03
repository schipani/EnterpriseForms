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
    bool IsProtectedByAncestor = false);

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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StepUpEvidence = null)
{
    public override string ToString() =>
        $"ConfigureRecordChallengeCommand {{ OrganizationId = {OrganizationId}, ChallengeAction = {ChallengeAction}, ChallengeSecret = {(ChallengeSecret is null ? "null" : "[redacted]")}, UnlockLifetimeMinutes = {UnlockLifetimeMinutes}, ExpectedChallengePolicyVersion = {ExpectedChallengePolicyVersion} }}";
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
}

/// <summary>
/// Phase C15: the single business mapping of the Authority's content-check denial <c>RECORD_CHALLENGE_REQUIRED</c> to Problem 403
/// <c>RECORD_CHALLENGE_REQUIRED</c> (never the concealing 404: the caller may read the record once it is unlocked). Every other denial
/// keeps its existing mapping.
/// </summary>
public static class RecordChallengeDenial
{
    public static bool IsChallengeRequired(PermissionDecision decision) =>
        decision is { Allowed: false } && string.Equals(decision.DenialReasonCode, RecordChallengeErrorCodes.Required, StringComparison.Ordinal);

    public static bool IsChallengeRequired(AuthorityClientException exception) =>
        exception is not null && string.Equals(exception.ErrorCode, RecordChallengeErrorCodes.Required, StringComparison.Ordinal);

    public static BusinessException Exception() => new("RECORD_CHALLENGE_REQUIRED", 403, "this record is protected by an access challenge; unlock it to continue");

    /// <summary>Throws the 403 when the Authority denied <paramref name="decision"/> only because the record is locked.</summary>
    public static void ThrowIfChallengeRequired(PermissionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (IsChallengeRequired(decision))
        {
            throw Exception();
        }
    }
}
