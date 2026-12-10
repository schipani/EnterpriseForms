namespace EnterpriseForms.Contracts.Features;

// Phase C13 WP2/WP3 (WP-0 §3.2, §5): the browser-facing /api/v1/imports contract. Identifiers, codes, counts and structural locations only:
// no response carries a source value, a source header text or a document file name.

/// <summary>Create an import job for a target form (Idempotency-Key required). The importer needs import_records and create_record.</summary>
public sealed record CreateImportRequest(Guid TargetFormDefinitionId);

/// <summary>A received source chunk (1-based; 4 MiB except the last).</summary>
public sealed record ImportSourceChunkReceiptResponse(Guid ImportJobId, int ChunkNumber, long ChunkBytes, IReadOnlyList<int> ReceivedChunkNumbers, bool AlreadyReceived);

/// <summary>Completes the source: exactly <paramref name="ChunkCount"/> chunks of <paramref name="SourceBytes"/> bytes in total.</summary>
public sealed record CompleteImportSourceRequest(int ChunkCount, long SourceBytes);

/// <summary>
/// One CSV column's mapping by index (headers are never sent back to the server): <c>Field</c> with a target field key, <c>DoNotImport</c>, or
/// <c>SourceRecordKey</c> (the optional duplicate-detection key; at most one).
/// </summary>
public sealed record ImportColumnMapping(int ColumnIndex, string Target, string? FieldKey = null);

/// <summary>
/// Parsing presets for CSV values: date order (<c>yyyy-MM-dd</c>, <c>dd/MM/yyyy</c>, <c>MM/dd/yyyy</c>), number style (<c>Invariant</c>,
/// <c>en-CA</c>, <c>fr-CA</c>, <c>de-DE</c>) and the IANA zone of local date-times. Ambiguous values are rejected, never guessed.
/// </summary>
public sealed record ImportParsingPresets(string DateFormat = "yyyy-MM-dd", string NumberFormat = "Invariant", string TimeZone = "Etc/UTC");

/// <summary>
/// The mapping (If-Match). CSV: every column listed once in <paramref name="Columns"/>. JSON and archives: values map by field key (JSON) or
/// field id (archive); every source key that does not name a target field must be listed in <paramref name="ExcludedSourceKeys"/> (field keys,
/// or field ids for an archive), or the dry run refuses with <c>MAPPING_INCOMPLETE</c>. <paramref name="ExcludeFieldsNotInTargetVersion"/>
/// excludes archive values of fields not placed in the current version (otherwise a row error <c>FIELD_NOT_IN_TARGET_VERSION</c>). Owner:
/// <c>User</c> (the importer) or <c>Team</c> with a team of which the importer is an active member (the Authority decides).
/// </summary>
public sealed record UpdateImportMappingRequest(
    IReadOnlyList<ImportColumnMapping>? Columns,
    IReadOnlyList<string>? ExcludedSourceKeys,
    bool ExcludeFieldsNotInTargetVersion,
    ImportParsingPresets? Presets,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    bool DuplicateDetection);

/// <summary>The explicit choice for each duplicate collision group (<c>Exclude</c> or <c>ImportAsNew</c>); never a silent merge.</summary>
public sealed record ImportDuplicateChoice(int CollisionGroup, string Choice);

public sealed record ResolveImportDuplicatesRequest(IReadOnlyList<ImportDuplicateChoice> Choices);

/// <summary>
/// Approve the dry run (step-up; If-Match). BL-DOCSEC-01 DS-2a (owner decision, review M1): a partial package
/// (<c>SourceWithheldDocumentCount</c> above zero) is approved only with <c>AcknowledgedPartialSourceManifestSha256Hex</c> equal to its
/// <c>SourceManifestSha256Hex</c> (422 <c>IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED</c>); the Authority keeps the acknowledgement with the
/// approval and every execution step requires it. Ignored for a complete source.
/// </summary>
public sealed record ApproveImportRequest(bool UseDevelopmentStepUp = false, string? AcknowledgedPartialSourceManifestSha256Hex = null);

/// <summary>Rebind the approval to this session after a new sign-in (step-up).</summary>
public sealed record RebindImportRequest(bool UseDevelopmentStepUp = false);

/// <summary>Advance one bounded step (session-driven; processing pauses when every tab of the importer is closed).</summary>
public sealed record AdvanceImportRequest();

/// <summary>Structural issue of one item: a code with target field keys and source column indexes; never a value.</summary>
public sealed record ImportRowIssueResponse(int RowNumber, string ItemPath, string Outcome, IReadOnlyList<string> Codes, IReadOnlyList<string> FieldKeys, IReadOnlyList<int> ColumnIndexes);

/// <summary>A duplicate collision group: its ordinal, kind (<c>Ledger</c>, <c>WithinSource</c>, <c>SourceReupload</c>), the rows by number and the recorded choice.</summary>
public sealed record ImportCollisionGroupResponse(int CollisionGroup, string CollisionKind, IReadOnlyList<int> RowNumbers, string? Choice);

/// <summary>
/// An import job as its requester sees it. <c>RetryAfterMilliseconds</c> is set only on an advance answer that did no work because the organization's import pacing budget is spent
/// (WP-0 §3.6, §8; second AI review B6): the runner waits that long before the next step. Absent everywhere else.
/// <c>OutcomesProvisional</c> (WP-0 §3.14) is true for an approved import that ended while the Authority's evidence could not be read: its
/// counts, row outcomes and report are provisional (a record committed just before the end may show as not started) until the sweeper reads
/// the evidence and corrects them; false once they come from the evidence, and for every job that has not ended or was never approved.
/// <c>OutcomesCorrectionStopped</c> (third AI review minor 4) is true for a provisional import whose evidence failed an integrity verification
/// (a security incident was recorded): its outcomes are not corrected automatically. False otherwise.
/// <c>SourceWithheldDocumentCount</c>, <c>PartialSource</c> and <c>SourceManifestSha256Hex</c> (BL-DOCSEC-01 DS-2a review M1): the document
/// versions the archive's signed manifest withheld (Protected documents), whether the source is therefore a partial package, and the
/// manifest digest an approval must acknowledge. Display hints read from the dry run; the approval and every execution step decide from the
/// verified archive and the Authority's own publication, never from these values. A partial package's import is never complete.
/// </summary>
public sealed record ImportJobResponse(
    Guid ImportJobId,
    Guid OrganizationId,
    Guid TargetFormDefinitionId,
    Guid? TargetFormVersionId,
    string? SourceFormat,
    string ImportJobState,
    long ImportJobRevision,
    string ETag,
    long SourceBytes,
    IReadOnlyList<int> ReceivedChunkNumbers,
    int ItemCount,
    int ValidItemCount,
    int ErrorItemCount,
    int ExcludedItemCount,
    int DocumentEntryCount,
    int CommittedItemCount,
    int RegisteredOnlyItemCount,
    int NotStartedItemCount,
    int RejectedDocumentCount,
    int CommittedDocumentVersionCount,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    bool DuplicateDetectionEnabled,
    bool MappingConfigured,
    string? LastErrorCode,
    string? StateReasonCode,
    bool Retryable,
    DateTimeOffset CreatedOn,
    DateTimeOffset? DryRunCompletedOn,
    DateTimeOffset? ApprovedOn,
    DateTimeOffset? ExpiresOn,
    DateTimeOffset? TerminalOn,
    bool ProcessingPausesWhenTabsClosed,
    IReadOnlyList<string> AvailableReports,
    IReadOnlyList<ImportCollisionGroupResponse> CollisionGroups,
    IReadOnlyList<ImportRowIssueResponse> RowIssues,
    ImportSavedMappingResponse? SavedMapping = null,
    int? RetryAfterMilliseconds = null,
    bool OutcomesProvisional = false,
    bool OutcomesCorrectionStopped = false,
    int SourceWithheldDocumentCount = 0,
    bool PartialSource = false,
    string? SourceManifestSha256Hex = null);

/// <summary>
/// The job's saved mapping, returned to the importer only (a job of another user answers 404), so PG-076 can reopen the mapping step where it
/// was left. It is the stored structure, never source data: CSV columns by index with their target (no header text is stored or returned; the
/// browser reads the headers from the file again), archive exclusions as target field ids, the presets, the owner choice and duplicate
/// detection. JSON source keys that were marked Do not import are stored only as keyed MACs, so they are not returned; only their number is.
/// Absent in the job list and while no mapping is saved.
/// </summary>
public sealed record ImportSavedMappingResponse(
    IReadOnlyList<ImportColumnMapping>? Columns,
    IReadOnlyList<Guid> ExcludedFieldIds,
    int ExcludedSourceKeyCount,
    bool ExcludeFieldsNotInTargetVersion,
    ImportParsingPresets Presets,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    bool DuplicateDetection);

public sealed record ImportJobPageResponse(IReadOnlyList<ImportJobResponse> Jobs, string? NextCursor);

/// <summary>Security administrators: the users holding the form's record_importer relation (users only).</summary>
public sealed record RecordImportersResponse(Guid FormDefinitionId, IReadOnlyList<FormAccessSubjectResponse> Importers);

public sealed record UpdateRecordImportersRequest(IReadOnlyList<Guid>? GrantUserIds, IReadOnlyList<Guid>? RevokeUserIds, bool UseDevelopmentStepUp = false);

// Phase C16 (C13 WP-0 §18 R4, R14; OD-AI-10): the import operator workflow for Security Administrators and Organization Owners. Every
// decision (who may act, step-up, the two-person rule, expiry) is the Authority's; a release is executed from the Authority's evidence only.

/// <summary>The import operator page: ended imports that may still hold source keys, open and recent approvals, and the MAC key versions.</summary>
public sealed record ImportOperationsResponse(
    IReadOnlyList<UnresolvedImportJobResponse> UnresolvedJobs,
    IReadOnlyList<ImportOperatorApprovalResponse> Approvals,
    int CurrentMacKeyVersion,
    IReadOnlyList<ImportMacKeyVersionResponse> MacKeyVersions);

/// <summary>
/// An ended, approved import whose outcomes are provisional or whose duplicate ledger is not reconciled: it may hold up to
/// <c>ApprovedKeyedItemCount</c> source keys. <c>ReconciliationStopped</c>: its automatic reconciliation stopped on an integrity failure.
/// </summary>
public sealed record UnresolvedImportJobResponse(
    Guid ImportJobId,
    Guid TargetFormDefinitionId,
    string ImportJobState,
    DateTimeOffset? TerminalOn,
    bool DuplicateDetectionEnabled,
    bool OutcomesProvisional,
    bool LedgerUnreconciled,
    bool ReconciliationStopped,
    int EvidenceReconciliationAttemptCount,
    int? ApprovedKeyedItemCount);

public sealed record ImportOperatorApprovalResponse(
    Guid ImportOperatorApprovalId,
    string OperatorActionName,
    Guid? ImportJobId,
    int? ExpectedMacKeyVersion,
    Guid RequestedByUserId,
    string? RequestedByDisplayName,
    string ApprovalRequestReason,
    DateTimeOffset ApprovalRequestedOn,
    DateTimeOffset ApprovalExpiresOn,
    string ApprovalStatusName,
    Guid? DecidedByUserId,
    string? DecidedByDisplayName,
    DateTimeOffset? ApprovalDecidedOn,
    DateTimeOffset? ApprovalCompletedOn,
    int? CompletedMacKeyVersion,
    int? ReleasedLedgerEntryCount,
    bool IsCallerRequester);

/// <summary>A duplicate-ledger MAC key version (never key material); every version is kept while ledger entries use it.</summary>
public sealed record ImportMacKeyVersionResponse(int MacKeyVersion, DateTimeOffset MacKeyCreatedOn, bool IsCurrent);

/// <summary>Request a two-person release of an ended import's held source keys (step-up; reason 10..500 characters).</summary>
public sealed record RequestImportKeyReleaseRequest(string ApprovalRequestReason, bool UseDevelopmentStepUp = false);

/// <summary>Request a two-person rotation of the organization's duplicate-ledger MAC key (step-up; reason 10..500 characters).</summary>
public sealed record RequestImportMacKeyRotationRequest(string ApprovalRequestReason, bool UseDevelopmentStepUp = false);

/// <summary>Approve or reject (step-up, a different person than the requester), withdraw (the requester) or execute an approved action again.</summary>
public sealed record DecideImportOperatorApprovalRequest(bool UseDevelopmentStepUp = false);
