namespace EnterpriseForms.Contracts.Features;

// Phase C12 WP2/WP3 (docs/architecture/PHASE_C12_WP0_EXPORT_CENTER_PROPOSAL.md §3.2, §3.5, §3.6, §3.8.1, §3.9, §5): Export Center wire
// contracts. An export is never a search: a scope is a form or an explicit record list, never a value predicate (ADR-PB-004).

/// <summary>
/// The scope and options of an export. <c>ScopeKind</c> <c>Form</c> needs <c>FormDefinitionId</c>; <c>RecordList</c> needs 1..500
/// <c>FormRecordIds</c>. <c>SelectedFieldDefinitionIds</c> null means "all readable fields". <c>PresentationIanaTimeZoneId</c> is the IANA
/// zone of date-time values (offset-bearing ISO 8601), chosen by the client (default: the caller's effective zone).
/// </summary>
public sealed record ExportScopeRequest(
    string ExportIntent,
    string ExportFormat,
    string ScopeKind,
    Guid? FormDefinitionId,
    IReadOnlyList<Guid>? FormRecordIds,
    bool DocumentsIncluded,
    bool RelatedRecordsIncluded,
    IReadOnlyList<Guid>? SelectedFieldDefinitionIds,
    string PresentationIanaTimeZoneId,
    Guid? DataGovernanceGrantId = null,
    bool RecordHistoryIncluded = false);

/// <summary>Submission (<c>POST /exports</c>): the scope plus the synthetic Development/Testing step-up flag (PB-08 elsewhere).</summary>
public sealed record CreateExportRequest(
    string ExportIntent,
    string ExportFormat,
    string ScopeKind,
    Guid? FormDefinitionId,
    IReadOnlyList<Guid>? FormRecordIds,
    bool DocumentsIncluded,
    bool RelatedRecordsIncluded,
    IReadOnlyList<Guid>? SelectedFieldDefinitionIds,
    string PresentationIanaTimeZoneId,
    bool UseDevelopmentStepUp = false,
    Guid? DataGovernanceGrantId = null,
    bool RecordHistoryIncluded = false);

/// <summary>A field of the picker: readable in at least one in-scope record, with its classification badge (Authority-held).</summary>
public sealed record ExportPreviewField(Guid FieldDefinitionId, Guid FormDefinitionId, string FieldLabel, string FieldDataType, string FieldClassification, int RecordCount);

/// <summary>
/// Preview (no job, nothing decrypted): counts, the field picker and the document classification badges of the caller's own projection.
/// Document counts cover the current versions the caller can read (retained versions of full readers are added at generation).
/// </summary>
public sealed record ExportPreviewResponse(
    int RecordCount,
    int DocumentCount,
    long DocumentTotalBytes,
    IReadOnlyList<ExportPreviewField> Fields,
    IReadOnlyList<string> DocumentClassifications,
    IReadOnlyList<Guid> FormDefinitionIds,
    bool BoundsHold,
    int MaximumRecords,
    int MaximumDocuments,
    long MaximumArtifactBytes,
    bool Lossy,
    int ExcludedChallengedRecordCount = 0);

/// <summary>
/// One export job of the caller. Progress totals are the caller's own authorized set. <c>Paused</c> is not stored: the page shows it when
/// no session advances the job. <c>ManifestSha256</c> and <c>OrganizationId</c> are shown beside the signing-key fingerprint (§3.8.1).
/// BL-DOCSEC-01 DS-2a: <c>WithheldDocumentCount</c>, <c>WithheldDocuments</c> and <c>FullFidelity</c> are display hints the business
/// runtime keeps for the job card; they are <b>not authoritative</b>. The signed manifest (its <c>withheldDocuments</c> and
/// <c>fidelity</c>, re-verified by the Authority before it signed) is the evidence, and a download refuses a job whose hint differs from
/// it. The Authority checks its published withheld count against the job at publication. <c>WithheldDocuments</c> is returned only by the
/// single-export read (<c>GET /api/v1/exports/{id}</c>), at most <see cref="MaximumWithheldDocumentsInResponse"/> entries with
/// <c>WithheldDocumentsTruncated</c> set when there are more; list, page and command responses carry the count only.
/// </summary>
public sealed record ExportJobResponse(
    Guid ExportJobId,
    Guid OrganizationId,
    string ExportIntent,
    string ExportFormat,
    string ScopeKind,
    Guid? FormDefinitionId,
    bool DocumentsIncluded,
    bool RelatedRecordsIncluded,
    string PresentationIanaTimeZoneId,
    string ExportJobState,
    long JobRevision,
    int TotalRecordCount,
    int ProcessedRecordCount,
    int PublishedRecordCount,
    int CommittedPartCount,
    int ExportedDocumentCount,
    long ArtifactPlaintextBytes,
    string? ManifestSha256,
    string? LastErrorCode,
    bool Retryable,
    string? InvalidationReasonCode,
    DateTimeOffset CreatedOn,
    DateTimeOffset? GenerationDeadlineOn,
    DateTimeOffset? ScopeExpiresOn,
    DateTimeOffset? ReadyOn,
    DateTimeOffset? ExpiresOn,
    DateTimeOffset? TerminalOn,
    bool Lossy,
    Guid? DataGovernanceGrantId = null,
    bool RecordHistoryIncluded = false,
    int ExcludedChallengedRecordCount = 0,
    int WithheldDocumentCount = 0,
    IReadOnlyList<ExportWithheldDocumentResponse>? WithheldDocuments = null,
    bool FullFidelity = false,
    bool WithheldDocumentsTruncated = false)
{
    /// <summary>The most withheld document versions a single-export read returns (the count is always complete).</summary>
    public const int MaximumWithheldDocumentsInResponse = 500;
}

/// <summary>
/// BL-DOCSEC-01 DS-2a: one document version the export withheld (identifiers and the reason code only; never a file name, label or value).
/// The signed manifest is the evidence; this list is the requester's view of it. <c>WithheldReasonCode</c> is <c>DOCUMENT_PIN_REQUIRED</c>.
/// </summary>
public sealed record ExportWithheldDocumentResponse(Guid FormRecordId, Guid FileAttachmentId, int VersionNumber, string WithheldReasonCode);

public sealed record ExportJobPageResponse(IReadOnlyList<ExportJobResponse> Items, string? NextCursor);

/// <summary>
/// One advance step (the app-shell runner, file-transfer lane). <c>ResumeInThisSession</c> rebinds the job to this session at the
/// Authority (step-up); without it, a step from a session other than the current binding is 409 <c>EXPORT_RESUME_REQUIRED</c>.
/// </summary>
public sealed record AdvanceExportRequest(bool ResumeInThisSession = false, bool UseDevelopmentStepUp = false);

/// <summary>A single-use Authority download authorization (5 minutes, bound to this session) for <c>GET /exports/{id}/content</c>.</summary>
public sealed record CreateExportDownloadAuthorizationRequest(bool UseDevelopmentStepUp = false);

public sealed record ExportDownloadAuthorizationResponse(Guid DownloadAuthorizationId, DateTimeOffset ExpiresOn);

/// <summary>
/// <c>manifest.signature.json</c> (§3.8.1): assembled from the Authority-held statement and signature. Only <c>StatementBase64</c> is
/// signed; <c>Statement</c> is a parsed copy marked non-authoritative. Key name and version equal the statement's.
/// </summary>
public sealed record ExportManifestSignatureDocument(
    string StatementBase64,
    ExportManifestStatementCopy Statement,
    bool StatementCopyIsAuthoritative,
    string Algorithm,
    string SigningKeyName,
    int SigningKeyVersion,
    string SignatureBase64);

public sealed record ExportManifestStatementCopy(
    string Domain,
    Guid OrganizationId,
    Guid ExportJobId,
    Guid ExportAuthorizationId,
    Guid RequestedByUserId,
    string RecordSetDigest,
    string ManifestSha256,
    string? ContentSha256,
    string ArtifactPartsDigest,
    string Intent,
    string Format,
    DateTimeOffset PublishedOn);

public sealed record ExportSigningKeyResponse(string KeyName, int KeyVersion, string SubjectPublicKeyInfoBase64, string Sha256Fingerprint, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, bool CurrentSigningKey);

public sealed record ExportSigningKeysResponse(string Algorithm, string Domain, bool SigningAvailable, IReadOnlyList<ExportSigningKeyResponse> Keys);

// ---------------------------------------------------------------- Phase C17 (OD-AI-15): data-governance grants

/// <summary>
/// Request a data-governance grant (OrganizationOwner, step-up) for a <c>FullTenantAuthorized</c> or <c>MigrationPackage</c> export.
/// <c>GrantScopeKind</c> <c>Organization</c> or <c>Form</c> (with <c>FormDefinitionId</c>); <c>TargetOrganizationId</c> and
/// <c>RecordHistoryIncluded</c> are MigrationPackage options; the reason is 10..500 characters.
/// </summary>
public sealed record CreateDataGovernanceGrantRequest(
    string ExportIntent,
    string GrantScopeKind,
    Guid? FormDefinitionId,
    Guid? TargetOrganizationId,
    bool RecordHistoryIncluded,
    string GrantRequestReason,
    bool UseDevelopmentStepUp = false);

/// <summary>Approve, approve as the target organization, reject, withdraw or revoke (step-up where the Authority requires it).</summary>
public sealed record DecideDataGovernanceGrantRequest(bool UseDevelopmentStepUp = false);

/// <summary>One grant: who requested and approved it are shown by display name only when the caller's organization knows them.</summary>
public sealed record DataGovernanceGrantResponse(
    Guid DataGovernanceGrantId,
    Guid OrganizationId,
    string ExportIntent,
    string GrantScopeKind,
    Guid? FormDefinitionId,
    Guid? TargetOrganizationId,
    bool RecordHistoryIncluded,
    string GrantRequestReason,
    string? RequestedByDisplayName,
    DateTimeOffset GrantRequestedOn,
    DateTimeOffset GrantExpiresOn,
    string GrantStatus,
    string? ApprovedByDisplayName,
    DateTimeOffset? GrantDecidedOn,
    bool TargetApproved,
    Guid? ExecutedExportJobId,
    DateTimeOffset? GrantExecutedOn,
    DateTimeOffset? GrantRevokedOn,
    bool IsCallerRequester,
    bool CanDecide,
    bool CanApproveAsTarget,
    bool CanRevoke,
    bool CanWithdraw);

public sealed record DataGovernanceGrantListResponse(IReadOnlyList<DataGovernanceGrantResponse> Items);
