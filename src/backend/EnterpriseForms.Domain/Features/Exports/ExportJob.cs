namespace EnterpriseForms.Domain.Features.Exports;

/// <summary>
/// Phase C12 WP2 (WP-0 §3.5, §3.6, §5): one personal export job. Untrusted business state (a hint): every step, publication and
/// download also asks the Authority, which holds the scope, record set, session binding, publication and download authorizations.
/// Holds identifiers, counts, codes and digests only — never values, labels or file names.
/// </summary>
public sealed class ExportJob
{
    public Guid ExportJobId { get; set; }

    public Guid TenantId { get; set; }

    public Guid RequestedByUserId { get; set; }

    public string ExportIntentName { get; set; } = ExportIntents.AuthorizedProjection;

    public string ExportFormatName { get; set; } = ExportFormats.JsonArchive;

    public string ExportScopeKindName { get; set; } = ExportScopeKinds.Form;

    public Guid? ScopeFormDefinitionId { get; set; }

    /// <summary>The caller's field selection as a JSON array of ids, or null for "all readable fields".</summary>
    public string? SelectedFieldDefinitionIds { get; set; }

    /// <summary>The explicit record list of the request as a JSON array (explicit-list scope only; ids the requester supplied).</summary>
    public string? RequestedFormRecordIds { get; set; }

    public bool DocumentsIncluded { get; set; }

    public bool RelatedRecordsIncluded { get; set; }

    /// <summary>Phase C17: the data-governance grant of a FullTenantAuthorized or MigrationPackage job (null for AuthorizedProjection).</summary>
    public Guid? DataGovernanceGrantId { get; set; }

    /// <summary>Phase C17: MigrationPackage with earlier accepted revisions.</summary>
    public bool RecordHistoryIncluded { get; set; }

    /// <summary>Phase C17: challenged records the Authority left out of a governance export (a count only).</summary>
    public int ExcludedChallengedRecordCount { get; set; }

    public bool IsGovernance => DataGovernanceGrantId is not null;

    public string PresentationIanaTimeZoneId { get; set; } = "Etc/UTC";

    public string? ScopeDigestHex { get; set; }

    public string? RecordSetDigestHex { get; set; }

    public string IdempotencyKeyText { get; set; } = string.Empty;

    public string RequestDigestHex { get; set; } = string.Empty;

    public Guid? AuthorityExportAuthorizationId { get; set; }

    public string ExportJobState { get; set; } = ExportJobStates.Admitted;

    public long JobRevisionNumber { get; set; } = 1;

    public string? JobLeaseOwnerText { get; set; }

    public DateTimeOffset? JobLeaseExpiresOn { get; set; }

    public int TotalRecordCount { get; set; }

    public int ProcessedRecordCount { get; set; }

    public int PublicationCursorNumber { get; set; }

    public int CommittedPartCount { get; set; }

    public long ArtifactPlaintextBytes { get; set; }

    public int ExportedDocumentCount { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: document versions the Authority's release decision withheld (a display hint; the signed manifest is the evidence).</summary>
    public int WithheldDocumentCount { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a: the withheld document versions as a JSON array of identifiers and the reason code (record, attachment, version,
    /// reason), or null when none. A hint for the requester's job view only; never values, labels or file names.
    /// </summary>
    public string? WithheldDocumentsJson { get; set; }

    public string? ManifestSha256Hex { get; set; }

    public string? LastErrorCode { get; set; }

    public int ConsecutiveFailureCount { get; set; }

    public string? InvalidationReasonCode { get; set; }

    public DateTimeOffset CreatedOn { get; set; }

    public DateTimeOffset? GenerationDeadlineOn { get; set; }

    public DateTimeOffset? ScopeExpiresOn { get; set; }

    public DateTimeOffset? ReadyOn { get; set; }

    public DateTimeOffset? ExpiresOn { get; set; }

    public DateTimeOffset? TerminalOn { get; set; }

    public DateTimeOffset JobModifiedOn { get; set; }
}

/// <summary>One record of the Authority-resolved set, in the Authority's order (a hint re-checked against the Authority record-set digest).</summary>
public sealed class ExportJobRecord
{
    public Guid ExportJobRecordId { get; set; }

    public Guid TenantId { get; set; }

    public Guid ExportJobId { get; set; }

    public Guid FormRecordId { get; set; }

    /// <summary>The Authority-bound form of the record.</summary>
    public Guid FormDefinitionId { get; set; }

    /// <summary>The Authority parent edge to another resolved record (related records only).</summary>
    public Guid? ParentFormRecordId { get; set; }

    public int RecordSequenceNumber { get; set; }

    public Guid ExportedCommittedOperationId { get; set; }

    public long ExportedContentRevision { get; set; }

    /// <summary>The committed data part that holds the record's entry (set when the record is processed).</summary>
    public Guid? ExportJobPartId { get; set; }
}

/// <summary>
/// One part attempt of the artifact: ciphertext only, under the organization's <c>export-artifact</c> key. The row is written
/// (pending) before the upload, committed with the step's progress, and purged (blob deleted, wrapped key erased) by the sweeper.
/// </summary>
public sealed class ExportJobPart
{
    public Guid ExportJobPartId { get; set; }

    public Guid TenantId { get; set; }

    public Guid ExportJobId { get; set; }

    public int PartSequenceNumber { get; set; }

    public Guid PartAttemptId { get; set; }

    /// <summary><see cref="ExportPartKinds"/>: what the part's framed entries are (records and documents, the step index, layouts, the manifest).</summary>
    public string PartContentKindName { get; set; } = ExportPartKinds.Entries;

    public string StorageObjectKey { get; set; } = string.Empty;

    /// <summary>The part's data key wrapped by the export-artifact key; null once purged (crypto-erasure, DR-11) or before the upload.</summary>
    public byte[]? WrappedDataKeyBytes { get; set; }

    public string? EncryptionKeyReference { get; set; }

    public long CiphertextByteLength { get; set; }

    public long PlaintextByteLength { get; set; }

    public string? PlaintextSha256Hex { get; set; }

    public string? CiphertextSha256Hex { get; set; }

    public DateTimeOffset PartCreatedOn { get; set; }

    public DateTimeOffset? PartCommittedOn { get; set; }

    public DateTimeOffset? PartPurgedOn { get; set; }
}

public static class ExportIntents
{
    public const string AuthorizedProjection = "AuthorizedProjection";
    public const string FullTenantAuthorized = "FullTenantAuthorized";
    public const string MigrationPackage = "MigrationPackage";
}

public static class ExportFormats
{
    public const string JsonArchive = "JsonArchive";
    public const string Csv = "Csv";

    public static readonly IReadOnlyList<string> All = [JsonArchive, Csv];
}

public static class ExportScopeKinds
{
    public const string Form = "Form";
    public const string RecordList = "RecordList";

    /// <summary>Phase C17: every record of the organization (governance intents with an Organization-scoped grant).</summary>
    public const string Organization = "Organization";

    public static readonly IReadOnlyList<string> All = [Form, RecordList];
}

public static class ExportPartKinds
{
    /// <summary>Framed record entries and document chunks.</summary>
    public const string Entries = "Entries";

    /// <summary>The step index (identities, digests and entry names of the records the step produced; never delivered).</summary>
    public const string Index = "Index";

    /// <summary>The layout entries written by the final publication step (JSON archive).</summary>
    public const string Layouts = "Layouts";

    /// <summary>The single last part: <c>manifest.json</c>.</summary>
    public const string Manifest = "Manifest";

    public static readonly IReadOnlyList<string> All = [Entries, Index, Layouts, Manifest];
}

/// <summary>
/// WP-0 §3.6: <c>Admitted → Generating → Publishing → Ready</c>; terminal <c>Cancelled</c>, <c>Failed</c>, <c>Invalidated</c>,
/// <c>Expired</c>. Forward-only (a database trigger enforces the same table); <c>Failed → Generating</c> through retry only.
/// </summary>
public static class ExportJobStates
{
    public const string Admitted = "Admitted";
    public const string Generating = "Generating";
    public const string Publishing = "Publishing";
    public const string Ready = "Ready";
    public const string Cancelled = "Cancelled";
    public const string Failed = "Failed";
    public const string Invalidated = "Invalidated";
    public const string Expired = "Expired";

    public static readonly IReadOnlyList<string> All = [Admitted, Generating, Publishing, Ready, Cancelled, Failed, Invalidated, Expired];

    /// <summary>The permitted state changes (a same-state update is always permitted for a non-terminal state).</summary>
    public static readonly IReadOnlyList<(string From, string To)> Transitions =
    [
        (Admitted, Generating), (Admitted, Failed), (Admitted, Cancelled), (Admitted, Invalidated), (Admitted, Expired),
        (Generating, Publishing), (Generating, Failed), (Generating, Cancelled), (Generating, Invalidated), (Generating, Expired),
        (Publishing, Ready), (Publishing, Failed), (Publishing, Cancelled), (Publishing, Invalidated), (Publishing, Expired),
        (Ready, Cancelled), (Ready, Invalidated), (Ready, Expired),
        (Failed, Generating),
    ];

    public static bool IsTerminal(string state) => state is Cancelled or Failed or Invalidated or Expired;

    /// <summary>Counted against the per-user limit of open jobs (WP-0 §3.6).</summary>
    public static bool IsOpen(string state) => state is Admitted or Generating or Publishing;

    public static bool CanTransition(string from, string to) =>
        (from == to && !IsTerminal(from)) || Transitions.Contains((from, to));
}

/// <summary>Invalidation reasons (codes only).</summary>
public static class ExportInvalidationReasons
{
    public const string AuthorizationChanged = "AUTHORIZATION_CHANGED";
    public const string ContentChanged = "CONTENT_CHANGED";
    public const string ScopeChanged = "SCOPE_CHANGED";
    public const string RecordSetMismatch = "RECORD_SET_MISMATCH";
    public const string ArtifactTampered = "ARTIFACT_TAMPERED";
    public const string ManifestRejected = "MANIFEST_REJECTED";
    public const string PublicationConflict = "PUBLICATION_CONFLICT";
}
