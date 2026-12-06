using System.Text;

namespace AuthorizationAuthority.Contracts.V1;

// BL-DOCSEC-01 DS-2a (C-254): Protected documents — PIN verification, document unlocks, owner PIN commands and the K_pin provisioning
// ceremony. Design: docs/architecture/BL_DOCSEC_01_DOCUMENT_SECURITY_LEVELS_PROPOSAL.md §5.1–§5.10, §10.4, §11.2 rule 5.
// Private internal contract (/internal/v1), snake_case JSON. A PIN is accepted only in a request body; it is never returned, logged,
// journalled or echoed (every request record carrying a PIN redacts it in ToString). The session an unlock binds to is the one named by
// the X-Delegated-Session-Digest header, never a body value. Remaining attempts are never disclosed.

/// <summary>Stable refusal codes of the PIN machinery (the business maps them to localized text).</summary>
public static class DocumentPinErrorCodes
{
    /// <summary>403: the PIN did not verify (one generic code; nothing about the remaining budget).</summary>
    public const string PinFailed = "DOCUMENT_PIN_FAILED";

    /// <summary>429 with Retry-After: the caller is temporarily locked out (repeated failures will block access to the document).</summary>
    public const string PinLocked = "DOCUMENT_PIN_LOCKED";

    /// <summary>403: the caller is blocked for this document until a record owner re-admits them.</summary>
    public const string PinUserBlocked = "DOCUMENT_PIN_USER_BLOCKED";

    /// <summary>409: the document's protection is in <c>PinResetRequired</c>; an owner must set a new PIN.</summary>
    public const string PinResetRequired = "DOCUMENT_PIN_RESET_REQUIRED";

    /// <summary>503: the organization's PIN-protection key (K_pin) is unavailable; nothing falls back and nothing is released.</summary>
    public const string PinServiceUnavailable = "DOCUMENT_PIN_SERVICE_UNAVAILABLE";

    /// <summary>503: the Argon2id hashing capacity (or the organization's share of it) is exhausted; the reserved attempt is released.</summary>
    public const string PinServiceBusy = "DOCUMENT_PIN_SERVICE_BUSY";

    /// <summary>409 at Commit: the document's PIN credential revision or protection state changed after the replacement intent was registered.</summary>
    public const string PinChanged = "DOCUMENT_PIN_CHANGED";

    /// <summary>429: the PIN-creation quota (20 per user per hour, 200 per organization per hour) is exhausted.</summary>
    public const string PinCreationLimit = "DOCUMENT_PIN_CREATION_LIMIT";

    /// <summary>400: the request for a Protected level carries no PIN, or a PIN where none is accepted.</summary>
    public const string PinMissing = "DOCUMENT_PIN_MISSING";

    /// <summary>409: the document is not Protected (verify, change, unprotect or re-admit on a Secured document).</summary>
    public const string NotProtected = "DOCUMENT_NOT_PROTECTED";

    /// <summary>409: ProtectDocument on a document that is already Protected (use ChangeDocumentPin).</summary>
    public const string AlreadyProtected = "DOCUMENT_ALREADY_PROTECTED";

    /// <summary>409: ProtectDocument or UnprotectDocument on a Sealed document (never permitted).</summary>
    public const string SealedImmutable = "DOCUMENT_SECURITY_SEALED_IMMUTABLE";

    /// <summary>412: the expected registration revision (If-Match) is stale; nothing changed.</summary>
    public const string RegistrationRevisionStale = "DOCUMENT_REGISTRATION_REVISION_STALE";

    /// <summary>400: the unlock lifetime is not one of 5, 15 or 30 minutes.</summary>
    public const string UnlockLifetimeInvalid = "DOCUMENT_UNLOCK_LIFETIME_INVALID";

    /// <summary>409: re-admission names a user who is not blocked for this document.</summary>
    public const string UserNotBlocked = "DOCUMENT_PIN_USER_NOT_BLOCKED";
}

/// <summary>PIN rule refusals (400), each with its own explanatory message in the business catalogue (§5.4 "Format").</summary>
public static class DocumentPinRuleCodes
{
    /// <summary>Not 6 to 12 ASCII digits.</summary>
    public const string Format = "DOCUMENT_PIN_FORMAT_INVALID";

    /// <summary>All digits the same (000000).</summary>
    public const string AllSameDigits = "DOCUMENT_PIN_ALL_SAME_DIGITS";

    /// <summary>An ascending or descending run, including runs that wrap (123456, 987654, 890123).</summary>
    public const string SequentialRun = "DOCUMENT_PIN_SEQUENTIAL";

    /// <summary>A repeated short pattern (121212, 123123).</summary>
    public const string RepeatedPattern = "DOCUMENT_PIN_REPEATED_PATTERN";

    /// <summary>Date-shaped (6 digits: DDMMYY, MMDDYY, YYMMDD; 8 digits: DDMMYYYY, MMDDYYYY, YYYYMMDD with years 1900–2099).</summary>
    public const string DateShaped = "DOCUMENT_PIN_DATE_SHAPED";

    /// <summary>On the built-in blocklist of the most frequent 6- and 8-digit PINs.</summary>
    public const string Common = "DOCUMENT_PIN_TOO_COMMON";

    public static readonly IReadOnlyList<string> All = [Format, AllSameDigits, SequentialRun, RepeatedPattern, DateShaped, Common];
}

/// <summary>The protection states of a Protected registration (§5.1).</summary>
public static class DocumentPinProtectionStates
{
    public const string Active = "Active";
    public const string PinResetRequired = "PinResetRequired";

    /// <summary>The protection was removed (UnprotectDocument); the lineage and the tombstone credential revision are kept.</summary>
    public const string Removed = "Removed";
}

/// <summary>Why a document unlock was revoked (recorded on the unlock row).</summary>
public static class DocumentUnlockRevocationReasons
{
    public const string PinChanged = "PinChanged";
    public const string ProtectionRemoved = "ProtectionRemoved";
    public const string ProtectionEstablished = "ProtectionEstablished";
    public const string UserReadmitted = "UserReadmitted";
    public const string DocumentPurged = "DocumentPurged";
    public const string RecoveryRunbook = "RecoveryRunbook";
}

/// <summary>The unlock lifetimes in minutes (the C15 set; default 15).</summary>
public static class DocumentUnlockLifetimes
{
    public const int DefaultMinutes = 15;

    public static readonly IReadOnlyList<int> AllowedMinutes = [5, 15, 30];
}

/// <summary>
/// Verify the document's PIN and obtain a session-bound document unlock (§5.4, §5.10). The caller must hold Download or Replace on the
/// document; otherwise 404 and the PIN is never evaluated. The record challenge gate applies first. The unlock grants only what the caller's
/// permission already allows.
/// </summary>
public sealed record VerifyDocumentPinRequest(Guid OrganizationId, Guid FormRecordId, Guid FileAttachmentId, string? DocumentPin, int? UnlockLifetimeMinutes = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", FormRecordId = ").Append(FormRecordId)
            .Append(", FileAttachmentId = ").Append(FileAttachmentId).Append(", DocumentPin = [redacted], UnlockLifetimeMinutes = ").Append(UnlockLifetimeMinutes);
        return true;
    }
}

/// <summary>The issued unlock: its identity (for audit correlation only; never accepted as evidence) and expiry.</summary>
public sealed record DocumentUnlockResult(Guid DocumentAccessUnlockId, DateTimeOffset UnlockExpiresOn, long AuthorizationRevision);

/// <summary>
/// A document's protection as the caller may see it (Download or Replace on the document; otherwise 404). <c>CallerUnlockExpiresOn</c> is set
/// only while a valid unlock exists for the caller in this session; <c>CallerLockedOutUntil</c> only during a lockout. Counts are never shown.
/// </summary>
public sealed record DocumentPinState(
    Guid OrganizationId,
    Guid FormRecordId,
    Guid FileAttachmentId,
    string DocumentSecurityLevel,
    string? PinProtectionState,
    long RegistrationRevision,
    bool CanManagePin,
    DateTimeOffset? CallerUnlockExpiresOn,
    DateTimeOffset? CallerLockedOutUntil,
    bool CallerBlocked,
    long AuthorizationRevision);

/// <summary>
/// <c>ProtectDocument</c> (Secured → Protected) and <c>ChangeDocumentPin</c> (also leaves <c>PinResetRequired</c>) payloads: current record
/// owner, step-up, the caller's own record unlock if the record is challenged, If-Match on the registration revision (0 = no registration yet).
/// </summary>
public sealed record DocumentPinCommandPayload(Guid FileAttachmentId, string? DocumentPin, long ExpectedRegistrationRevision, string? StepUpEvidence = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("FileAttachmentId = ").Append(FileAttachmentId).Append(", DocumentPin = [redacted], ExpectedRegistrationRevision = ")
            .Append(ExpectedRegistrationRevision).Append(", StepUpEvidence = [redacted]");
        return true;
    }
}

/// <summary><c>UnprotectDocument</c> payload (Protected → Secured; refused where the effective minimum is Protected or higher, and for Sealed).</summary>
public sealed record UnprotectDocumentPayload(Guid FileAttachmentId, long ExpectedRegistrationRevision, string? StepUpEvidence = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("FileAttachmentId = ").Append(FileAttachmentId).Append(", ExpectedRegistrationRevision = ").Append(ExpectedRegistrationRevision)
            .Append(", StepUpEvidence = [redacted]");
        return true;
    }
}

/// <summary><c>ReadmitDocumentPinUser</c> payload: lifts one user's block for the document and resets that user's counters (§5.4).</summary>
public sealed record ReadmitDocumentPinUserPayload(Guid FileAttachmentId, Guid ReadmittedAuthorityUserId, long ExpectedRegistrationRevision, string? StepUpEvidence = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("FileAttachmentId = ").Append(FileAttachmentId).Append(", ReadmittedAuthorityUserId = ").Append(ReadmittedAuthorityUserId)
            .Append(", ExpectedRegistrationRevision = ").Append(ExpectedRegistrationRevision).Append(", StepUpEvidence = [redacted]");
        return true;
    }
}

/// <summary>Operator-plane K_pin provisioning ceremony for an existing organization (§5.9.1): idempotent; provision, inspect, probe, journal.</summary>
public sealed record ProvisionDocumentPinKeyRequest(string ChangeReason);

/// <summary>The proven K_pin catalogue entry. <c>AlreadyProvisioned</c>: the ceremony found the key proven and changed nothing.</summary>
public sealed record DocumentPinKeyProvisioningResult(
    Guid OrganizationId,
    string KeyPurposeName,
    string ProviderName,
    string ProviderKeyName,
    int CurrentSigningKeyVersion,
    string? ProviderKeyVersionReference,
    DateTimeOffset KeyProvenOn,
    bool AlreadyProvisioned);

/// <summary>Operator-plane runbook revocation of every live document unlock of an organization (recovery cutover until G14's epoch, §5.10).</summary>
public sealed record RevokeDocumentUnlocksRequest(string ChangeReason);

/// <summary>The number of unlocks the runbook step revoked.</summary>
public sealed record RevokeDocumentUnlocksResult(Guid OrganizationId, int RevokedUnlockCount, DateTimeOffset RevokedOn);
