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

    /// <summary>Starts at 1; advanced only by owner level commands (DS-2a).</summary>
    public long RegistrationRevision { get; set; } = 1;

    /// <summary>The content operation whose Commit created the registration.</summary>
    public Guid RegisteredByContentChangeOperationId { get; set; }

    /// <summary>The record's committed content revision that first accepted the attachment under this registration.</summary>
    public long RegisteredOnContentRevision { get; set; }

    public DateTimeOffset RegistrationCreatedOn { get; set; }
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
