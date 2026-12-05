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

    /// <summary>The business code of a document whose content-release decision could not be obtained (fail closed).</summary>
    public const string DecisionUnavailable = "DOCUMENT_SECURITY_DECISION_UNAVAILABLE";
}

/// <summary>A File field's published document-security settings (§9.4).</summary>
public sealed record PublishedDocumentSecuritySettings(IReadOnlyList<string> PermittedDocumentSecurityLevels, string MinimumDocumentSecurityLevel, string DefaultDocumentSecurityLevel);

/// <summary>The Authority's effective settings for a field (field entry × organization policy × availability).</summary>
public sealed record EffectiveDocumentSecuritySettings(IReadOnlyList<string> EffectivePermittedLevels, string EffectiveMinimumLevel, string? EffectiveDefaultLevel, string? RefusalReasonCode);

/// <summary>A C16 restore source: the accepted attachment version row the Authority reads back and verifies.</summary>
public sealed record DocumentRestoreSource(Guid SourceFileAttachmentId, int SourceAttachmentVersionNumber, string SourceCanonicalBytesBase64, string SourceRowSignatureBase64);

/// <summary>A C13 import binding: the live import authorization, its approved item-set digest and the document's manifest digest.</summary>
public sealed record DocumentImportBinding(Guid ImportAuthorizationId, string VerifiedManifestDigestHex, string ContentSha256Hex);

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
    bool RestoreIntoNewAttachment = false);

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

/// <summary>The decision. <c>Released</c> false carries a stable refusal code.</summary>
public sealed record DocumentContentReleaseDecision(
    bool Released,
    string? RefusalReasonCode,
    string? DocumentSecurityLevel,
    long? RegistrationRevision,
    long AuthorizationRevision,
    long CommittedContentRevision,
    Guid CorrelationId);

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

/// <summary>BL-DOCSEC-01 DS-1: the Authority's document-security routes (business workload credential plus the delegated user assertion).</summary>
public interface IDocumentSecurityAuthority
{
    Task<DocumentAttachmentIntentResult> RegisterDocumentIntentAsync(DelegatedUserContext user, RegisterDocumentIntentRequest request, CancellationToken cancellationToken);

    Task<DocumentAttachmentIntentState> BindDocumentIntentContentAsync(DelegatedUserContext user, BindDocumentIntentContentRequest request, CancellationToken cancellationToken);

    Task<DocumentAttachmentIntentState> AbandonDocumentIntentAsync(DelegatedUserContext user, AbandonDocumentIntentRequest request, CancellationToken cancellationToken);

    Task<DocumentContentReleaseDecision> AuthorizeDocumentContentReleaseAsync(DelegatedUserContext user, AuthorizeDocumentContentReleaseRequest request, CancellationToken cancellationToken);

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

        return ex.HttpStatusCode >= 500
            ? new BusinessException("AUTHORITY_UNAVAILABLE", 503, "the authorization authority is unavailable; try again shortly")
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

    /// <summary>The business error of a refused release (the Authority's stable code; never a document identity or level detail).</summary>
    public static BusinessException Refused(string? refusalReasonCode)
    {
        var code = string.IsNullOrWhiteSpace(refusalReasonCode) ? DocumentSecurityErrorCodes.DecisionUnavailable : refusalReasonCode;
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
