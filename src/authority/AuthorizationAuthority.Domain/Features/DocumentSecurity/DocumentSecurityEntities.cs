namespace AuthorizationAuthority.Domain.Features.DocumentSecurity;

// BL-DOCSEC-01 DS-1 (C-253): Authority-held document security state (AuthorityDb only; design §4.3, §5.1, §9.4, §11). Nothing here is
// read from or written to BusinessDb; the business holds hints only.

/// <summary>
/// The organization's document security policy (§9.4) and its cut-over state (§4.3), in one small table (one row per organization; an
/// absent row is the default: permitted Secured and Protected, minimum Secured, revision 0, Phase 1). The policy columns change only
/// through the journalled <c>UpdateDocumentSecurityPolicy</c> security command; the enforcement columns only through the operator-plane
/// activation, once, never back.
/// </summary>
public sealed class OrganizationDocumentSecurityPolicy
{
    public Guid OrganizationDocumentSecurityPolicyId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary>Canonical comma-separated ascending list (for example <c>Secured,Protected</c>).</summary>
    public string PermittedDocumentSecurityLevels { get; set; } = "Secured,Protected";

    public string MinimumDocumentSecurityLevel { get; set; } = "Secured";

    /// <summary>Incremented by every accepted policy command (If-Match of the management API); 0 = the default policy.</summary>
    public long DocumentSecurityPolicyRevision { get; set; }

    public string EnforcementPhaseName { get; set; } = DocumentSecurityEnforcementPhaseNames.IntentsRecorded;

    /// <summary>The content-integrity revision at activation (Phase 2); null in Phase 1.</summary>
    public long? EnforcementCutOverContentRevision { get; set; }

    public DateTimeOffset? EnforcementActivatedOn { get; set; }

    /// <summary>The operator (workload name of the operator plane) that activated Phase 2.</summary>
    public string? EnforcementActivatedByOperatorName { get; set; }

    /// <summary>The security command that last changed the policy columns (null while only the enforcement columns were written).</summary>
    public Guid? UpdatedBySecurityCommandId { get; set; }

    public DateTimeOffset PolicyUpdatedOn { get; set; }
}

public static class DocumentSecurityEnforcementPhaseNames
{
    public const string IntentsRecorded = "IntentsRecorded";
    public const string Enforced = "Enforced";
}

/// <summary>
/// An Authority-held intent for one attachment version being created (§5.1, §11.1): the allocated attachment id, the intended level, the
/// creating user, the declared size and the bound content digest. The client-held token is never stored; only its SHA-256.
/// </summary>
public sealed class DocumentAttachmentIntent
{
    public Guid DocumentAttachmentIntentId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    /// <summary>The record's form (Authority registry), whose latest registered publication governs the field.</summary>
    public Guid FormDefinitionId { get; set; }

    public Guid FieldDefinitionId { get; set; }

    /// <summary>Allocated by the Authority (UUID v7) for a new attachment; the existing id for a replacement or a same-attachment restore.</summary>
    public Guid FileAttachmentId { get; set; }

    public string IntentKindName { get; set; } = string.Empty;

    /// <summary>The business upload session (or job) the intent was registered for; a correlation hint only.</summary>
    public string UploadSessionReference { get; set; } = string.Empty;

    public string IntendedDocumentSecurityLevel { get; set; } = "Secured";

    /// <summary>The Authority user that registered the intent; Commit requires the same committing actor.</summary>
    public Guid IntentCreatorUserId { get; set; }

    public long DeclaredContentSizeBytes { get; set; }

    /// <summary>SHA-256 of the 256-bit client token (interactive intents); null for restore and import intents, which are bound at registration.</summary>
    public byte[]? IntentTokenDigest { get; set; }

    /// <summary>SHA-256 of the uploaded plaintext (interactive), of the restore source (restore) or from the verified import manifest (import).</summary>
    public byte[]? BoundContentSha256 { get; set; }

    /// <summary>The accepted version number a replacement or same-attachment restore was bound to; null for a new attachment.</summary>
    public int? ReplacedAttachmentVersionNumber { get; set; }

    public Guid? RestoreSourceFileAttachmentId { get; set; }

    public int? RestoreSourceAttachmentVersionNumber { get; set; }

    public Guid? ImportAuthorizationId { get; set; }

    /// <summary>The verified import manifest digest (32 bytes) presented with the import authorization.</summary>
    public byte[]? ImportManifestDigest { get; set; }

    /// <summary>
    /// The approved import manifest's document ordinal an Import intent is bound to (C-253 N-2): a first version claims the document's version 1
    /// entry once per import, record and field; every later version of the same attachment names the same document. Null for every other kind.
    /// </summary>
    public int? ImportAttachmentOrdinal { get; set; }

    /// <summary>
    /// What bound a later imported version (C-253 AI review, item 2): <see cref="DocumentImportBindingBasisNames.ProducerChain"/> (a consumed Import
    /// intent of the same authorization and document produced the accepted version) or <see cref="DocumentImportBindingBasisNames.Phase1Fallback"/>
    /// (the Phase 1 fallback, bound to the presented current row). Null for a first imported version, for every other kind and for an intent
    /// registered before the column existed; Commit refuses every later imported version that is not chain-bound once enforcement is active.
    /// </summary>
    public string? ImportBindingBasisName { get; set; }

    public string IntentStateName { get; set; } = DocumentIntentStateNames.Open;

    /// <summary>The organization authorization revision when the intent was registered (journal ordering, §5.8).</summary>
    public long IntentAuthorizationRevision { get; set; }

    public DateTimeOffset IntentCreatedOn { get; set; }

    /// <summary>The upload session lifetime end; the Authority backstop abandons an Open intent 48 h after it.</summary>
    public DateTimeOffset IntentExpiresOn { get; set; }

    public DateTimeOffset? IntentClosedOn { get; set; }

    /// <summary>Why the intent was abandoned (business abandonment code or the Authority backstop); null while Open or when Consumed.</summary>
    public string? IntentClosureReasonCode { get; set; }

    /// <summary>The content operation whose Commit consumed the intent.</summary>
    public Guid? ConsumedByContentChangeOperationId { get; set; }

    // ---- BL-DOCSEC-01 DS-2a (§5.1, §5.2, §5.3, §10.4): the pending verifier of a Protected intent, and the bound credential revision ----

    /// <summary>The protection lineage the pending verifier is bound to (a new lineage for a new document; the source's for a restore copy).</summary>
    public Guid? PendingPinProtectionLineageId { get; set; }

    /// <summary>The pending protected verifier (32 bytes, HMAC under K_pin); purged when the intent is abandoned or consumed.</summary>
    public byte[]? PendingPinSecretVerifier { get; set; }

    public byte[]? PendingPinHashSalt { get; set; }

    public int? PendingPinHashParametersVersion { get; set; }

    public int? PendingPinProtectionKeyVersion { get; set; }

    /// <summary>The provider's own reference of that key version (opaque; null for providers whose versions are the ordinal).</summary>
    public string? PendingPinProtectionKeyVersionReference { get; set; }

    /// <summary>A restore copy only: the credential revision the new registration starts at (the source's plus one; never reused).</summary>
    public long? PendingPinCredentialRevision { get; set; }

    /// <summary>
    /// A replacement or same-attachment restore of a Protected document: the document's credential revision when the intent was registered
    /// (rule 5 refuses Commit when it changed). Null for an intent registered while the document was not Protected.
    /// </summary>
    public long? BoundPinCredentialRevision { get; set; }
}

public static class DocumentIntentStateNames
{
    public const string Open = "Open";
    public const string Consumed = "Consumed";
    public const string Abandoned = "Abandoned";
}

/// <summary>The binding basis of a later imported version (<see cref="DocumentAttachmentIntent.ImportBindingBasisName"/>).</summary>
public static class DocumentImportBindingBasisNames
{
    /// <summary>The accepted version was produced by a consumed Import intent of the same authorization and manifest document.</summary>
    public const string ProducerChain = "ProducerChain";

    /// <summary>Phase 1 only: no intent names the attachment, so the presented current row bound the version (§4.3 "no upload stops").</summary>
    public const string Phase1Fallback = "Phase1Fallback";
}

/// <summary>
/// One row per attachment committed with an intent or after the organization's cut-over (§4.3, §5.1): its level and registration revision.
/// DS-1 creates Secured registrations only; the PIN and Sealed columns arrive with DS-2a and the Sealed track.
/// </summary>
public sealed class DocumentSecurityRegistration
{
    public Guid DocumentSecurityRegistrationId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public Guid FileAttachmentId { get; set; }

    public string DocumentSecurityLevel { get; set; } = "Secured";

    /// <summary>Starts at 1; advanced only by owner level and PIN commands (DS-2a) and the purge scrub.</summary>
    public long RegistrationRevision { get; set; } = 1;

    /// <summary>The content operation whose Commit created the registration; null when an owner command created it (DS-2a).</summary>
    public Guid? RegisteredByContentChangeOperationId { get; set; }

    /// <summary>DS-2a: the owner command that created the registration (ProtectDocument on an unregistered pre-cut-over document); null otherwise.</summary>
    public Guid? RegisteredBySecurityCommandId { get; set; }

    /// <summary>The record's committed content revision that first accepted the attachment under this registration (0 when an owner command created it).</summary>
    public long RegisteredOnContentRevision { get; set; }

    public DateTimeOffset RegistrationCreatedOn { get; set; }

    // ---- BL-DOCSEC-01 DS-2a (§5.1, §5.4): PIN protection ----

    /// <summary>Set when the document is first protected and kept across UnprotectDocument, re-protection and a restore copy (counters follow it).</summary>
    public Guid? PinProtectionLineageId { get; set; }

    /// <summary>HMAC-SHA-256(K_pin[v], label ‖ organization ‖ lineage ‖ Argon2id(pin)); 32 bytes; null when not Protected.</summary>
    public byte[]? PinSecretVerifier { get; set; }

    public byte[]? PinHashSalt { get; set; }

    public int? PinHashParametersVersion { get; set; }

    /// <summary>The Authority's ordinal of the K_pin version the verifier was computed under.</summary>
    public int? PinProtectionKeyVersion { get; set; }

    /// <summary>The provider's own reference of that version (opaque; null for providers whose versions are the ordinal).</summary>
    public string? PinProtectionKeyVersionReference { get; set; }

    /// <summary>Monotonic and never reused: incremented by every PIN change, removal, re-protection and reset requirement; 0 before any protection.</summary>
    public long PinCredentialRevision { get; set; }

    /// <summary><c>Active</c>, <c>PinResetRequired</c> or <c>Removed</c> (the tombstone keeps the lineage and revision); null when never protected.</summary>
    public string? PinProtectionStateName { get; set; }

    public DateTimeOffset? RegistrationModifiedOn { get; set; }

    /// <summary>
    /// DS-2a AI review M-2: the journal entry that authorized the last protection change (level, state, salt, lineage or registration
    /// revision): the owner command's <c>SecurityCommandCommitted</c> entry or the purge scrub's <c>DocumentPinProtectionPurged</c> entry. The
    /// database refuses, at commit, a protection change whose referenced entry does not name exactly this change.
    /// </summary>
    public Guid? ProtectionChangeSecurityJournalEntryId { get; set; }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.1, §5.10): session-bound evidence that a user verified a Protected document's PIN. Valid only while every bound
/// revision is current and the record's challenge policy version is unchanged (C-254), the session is live and the expiry has not passed.
/// Never journalled (a recovery cutover discards unlocks); revocation is an update, never a delete.
/// </summary>
public sealed class DocumentAccessUnlock
{
    public Guid DocumentAccessUnlockId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public Guid FileAttachmentId { get; set; }

    public Guid AuthorityUserId { get; set; }

    public Guid AuthenticatedSessionId { get; set; }

    public long UnlockAuthorizationRevision { get; set; }

    public long UnlockPinCredentialRevision { get; set; }

    public long UnlockRegistrationRevision { get; set; }

    /// <summary>C-254: the record's own challenge policy version when the unlock was issued (0 when the record has no challenge row).</summary>
    public long UnlockRecordChallengePolicyVersion { get; set; }

    public DateTimeOffset UnlockCreatedOn { get; set; }

    public DateTimeOffset UnlockExpiresOn { get; set; }

    public DateTimeOffset? UnlockRevokedOn { get; set; }

    public string? UnlockRevocationReason { get; set; }

    /// <summary>
    /// DS-2a AI review m-1/m-2: SHA-256 over the record gate at issue (the enabled challenges of the record's whole ancestor chain with their
    /// policy versions, and every record security policy revision of the organization). A change to any of them ends the unlock.
    /// </summary>
    public byte[]? UnlockRecordGateDigest { get; set; }

    /// <summary>
    /// DS-2a AI review M-2: the <c>DocumentUnlockIssued</c> audit entry written with the unlock. The database refuses, at commit, an unlock
    /// without an entry that names it, or whose registration and settled attempt do not match.
    /// </summary>
    public Guid? IssuedBySecurityJournalEntryId { get; set; }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.4): one durable throttle counter. Per-document scopes are keyed by the protection lineage, never by the attachment;
/// a scope that has no user or no lineage stores <see cref="Guid.Empty"/> there (so the conflict target of the atomic reservation is total).
/// </summary>
public sealed class DocumentPinAttempt
{
    public Guid DocumentPinAttemptId { get; set; }

    public Guid OrganizationId { get; set; }

    public string AttemptScopeName { get; set; } = string.Empty;

    public Guid AuthorityUserId { get; set; }

    public Guid PinProtectionLineageId { get; set; }

    public DateTimeOffset AttemptWindowStartedOn { get; set; }

    public int AttemptFailureCount { get; set; }

    public DateTimeOffset? AttemptLastFailureOn { get; set; }

    public DateTimeOffset? AttemptLockoutUntil { get; set; }

    /// <summary>UserDocumentConsecutive only: set when the tenth consecutive failure is recorded; lifted only by owner re-admission.</summary>
    public DateTimeOffset? UserDocumentBlockedOn { get; set; }

    /// <summary>DocumentAllUsersAlert only: when the alert was last raised (at most once per document per 24 h).</summary>
    public DateTimeOffset? AlertLastRaisedOn { get; set; }

    /// <summary>The reservation that last incremented the counter (tells a caller whether its own reservation counted).</summary>
    public Guid? AttemptLastReservationId { get; set; }

    /// <summary>
    /// DS-2a AI review M-1 (UserDocumentConsecutive only): reservations committed and not yet settled. With
    /// <see cref="AttemptLastFailureOn"/> (the latest reservation) it tells an evaluation in flight from one that crashed.
    /// </summary>
    public int AttemptPendingReservationCount { get; set; }

    public DateTimeOffset AttemptRowModifiedOn { get; set; }
}

/// <summary>The throttle scopes (§5.1, §5.4), plus the two PIN-creation quota scopes.</summary>
public static class DocumentPinAttemptScopes
{
    public const string UserDocumentWindow = "UserDocumentWindow";
    public const string UserDocumentConsecutive = "UserDocumentConsecutive";
    public const string UserOrganizationWindow = "UserOrganizationWindow";
    public const string UserOrganizationVerifyRequests = "UserOrganizationVerifyRequests";
    public const string DocumentAllUsersAlert = "DocumentAllUsersAlert";
    public const string UserPinCreationWindow = "UserPinCreationWindow";
    public const string OrganizationPinCreationWindow = "OrganizationPinCreationWindow";

    public static readonly IReadOnlyList<string> All = [UserDocumentWindow, UserDocumentConsecutive, UserOrganizationWindow, UserOrganizationVerifyRequests, DocumentAllUsersAlert,
        UserPinCreationWindow, OrganizationPinCreationWindow];
}

/// <summary>The protection states of <see cref="DocumentSecurityRegistration.PinProtectionStateName"/>.</summary>
public static class DocumentPinProtectionStateNames
{
    public const string Active = "Active";
    public const string PinResetRequired = "PinResetRequired";
    public const string Removed = "Removed";
}

/// <summary>
/// The legacy set written once by the Phase 2 activation (§4.3): every attachment present in the organization's accepted manifests without a
/// registration at the cut-over. An unregistered leaf is released as Secured only if its attachment is in this set; the set never grows.
/// </summary>
public sealed class DocumentSecurityLegacyAttachment
{
    public Guid DocumentSecurityLegacyAttachmentId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public Guid FileAttachmentId { get; set; }

    public long CutOverContentRevision { get; set; }

    public DateTimeOffset LegacyRecordedOn { get; set; }
}
