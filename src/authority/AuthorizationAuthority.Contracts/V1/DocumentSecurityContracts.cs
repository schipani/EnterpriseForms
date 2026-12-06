namespace AuthorizationAuthority.Contracts.V1;

// BL-DOCSEC-01 DS-1 (C-253): document security levels — foundations. Design:
// docs/architecture/BL_DOCSEC_01_DOCUMENT_SECURITY_LEVELS_PROPOSAL.md (§4.3, §5.1–§5.5, §5.8, §9.2, §9.4, §11).
// Every level, intent and registration is Authority-held; the business database holds hints only. In DS-1 only Secured is
// effectively available: Protected needs the organization's K_pin and the PIN machinery (DS-2a) and Sealed is not authorized.

/// <summary>The three document security levels, ordered Secured &lt; Protected &lt; Sealed (the order is used only for minimums, §9.4).</summary>
public static class DocumentSecurityLevels
{
    public const string Secured = "Secured";
    public const string Protected = "Protected";
    public const string Sealed = "Sealed";

    /// <summary>All levels in ascending order.</summary>
    public static readonly IReadOnlyList<string> Ordered = [Secured, Protected, Sealed];

    /// <summary>The rank of a known level (0, 1, 2); -1 for an unknown name (callers refuse it).</summary>
    public static int Rank(string? level) => level switch
    {
        Secured => 0,
        Protected => 1,
        Sealed => 2,
        _ => -1,
    };

    public static bool IsKnown(string? level) => Rank(level) >= 0;
}

/// <summary>Stable refusal codes of the document security foundations (the business maps them to localized text).</summary>
public static class DocumentSecurityErrorCodes
{
    /// <summary>The level (or every level of the field) is not effectively available: Protected before DS-2a, Sealed while not authorized.</summary>
    public const string LevelUnavailable = "DOCUMENT_SECURITY_LEVEL_UNAVAILABLE";

    /// <summary>The requested level is outside the field's effective permitted levels.</summary>
    public const string LevelNotPermitted = "DOCUMENT_SECURITY_LEVEL_NOT_PERMITTED";

    /// <summary>A replacement, restore or downgrade would leave the document below the field's effective minimum.</summary>
    public const string BelowMinimum = "DOCUMENT_SECURITY_MINIMUM";

    /// <summary>An attachment first accepted after the organization's cut-over has no registration; it is not released.</summary>
    public const string RegistrationMissing = "DOCUMENT_SECURITY_REGISTRATION_MISSING";

    /// <summary>The document is Protected and no valid document unlock exists (unlocks arrive in DS-2a).</summary>
    public const string PinRequired = "DOCUMENT_PIN_REQUIRED";

    /// <summary>A Protected or Sealed document is withheld from an ordinary export or governance package (§10.3).</summary>
    public const string WithheldFromExport = "DOCUMENT_SECURITY_WITHHELD";

    /// <summary>A document included in an export has a different level or registration revision than the export manifest recorded.</summary>
    public const string ExportDocumentSecurityChanged = "EXPORT_DOCUMENT_SECURITY_CHANGED";

    /// <summary>The organization policy is invalid (empty permitted set, unknown level, a permitted level below the minimum, Sealed requested).</summary>
    public const string PolicyInvalid = "DOCUMENT_SECURITY_POLICY_INVALID";

    /// <summary>The expected document security policy revision (If-Match) is stale.</summary>
    public const string PolicyRevisionStale = "DOCUMENT_SECURITY_POLICY_REVISION_STALE";

    /// <summary>A field's published document-security settings are invalid (§9.4 publication validation).</summary>
    public const string FieldSettingsInvalid = "DOCUMENT_SECURITY_FIELD_SETTINGS_INVALID";

    /// <summary>A publication loosens a field's document-security settings and carries no valid step-up confirmation.</summary>
    public const string LooseningRequiresStepUp = "DOCUMENT_SECURITY_LOOSENING_STEP_UP_REQUIRED";

    /// <summary>Resolve found a loosening confirmation whose manifest digest or baseline no longer matches; prepare the publication again.</summary>
    public const string LooseningConfirmationStale = "DOCUMENT_SECURITY_LOOSENING_CONFIRMATION_STALE";

    /// <summary>The field has no registered publication, or is not a File field of the record's form.</summary>
    public const string FieldNotRegistered = "DOCUMENT_SECURITY_FIELD_NOT_REGISTERED";

    /// <summary>No intent with this identity exists in the organization (or it belongs to another actor).</summary>
    public const string IntentNotFound = "DOCUMENT_INTENT_NOT_FOUND";

    /// <summary>The intent is no longer Open (consumed, abandoned or expired).</summary>
    public const string IntentNotOpen = "DOCUMENT_INTENT_NOT_OPEN";

    /// <summary>The intent token does not match the intent.</summary>
    public const string IntentTokenInvalid = "DOCUMENT_INTENT_TOKEN_INVALID";

    /// <summary>The intent's content is already bound to a different digest.</summary>
    public const string IntentAlreadyBound = "DOCUMENT_INTENT_ALREADY_BOUND";

    /// <summary>The intent request is malformed or names an attachment, version or source that does not fit the record.</summary>
    public const string IntentInvalid = "DOCUMENT_INTENT_INVALID";

    /// <summary>The restore source row could not be verified against the Authority's accepted evidence.</summary>
    public const string RestoreSourceUnverified = "DOCUMENT_RESTORE_SOURCE_UNVERIFIED";

    /// <summary>The import binding does not name a live import authorization of the organization with that manifest digest.</summary>
    public const string ImportBindingUnverified = "DOCUMENT_IMPORT_BINDING_UNVERIFIED";

    // Commit refusal reasons: the commit answers 409 with the code itself; the operation is aborted with reason DOCUMENT_SECURITY_INVALID_AT_COMMIT.

    /// <summary>A new or changed attachment leaf has no Open intent where one is required.</summary>
    public const string CommitIntentMissing = "DOCUMENT_INTENT_REQUIRED";

    /// <summary>The leaf does not match its intent (record, field, previous version, creator, size or content digest).</summary>
    public const string CommitIntentMismatch = "DOCUMENT_INTENT_MISMATCH";

    /// <summary>The intent's content was never bound.</summary>
    public const string CommitIntentUnbound = "DOCUMENT_INTENT_CONTENT_UNBOUND";

    /// <summary>The candidate's scan verdict is not the one its level requires (every non-Sealed level requires Clean).</summary>
    public const string CommitScanVerdict = "DOCUMENT_SCAN_VERDICT_REJECTED";

    /// <summary>The organization's enforcement is already active (activation is idempotent and answers the recorded activation).</summary>
    public const string EnforcementAlreadyActive = "DOCUMENT_SECURITY_ENFORCEMENT_ALREADY_ACTIVE";

    /// <summary>
    /// Phase 2 cannot be activated yet (409): current attachments were accepted before attachment version evidence existed (pre-C10 heads), so
    /// after activation they could never be replaced or restored in place. The detail reports counts only; an accepted change of each such
    /// record (carrying its documents) records the evidence.
    /// </summary>
    public const string EnforcementNotReady = "DOCUMENT_SECURITY_ENFORCEMENT_NOT_READY";

    /// <summary>
    /// The commit changes an attachment for which another user's upload is in progress (that user's Open intent names it), and the committing
    /// user holds no intent for it (409). Nothing was accepted; commit again once that upload is committed or abandoned.
    /// </summary>
    public const string CommitIntentHeldByAnotherUser = "DOCUMENT_INTENT_HELD_BY_ANOTHER_USER";

    /// <summary>The release purpose acts in a browser session and no live Authority session of the caller was presented (401).</summary>
    public const string ReleaseSessionRequired = "DOCUMENT_RELEASE_SESSION_REQUIRED";

    /// <summary>The requested attachment version's content was disposed by an approved retention purge (410).</summary>
    public const string VersionDisposed = "DOCUMENT_VERSION_DISPOSED_BY_RETENTION";
}

/// <summary>Purposes of <see cref="AuthorizeDocumentContentReleaseRequest"/> (§5.5).</summary>
public static class DocumentContentReleasePurposes
{
    public const string InteractiveDownload = "InteractiveDownload";
    public const string StreamRecheck = "StreamRecheck";
    public const string ExportCreation = "ExportCreation";
    public const string ExportGeneration = "ExportGeneration";
    public const string ExportDownload = "ExportDownload";
    public const string GovernancePackage = "GovernancePackage";

    public static readonly IReadOnlyList<string> All = [InteractiveDownload, StreamRecheck, ExportCreation, ExportGeneration, ExportDownload, GovernancePackage];

    /// <summary>Export and governance purposes withhold Protected and Sealed documents (§10.3 recommended design).</summary>
    public static bool IsExportPurpose(string purpose) => purpose is ExportCreation or ExportGeneration or ExportDownload or GovernancePackage;

    /// <summary>
    /// §5.5 step 1: the purposes that act in the caller's browser session and require it to be live (<c>X-Delegated-Session-Digest</c>).
    /// <c>ExportGeneration</c> and <c>GovernancePackage</c> run without a session; their bound evidence is the named export authorization.
    /// </summary>
    public static bool RequiresLiveSession(string purpose) => purpose is InteractiveDownload or StreamRecheck or ExportCreation or ExportDownload;
}

/// <summary>Kinds of <see cref="RegisterDocumentIntentRequest"/> (§11.1).</summary>
public static class DocumentIntentKinds
{
    /// <summary>A new document; the Authority allocates its <c>file_attachment_id</c>.</summary>
    public const string NewDocument = "NewDocument";

    /// <summary>A new version of an existing accepted attachment, bound to its current accepted version number.</summary>
    public const string Replacement = "Replacement";

    /// <summary>A C16 restore of an accepted attachment version (into a new attachment or as a new version of the same one).</summary>
    public const string Restore = "Restore";

    /// <summary>A C13/C17 import or migration document, bound to a live import authorization and its verified manifest digest.</summary>
    public const string Import = "Import";

    public static readonly IReadOnlyList<string> All = [NewDocument, Replacement, Restore, Import];
}

/// <summary>Intent states (§5.1).</summary>
public static class DocumentIntentStates
{
    public const string Open = "Open";
    public const string Consumed = "Consumed";
    public const string Abandoned = "Abandoned";
}

/// <summary>Per-organization cut-over phases (§4.3).</summary>
public static class DocumentSecurityEnforcementPhases
{
    /// <summary>Phase 1: an intent present for a leaf is fully enforced; a new or changed leaf without an intent is still accepted.</summary>
    public const string IntentsRecorded = "IntentsRecorded";

    /// <summary>Phase 2: every new or changed leaf needs an intent and every committed attachment gets an explicit registration.</summary>
    public const string Enforced = "Enforced";
}

/// <summary>
/// Document-security settings of a File field in a registered published field manifest (§9.4). Absent on an entry (every version
/// published before the feature): permitted Secured and Protected, minimum Secured, default Secured.
/// </summary>
public sealed record PublishedDocumentSecuritySettings(
    IReadOnlyList<string> PermittedDocumentSecurityLevels,
    string MinimumDocumentSecurityLevel,
    string DefaultDocumentSecurityLevel);

/// <summary>The Authority's effective settings for a field (field entry × organization policy × availability, §9.4).</summary>
/// <param name="EffectivePermittedLevels">Levels a new document may have now, ascending; empty when the field accepts no new documents.</param>
/// <param name="EffectiveMinimumLevel">The lowest level any document on the field may keep or return to.</param>
/// <param name="EffectiveDefaultLevel">The level preselected for uploaders; null when no level is effectively permitted.</param>
/// <param name="RefusalReasonCode">Null when new documents are accepted; otherwise <see cref="DocumentSecurityErrorCodes.LevelUnavailable"/>.</param>
public sealed record EffectiveDocumentSecuritySettings(
    IReadOnlyList<string> EffectivePermittedLevels,
    string EffectiveMinimumLevel,
    string? EffectiveDefaultLevel,
    string? RefusalReasonCode);

/// <summary>The field's governing entry and effective settings as the business upload control shows them.</summary>
public sealed record FieldDocumentSecuritySettingsView(
    Guid OrganizationId,
    Guid FormDefinitionId,
    Guid FieldDefinitionId,
    int GoverningFormVersionNumber,
    PublishedDocumentSecuritySettings FieldSettings,
    EffectiveDocumentSecuritySettings EffectiveSettings,
    long DocumentSecurityPolicyRevision,
    bool PublicationPending);

/// <summary>
/// Payload of <see cref="SecurityCommandKind.UpdateDocumentSecurityPolicy"/>: Organization Owner, step-up, If-Match on the policy
/// revision (<c>ExpectedDocumentSecurityPolicyRevision</c>; 0 for an organization that still has the default policy). The step-up
/// evidence is stripped from the journalled payload; the journal body records the previous and new values.
/// </summary>
public sealed record UpdateDocumentSecurityPolicyPayload(
    IReadOnlyList<string> PermittedDocumentSecurityLevels,
    string MinimumDocumentSecurityLevel,
    long ExpectedDocumentSecurityPolicyRevision,
    string? StepUpEvidence = null)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("PermittedDocumentSecurityLevels = [").Append(string.Join(", ", PermittedDocumentSecurityLevels ?? [])).Append("], ");
        builder.Append("MinimumDocumentSecurityLevel = ").Append(MinimumDocumentSecurityLevel).Append(", ");
        builder.Append("ExpectedDocumentSecurityPolicyRevision = ").Append(ExpectedDocumentSecurityPolicyRevision).Append(", ");
        builder.Append("StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>The organization's Authority-held document security policy (the default when the organization has none recorded).</summary>
/// <param name="AvailableDocumentSecurityLevels">Levels the deployment can offer now (DS-1: Secured only).</param>
public sealed record DocumentSecurityPolicyView(
    Guid OrganizationId,
    IReadOnlyList<string> PermittedDocumentSecurityLevels,
    string MinimumDocumentSecurityLevel,
    long DocumentSecurityPolicyRevision,
    string EnforcementPhaseName,
    long? EnforcementCutOverContentRevision,
    DateTimeOffset? EnforcementActivatedOn,
    IReadOnlyList<string> AvailableDocumentSecurityLevels,
    bool IsDefaultPolicy,
    long AuthorizationRevision);

/// <summary>Impact preview of a proposed organization policy (tenant-scoped counts only, §9.4).</summary>
public sealed record DocumentSecurityPolicyImpactRequest(IReadOnlyList<string> PermittedDocumentSecurityLevels, string MinimumDocumentSecurityLevel);

/// <summary>Counts only; no field, record or document identity is returned.</summary>
public sealed record DocumentSecurityPolicyImpactPreview(
    int FieldsWithChangedEffectiveSettings,
    int FieldsAcceptingNoNewDocuments,
    int DocumentsBelowNewMinimum,
    long DocumentSecurityPolicyRevision,
    string? ProposalRefusalReasonCode);

/// <summary>A C16 restore source: the accepted attachment version whose row the Authority reads back and verifies (§11.1).</summary>
/// <param name="SourceFileAttachmentId">The attachment the version belongs to (the same record).</param>
/// <param name="SourceAttachmentVersionNumber">The version restored.</param>
/// <param name="SourceCanonicalBytesBase64">The canonical signed bytes of the source version row.</param>
/// <param name="SourceRowSignatureBase64">Its row signature.</param>
public sealed record DocumentRestoreSource(
    Guid SourceFileAttachmentId,
    int SourceAttachmentVersionNumber,
    string SourceCanonicalBytesBase64,
    string SourceRowSignatureBase64);

/// <summary>
/// An import binding: the live import authorization, its verified manifest digest and the document's digest from that manifest. With
/// <c>ReplacesFileAttachmentId</c> the intent is a later version of an imported attachment: the replaced attachment's accepted version must
/// have been produced by an import intent of the same authorization, and the approved manifest must list this digest and size as the next
/// version of the same document. <c>AttachmentOrdinal</c> (required) names the approved manifest's document: a first version claims that
/// document's version 1 entry (one attachment per document of an import), and every later version of the attachment must name the same document.
/// </summary>
public sealed record DocumentImportBinding(Guid ImportAuthorizationId, string VerifiedManifestDigestHex, string ContentSha256Hex, int? AttachmentOrdinal = null);

/// <summary>
/// The current accepted row of the attachment an intent replaces (replacement, in-place restore, later import version), as the verified
/// snapshot holds it. The Authority uses it only when its own accepted leaf has no version evidence (a head accepted before C10 WP8): the
/// row must then be byte-for-byte the accepted leaf (canonical digest and row signature) and name this organization, record, field and
/// attachment; the intent binds the version number read from that verified row. A presented row is always verified when sent.
/// </summary>
/// <param name="CanonicalBytesBase64">The canonical signed bytes of the current attachment version row.</param>
/// <param name="RowSignatureBase64">Its row signature.</param>
public sealed record DocumentCurrentAttachmentRow(string CanonicalBytesBase64, string RowSignatureBase64);

/// <summary>
/// Registers an intent for every path that creates an attachment version (§11.1). The Authority checks Edit or share-Replace
/// authorization, effective settings from its own registered field entry and organization policy (never a client value), and that no
/// publication of the form is pending. <c>RequestedDocumentSecurityLevel</c> null means the effective default (new document) or the
/// document's current level (replacement, restore).
/// </summary>
public sealed record RegisterDocumentIntentRequest(
    Guid OrganizationId,
    Guid FormRecordId,
    Guid FieldDefinitionId,
    string IntentKind,
    long DeclaredContentSizeBytes,
    string UploadSessionReference,
    string? RequestedDocumentSecurityLevel = null,
    Guid? ReplacesFileAttachmentId = null,
    DocumentRestoreSource? RestoreSource = null,
    DocumentImportBinding? ImportBinding = null,
    bool RestoreIntoNewAttachment = false,
    DocumentCurrentAttachmentRow? CurrentAttachmentRow = null,
    string? DocumentPin = null)
{
    // BL-DOCSEC-01 DS-2a (§5.2, §5.7): the PIN of a new Protected document travels once, in this body; it is never printed.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", ");
        builder.Append("FormRecordId = ").Append(FormRecordId).Append(", ");
        builder.Append("FieldDefinitionId = ").Append(FieldDefinitionId).Append(", ");
        builder.Append("IntentKind = ").Append(IntentKind).Append(", ");
        builder.Append("DeclaredContentSizeBytes = ").Append(DeclaredContentSizeBytes).Append(", ");
        builder.Append("UploadSessionReference = ").Append(UploadSessionReference).Append(", ");
        builder.Append("RequestedDocumentSecurityLevel = ").Append(RequestedDocumentSecurityLevel).Append(", ");
        builder.Append("ReplacesFileAttachmentId = ").Append(ReplacesFileAttachmentId).Append(", ");
        builder.Append("RestoreIntoNewAttachment = ").Append(RestoreIntoNewAttachment).Append(", ");
        builder.Append("DocumentPin = ").Append(DocumentPin is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>
/// The registered intent. <c>IntentTokenBase64</c> (256 bits) is returned once, only for interactive intents; the Authority keeps its
/// SHA-256 digest. Restore and import intents are bound at registration and carry no token.
/// </summary>
public sealed record DocumentAttachmentIntentResult(
    Guid DocumentAttachmentIntentId,
    Guid FileAttachmentId,
    string IntentKind,
    string IntendedDocumentSecurityLevel,
    string? IntentTokenBase64,
    bool ContentBound,
    int? ReplacedAttachmentVersionNumber,
    DateTimeOffset IntentExpiresOn,
    long AuthorizationRevision,
    EffectiveDocumentSecuritySettings EffectiveSettings)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("DocumentAttachmentIntentId = ").Append(DocumentAttachmentIntentId).Append(", ");
        builder.Append("FileAttachmentId = ").Append(FileAttachmentId).Append(", ");
        builder.Append("IntentKind = ").Append(IntentKind).Append(", ");
        builder.Append("IntendedDocumentSecurityLevel = ").Append(IntendedDocumentSecurityLevel).Append(", ");
        builder.Append("IntentTokenBase64 = ").Append(IntentTokenBase64 is null ? "null" : "[redacted]").Append(", ");
        builder.Append("ContentBound = ").Append(ContentBound).Append(", ");
        builder.Append("IntentExpiresOn = ").Append(IntentExpiresOn);
        return true;
    }
}

/// <summary>Binds the SHA-256 of the exact uploaded bytes to the intent, with the token returned at registration (§5.2 step 4).</summary>
public sealed record BindDocumentIntentContentRequest(Guid OrganizationId, Guid DocumentAttachmentIntentId, string IntentTokenBase64, string ContentSha256Hex)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId).Append(", ");
        builder.Append("DocumentAttachmentIntentId = ").Append(DocumentAttachmentIntentId).Append(", ");
        builder.Append("IntentTokenBase64 = [redacted], ");
        builder.Append("ContentSha256Hex = ").Append(ContentSha256Hex);
        return true;
    }
}

/// <summary>Abandons an Open intent (session cancelled or failed terminally). A hostile caller can only cause denial of service.</summary>
public sealed record AbandonDocumentIntentRequest(Guid OrganizationId, Guid DocumentAttachmentIntentId, string AbandonReasonCode);

/// <summary>The intent's state after Bind or Abandon.</summary>
public sealed record DocumentAttachmentIntentState(Guid DocumentAttachmentIntentId, Guid FileAttachmentId, string IntentState, bool ContentBound, DateTimeOffset IntentExpiresOn);

/// <summary>
/// The one content-release decision (§5.5), called before any document content leaves the server. Order: tenant and live session (or the
/// purpose's bound evidence) → the existing verified-read permission (Download, share CanDownload, historic-version rule) → record
/// challenge (C15) → level. <c>AttachmentVersionNumber</c> null = the current accepted version. Export purposes name the
/// <c>ExportAuthorizationId</c>; <c>ExportDownload</c> also names the level and registration revision recorded in the export manifest.
/// </summary>
public sealed record AuthorizeDocumentContentReleaseRequest(
    Guid OrganizationId,
    Guid FormRecordId,
    Guid FileAttachmentId,
    string ReleasePurpose,
    int? AttachmentVersionNumber = null,
    Guid? ExportAuthorizationId = null,
    string? RecordedDocumentSecurityLevel = null,
    long? RecordedRegistrationRevision = null);

/// <summary>
/// The decision. <c>Released</c> false carries a stable <c>RefusalReasonCode</c>. <c>DocumentSecurityLevel</c> and
/// <c>RegistrationRevision</c> are returned only once the permission gates passed (never for an unauthorized caller);
/// <c>RegistrationRevision</c> is 0 for a pre-cut-over (legacy) attachment without a registration. <c>FormRecordId</c>,
/// <c>FileAttachmentId</c> and <c>AttachmentVersionNumber</c> name what the decision is about: the requested version, or for the current
/// version the accepted leaf's version (null only for a current leaf accepted before C10 WP8 version evidence). A consumer opens content
/// only when they name exactly the document it is about to open.
/// </summary>
public sealed record DocumentContentReleaseDecision(
    bool Released,
    string? RefusalReasonCode,
    string? DocumentSecurityLevel,
    long? RegistrationRevision,
    long AuthorizationRevision,
    long CommittedContentRevision,
    Guid CorrelationId,
    Guid FormRecordId,
    Guid FileAttachmentId,
    int? AttachmentVersionNumber);

/// <summary>An attachment's level in the verified projection, returned only alongside an authorized attachment item.</summary>
/// <param name="RegistrationRevision">0 for an unregistered pre-cut-over attachment (Secured).</param>
/// <param name="RegistrationMissing">True for an attachment first accepted after the cut-over without a registration (not released).</param>
public sealed record AttachmentDocumentSecurity(Guid FileAttachmentId, string DocumentSecurityLevel, long RegistrationRevision, bool RegistrationMissing = false);

/// <summary>Operator-plane activation of Phase 2 for one organization (§4.3). Idempotent: a second call answers the recorded activation.</summary>
public sealed record ActivateDocumentSecurityEnforcementRequest(string ChangeReason);

/// <summary>The recorded activation: the cut-over content-integrity revision and the legacy set (count and digest; the list is journalled).</summary>
public sealed record DocumentSecurityEnforcementActivation(
    Guid OrganizationId,
    string EnforcementPhaseName,
    long CutOverContentIntegrityRevision,
    int LegacyAttachmentCount,
    string LegacyAttachmentSetDigestHex,
    DateTimeOffset ActivatedOn,
    bool AlreadyActive);

/// <summary>Result of the Authority's intent expiry backstop (operator plane / scheduled): intents abandoned 48 h after their session lifetime.</summary>
public sealed record DocumentIntentBackstopResult(int AbandonedIntentCount, DateTimeOffset EvaluatedOn);
