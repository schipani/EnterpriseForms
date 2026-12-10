namespace EnterpriseForms.Domain.Features.Imports;

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.3–§3.6, §3.12, §5): one personal import job. Untrusted business state (a hint): every dry run, approval, step
/// and report also asks the Authority, which holds the approved item set, the bound digests, the session binding and the evidence. Holds
/// identifiers, counts, codes and keyed digests only — never source values, labels, headers or file names.
/// </summary>
public sealed class ImportJob
{
    public Guid ImportJobId { get; set; }

    public Guid TenantId { get; set; }

    public Guid RequestedByUserId { get; set; }

    public Guid TargetFormDefinitionId { get; set; }

    /// <summary>The target form's current published version, bound at the dry run (OD-C13-8: current version only).</summary>
    public Guid? TargetFormVersionId { get; set; }

    /// <summary><see cref="ImportSourceFormats"/>; identified from content at source completion (null before).</summary>
    public string? ImportSourceFormat { get; set; }

    public string ImportJobState { get; set; } = ImportJobStates.Created;

    public long ImportJobRevision { get; set; } = 1;

    /// <summary>SHA-256 (hex) of the caller's Idempotency-Key (the key itself is not stored).</summary>
    public string IdempotencyKeyDigest { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) of the canonical creation request (a replay with another body is refused).</summary>
    public string RequestDigestHex { get; set; } = string.Empty;

    /// <summary>The source re-upload digest: HMAC under the organization's import-duplicate-mac key (§3.3, review 2 M5); never an unkeyed digest.</summary>
    public string? SourceKeyedDigestHex { get; set; }

    /// <summary>The duplicate-MAC key version <see cref="SourceKeyedDigestHex"/> was computed under.</summary>
    public int? SourceDigestMacKeyVersion { get; set; }

    public long SourceByteLength { get; set; }

    public int ReceivedPartCount { get; set; }

    /// <summary>The parts digest (§3.3): sequence, attempt and ciphertext SHA-256 of every committed source part, and their count.</summary>
    public string? PartsDigestHex { get; set; }

    /// <summary>The canonical mapping, presets, exclusions and owner choice (JSON; no source values, headers by index only).</summary>
    public string? MappingConfigurationJson { get; set; }

    public string? DryRunDigestHex { get; set; }

    /// <summary>The validator rule-set version the dry run used (part of the dry-run digest).</summary>
    public int ValidatorRuleSetVersion { get; set; }

    /// <summary>The job seed (32 random bytes) sealed under <c>import-staging</c> with object kind <c>JobSeed</c>; null once erased.</summary>
    public byte[]? SealedJobSeedBytes { get; set; }

    /// <summary>The seed's wrapped data key (import-staging purpose); null once erased.</summary>
    public byte[]? JobSeedWrappedKeyBytes { get; set; }

    public string? JobSeedKeyReference { get; set; }

    /// <summary>The seed's attempt id (the data key identifier of its seal).</summary>
    public Guid? JobSeedAttemptId { get; set; }

    /// <summary>SHA-256 (hex) of the sealed seed bytes, bound in the Authority at approval.</summary>
    public string? JobSeedDigestHex { get; set; }

    public Guid? AuthorityImportAuthorizationId { get; set; }

    /// <summary><c>User</c> or <c>Team</c> (the importer, or one team of which the importer is an active member; the Authority decides).</summary>
    public string OwnerSubjectKind { get; set; } = ImportOwnerSubjectKinds.User;

    public Guid? OwnerTeamId { get; set; }

    public bool DuplicateDetectionEnabled { get; set; }

    /// <summary>The explicit per-group duplicate choices (JSON; collision group ordinals and the choice; no source keys).</summary>
    public string? DuplicateResolutionJson { get; set; }

    public string? JobLeaseOwnerText { get; set; }

    public DateTimeOffset? JobLeaseExpiresOn { get; set; }

    /// <summary>
    /// The attempt number of the current registration batch (part of its idempotency key, review 2 M1): counted up for each refused attempt
    /// and back to 0 when a batch is effective, so it stays within the Authority's 1..1000 (AI review m3).
    /// </summary>
    public int RegistrationAttemptNumber { get; set; }

    /// <summary>
    /// The end of this job's latest pacing reservation (§3.6, §8: at most 5 records per second per organization; AI review M8). The
    /// organization's horizon is the latest of these over its jobs, read under the organization's import lock.
    /// </summary>
    public DateTimeOffset? PacingReservedUntil { get; set; }

    public int ItemCount { get; set; }

    public int ValidItemCount { get; set; }

    public int ErrorItemCount { get; set; }

    public int ExcludedItemCount { get; set; }

    public int DocumentEntryCount { get; set; }

    /// <summary>Evidence-derived counts (GetImportEvidence; never business row hints).</summary>
    public int CommittedItemCount { get; set; }

    public int RegisteredOnlyItemCount { get; set; }

    public int NotStartedItemCount { get; set; }

    public int RejectedDocumentCount { get; set; }

    public int CommittedDocumentVersionCount { get; set; }

    public string? LastErrorCode { get; set; }

    /// <summary>The reason of a pause, stale, failure or quarantine (a code).</summary>
    public string? StateReasonCode { get; set; }

    public int ConsecutiveFailureCount { get; set; }

    public DateTimeOffset CreatedOn { get; set; }

    public DateTimeOffset? DryRunCompletedOn { get; set; }

    public DateTimeOffset? ApprovedOn { get; set; }

    /// <summary>The Authority approval expiry (24 h, one rebind extension), or the abandonment deadline before approval.</summary>
    public DateTimeOffset? ExpiresOn { get; set; }

    public DateTimeOffset? TerminalOn { get; set; }

    /// <summary>When source parts, reports and the sealed seed were crypto-erased by the sweeper.</summary>
    public DateTimeOffset? ArtifactsErasedOn { get; set; }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4): set once when the duplicate ledger holds the entry of every record the Authority's evidence shows
    /// committed by this import (written from the MACs stored on the rows at approval, never from the source). Until then the sweeper keeps
    /// reconciling the terminal job from Authority evidence, independently of artifact erasure.
    /// </summary>
    public DateTimeOffset? LedgerReconciledOn { get; set; }

    /// <summary>
    /// Late outcome reconciliation (WP-0 §3.6, §3.14): set once, on an approved terminal job, when its row outcomes, counts and execution report
    /// were derived from the Authority's complete evidence — when the job ended, or later by the sweeper when it ended without readable evidence
    /// (an Authority outage at the stop). Until then the job's outcomes are provisional (the job API says so) and the sweeper reads the evidence
    /// again; the guard permits exactly one evidence-driven correction of a terminal job's counts, in the update that sets this marker.
    /// </summary>
    public DateTimeOffset? OutcomeEvidenceReadOn { get; set; }

    /// <summary>
    /// Duplicate-ledger review correction (minor 1): the number of approved items that carry a source record key, set once at approval with
    /// their stored MACs (the approval binding keeps it). Every ledger reconciliation that reads every row (a step, the job's end, the sweeper)
    /// checks that exactly this many rows hold a MAC; a mismatch is an integrity failure and the ledger is not marked reconciled.
    /// </summary>
    public int? ApprovedKeyedItemCount { get; set; }

    /// <summary>
    /// Duplicate-ledger review correction (M3; third AI review minor 8: renamed, it counts both reconciliations): the sweeper's failed attempts
    /// to reconcile this terminal job from the Authority's evidence (its duplicate ledger and/or its provisional outcomes), counted up (never
    /// down); the sweeper takes the least recently attempted jobs first, so a job that keeps failing never blocks the others.
    /// </summary>
    public int EvidenceReconciliationAttemptCount { get; set; }

    /// <summary>When the sweeper last failed to reconcile this terminal job from the Authority's evidence (null: no failed attempt).</summary>
    public DateTimeOffset? EvidenceReconciliationAttemptedOn { get; set; }

    /// <summary>
    /// Third AI review minor 4 (WP-0 §3.14): set once, on an approved terminal job, when its evidence reconciliation stopped because of an
    /// integrity failure (the Authority's evidence is not the job's, or the job's stored duplicate-ledger evidence is not whole), at the job's
    /// end or by the sweeper; an integrity incident was recorded then. It is not an outage: the sweeper does not retry it (one incident, not one
    /// per sweep), its outcomes, if still provisional, are never corrected automatically, and its duplicate ledger stays unreconciled, so its
    /// rows keep blocking their source keys for other imports (fail closed) until an operator resolves the incident.
    /// </summary>
    public DateTimeOffset? EvidenceReconciliationStoppedOn { get; set; }

    public DateTimeOffset JobModifiedOn { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1: the document versions the archive's signed manifest withheld, read at the dry run (0 for CSV, JSON and
    /// complete archives). A display hint: the approval and execution decide from the verified archive and the Authority.
    /// </summary>
    public int SourceWithheldDocumentCount { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a review M1: the archive's signed manifest digest (the value a partial package's approval acknowledges); a display hint.</summary>
    public string? SourceManifestSha256Hex { get; set; }
}

/// <summary>
/// One encrypted object of a job: a source part (4 MiB plaintext chunks, the last shorter) or a report. Ciphertext only, under the
/// organization's <c>import-staging</c> key with the object kind in the AAD; written pending before the upload, committed after it, and purged
/// (blob deleted, wrapped key erased) by the sweeper.
/// </summary>
public sealed class ImportJobPart
{
    public Guid ImportJobPartId { get; set; }

    public Guid TenantId { get; set; }

    public Guid ImportJobId { get; set; }

    /// <summary><see cref="ImportPartKinds"/>.</summary>
    public string PartContentKindName { get; set; } = ImportPartKinds.SourcePart;

    /// <summary>Reports only: <see cref="ImportReportKinds"/>.</summary>
    public string? ReportKindName { get; set; }

    public int PartSequenceNumber { get; set; }

    public Guid PartAttemptId { get; set; }

    public string StorageObjectKey { get; set; } = string.Empty;

    public byte[]? WrappedDataKeyBytes { get; set; }

    public string? EncryptionKeyReference { get; set; }

    public long CiphertextByteLength { get; set; }

    public long PlaintextByteLength { get; set; }

    public string? CiphertextSha256Hex { get; set; }

    public DateTimeOffset PartCreatedOn { get; set; }

    public DateTimeOffset? PartCommittedOn { get; set; }

    public DateTimeOffset? PartPurgedOn { get; set; }
}

/// <summary>
/// One item of the dry run (a root, a child): structural identity, codes and evidence-derived outcome. A display hint only; the Authority
/// holds the approved item set and the evidence.
/// </summary>
public sealed class ImportJobRow
{
    public Guid ImportJobRowId { get; set; }

    public Guid TenantId { get; set; }

    public Guid ImportJobId { get; set; }

    public int ItemOrdinal { get; set; }

    public int RowNumber { get; set; }

    public string ItemPath { get; set; } = string.Empty;

    public string? ParentItemPath { get; set; }

    public Guid ItemFormDefinitionId { get; set; }

    /// <summary><see cref="ImportRowOutcomes"/>.</summary>
    public string RowOutcomeCode { get; set; } = ImportRowOutcomes.Valid;

    /// <summary>The row's issues as JSON (codes, target field keys, source header indexes; never values).</summary>
    public string? RowIssueCodesJson { get; set; }

    /// <summary>The derived record id (approved items only).</summary>
    public Guid? CreatedFormRecordId { get; set; }

    public string? ItemCandidateDigestHex { get; set; }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4): the duplicate-ledger MAC key version of <see cref="SourceKeyMacHex"/>; with it, set once at approval for
    /// an approved item that carries a source record key (duplicate detection only).
    /// </summary>
    public int? DuplicateMacKeyVersion { get; set; }

    /// <summary>
    /// The item's keyed source-key MAC (§3.9, <c>ImportDigests.RecordKeyMac</c>; never the key or the source key), so the item's ledger entry can be
    /// written from Authority evidence alone after a crash, a cancellation, an expiry or the erasure of the source.
    /// </summary>
    public string? SourceKeyMacHex { get; set; }

    public int DocumentEntryCount { get; set; }

    public int CommittedDocumentVersionCount { get; set; }

    public DateTimeOffset RowModifiedOn { get; set; }
}

/// <summary>A committed import item's keyed source key (§3.9): (target form, MAC key version, HMAC of the source key) — or a committed source's keyed digest.</summary>
public sealed class ImportDuplicateKey
{
    public Guid ImportDuplicateKeyId { get; set; }

    public Guid TenantId { get; set; }

    public Guid TargetFormDefinitionId { get; set; }

    /// <summary><see cref="ImportDuplicateKeyKinds"/>.</summary>
    public string DuplicateKeyKindName { get; set; } = ImportDuplicateKeyKinds.RecordKey;

    public int DuplicateMacKeyVersion { get; set; }

    public string SourceKeyMacHex { get; set; } = string.Empty;

    public Guid ImportJobId { get; set; }

    public Guid? FormRecordId { get; set; }

    public DateTimeOffset DuplicateKeyCreatedOn { get; set; }
}

/// <summary>One version of an organization's duplicate-ledger MAC key: random 256 bits, wrapped under <c>import-duplicate-mac</c> (never derived from a wrap key).</summary>
public sealed class ImportDuplicateMacKey
{
    public Guid ImportDuplicateMacKeyId { get; set; }

    public Guid TenantId { get; set; }

    public int DuplicateMacKeyVersion { get; set; }

    public byte[] WrappedMacKeyBytes { get; set; } = [];

    public string MacKeyReference { get; set; } = string.Empty;

    public DateTimeOffset MacKeyCreatedOn { get; set; }
}

public static class ImportSourceFormats
{
    public const string Csv = "Csv";
    public const string Json = "Json";
    public const string JsonArchive = "JsonArchive";

    public static readonly IReadOnlyList<string> All = [Csv, Json, JsonArchive];
}

public static class ImportOwnerSubjectKinds
{
    public const string User = "User";
    public const string Team = "Team";
}

public static class ImportPartKinds
{
    public const string SourcePart = "SourcePart";
    public const string Report = "Report";

    public static readonly IReadOnlyList<string> All = [SourcePart, Report];
}

public static class ImportReportKinds
{
    public const string DryRun = "DryRun";
    public const string Execution = "Execution";

    public static readonly IReadOnlyList<string> All = [DryRun, Execution];
}

public static class ImportDuplicateKeyKinds
{
    public const string RecordKey = "RecordKey";
    public const string SourceDigest = "SourceDigest";

    public static readonly IReadOnlyList<string> All = [RecordKey, SourceDigest];
}

/// <summary>Row outcomes (codes only). Business-derived data errors are labelled as such; the others come from Authority evidence.</summary>
public static class ImportRowOutcomes
{
    public const string Valid = "Valid";
    public const string Invalid = "Invalid";
    public const string Excluded = "Excluded";
    public const string Committed = "Committed";
    public const string RegisteredNotCommitted = "RegisteredNotCommitted";
    public const string NotStarted = "NotStarted";
    public const string DataError = "DataError";
    public const string ChangedOutsideImport = "ChangedOutsideImport";

    public static readonly IReadOnlyList<string> All = [Valid, Invalid, Excluded, Committed, RegisteredNotCommitted, NotStarted, DataError, ChangedOutsideImport];

    /// <summary>
    /// Outcomes another import's duplicate check never yields to: not approved (Invalid, Excluded). Fourth AI review F1: <c>DataError</c> is not
    /// among them, because the create path may have refused after the Authority committed the record (until the evidence makes the row
    /// Committed and its ledger entry is written); only a <c>DataError</c> row that is a yield (its issue codes say it gave the key up; the
    /// Application's <c>ImportErrorCodes.DuplicateYieldCodes</c>) is not a holder, so two imports of one key never yield to each other's yield
    /// (third AI review M-C). The row of an open (or unreconciled) import in any other outcome may hold, or come to hold, a committed record (M2).
    /// </summary>
    public static readonly IReadOnlySet<string> NeverCommitted = new HashSet<string>(StringComparer.Ordinal) { Invalid, Excluded };

    /// <summary>The final outcomes, once a terminal job's ledger is reconciled, that are not a commit (their stored MACs may be cleared at erasure).</summary>
    public static readonly IReadOnlySet<string> FinalNotCommitted = new HashSet<string>(StringComparer.Ordinal) { Invalid, Excluded, DataError, NotStarted, RegisteredNotCommitted, ChangedOutsideImport };
}

/// <summary>
/// WP-0 §3.12 (STD:15 plus ScanPending, Paused and Stale):
/// <c>Created → Uploaded → Validated → ReviewRequired → Approved → Processing → Completed | PartiallyCompleted | Failed | Cancelled | Quarantined</c>.
/// Forward-only (a database trigger enforces the same table). <c>ScanPending</c> and <c>Paused</c> are retryable holds; <c>Stale</c> is terminal
/// (a changed form version or layout needs a new dry run and approval).
/// </summary>
public static class ImportJobStates
{
    public const string Created = "Created";
    public const string Uploaded = "Uploaded";
    public const string ScanPending = "ScanPending";
    public const string Validated = "Validated";
    public const string ReviewRequired = "ReviewRequired";
    public const string Approved = "Approved";
    public const string Processing = "Processing";
    public const string Paused = "Paused";
    public const string Completed = "Completed";
    public const string PartiallyCompleted = "PartiallyCompleted";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string Quarantined = "Quarantined";
    public const string Stale = "Stale";

    public static readonly IReadOnlyList<string> All =
        [Created, Uploaded, ScanPending, Validated, ReviewRequired, Approved, Processing, Paused, Completed, PartiallyCompleted, Failed, Cancelled, Quarantined, Stale];

    /// <summary>The permitted state changes (a same-state update is always permitted for a non-terminal state).</summary>
    public static readonly IReadOnlyList<(string From, string To)> Transitions =
    [
        (Created, Uploaded), (Created, Failed), (Created, Cancelled),
        (Uploaded, ScanPending), (Uploaded, Validated), (Uploaded, ReviewRequired), (Uploaded, Failed), (Uploaded, Cancelled), (Uploaded, Quarantined), (Uploaded, Stale),
        (ScanPending, Uploaded), (ScanPending, Validated), (ScanPending, ReviewRequired), (ScanPending, Failed), (ScanPending, Cancelled), (ScanPending, Quarantined),
        (Validated, ReviewRequired), (Validated, Approved), (Validated, Uploaded), (Validated, Failed), (Validated, Cancelled), (Validated, Quarantined), (Validated, Stale),
        (ReviewRequired, Validated), (ReviewRequired, Uploaded), (ReviewRequired, Failed), (ReviewRequired, Cancelled), (ReviewRequired, Quarantined), (ReviewRequired, Stale),
        (Approved, Processing), (Approved, Paused), (Approved, Failed), (Approved, Cancelled), (Approved, Stale), (Approved, Quarantined),
        (Processing, Paused), (Processing, Completed), (Processing, PartiallyCompleted), (Processing, Failed), (Processing, Cancelled), (Processing, Quarantined), (Processing, Stale),
        (Paused, Processing), (Paused, Failed), (Paused, Cancelled), (Paused, Quarantined), (Paused, Stale), (Paused, Completed), (Paused, PartiallyCompleted),
    ];

    public static bool IsTerminal(string state) => state is Completed or PartiallyCompleted or Failed or Cancelled or Quarantined or Stale;

    /// <summary>Counted against the per-user limit of open jobs (§3.6).</summary>
    public static bool IsOpen(string state) => !IsTerminal(state);

    /// <summary>States in which <c>advance</c> may run an execution step.</summary>
    public static bool IsExecutable(string state) => state is Approved or Processing or Paused;

    public static bool CanTransition(string from, string to) =>
        (from == to && !IsTerminal(from)) || Transitions.Contains((from, to));
}
