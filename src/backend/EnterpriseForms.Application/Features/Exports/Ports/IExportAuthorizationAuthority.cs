using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Features.Exports.Ports;

// Phase C12 WP1 (WP-0 §3.4): the business API's narrow port to the Authority export-authorization service. Every decision is the
// Authority's: scope resolution from its own facts, export_records (evaluated nowhere else), step-up, session binding, the once-only
// signed publication and single-use download authorizations. The business passes the user's assertion and its session digest and
// receives identifiers, digests, counts and the Authority-held statement and signature. DTOs mirror the private Authority contract
// (AuthorizationAuthority.Contracts.V1.ExportContracts, snake_case on the wire). The manifest.json contract and the signed statement
// are the shared EnterpriseForms.Integrity.Exports types (ExportManifestV1, ExportManifestStatementV1). No call changes any
// authorization revision.

/// <summary>Resolve modes (Authority <c>ExportResolveModes</c>).</summary>
public static class AuthorityExportResolveModes
{
    public const string Preview = "Preview";
    public const string Submit = "Submit";
    public const string Resume = "Resume";
}

/// <summary>Check purposes: the business client maps each to its own Authority check route (the purpose is never a wire value).</summary>
public static class AuthorityExportCheckPurposes
{
    public const string Generation = "Generation";
    public const string Publication = "Publication";
    public const string Download = "Download";
    public const string PublishedRead = "PublishedRead";
}

/// <summary>The Authority's export error codes (WP-0 §5); the business maps them unchanged.</summary>
public static class AuthorityExportErrorCodes
{
    public const string SelfGrantRefused = "EXPORT_SELF_GRANT_REFUSED";
    public const string IntentNotAvailable = "EXPORT_INTENT_NOT_AVAILABLE";
    public const string FormatNotAvailable = "EXPORT_FORMAT_NOT_AVAILABLE";
    public const string PermissionRequired = "EXPORT_PERMISSION_REQUIRED";
    public const string ScopeNotAvailable = "EXPORT_SCOPE_NOT_AVAILABLE";
    public const string ScopeTooLarge = "EXPORT_SCOPE_TOO_LARGE";
    public const string AuthorizationNotAvailable = "EXPORT_AUTHORIZATION_NOT_AVAILABLE";
    public const string ResumeRequired = "EXPORT_RESUME_REQUIRED";
    public const string AuthorizationRevoked = "EXPORT_AUTHORIZATION_REVOKED";
    public const string Expired = "EXPORT_EXPIRED";
    public const string ScopeChanged = "EXPORT_SCOPE_CHANGED";
    public const string NotReady = "EXPORT_NOT_READY";
    public const string PublicationConflict = "EXPORT_PUBLICATION_CONFLICT";
    public const string ManifestRejected = "EXPORT_MANIFEST_REJECTED";
    public const string DownloadAuthorizationInvalid = "EXPORT_DOWNLOAD_AUTHORIZATION_INVALID";
    public const string SessionInvalid = "EXPORT_SESSION_INVALID";
    public const string SealUnavailable = "EXPORT_MANIFEST_SEAL_UNAVAILABLE";
    public const string FieldNotExportable = "EXPORT_FIELD_NOT_EXPORTABLE";

    /// <summary>Phase C17: a governance intent without a usable data-governance grant (PB13-12).</summary>
    public const string DataGovernanceGrantRequired = "DATA_GOVERNANCE_GRANT_REQUIRED";

    /// <summary>BL-DOCSEC-01 DS-2a WP-D: an accepted attachment leaf has no version number (accepted before C10 WP8); completeness cannot be proven.</summary>
    public const string RetainedVersionEvidenceMissing = "RETAINED_VERSION_EVIDENCE_MISSING";

    /// <summary>BL-DOCSEC-01 DS-2a WP-D: the record's accepted history is longer than the configured retained-version bound.</summary>
    public const string RetainedVersionInventoryBoundExceeded = "RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED";

    /// <summary>BL-DOCSEC-01 DS-2a WP-D review M3: the retained-version inventory exceeds the configured publication work budget.</summary>
    public const string RetainedVersionInventoryBudgetExceeded = "RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED";
}

public sealed record AuthorityExportScopeRequest(
    Guid OrganizationId,
    string SessionDigestBase64,
    string Mode,
    Guid? ExportJobId,
    string ExportIntent,
    string ExportFormat,
    string ScopeKind,
    Guid? FormDefinitionId,
    IReadOnlyList<Guid>? FormRecordIds,
    bool RelatedRecordsIncluded,
    bool DocumentsIncluded,
    IReadOnlyList<Guid>? SelectedFieldDefinitionIds,
    string PresentationIanaTimeZoneId,
    string? StepUpEvidence = null,
    Guid? DataGovernanceGrantId = null,
    bool RecordHistoryIncluded = false);

public sealed record AuthorityExportResolvedRecord(Guid FormRecordId, Guid FormDefinitionId, Guid CommittedOperationId, long CommittedContentRevision, Guid? ParentFormRecordId);

public sealed record AuthorityExportFieldClassification(Guid FormDefinitionId, Guid FieldDefinitionId, string FieldDataType, string FieldClassification, string ProtectionMode);

public sealed record AuthorityExportScopeResolution(
    string Mode,
    Guid? ExportAuthorizationId,
    Guid? ExportJobId,
    IReadOnlyList<AuthorityExportResolvedRecord> Records,
    IReadOnlyList<Guid> FormDefinitionIds,
    IReadOnlyList<AuthorityExportFieldClassification> Fields,
    string ScopeDigestHex,
    string RecordSetDigestHex,
    DateTimeOffset? ScopeExpiresOn,
    DateTimeOffset? GenerationDeadlineOn,
    long AuthorizationRevision,
    Guid CorrelationId,
    int ExcludedChallengedRecordCount = 0);

public sealed record AuthorityExportCheckRequest(Guid OrganizationId, string SessionDigestBase64, string Purpose, Guid? ExportDownloadAuthorizationId = null);

public sealed record AuthorityExportArtifactPart(int PartSequence, Guid PartAttemptId, string CiphertextSha256Hex);

public sealed record AuthorityExportPublication(
    string ManifestSha256Hex,
    string RecordSetDigestHex,
    string ArtifactPartsDigestHex,
    string? ContentSha256Hex,
    IReadOnlyList<AuthorityExportArtifactPart> Parts,
    string StatementBase64,
    string SignatureBase64,
    string Algorithm,
    string SigningKeyName,
    int SigningKeyVersion,
    DateTimeOffset PublishedOn,
    DateTimeOffset ArtifactExpiresOn,
    int WithheldDocumentCount = 0);

public sealed record AuthorityExportCheckResult(
    Guid ExportAuthorizationId,
    Guid ExportJobId,
    string RecordSetDigestHex,
    DateTimeOffset? ScopeExpiresOn,
    DateTimeOffset GenerationDeadlineOn,
    DateTimeOffset? ArtifactExpiresOn,
    long AuthorizationRevision,
    AuthorityExportPublication? Publication,
    Guid CorrelationId,
    Guid? DataGovernanceGrantId = null);

public sealed record AuthorityBindExportPublicationRequest(Guid OrganizationId, string SessionDigestBase64, string ManifestBase64, IReadOnlyList<AuthorityExportArtifactPart> Parts, string? ContentSha256Hex = null);

public sealed record AuthorityIssueExportDownloadRequest(Guid OrganizationId, string SessionDigestBase64, string? StepUpEvidence = null);

public sealed record AuthorityExportDownloadAuthorizationIssued(Guid ExportDownloadAuthorizationId, Guid ExportAuthorizationId, DateTimeOffset ExpiresOn, Guid CorrelationId);

public sealed record AuthorityConsumeExportDownloadRequest(Guid OrganizationId, string SessionDigestBase64);

public sealed record AuthorityExportDownloadAdmission(
    Guid ExportDownloadAuthorizationId,
    Guid ExportAuthorizationId,
    Guid ExportJobId,
    DateTimeOffset ConsumedOn,
    DateTimeOffset? ScopeExpiresOn,
    long AuthorizationRevision,
    AuthorityExportPublication Publication,
    Guid CorrelationId);

public sealed record AuthorityRevokeExportRequest(Guid OrganizationId, Guid? ExportAuthorizationId, Guid? ExportJobId, string ReasonCode);

public sealed record AuthorityExportRevocation(Guid ExportAuthorizationId, Guid ExportJobId, DateTimeOffset RevokedOn, string ReasonCode, bool AlreadyRevoked, Guid CorrelationId);

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): a governance export asks the Authority which retained document versions (and, with record history,
/// which accepted revisions) one record must carry; the business never derives that set from its own staged rows.
/// </summary>
public sealed record AuthorityExportRetainedVersionInventoryRequest(Guid OrganizationId, string SessionDigestBase64, Guid FormRecordId, Guid CommittedOperationId);

/// <summary>
/// One retained (non-current, not disposed) document version and the accepted commit that last carried it. <paramref name="RemovedFromHead"/>
/// (review M1): a version of an attachment no longer on the exported head, carried and classified <c>RemovedFromHead</c>.
/// </summary>
public sealed record AuthorityExportRetainedDocumentVersion(Guid FileAttachmentId, int VersionNumber, Guid SourceCommittedOperationId, long SourceContentRevision, bool RemovedFromHead = false);

/// <summary>One accepted revision below the exported one that the record history must carry.</summary>
public sealed record AuthorityExportHistoryRevisionReference(long ContentRevision, Guid CommittedOperationId);

public sealed record AuthorityExportRetainedVersionInventory(
    Guid FormRecordId,
    Guid CommittedOperationId,
    long ContentRevision,
    IReadOnlyList<AuthorityExportRetainedDocumentVersion> RetainedVersions,
    IReadOnlyList<AuthorityExportHistoryRevisionReference> HistoryRevisions,
    Guid CorrelationId);

public sealed record AuthorityExportSigningKey(string KeyName, int KeyVersion, string SubjectPublicKeyInfoBase64, string Sha256FingerprintHex, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, bool CurrentSigningKey);

public sealed record AuthorityExportSigningKeys(string Algorithm, string Domain, bool SigningAvailable, IReadOnlyList<AuthorityExportSigningKey> Keys);

public interface IExportAuthorizationAuthority
{
    /// <summary>Preview (nothing persisted), Submit (step-up; creates the authorization) or Resume (step-up; rebinds to this session).</summary>
    Task<AuthorityExportScopeResolution> ResolveAsync(DelegatedUserContext user, AuthorityExportScopeRequest request, CancellationToken cancellationToken);

    Task<AuthorityExportCheckResult> CheckAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityExportCheckRequest request, CancellationToken cancellationToken);

    /// <summary>Sends the exact manifest.json bytes and the committed part list; returns the Authority-held statement and ES256 signature.</summary>
    Task<AuthorityExportPublication> BindPublicationAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityBindExportPublicationRequest request, CancellationToken cancellationToken);

    Task<AuthorityExportDownloadAuthorizationIssued> IssueDownloadAuthorizationAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityIssueExportDownloadRequest request, CancellationToken cancellationToken);

    Task<AuthorityExportDownloadAdmission> ConsumeDownloadAuthorizationAsync(DelegatedUserContext user, Guid exportAuthorizationId, Guid exportDownloadAuthorizationId, AuthorityConsumeExportDownloadRequest request, CancellationToken cancellationToken);

    /// <summary>Revoke as the requester (cancel). Revoke-only.</summary>
    Task<AuthorityExportRevocation> RevokeAsync(DelegatedUserContext user, AuthorityRevokeExportRequest request, CancellationToken cancellationToken);

    /// <summary>Revoke as the business workload alone (invalidation, expiry). Revoke-only: nothing can be granted this way.</summary>
    Task<AuthorityExportRevocation> RevokeAsWorkloadAsync(AuthorityRevokeExportRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D (C-255): the retained-version inventory of one record of a governance export (read-only; generation-check
    /// preconditions apply). 422 <c>RETAINED_VERSION_EVIDENCE_MISSING</c> for a legacy leaf without a version number; 409 when the record's
    /// accepted content changed; 423 when the accepted history is inconsistent or the record quarantined.
    /// </summary>
    Task<AuthorityExportRetainedVersionInventory> GetRetainedVersionInventoryAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityExportRetainedVersionInventoryRequest request, CancellationToken cancellationToken);

    /// <summary>The Authority's pinned export seal keys with fingerprints and validity windows.</summary>
    Task<AuthorityExportSigningKeys> GetSigningKeysAsync(CancellationToken cancellationToken);
}
