namespace AuthorizationAuthority.Contracts.V1;

// Phase C12 WP1 (WP-0 §3.3, §3.4, §3.8.1) — the export-authorization service. Private internal contract: business workload credential
// plus the delegated user assertion (revoke also accepts the business workload alone). No call is a security command and no call
// changes the organization authorization revision. The manifest.json contract and the signed statement are defined in the shared
// EnterpriseForms.Integrity.Exports namespace (ExportManifestV1, ExportManifestStatementV1), used by both the Authority and the
// business runtime; see docs/dynamic-forms/export-manifest-seal-format.md.

/// <summary>Resolve modes: <c>Preview</c> persists nothing; <c>Submit</c> creates the authorization; <c>Resume</c> rebinds it to the calling session.</summary>
public static class ExportResolveModes
{
    public const string Preview = "Preview";
    public const string Submit = "Submit";
    public const string Resume = "Resume";
}

/// <summary>
/// One export scope as the caller requested it (the Authority resolves it from its own facts only). <c>ScopeKind</c> <c>Form</c> needs
/// <c>FormDefinitionId</c>; <c>RecordList</c> needs 1..500 distinct <c>FormRecordIds</c>. <c>SelectedFieldDefinitionIds</c> null means
/// "all readable fields". The selection, options and time zone are bound by the scope digest. <c>ExportJobId</c> is required for
/// Submit and Resume (the business fixes it before the first call); <c>StepUpEvidence</c> is required for Submit and Resume.
/// </summary>
public sealed record ExportScopeRequest(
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
    bool RecordHistoryIncluded = false)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", SessionDigestBase64 = ").Append(SessionDigestBase64)
            .Append(", Mode = ").Append(Mode)
            .Append(", ExportJobId = ").Append(ExportJobId)
            .Append(", ExportIntent = ").Append(ExportIntent)
            .Append(", ExportFormat = ").Append(ExportFormat)
            .Append(", ScopeKind = ").Append(ScopeKind)
            .Append(", FormDefinitionId = ").Append(FormDefinitionId)
            .Append(", FormRecordIds = ").Append(FormRecordIds)
            .Append(", RelatedRecordsIncluded = ").Append(RelatedRecordsIncluded)
            .Append(", DocumentsIncluded = ").Append(DocumentsIncluded)
            .Append(", SelectedFieldDefinitionIds = ").Append(SelectedFieldDefinitionIds)
            .Append(", PresentationIanaTimeZoneId = ").Append(PresentationIanaTimeZoneId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", DataGovernanceGrantId = ").Append(DataGovernanceGrantId)
            .Append(", RecordHistoryIncluded = ").Append(RecordHistoryIncluded);
        return true;
    }
}

/// <summary>A resolved record: its Authority-bound form, current committed operation and revision, and (children) its Authority parent.</summary>
public sealed record ExportResolvedRecord(Guid FormRecordId, Guid FormDefinitionId, Guid CommittedOperationId, long CommittedContentRevision, Guid? ParentFormRecordId);

/// <summary>
/// An Authority-held field classification (latest registered published version of the form); the manifest must state the same type and
/// classification. Labels are not returned (the business shows its own layout label, for readable fields only).
/// </summary>
public sealed record ExportFieldClassification(Guid FormDefinitionId, Guid FieldDefinitionId, string FieldDataType, string FieldClassification, string ProtectionMode);

/// <summary>The Authority's resolution. <c>ExportAuthorizationId</c> is null for Preview.</summary>
public sealed record ExportScopeResolution(
    string Mode,
    Guid? ExportAuthorizationId,
    Guid? ExportJobId,
    IReadOnlyList<ExportResolvedRecord> Records,
    IReadOnlyList<Guid> FormDefinitionIds,
    IReadOnlyList<ExportFieldClassification> Fields,
    string ScopeDigestHex,
    string RecordSetDigestHex,
    DateTimeOffset? ScopeExpiresOn,
    DateTimeOffset? GenerationDeadlineOn,
    long AuthorizationRevision,
    Guid CorrelationId,
    int ExcludedChallengedRecordCount = 0);

/// <summary>
/// Body of the generation, publication and published-read check routes. The check purpose is the route the caller chose (one route per
/// purpose; CodeQL alert #10 remediation on the C-168 precedent), never a body value: a body cannot select or widen the check it receives.
/// </summary>
public sealed record ExportAuthorizationCheckRequest(Guid OrganizationId, string SessionDigestBase64);

/// <summary>Body of the download check route only: the consumed single-use download authorization the re-check is bound to.</summary>
public sealed record ExportDownloadCheckRequest(Guid OrganizationId, string SessionDigestBase64, Guid ExportDownloadAuthorizationId);

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): body of the retained-version inventory route of a governance export (generation binding): one
/// resolved record at its exported committed operation.
/// </summary>
public sealed record ExportRetainedVersionInventoryRequest(Guid OrganizationId, string SessionDigestBase64, Guid FormRecordId, Guid CommittedOperationId);

/// <summary>
/// One retained document version the export must carry (included or, for a Protected document, withheld) and the latest accepted earlier
/// commit that carries it. <paramref name="RemovedFromHead"/> (review M1): the attachment is no longer on the exported head (soft-deleted
/// or unlinked); the version is carried and classified <c>RemovedFromHead</c>.
/// </summary>
public sealed record ExportRetainedDocumentVersion(Guid FileAttachmentId, int VersionNumber, Guid SourceCommittedOperationId, long SourceContentRevision, bool RemovedFromHead = false);

/// <summary>One earlier accepted revision a MigrationPackage with record history must carry.</summary>
public sealed record ExportHistoryRevisionReference(long ContentRevision, Guid CommittedOperationId);

/// <summary>
/// WP-D: the Authority's expected inventory of one record of a governance export, from Authority state only: the current version of each
/// attachment of the exported head, every retained version (accepted on an attachment leaf of an earlier commit, not disposed by an
/// approved retention purge), every non-disposed accepted version of an attachment no longer on the head (review M1) and, with record history, exactly the earlier revisions the package must carry (newest first kept, ascending).
/// </summary>
public sealed record ExportRetainedVersionInventory(
    Guid FormRecordId,
    Guid CommittedOperationId,
    long ContentRevision,
    IReadOnlyList<ExportRetainedDocumentVersion> RetainedVersions,
    IReadOnlyList<ExportHistoryRevisionReference> HistoryRevisions,
    Guid CorrelationId);

/// <summary>One committed artifact part (sequence from 1, attempt id, SHA-256 of its ciphertext, lower-case hex).</summary>
public sealed record ExportArtifactPart(int PartSequence, Guid PartAttemptId, string CiphertextSha256Hex);

/// <summary>
/// The Authority-held publication: digests, part list, the canonical statement and its ES256 signature. BL-DOCSEC-01 DS-2a:
/// <c>WithheldDocumentCount</c> is the number of withheld document versions the Authority re-verified in the signed manifest (zero when
/// nothing is withheld); the business runtime compares its job hint with it.
/// </summary>
public sealed record ExportPublication(
    string ManifestSha256Hex,
    string RecordSetDigestHex,
    string ArtifactPartsDigestHex,
    string? ContentSha256Hex,
    IReadOnlyList<ExportArtifactPart> Parts,
    string StatementBase64,
    string SignatureBase64,
    string Algorithm,
    string SigningKeyName,
    int SigningKeyVersion,
    DateTimeOffset PublishedOn,
    DateTimeOffset ArtifactExpiresOn,
    int WithheldDocumentCount = 0);

/// <summary>A successful Check (every refusal is an error). <c>Publication</c> is present once bound.</summary>
public sealed record ExportAuthorizationCheckResult(
    Guid ExportAuthorizationId,
    Guid ExportJobId,
    string RecordSetDigestHex,
    DateTimeOffset? ScopeExpiresOn,
    DateTimeOffset GenerationDeadlineOn,
    DateTimeOffset? ArtifactExpiresOn,
    long AuthorizationRevision,
    ExportPublication? Publication,
    Guid CorrelationId,
    Guid? DataGovernanceGrantId = null);

/// <summary>Bind publication: the exact manifest.json bytes, the committed part list and (CSV only) the CSV content digest.</summary>
public sealed record BindExportPublicationRequest(Guid OrganizationId, string SessionDigestBase64, string ManifestBase64, IReadOnlyList<ExportArtifactPart> Parts, string? ContentSha256Hex = null);

public sealed record IssueExportDownloadRequest(Guid OrganizationId, string SessionDigestBase64, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", SessionDigestBase64 = ").Append(SessionDigestBase64)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

public sealed record ExportDownloadAuthorizationIssued(Guid ExportDownloadAuthorizationId, Guid ExportAuthorizationId, DateTimeOffset ExpiresOn, Guid CorrelationId);

public sealed record ConsumeExportDownloadRequest(Guid OrganizationId, string SessionDigestBase64);

/// <summary>A consumed download authorization: the Authority-held publication the server must verify before the first byte.</summary>
public sealed record ExportDownloadAdmission(
    Guid ExportDownloadAuthorizationId,
    Guid ExportAuthorizationId,
    Guid ExportJobId,
    DateTimeOffset ConsumedOn,
    DateTimeOffset? ScopeExpiresOn,
    long AuthorizationRevision,
    ExportPublication Publication,
    Guid CorrelationId);

/// <summary>Revoke by authorization id or by job id (exactly one). Revoke-only: nothing is ever granted or restored through it.</summary>
public sealed record RevokeExportAuthorizationRequest(Guid OrganizationId, Guid? ExportAuthorizationId, Guid? ExportJobId, string ReasonCode);

public sealed record ExportAuthorizationRevocation(Guid ExportAuthorizationId, Guid ExportJobId, DateTimeOffset RevokedOn, string ReasonCode, bool AlreadyRevoked, Guid CorrelationId);

/// <summary>A pinned export seal key (from Authority configuration only) with its SHA-256 fingerprint and validity window.</summary>
public sealed record ExportSigningKey(string KeyName, int KeyVersion, string SubjectPublicKeyInfoBase64, string Sha256FingerprintHex, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, bool CurrentSigningKey);

public sealed record ExportSigningKeys(string Algorithm, string Domain, bool SigningAvailable, IReadOnlyList<ExportSigningKey> Keys);

// ---------------------------------------------------------------- Phase C17 (OD-AI-15): data-governance grants

/// <summary>
/// Request a data-governance grant for a <c>FullTenantAuthorized</c> or <c>MigrationPackage</c> export (OrganizationOwner, step-up).
/// <c>GrantScopeKind</c> <c>Organization</c> or <c>Form</c> (with <c>FormDefinitionId</c>); <c>TargetOrganizationId</c> only for a
/// cross-organization MigrationPackage; reason 10..500 characters.
/// </summary>
public sealed record RequestDataGovernanceGrantRequest(
    Guid OrganizationId,
    string ExportIntent,
    string GrantScopeKind,
    Guid? FormDefinitionId,
    Guid? TargetOrganizationId,
    bool RecordHistoryIncluded,
    string GrantRequestReason,
    string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", ExportIntent = ").Append(ExportIntent)
            .Append(", GrantScopeKind = ").Append(GrantScopeKind)
            .Append(", FormDefinitionId = ").Append(FormDefinitionId)
            .Append(", TargetOrganizationId = ").Append(TargetOrganizationId)
            .Append(", RecordHistoryIncluded = ").Append(RecordHistoryIncluded)
            .Append(", GrantRequestReason = ").Append(GrantRequestReason)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>Approve, reject, withdraw or revoke: <c>OrganizationId</c> is the caller's organization (the target organization for a target approval).</summary>
public sealed record DecideDataGovernanceGrantRequest(Guid OrganizationId, string? StepUpEvidence = null, string? ReasonCode = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", ReasonCode = ").Append(ReasonCode);
        return true;
    }
}

/// <summary>One grant as the Authority holds it (no record content; requester and approvers are Authority user ids).</summary>
public sealed record DataGovernanceGrantState(
    Guid DataGovernanceGrantId,
    Guid OrganizationId,
    string ExportIntent,
    string GrantScopeKind,
    Guid? FormDefinitionId,
    Guid? TargetOrganizationId,
    bool RecordHistoryIncluded,
    string GrantRequestReason,
    Guid RequestedByUserId,
    DateTimeOffset GrantRequestedOn,
    DateTimeOffset GrantExpiresOn,
    string GrantStatus,
    Guid? ApprovedByUserId,
    DateTimeOffset? GrantDecidedOn,
    Guid? TargetApprovedByUserId,
    DateTimeOffset? TargetApprovedOn,
    Guid? ExecutedExportJobId,
    DateTimeOffset? GrantExecutedOn,
    DateTimeOffset? GrantRevokedOn,
    bool IsCallerRequester,
    bool CanDecide,
    bool CanApproveAsTarget,
    bool CanRevoke,
    long GrantRevision);

public sealed record DataGovernanceGrantList(Guid OrganizationId, IReadOnlyList<DataGovernanceGrantState> Items, Guid CorrelationId);
