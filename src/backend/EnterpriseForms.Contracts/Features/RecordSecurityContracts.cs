namespace EnterpriseForms.Contracts.Features;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, PG-024): a record's access challenge as the caller may see it, decided by the Authorization Authority.
/// <c>CanManageChallenge</c> is true for the record's owner (or an active member of the owning team). <c>CallerUnlockExpiresOn</c> is the
/// caller's own current unlock in this session, if any; <c>CallerLockedOutUntil</c> is set while the caller's attempts are locked out.
/// <c>IsProtectedByAncestor</c> is true when the record has no passphrase of its own but a record it belongs to (a related-record parent
/// or a further ancestor) has one: the record's content is then locked until the caller unlocks it with that passphrase, which can be done
/// from this record. <c>CallerUnlockExpiresOn</c> is then the earliest expiry of the unlocks that currently open the content.
/// Phase C15 outstanding (review m-12): <c>CallerOwnUnlockExpiresOn</c> is the caller's unlock of this record's own passphrase in this session,
/// which is what changing or removing it requires.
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
    bool IsProtectedByAncestor,
    string EffectiveChallengeRequirement = "Optional",
    string EffectiveDiscoveryMode = "AuthorizedListing",
    bool IsSetupRequired = false,
    RecordChallengeRecoveryRequestSummary? RecoveryRequest = null,
    DateTimeOffset? CallerOwnUnlockExpiresOn = null);

/// <summary>
/// Phase C15 outstanding (OD-AI-5): the record's open or approved lost-passphrase recovery request, shown to callers who may manage the
/// challenge. Once approved, <c>RecoveryCompletionDeadline</c> is the end of the window in which the requester sets a new passphrase once
/// (configure with <c>Rotate</c> and <c>RecoveryRequestId</c>, without unlocking).
/// </summary>
public sealed record RecordChallengeRecoveryRequestSummary(
    Guid RecordChallengeRecoveryRequestId,
    string RecoveryStatusName,
    DateTimeOffset RecoveryRequestExpiresOn,
    DateTimeOffset? RecoveryCompletionDeadline,
    bool IsCallerRequester);

/// <summary>
/// Phase C15: enables, rotates or disables the record's passphrase challenge (owner only, step-up, Idempotency-Key).
/// <c>ChallengeAction</c> is <c>Enable</c>, <c>Rotate</c> or <c>Disable</c>; <c>ChallengeSecret</c> (12 to 256 characters) is required to
/// enable or rotate and must be absent to disable. <c>UnlockLifetimeMinutes</c> is 5, 15 or 30. <c>ExpectedChallengePolicyVersion</c>
/// guards against a concurrent change (409). <c>UseDevelopmentStepUp</c> presents the development-only synthetic step-up marker (G27).
/// Phase C15 outstanding: <c>Rotate</c> and <c>Disable</c> need the caller to have unlocked the record in this session
/// (<c>RECORD_CHALLENGE_UNLOCK_REQUIRED</c>), except a <c>Rotate</c> carrying the caller's approved <c>RecoveryRequestId</c>; <c>Disable</c> is
/// refused while the record's effective requirement is <c>Required</c> (<c>RECORD_CHALLENGE_MANDATORY</c>).
/// The secret is never stored, logged or returned.
/// </summary>
public sealed record ConfigureRecordChallengeRequest(
    string ChallengeAction,
    string? ChallengeSecret = null,
    int? UnlockLifetimeMinutes = null,
    long? ExpectedChallengePolicyVersion = null,
    bool? UseDevelopmentStepUp = null,
    Guid? RecoveryRequestId = null)
{
    public override string ToString() =>
        $"ConfigureRecordChallengeRequest {{ ChallengeAction = {ChallengeAction}, ChallengeSecret = {(ChallengeSecret is null ? "null" : "[redacted]")}, UnlockLifetimeMinutes = {UnlockLifetimeMinutes}, ExpectedChallengePolicyVersion = {ExpectedChallengePolicyVersion}, UseDevelopmentStepUp = {UseDevelopmentStepUp}, RecoveryRequestId = {RecoveryRequestId} }}";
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

// ---- Phase C15 outstanding (OD-AI-1..5): record security policies and lost-passphrase recovery ----

/// <summary>
/// A form's record security policy (<c>ChallengeRequirement</c> Optional or Required; <c>DiscoveryMode</c> AuthorizedListing or Concealed),
/// the organization minimum and the effective (strictest) values, as held by the Authorization Authority. <c>CanManagePolicy</c>: the
/// caller designs the form.
/// </summary>
public sealed record FormSecurityPolicyResponse(
    Guid OrganizationId,
    Guid FormDefinitionId,
    string FormChallengeRequirement,
    string FormDiscoveryMode,
    string OrganizationChallengeRequirement,
    string OrganizationDiscoveryMode,
    string EffectiveChallengeRequirement,
    string EffectiveDiscoveryMode,
    long FormPolicyRevision,
    bool CanManagePolicy);

/// <summary>Sets a form's or the organization's record security policy (step-up, Idempotency-Key; a stale revision is 409).</summary>
public sealed record UpdateRecordSecurityPolicyRequest(string ChallengeRequirement, string DiscoveryMode, long? ExpectedPolicyRevision = null, bool? UseDevelopmentStepUp = null);

/// <summary>The organization's record security minimum. Every member may read it; <c>CanManagePolicy</c>: organization owners.</summary>
public sealed record OrganizationRecordSecurityPolicyResponse(Guid OrganizationId, string ChallengeRequirement, string DiscoveryMode, long PolicyRevision, bool CanManagePolicy);

/// <summary>Requests a lost-passphrase recovery (record owner; reason 10 to 500 characters).</summary>
public sealed record CreateRecordChallengeRecoveryRequest(string RecoveryRequestReason);

/// <summary>Approves, rejects (approver; step-up) or withdraws (requester) a recovery request.</summary>
public sealed record DecideRecordChallengeRecoveryRequest(bool? UseDevelopmentStepUp = null);

/// <summary>
/// A passphrase recovery request for approvers (organization owners and security administrators): the record id, the requester, the
/// reason and the times — never the record's content, form name or title.
/// </summary>
public sealed record RecordChallengeRecoveryRequestItemResponse(
    Guid RecordChallengeRecoveryRequestId,
    Guid FormRecordId,
    string? RequestedByDisplayName,
    string RecoveryRequestReason,
    DateTimeOffset RecoveryRequestedOn,
    DateTimeOffset RecoveryRequestExpiresOn,
    string RecoveryStatusName,
    DateTimeOffset? RecoveryCompletionDeadline = null,
    bool IsCallerRequester = false);

public sealed record RecordChallengeRecoveryRequestListResponse(IReadOnlyList<RecordChallengeRecoveryRequestItemResponse> Items);

