namespace AuthorizationAuthority.Domain.Features.RecordChallenges;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, SEC-03/SEC-16): the Authority-held passphrase challenge of one record. Only the Argon2id output and its
/// random salt are stored, never the passphrase. The state lives here, never in BusinessDb, so a business database writer cannot disable a
/// challenge or forge an unlock. It is evidence, not a security command: changing it never advances the organization authorization revision.
/// </summary>
public sealed class RecordAccessChallenge
{
    public Guid RecordAccessChallengeId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public string ChallengeTypeName { get; set; } = RecordChallengeTypes.Passphrase;

    /// <summary>The 32-byte Argon2id output while enabled; empty after Disable (the old hash is not retained).</summary>
    public byte[] ChallengeSecretHash { get; set; } = [];

    /// <summary>The 16-byte random salt while enabled; empty after Disable.</summary>
    public byte[] ChallengeHashSalt { get; set; } = [];

    /// <summary>The Argon2id parameter set the hash was produced with (verification always uses the recorded version).</summary>
    public int ChallengeHashParametersVersion { get; set; }

    /// <summary>Incremented by every Enable, Rotate and Disable; an unlock is valid only for the version it was issued at.</summary>
    public long ChallengePolicyVersion { get; set; }

    public bool IsChallengeEnabled { get; set; }

    public int UnlockLifetimeMinutes { get; set; }

    public DateTimeOffset ChallengeCreatedOn { get; set; }

    public Guid ChallengeCreatedByUserId { get; set; }

    public DateTimeOffset ChallengeModifiedOn { get; set; }

    public Guid ChallengeModifiedByUserId { get; set; }

    /// <summary>Set by Disable, cleared by a later Enable.</summary>
    public DateTimeOffset? ChallengeRevokedOn { get; set; }

    /// <summary>The Idempotency-Key of the last configure command (deterministic replay of that command only).</summary>
    public string? LastConfigureIdempotencyKey { get; set; }

    /// <summary>SHA-256 over the last configure command's canonical request WITHOUT the passphrase (a replay re-verifies the passphrase instead).</summary>
    public byte[]? LastConfigureRequestDigest { get; set; }
}

/// <summary>
/// Phase C15: a short-lived unlock of one record for one user in one Authority session. Valid only while unrevoked, unexpired, at the
/// challenge policy version and the organization authorization revision it was issued at, and while the session is live.
/// </summary>
public sealed class RecordAccessUnlock
{
    public Guid RecordAccessUnlockId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public Guid AuthorityUserId { get; set; }

    public Guid AuthenticatedSessionId { get; set; }

    public long ChallengePolicyVersion { get; set; }

    /// <summary>The organization authorization revision at issue: any share, ownership, team or role change invalidates the unlock.</summary>
    public long UnlockAuthorizationRevision { get; set; }

    public DateTimeOffset UnlockIssuedOn { get; set; }

    public DateTimeOffset UnlockExpiresOn { get; set; }

    public DateTimeOffset? UnlockRevokedOn { get; set; }

    public string? UnlockRevocationReason { get; set; }
}

/// <summary>
/// Phase C15: durable failed-attempt counters of a record challenge, per user and record (<see cref="RecordChallengeAttemptScopes.UserRecord"/>)
/// and per record (<see cref="RecordChallengeAttemptScopes.Record"/>, <see cref="AuthorityUserId"/> null). An attempt is counted before the
/// passphrase is evaluated, so concurrent guesses cannot exceed the limit; a success returns the count.
/// </summary>
public sealed class RecordChallengeAttempt
{
    public Guid RecordChallengeAttemptId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public string AttemptScopeName { get; set; } = RecordChallengeAttemptScopes.UserRecord;

    public Guid? AuthorityUserId { get; set; }

    public int FailedAttemptCount { get; set; }

    public DateTimeOffset AttemptWindowStartedOn { get; set; }

    public DateTimeOffset? LockedOutUntil { get; set; }

    public DateTimeOffset LastAttemptOn { get; set; }
}

public static class RecordChallengeTypes
{
    public const string Passphrase = "Passphrase";
}

public static class RecordChallengeAttemptScopes
{
    public const string UserRecord = "UserRecord";
    public const string Record = "Record";
}

/// <summary>Why an unlock stopped being valid before its expiry.</summary>
public static class RecordUnlockRevocationReasons
{
    public const string ChallengeEnabled = "CHALLENGE_ENABLED";
    public const string ChallengeRotated = "CHALLENGE_ROTATED";
    public const string ChallengeDisabled = "CHALLENGE_DISABLED";
    public const string UnlocksRevoked = "UNLOCKS_REVOKED";

    /// <summary>Phase C15 outstanding (OD-AI-5): an approved lost-passphrase recovery set a new passphrase.</summary>
    public const string RecoveryCompleted = "RECOVERY_COMPLETED";
}
