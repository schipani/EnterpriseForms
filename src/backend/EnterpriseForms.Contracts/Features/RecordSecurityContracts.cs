namespace EnterpriseForms.Contracts.Features;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, PG-024): a record's access challenge as the caller may see it, decided by the Authorization Authority.
/// <c>CanManageChallenge</c> is true for the record's owner (or an active member of the owning team). <c>CallerUnlockExpiresOn</c> is the
/// caller's own current unlock in this session, if any; <c>CallerLockedOutUntil</c> is set while the caller's attempts are locked out.
/// <c>IsProtectedByAncestor</c> is true when the record has no passphrase of its own but a record it belongs to (a related-record parent
/// or a further ancestor) has one: the record's content is then locked until the caller unlocks it with that passphrase, which can be done
/// from this record. <c>CallerUnlockExpiresOn</c> is then the earliest expiry of the unlocks that currently open the content.
/// </summary>
public sealed record RecordSecurityResponse(
    Guid OrganizationId,
    Guid FormRecordId,
    bool IsChallengeEnabled,
    string? ChallengeTypeName,
    long ChallengePolicyVersion,
    int? UnlockLifetimeMinutes,
    bool CanManageChallenge,
    DateTimeOffset? CallerUnlockExpiresOn,
    DateTimeOffset? CallerLockedOutUntil,
    bool IsProtectedByAncestor);

/// <summary>
/// Phase C15: enables, rotates or disables the record's passphrase challenge (owner only, step-up, Idempotency-Key).
/// <c>ChallengeAction</c> is <c>Enable</c>, <c>Rotate</c> or <c>Disable</c>; <c>ChallengeSecret</c> (12 to 256 characters) is required to
/// enable or rotate and must be absent to disable. <c>UnlockLifetimeMinutes</c> is 5, 15 or 30. <c>ExpectedChallengePolicyVersion</c>
/// guards against a concurrent change (409). <c>UseDevelopmentStepUp</c> presents the development-only synthetic step-up marker (G27).
/// The secret is never stored, logged or returned.
/// </summary>
public sealed record ConfigureRecordChallengeRequest(
    string ChallengeAction,
    string? ChallengeSecret = null,
    int? UnlockLifetimeMinutes = null,
    long? ExpectedChallengePolicyVersion = null,
    bool? UseDevelopmentStepUp = null)
{
    public override string ToString() =>
        $"ConfigureRecordChallengeRequest {{ ChallengeAction = {ChallengeAction}, ChallengeSecret = {(ChallengeSecret is null ? "null" : "[redacted]")}, UnlockLifetimeMinutes = {UnlockLifetimeMinutes}, ExpectedChallengePolicyVersion = {ExpectedChallengePolicyVersion}, UseDevelopmentStepUp = {UseDevelopmentStepUp} }}";
}

/// <summary>Phase C15: an unlock attempt. A failure is always the generic <c>RECORD_CHALLENGE_FAILED</c>; the secret is never echoed.</summary>
public sealed record VerifyRecordChallengeRequest(string ChallengeSecret)
{
    public override string ToString() => "VerifyRecordChallengeRequest { ChallengeSecret = [redacted] }";
}

/// <summary>Phase C15: the unlock just granted to the caller in this session, and when it expires.</summary>
public sealed record RecordUnlockResponse(DateTimeOffset UnlockExpiresOn);

/// <summary>Phase C15: revokes every current unlock of the record (owner only, step-up).</summary>
public sealed record RevokeRecordUnlocksRequest(bool? UseDevelopmentStepUp = null);
