using System.Text.Json.Serialization;
using EnterpriseForms.Application.Common;

namespace EnterpriseForms.Application.Common.Authority;

// BL-DOCSEC-01 DS-1 (C-253): document security levels, business side. Wire shapes mirror the private Authority contract
// (AuthorizationAuthority.Contracts.V1.DocumentSecurityContracts, snake_case). The Authority allocates attachment ids, holds every intent,
// level, registration and the organization policy; the business database keeps hints only. The interactive intent token is returned to
// the browser once and is never stored, logged or echoed by the business API (ToString redacts it).

/// <summary>The document security levels (Secured &lt; Protected &lt; Sealed). In DS-1 only Secured is available.</summary>
public static class DocumentSecurityLevels
{
    public const string Secured = "Secured";
    public const string Protected = "Protected";
    public const string Sealed = "Sealed";

    public static bool IsKnown(string? level) => level is Secured or Protected or Sealed;
}

/// <summary>Release purposes of the content-release decision (§5.5).</summary>
public static class DocumentContentReleasePurposes
{
    public const string InteractiveDownload = "InteractiveDownload";
    public const string StreamRecheck = "StreamRecheck";
    public const string ExportCreation = "ExportCreation";
    public const string ExportGeneration = "ExportGeneration";
    public const string ExportDownload = "ExportDownload";
    public const string GovernancePackage = "GovernancePackage";
}

/// <summary>Intent kinds (§11.1).</summary>
public static class DocumentIntentKinds
{
    public const string NewDocument = "NewDocument";
    public const string Replacement = "Replacement";
    public const string Restore = "Restore";
    public const string Import = "Import";
}

/// <summary>The Authority's stable document security error codes the business surfaces unchanged as Problem Details codes.</summary>
public static class DocumentSecurityErrorCodes
{
    public const string LevelUnavailable = "DOCUMENT_SECURITY_LEVEL_UNAVAILABLE";
    public const string LevelNotPermitted = "DOCUMENT_SECURITY_LEVEL_NOT_PERMITTED";
    public const string BelowMinimum = "DOCUMENT_SECURITY_MINIMUM";
    public const string RegistrationMissing = "DOCUMENT_SECURITY_REGISTRATION_MISSING";
    public const string PinRequired = "DOCUMENT_PIN_REQUIRED";
    public const string WithheldFromExport = "DOCUMENT_SECURITY_WITHHELD";
    public const string ExportDocumentSecurityChanged = "EXPORT_DOCUMENT_SECURITY_CHANGED";
    public const string PolicyInvalid = "DOCUMENT_SECURITY_POLICY_INVALID";
    public const string PolicyRevisionStale = "DOCUMENT_SECURITY_POLICY_REVISION_STALE";
    public const string IntentTokenInvalid = "DOCUMENT_INTENT_TOKEN_INVALID";
    public const string IntentInvalid = "DOCUMENT_INTENT_INVALID";

    /// <summary>The Authority's code for a version whose content an approved retention purge disposed (mapped to <see cref="ContentDisposedByRetention"/>).</summary>
    public const string VersionDisposedByRetention = "DOCUMENT_VERSION_DISPOSED_BY_RETENTION";

    /// <summary>The existing business code (C16) of an earlier document version disposed by retention.</summary>
    public const string ContentDisposedByRetention = "CONTENT_DISPOSED_BY_RETENTION";

    /// <summary>The business code of a document whose content-release decision could not be obtained (fail closed).</summary>
    public const string DecisionUnavailable = "DOCUMENT_SECURITY_DECISION_UNAVAILABLE";

    /// <summary>
    /// The Authority's PIN rule refusals (400, one rule each; mirrors <c>DocumentPinRuleCodes</c> of the Authority contracts). They are the
    /// person's input error, not an Authority failure, so they keep their 400 and code end to end (the browser explains the rule and lets
    /// the person choose another PIN). Before this they became 503 AUTHORITY_UNAVAILABLE, so a weak PIN looked like an outage and the
    /// upload manager retried it as transient.
    /// </summary>
    public static readonly IReadOnlySet<string> PinRuleRefusals = new HashSet<string>(StringComparer.Ordinal)
    {
        "DOCUMENT_PIN_FORMAT_INVALID",
        "DOCUMENT_PIN_ALL_SAME_DIGITS",
        "DOCUMENT_PIN_SEQUENTIAL",
        "DOCUMENT_PIN_REPEATED_PATTERN",
        "DOCUMENT_PIN_DATE_SHAPED",
        "DOCUMENT_PIN_TOO_COMMON",
    };
}

/// <summary>A File field's published document-security settings (§9.4).</summary>
public sealed record PublishedDocumentSecuritySettings(IReadOnlyList<string> PermittedDocumentSecurityLevels, string MinimumDocumentSecurityLevel, string DefaultDocumentSecurityLevel);

/// <summary>The Authority's effective settings for a field (field entry × organization policy × availability).</summary>
public sealed record EffectiveDocumentSecuritySettings(IReadOnlyList<string> EffectivePermittedLevels, string EffectiveMinimumLevel, string? EffectiveDefaultLevel, string? RefusalReasonCode);

/// <summary>A C16 restore source: the accepted attachment version row the Authority reads back and verifies.</summary>
public sealed record DocumentRestoreSource(Guid SourceFileAttachmentId, int SourceAttachmentVersionNumber, string SourceCanonicalBytesBase64, string SourceRowSignatureBase64);

/// <summary>
/// A C13 import binding: the live import authorization, its approved item-set digest and the document's manifest digest. With
/// <c>ReplacesFileAttachmentId</c> it registers a later version of an imported attachment, which the Authority binds to the import
/// intent that produced the version before it and to the approved manifest's next version of the same document (never a business digest).
/// <c>AttachmentOrdinal</c> is the approved manifest's document ordinal; every version of one attachment names the same document.
/// </summary>
public sealed record DocumentImportBinding(Guid ImportAuthorizationId, string VerifiedManifestDigestHex, string ContentSha256Hex,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AttachmentOrdinal = null);

/// <summary>
/// The current accepted row of the attachment an intent replaces, from the verified snapshot. The Authority uses it only for a head
/// accepted before C10 WP8 (no version evidence on its leaf), after checking it is byte-for-byte the accepted leaf.
/// </summary>
public sealed record DocumentCurrentAttachmentRow(string CanonicalBytesBase64, string RowSignatureBase64)
{
    /// <summary>The row of an attachment in a verified snapshot, or null when the snapshot does not hold it.</summary>
    public static DocumentCurrentAttachmentRow? From(IEnumerable<StagedContentItem> observedItems, Guid? fileAttachmentId) =>
        fileAttachmentId is { } id && observedItems.FirstOrDefault(i => i.ItemKind == ManifestItemKind.Attachment && i.ItemId == id) is { } item
            ? new DocumentCurrentAttachmentRow(item.CanonicalBytesBase64, item.RowSignatureBase64)
            : null;
}

/// <summary>Registers an intent for a path that creates an attachment version (§11.1).</summary>
public sealed record RegisterDocumentIntentRequest(
    Guid OrganizationId,
    Guid FormRecordId,
    Guid FieldDefinitionId,
    string IntentKind,
    long DeclaredContentSizeBytes,
    string UploadSessionReference,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RequestedDocumentSecurityLevel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ReplacesFileAttachmentId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentRestoreSource? RestoreSource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentImportBinding? ImportBinding = null,
    bool RestoreIntoNewAttachment = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentCurrentAttachmentRow? CurrentAttachmentRow = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DocumentPin = null)
{
    // BL-DOCSEC-01 DS-2b: the PIN of a new Protected document travels once, in this body, to the Authority; it is never printed.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("FormRecordId = ").Append(FormRecordId).Append(", FieldDefinitionId = ").Append(FieldDefinitionId).Append(", IntentKind = ").Append(IntentKind)
            .Append(", RequestedDocumentSecurityLevel = ").Append(RequestedDocumentSecurityLevel).Append(", DocumentPin = ").Append(DocumentPin is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>The registered intent. <c>IntentTokenBase64</c> is returned once for interactive intents; it is never persisted or logged.</summary>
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
    EffectiveDocumentSecuritySettings? EffectiveSettings)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("DocumentAttachmentIntentId = ").Append(DocumentAttachmentIntentId).Append(", ");
        builder.Append("FileAttachmentId = ").Append(FileAttachmentId).Append(", ");
        builder.Append("IntentKind = ").Append(IntentKind).Append(", ");
        builder.Append("IntendedDocumentSecurityLevel = ").Append(IntendedDocumentSecurityLevel).Append(", ");
        builder.Append("IntentTokenBase64 = ").Append(IntentTokenBase64 is null ? "null" : "[redacted]").Append(", ");
        builder.Append("ContentBound = ").Append(ContentBound);
        return true;
    }
}

/// <summary>Binds the SHA-256 of the exact uploaded bytes to an interactive intent with its token (§5.2 step 4).</summary>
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

/// <summary>Abandons an Open intent.</summary>
public sealed record AbandonDocumentIntentRequest(Guid OrganizationId, Guid DocumentAttachmentIntentId, string AbandonReasonCode);

/// <summary>The intent's state after Bind or Abandon.</summary>
public sealed record DocumentAttachmentIntentState(Guid DocumentAttachmentIntentId, Guid FileAttachmentId, string IntentState, bool ContentBound, DateTimeOffset IntentExpiresOn);

/// <summary>The one content-release decision request (§5.5).</summary>
public sealed record AuthorizeDocumentContentReleaseRequest(
    Guid OrganizationId,
    Guid FormRecordId,
    Guid FileAttachmentId,
    string ReleasePurpose,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AttachmentVersionNumber = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ExportAuthorizationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordedDocumentSecurityLevel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? RecordedRegistrationRevision = null);

/// <summary>
/// The decision. <c>Released</c> false carries a stable refusal code. <c>FormRecordId</c>, <c>FileAttachmentId</c> and
/// <c>AttachmentVersionNumber</c> name the document version the Authority decided about (the version is null only for a current version
/// accepted before C10 WP8); content is opened only under a decision naming exactly that document.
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
    int? AttachmentVersionNumber)
{
    /// <summary>
    /// Whether this decision is about exactly <paramref name="fileAttachmentId"/> version <paramref name="versionNumber"/> of
    /// <paramref name="formRecordId"/>. A decision without a version (a current pre-C10 version) only covers the current version.
    /// </summary>
    public bool Covers(Guid formRecordId, Guid fileAttachmentId, int versionNumber, bool retainedVersion) =>
        FormRecordId == formRecordId && FileAttachmentId == fileAttachmentId && (AttachmentVersionNumber is { } version ? version == versionNumber : !retainedVersion);
}

/// <summary>An attachment's level in the verified projection (only alongside an authorized attachment).</summary>
public sealed record AttachmentDocumentSecurity(Guid FileAttachmentId, string DocumentSecurityLevel, long RegistrationRevision, bool RegistrationMissing = false);

/// <summary>The organization's Authority-held document security policy.</summary>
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

/// <summary>A proposed organization policy for the impact preview.</summary>
public sealed record DocumentSecurityPolicyImpactRequest(IReadOnlyList<string> PermittedDocumentSecurityLevels, string MinimumDocumentSecurityLevel);

/// <summary>Counts only; no field, record or document identity.</summary>
public sealed record DocumentSecurityPolicyImpactPreview(int FieldsWithChangedEffectiveSettings, int FieldsAcceptingNoNewDocuments, int DocumentsBelowNewMinimum, long DocumentSecurityPolicyRevision, string? ProposalRefusalReasonCode);

/// <summary>BL-DOCSEC-01 DS-2b: PIN verification request. The PIN appears only in this body and never in <c>ToString</c>.</summary>
public sealed record VerifyDocumentPinRequest(Guid OrganizationId, Guid FormRecordId, Guid FileAttachmentId, string? DocumentPin, int? UnlockLifetimeMinutes = null)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("FormRecordId = ").Append(FormRecordId).Append(", FileAttachmentId = ").Append(FileAttachmentId).Append(", DocumentPin = [redacted]");
        return true;
    }
}

/// <summary>The issued unlock: identity (audit correlation only) and expiry.</summary>
public sealed record DocumentUnlockResult(Guid DocumentAccessUnlockId, DateTimeOffset UnlockExpiresOn, long AuthorizationRevision);

/// <summary>A document's PIN protection as the caller may see it; counts are never shown.</summary>
public sealed record DocumentPinState(Guid OrganizationId, Guid FormRecordId, Guid FileAttachmentId, string DocumentSecurityLevel, string? PinProtectionState, long RegistrationRevision, bool CanManagePin,
    DateTimeOffset? CallerUnlockExpiresOn, DateTimeOffset? CallerLockedOutUntil, bool CallerBlocked, long AuthorizationRevision);

/// <summary>BL-DOCSEC-01 DS-1: the Authority's document-security routes (business workload credential plus the delegated user assertion).</summary>
public interface IDocumentSecurityAuthority
{
    Task<DocumentAttachmentIntentResult> RegisterDocumentIntentAsync(DelegatedUserContext user, RegisterDocumentIntentRequest request, CancellationToken cancellationToken);

    Task<DocumentAttachmentIntentState> BindDocumentIntentContentAsync(DelegatedUserContext user, BindDocumentIntentContentRequest request, CancellationToken cancellationToken);

    Task<DocumentAttachmentIntentState> AbandonDocumentIntentAsync(DelegatedUserContext user, AbandonDocumentIntentRequest request, CancellationToken cancellationToken);

    Task<DocumentContentReleaseDecision> AuthorizeDocumentContentReleaseAsync(DelegatedUserContext user, AuthorizeDocumentContentReleaseRequest request, CancellationToken cancellationToken);

    /// <summary>BL-DOCSEC-01 DS-2b: verify the PIN of one Protected document; the Authority issues a session-bound unlock (the PIN is never kept).</summary>
    Task<DocumentUnlockResult> VerifyDocumentPinAsync(DelegatedUserContext user, VerifyDocumentPinRequest request, CancellationToken cancellationToken);

    /// <summary>BL-DOCSEC-01 DS-2b: the caller's view of one document's PIN protection (404 unless the caller may download or replace it).</summary>
    Task<DocumentPinState> GetDocumentPinStateAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, Guid fileAttachmentId, CancellationToken cancellationToken);

    Task<DocumentSecurityPolicyView> GetDocumentSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken);

    Task<DocumentSecurityPolicyImpactPreview> PreviewDocumentSecurityPolicyImpactAsync(DelegatedUserContext user, Guid organizationId, DocumentSecurityPolicyImpactRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// BL-DOCSEC-01 DS-1: the business form of an Authority refusal on a document-security route. The Authority's code and status pass
/// through unchanged (RFC 9457 Problem Details by the business problem handler); an unavailable Authority is a fixed 503 (fail closed);
/// a record-challenge denial and the offboarding write fence keep their single existing mappings.
/// </summary>
public static class DocumentSecurityRefusals
{
    public static Exception ToBusiness(AuthorityClientException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        if (RecordChallengeDenial.IsChallengeRequired(ex) || ex.ErrorCode == OrganizationOffboardingErrorCodes.WriteFrozen)
        {
            return ex;
        }

        if (ex.HttpStatusCode >= 500)
        {
            return new BusinessException("AUTHORITY_UNAVAILABLE", 503, "the authorization authority is unavailable; try again shortly");
        }

        // G-P1: a version disposed by retention keeps the existing business code, status and text (C16-AIR-02).
        return ex.ErrorCode == DocumentSecurityErrorCodes.VersionDisposedByRetention
            ? DocumentContentRelease.DisposedByRetention()
            : new BusinessException(ex.ErrorCode, ex.HttpStatusCode is >= 400 and < 500 ? ex.HttpStatusCode : 409, ex.Message);
    }
}

/// <summary>
/// BL-DOCSEC-01 DS-1 (§5.5): the one content-release decision the business asks before any document content leaves the server. The
/// decision is the Authority's; the business never decides a level. An Authority failure is a failure to decide and fails closed.
/// </summary>
public static class DocumentContentRelease
{
    /// <summary>The Authority's decision (released or refused with a stable code). Authority errors become business errors (fail closed).</summary>
    public static async Task<DocumentContentReleaseDecision> DecideAsync(this IDocumentSecurityAuthority authority, RequestContext context, Guid formRecordId, Guid fileAttachmentId, string purpose, CancellationToken cancellationToken,
        int? attachmentVersionNumber = null, Guid? exportAuthorizationId = null, string? recordedDocumentSecurityLevel = null, long? recordedRegistrationRevision = null)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            return await authority.AuthorizeDocumentContentReleaseAsync(context.ToDelegatedUser(), new AuthorizeDocumentContentReleaseRequest(context.OrganizationId, formRecordId, fileAttachmentId, purpose,
                attachmentVersionNumber, exportAuthorizationId, recordedDocumentSecurityLevel, recordedRegistrationRevision), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }
    }

    /// <summary>The decision, or the refusal as a business error carrying the Authority's code (nothing is released).</summary>
    public static async Task<DocumentContentReleaseDecision> RequireReleasedAsync(this IDocumentSecurityAuthority authority, RequestContext context, Guid formRecordId, Guid fileAttachmentId, string purpose, CancellationToken cancellationToken,
        int? attachmentVersionNumber = null, Guid? exportAuthorizationId = null, string? recordedDocumentSecurityLevel = null, long? recordedRegistrationRevision = null)
    {
        var decision = await authority.DecideAsync(context, formRecordId, fileAttachmentId, purpose, cancellationToken, attachmentVersionNumber, exportAuthorizationId, recordedDocumentSecurityLevel, recordedRegistrationRevision).ConfigureAwait(false);
        return decision.Released ? decision : throw Refused(decision.RefusalReasonCode);
    }

    /// <summary>G-P1: the existing business error of a version disposed by retention (code, status and text unchanged, C16-AIR-02).</summary>
    public static BusinessException DisposedByRetention() =>
        new(DocumentSecurityErrorCodes.ContentDisposedByRetention, 410, "this earlier document version was disposed by retention");

    /// <summary>The business error of a refused release (the Authority's stable code; never a document identity or level detail).</summary>
    public static BusinessException Refused(string? refusalReasonCode)
    {
        var code = string.IsNullOrWhiteSpace(refusalReasonCode) ? DocumentSecurityErrorCodes.DecisionUnavailable : refusalReasonCode;
        if (code == DocumentSecurityErrorCodes.VersionDisposedByRetention)
        {
            return DisposedByRetention();
        }

        var status = code switch
        {
            DocumentSecurityErrorCodes.RegistrationMissing => 423,
            DocumentSecurityErrorCodes.ExportDocumentSecurityChanged => 409,
            DocumentSecurityErrorCodes.DecisionUnavailable => 503,
            _ => 403,
        };
        return new BusinessException(code, status, "this document's content is not released under its document security level");
    }
}
