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
    bool IsProtectedByAncestor = false);

/// <summary>Enable, Rotate or Disable the record's challenge (record owner or owning-team member, step-up, Idempotency-Key).</summary>
public sealed record ConfigureRecordChallengeRequest(
    Guid OrganizationId,
    string ChallengeAction,
    string? ChallengeSecret = null,
    int? UnlockLifetimeMinutes = null,
    long? ExpectedChallengePolicyVersion = null,
    string? StepUpEvidence = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", ChallengeAction = ").Append(ChallengeAction)
            .Append(", ChallengeSecret = [redacted], UnlockLifetimeMinutes = ").Append(UnlockLifetimeMinutes)
            .Append(", ExpectedChallengePolicyVersion = ").Append(ExpectedChallengePolicyVersion).Append(", StepUpEvidence = [redacted]");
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
public sealed record RevokeRecordUnlocksRequest(Guid OrganizationId, string? StepUpEvidence = null);
