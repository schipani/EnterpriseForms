using System.Text;

namespace AuthorizationAuthority.Contracts.V1;

// Phase C15 (CLAUDE.md §4C.5): record access challenges (passphrase unlock). Private internal contract (/internal/v1), snake_case JSON.
// The session the unlock binds to is the one named by the X-Delegated-Session-Digest header, never a body value. A passphrase is
// accepted only in a request body; it is never returned, logged, journaled or echoed (the request records redact it in ToString).

/// <summary>The challenge actions of <see cref="ConfigureRecordChallengeRequest"/>.</summary>
public static class RecordChallengeActions
{
    public const string Enable = "Enable";
    public const string Rotate = "Rotate";
    public const string Disable = "Disable";
}

/// <summary>
/// The record's challenge state as the caller may see it (requires discover on the record; otherwise a concealment 404).
/// <c>IsProtectedByAncestor</c>: the record has no enabled challenge of its own, but a challenged record it belongs to (an ancestor through
/// the related-record parent links) locks its content; a verify on this record then evaluates that ancestor's passphrase. The ancestor's
/// identity is never disclosed. <c>CallerUnlockExpiresOn</c> is set only while the content is unlocked for the caller in this session at every
/// challenged level, as the earliest of those expiries.
/// </summary>
public sealed record RecordChallengeState(
    Guid OrganizationId,
    Guid FormRecordId,
    bool IsChallengeEnabled,
    string ChallengeTypeName,
    long ChallengePolicyVersion,
    int UnlockLifetimeMinutes,
    bool CanManageChallenge,
    DateTimeOffset? CallerUnlockExpiresOn,
    DateTimeOffset? CallerLockedOutUntil,
    bool IsProtectedByAncestor = false,
    string EffectiveChallengeRequirement = "Optional",
    string EffectiveDiscoveryMode = "AuthorizedListing",
    bool IsSetupRequired = false,
    RecordChallengeRecoverySummary? RecoveryRequest = null,
    DateTimeOffset? CallerOwnUnlockExpiresOn = null);

/// <summary>
/// Phase C15 outstanding (OD-AI-5): the record's open or approved lost-passphrase recovery request as the caller may see it (shown to callers
/// who may manage the challenge only). <c>RecoveryCompletionDeadline</c> is set once approved: the requester may then Rotate once with
/// <c>recovery_request_id</c> before it.
/// </summary>
public sealed record RecordChallengeRecoverySummary(
    Guid RecordChallengeRecoveryRequestId,
    string RecoveryStatusName,
    DateTimeOffset RecoveryRequestExpiresOn,
    DateTimeOffset? RecoveryCompletionDeadline,
    bool IsCallerRequester);

/// <summary>Enable, Rotate or Disable the record's challenge (record owner or owning-team member, step-up, Idempotency-Key).</summary>
public sealed record ConfigureRecordChallengeRequest(
    Guid OrganizationId,
    string ChallengeAction,
    string? ChallengeSecret = null,
    int? UnlockLifetimeMinutes = null,
    long? ExpectedChallengePolicyVersion = null,
    string? StepUpEvidence = null,
    Guid? RecoveryRequestId = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", ChallengeAction = ").Append(ChallengeAction)
            .Append(", ChallengeSecret = [redacted], UnlockLifetimeMinutes = ").Append(UnlockLifetimeMinutes)
            .Append(", ExpectedChallengePolicyVersion = ").Append(ExpectedChallengePolicyVersion).Append(", StepUpEvidence = [redacted]")
            .Append(", RecoveryRequestId = ").Append(RecoveryRequestId);
        return true;
    }
}

/// <summary>Verify the passphrase and obtain a session-bound unlock (requires the caller's own access to the record first).</summary>
public sealed record VerifyRecordChallengeRequest(Guid OrganizationId, string? ChallengeSecret)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", ChallengeSecret = [redacted]");
        return true;
    }
}

public sealed record RecordUnlockResult(DateTimeOffset UnlockExpiresOn);

/// <summary>Revoke every live unlock of the record (record owner or owning-team member, step-up).</summary>
public sealed record RevokeRecordUnlocksRequest(Guid OrganizationId, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

// ---- Phase C15 outstanding (OD-AI-1..5): record security policies and lost-passphrase recovery ----

/// <summary>The challenge requirements and discovery modes of record security policies.</summary>
public static class RecordSecurityPolicyValues
{
    public const string Optional = "Optional";
    public const string Required = "Required";
    public const string AuthorizedListing = "AuthorizedListing";
    public const string Concealed = "Concealed";
}

/// <summary>
/// A form's record security policy, the organization minimum and the effective (strictest) result. Requires <c>design</c> or
/// <c>create_record</c> on the form or organization management; otherwise 404. <c>CanManagePolicy</c>: <c>design</c> on the form.
/// </summary>
public sealed record FormRecordSecurityPolicyState(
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

/// <summary>The organization's record security minimum. Any member may read it; <c>CanManagePolicy</c>: organization owners.</summary>
public sealed record OrganizationRecordSecurityPolicyState(Guid OrganizationId, string ChallengeRequirement, string DiscoveryMode, long PolicyRevision, bool CanManagePolicy);

/// <summary>Sets a form's or the organization's record security policy (step-up, Idempotency-Key; <c>expected_policy_revision</c> guards against lost updates).</summary>
public sealed record UpdateRecordSecurityPolicyRequest(Guid OrganizationId, string ChallengeRequirement, string DiscoveryMode, long? ExpectedPolicyRevision = null, string? StepUpEvidence = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", ChallengeRequirement = ").Append(ChallengeRequirement).Append(", DiscoveryMode = ").Append(DiscoveryMode)
            .Append(", ExpectedPolicyRevision = ").Append(ExpectedPolicyRevision).Append(", StepUpEvidence = [redacted]");
        return true;
    }
}

/// <summary>Requests a lost-passphrase recovery of the record (holder of <c>transfer_ownership</c>; reason 10..500 characters).</summary>
public sealed record CreateRecordChallengeRecoveryRequest(Guid OrganizationId, string? RecoveryRequestReason);

/// <summary>Approves, rejects (approver, step-up) or withdraws (requester) a recovery request.</summary>
public sealed record DecideRecordChallengeRecoveryRequest(Guid OrganizationId, string? StepUpEvidence = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", StepUpEvidence = [redacted]");
        return true;
    }
}

/// <summary>
/// A recovery request as its requester or an approver sees it: identifiers, reason and times only — never record content, form name or
/// title. <c>RecoveryStatusName</c> is computed (an undecided request past its expiry, or an approval past its completion deadline, is
/// <c>Expired</c>).
/// </summary>
public sealed record RecordChallengeRecoveryRequestState(
    Guid RecordChallengeRecoveryRequestId,
    Guid OrganizationId,
    Guid FormRecordId,
    Guid RequestedByUserId,
    string RecoveryRequestReason,
    DateTimeOffset RecoveryRequestedOn,
    DateTimeOffset RecoveryRequestExpiresOn,
    string RecoveryStatusName,
    Guid? DecidedByUserId,
    DateTimeOffset? RecoveryDecidedOn,
    DateTimeOffset? RecoveryCompletionDeadline,
    DateTimeOffset? RecoveryCompletedOn,
    bool IsCallerRequester);

/// <summary>The organization's recovery requests for approvers (organization owners and security administrators).</summary>
public sealed record RecordChallengeRecoveryRequestList(IReadOnlyList<RecordChallengeRecoveryRequestState> Items);
