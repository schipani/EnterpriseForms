using System.Globalization;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Imports;

/// <summary>
/// Business configuration section <c>Imports</c> (WP-0 §3.11 and §8 engineering defaults; PB-09: validated at startup, never larger than the
/// defaults). <see cref="RequireArchiveRequesterBinding"/> is I-11, approved by the owner for C13 (C-221): an archive is importable only by its
/// export requester, and the binding cannot be disabled. <see cref="TrustedSealKeyFingerprints"/> as for exports (empty: the Authority's pins alone, Development/Test).
/// </summary>
public sealed class ImportOptions
{
    public const string SectionName = "Imports";

    public long MaximumTextSourceBytes { get; set; } = 100L * 1024 * 1024;

    public long MaximumArchiveBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    public int MaximumItems { get; set; } = 2000;

    public int MaximumOpenJobsPerUser { get; set; } = 3;

    /// <summary>Items (registration and content commits) per advance step.</summary>
    public int StepItemLimit { get; set; } = 25;

    public long StepByteLimit { get; set; } = 64L * 1024 * 1024;

    public int StepTimeLimitSeconds { get; set; } = 10;

    public int LeaseSeconds { get; set; } = 120;

    /// <summary>
    /// §3.6, §8 (PB-09 pacing default): records an organization's imports register and commit per second, sustained. Reservations are made
    /// under the organization's import lock with a burst of at most one registration batch (25 items), so over any interval of t seconds an
    /// organization commits at most 5·t + 25 records.
    /// </summary>
    public int MaximumRecordsPerSecond { get; set; } = 5;

    /// <summary>Hours before an unapproved job is abandoned (the sweeper ends it).</summary>
    public int AbandonmentHours { get; set; } = 24;

    /// <summary>Days source parts, reports and the sealed seed are kept after a job is terminal.</summary>
    public int ArtifactRetentionDays { get; set; } = 7;

    public int SweepIntervalSeconds { get; set; } = 60;

    /// <summary>Jobs the sweeper takes per pass for each kind of work (expiry, ledger reconciliation, erasure).</summary>
    public int SweepBatchSize { get; set; } = 50;

    /// <summary>Consecutive transient failures before a processing job fails.</summary>
    public int MaximumConsecutiveFailures { get; set; } = 5;

    /// <summary>
    /// I-11 (owner decision C-221, 2026-11-30): approved for C13 — a signed archive is importable only by the user who requested its export.
    /// It cannot be relaxed by configuration (<see cref="Validate"/> refuses false); broader authorized migration is Phase C17 scope.
    /// </summary>
    public bool RequireArchiveRequesterBinding { get; set; } = true;

    public List<string> TrustedSealKeyFingerprints { get; set; } = [];

    /// <summary>
    /// Phase C16 (OD-AI-10): the Worker nominates a record registration without accepted content to the Authority's abandonment only this many
    /// hours after its creation attempt (or after its import ended). Organization configuration, not a product constant; the Authority applies
    /// its own minimum age and every other eligibility fact.
    /// </summary>
    public int RegistrationAbandonmentAgeHours { get; set; } = 24;

    /// <summary>Phase C16: hours before a nomination the Authority refused (NotEligible) is nominated again.</summary>
    public int RegistrationAbandonmentRecheckHours { get; set; } = 24;

    /// <summary>Phase C16: record ids nominated per sweep (the Authority's batch bound).</summary>
    public int RegistrationAbandonmentBatchSize { get; set; } = 100;

    public ImportSourceLimits Limits() => new()
    {
        MaximumTextSourceBytes = MaximumTextSourceBytes,
        MaximumArchiveBytes = MaximumArchiveBytes,
        MaximumItems = MaximumItems,
    };

    public void Validate()
    {
        if (MaximumTextSourceBytes is < 1024 or > 100L * 1024 * 1024 || MaximumArchiveBytes is < 1024 or > 2L * 1024 * 1024 * 1024 || MaximumItems is < 1 or > 2000
            || MaximumOpenJobsPerUser is < 1 or > 3 || StepItemLimit is < 1 or > 25 || StepByteLimit is < 1024 or > 64L * 1024 * 1024 || StepTimeLimitSeconds is < 1 or > 10
            || LeaseSeconds is < 30 or > 600 || MaximumRecordsPerSecond is < 1 or > 5 || AbandonmentHours is < 1 or > 24 || ArtifactRetentionDays is < 1 or > 7 || SweepIntervalSeconds is < 5 or > 600
            || SweepBatchSize is < 1 or > 50 || MaximumConsecutiveFailures is < 1 or > 5 || RegistrationAbandonmentAgeHours is < 1 or > 8760 || RegistrationAbandonmentRecheckHours is < 1 or > 720
            || RegistrationAbandonmentBatchSize is < 1 or > 100 || TrustedSealKeyFingerprints.Any(f => !ExportManifestSealV1.IsDigestHex(f)))
        {
            throw new InvalidOperationException("Imports: bounds outside the WP-0 §3.11/§8 defaults (never larger), or a trusted seal fingerprint that is not lower-case SHA-256 hex; refusing to start.");
        }

        if (!RequireArchiveRequesterBinding)
        {
            throw new InvalidOperationException("Imports: RequireArchiveRequesterBinding cannot be disabled (I-11, C-221: only the export requester imports a signed archive; broader migration is Phase C17); refusing to start.");
        }
    }
}

/// <summary>Codes of the business import API (WP-0 §5) beyond the Authority's own (which pass through unchanged).</summary>
public static class ImportErrorCodes
{
    public const string NotFound = "IMPORT_NOT_FOUND";
    public const string LimitReached = "IMPORT_LIMIT_REACHED";
    public const string SessionRequired = "IMPORT_SESSION_INVALID";
    public const string StateInvalid = "IMPORT_STATE_INVALID";
    public const string SourceIncomplete = "IMPORT_SOURCE_INCOMPLETE";
    public const string ChunkInvalid = "IMPORT_CHUNK_INVALID";
    public const string MappingRequired = "IMPORT_MAPPING_REQUIRED";
    public const string MappingInvalid = "IMPORT_MAPPING_INVALID";
    public const string MappingIncomplete = "MAPPING_INCOMPLETE";
    public const string OwnerClaimMappingRefused = "IMPORT_OWNER_CLAIM_MAPPING_REFUSED";
    public const string NothingToImport = "IMPORT_NOTHING_TO_IMPORT";
    public const string DuplicatesUnresolved = "IMPORT_DUPLICATES_UNRESOLVED";
    public const string StepInProgress = "IMPORT_STEP_IN_PROGRESS";
    public const string StepConflict = "IMPORT_STEP_CONFLICT";
    public const string ScanPending = "IMPORT_SCAN_PENDING";
    public const string DigestMismatch = "IMPORT_DIGEST_MISMATCH";
    public const string AuthorizationRepointed = "IMPORT_AUTHORIZATION_REPOINTED";
    public const string PartsTampered = "IMPORT_PARTS_TAMPERED";
    public const string PartMissing = "IMPORT_PART_MISSING";
    public const string DocumentTampered = "IMPORT_DOCUMENT_TAMPERED";
    public const string ReportNotReady = "IMPORT_REPORT_NOT_READY";
    public const string NotCancellable = "IMPORT_NOT_CANCELLABLE";
    public const string StorageUnavailable = "STORAGE_UNAVAILABLE";
    public const string EncryptionUnavailable = "ENCRYPTION_UNAVAILABLE";
    public const string AuthorityUnavailable = "AUTHORITY_UNAVAILABLE";
    public const string Expired = "IMPORT_EXPIRED";

    /// <summary>Phase C16 (R4): the Authority has not stated the import's authorization ended, or its evidence is incomplete (retry later).</summary>
    public const string ReleaseEvidenceUnavailable = "IMPORT_RELEASE_EVIDENCE_UNAVAILABLE";

    /// <summary>Phase C16 (R4): the import's rows belong to another organization (a rewritten job); its keys stay held (fail closed).</summary>
    public const string ReleaseTenantMismatch = "IMPORT_RELEASE_TENANT_MISMATCH";

    /// <summary>Phase C16 (R14): the organization's current MAC key version is no longer the one the approval was requested for.</summary>
    public const string MacKeyVersionChanged = "IMPORT_MAC_KEY_VERSION_CHANGED";

    /// <summary>Phase C16: entries of a nested repeating section (inside another section's entries) cannot be imported in this version.</summary>
    public const string NestedSectionUnsupported = "IMPORT_NESTED_SECTION_UNSUPPORTED";

    /// <summary>The business catalog no longer reproduces the approval (the job is Stale; AI review M1).</summary>
    public const string CatalogChanged = "IMPORT_CATALOG_CHANGED";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1 (owner decision): the source is a partial package (its export withheld Protected document versions) and the
    /// approval does not acknowledge exactly its manifest digest (422 at approval, here or at the Authority), or an execution step found no
    /// such acknowledgement in the Authority's authorization (an integrity failure).
    /// </summary>
    public const string PartialSourceNotAcknowledged = AuthorityImportErrorCodes.PartialSourceNotAcknowledged;

    /// <summary>A record or document refusal of the existing create or upload path for one item (a per-item outcome; AI review M6).</summary>
    public const string ItemRefused = "IMPORT_ITEM_REFUSED";

    /// <summary>The Authority's document evidence and the business upload sessions disagree (fail closed; AI review M3).</summary>
    public const string DocumentEvidenceMismatch = "IMPORT_DOCUMENT_EVIDENCE_MISMATCH";

    /// <summary>A document upload failed permanently in processing, was cancelled, or expired too often (the job fails; AI review M7).</summary>
    public const string DocumentProcessingFailed = "IMPORT_DOCUMENT_PROCESSING_FAILED";

    /// <summary>The sealed creation fingerprint of an item no longer matches its deterministic, digest-bound request (a rewrite; second AI review B3).</summary>
    public const string CreationFingerprintMismatch = "IMPORT_CREATION_FINGERPRINT_MISMATCH";

    /// <summary>The create-child path cannot find a parent the Authority's evidence shows this import committed (second AI review B3).</summary>
    public const string ParentMissing = "IMPORT_PARENT_MISSING";

    /// <summary>A bound form version's business layout no longer has the Authority's layout digest: published versions are immutable (B4).</summary>
    public const string LayoutTampered = "IMPORT_LAYOUT_TAMPERED";

    /// <summary>
    /// A wrapped duplicate-ledger MAC key version of the organization could not be unwrapped or authenticated (a rewritten or substituted
    /// <c>import_duplicate_mac_keys</c> row): an integrity failure at the dry run, at approval (before the Authority is asked) and in a step,
    /// never a retryable outage (an unavailable key service is <c>ENCRYPTION_UNAVAILABLE</c>).
    /// </summary>
    public const string DuplicateMacKeyTampered = "IMPORT_DUPLICATE_MAC_KEY_TAMPERED";

    /// <summary>The import-duplicate-mac key version refused authentication (<see cref="ImportStagingAuthenticationException"/>): an integrity failure.</summary>
    public static ImportIntegrityException MacKeyTampered(Exception inner) => new(DuplicateMacKeyTampered, quarantine: false, inner);

    /// <summary>A record key committed by another import after this approval (a per-item outcome; never imported twice; AI review M1).</summary>
    public const string DuplicateDetectedAtCommit = "IMPORT_DUPLICATE_DETECTED";

    /// <summary>
    /// A record key that another import of the organization approved for the same form and that it may have committed: that import has not
    /// finished, or it ended and its results are not yet confirmed (its duplicate ledger is not reconciled from the Authority's evidence) (a
    /// per-item outcome; never imported twice; duplicate-ledger review M2; no value). The rows can be imported again once the other import's
    /// results are confirmed.
    /// </summary>
    public const string DuplicateInActiveImport = "IMPORT_DUPLICATE_IN_ACTIVE_IMPORT";

    /// <summary>
    /// Fourth AI review F5: a record key held by another import whose results will not be confirmed automatically, because its evidence
    /// reconciliation stopped on an integrity failure (resolution by a security administrator, Phase C16). A per-item outcome; no value, no
    /// job identity. Fifth AI review F5-1: the importer's text says only that the other import's results could not be verified; it never
    /// says that another import failed a security verification or that a security incident was recorded.
    /// </summary>
    public const string DuplicateHeldByStoppedImport = "IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT";

    /// <summary>
    /// Fourth AI review F1: the issue codes of a row that gave its source key up to another import or to the ledger (a yield; the row did not
    /// reach the create path afterwards). Only such a <c>DataError</c> row is not a possible holder of a commit in other imports' duplicate
    /// checks; a data error for any other reason (the create path may have refused after the Authority committed) still holds its key while
    /// its import is open or its results are not confirmed.
    /// </summary>
    public static readonly IReadOnlySet<string> DuplicateYieldCodes = new HashSet<string>(StringComparer.Ordinal) { DuplicateDetectedAtCommit, DuplicateInActiveImport, DuplicateHeldByStoppedImport };

    /// <summary>Fourth AI review F1: whether a row with <paramref name="rowOutcomeCode"/> and <paramref name="rowIssueCodesJson"/> is a yield (see <see cref="DuplicateYieldCodes"/>).</summary>
    public static bool IsDuplicateYield(string rowOutcomeCode, string? rowIssueCodesJson) =>
        rowOutcomeCode == ImportRowOutcomes.DataError && Reports.ImportRowIssues.Parse(rowIssueCodesJson).Codes.Any(DuplicateYieldCodes.Contains);

    /// <summary>Codes that pause a job retryably (outages); every other stop is final.</summary>
    public static readonly IReadOnlySet<string> Retryable = new HashSet<string>(StringComparer.Ordinal)
    {
        AuthorityUnavailable, StorageUnavailable, EncryptionUnavailable, ScanPending, "AUTHORITY_NOT_READY", "STALE_AUTHORIZATION_REVISION", AuthorityImportErrorCodes.ResumeRequired,
        AuthorityImportErrorCodes.SessionInvalid, "DOCUMENT_PROCESSING",
    };

    public static bool IsRetryable(string? code) => code is not null && Retryable.Contains(code);

    public static BusinessException JobNotFound() => new(NotFound, 404, "import not found");

    /// <summary>
    /// Eighth AI review 5: the Authority refused the importer's cancellation (for example the importer's identity binding is disabled, or it
    /// holds no authorization of the job for them): nothing was cancelled, and the import's approval expires by itself.
    /// </summary>
    public const string CancelRefusedCode = "IMPORT_CANCEL_REFUSED";

    /// <summary>Eighth AI review 5: the business answer to a refused cancellation (403 when the importer may no longer act, else 409).</summary>
    public static BusinessException CancelRefused(AuthorityClientException refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return new(CancelRefusedCode, refusal.HttpStatusCode == 403 ? 403 : 409, "nothing was cancelled: the import's approval cannot be withdrawn from this sign-in and expires by itself");
    }

    /// <summary>The uniform answer for an absent job, another user's or another organization's job (and the Authority's equivalent).</summary>
    public static Exception Map(AuthorityClientException ex) =>
        ex.ErrorCode == AuthorityImportErrorCodes.AuthorizationNotAvailable ? JobNotFound() : ex;
}

/// <summary>State changes, revisions, ETags and responses of import jobs (the forward-only table is also a database trigger).</summary>
public static class ImportJobLifecycle
{
    public const string StepUpMarker = "synthetic-development-step-up";

    /// <summary>The validator rule-set version bound in the dry-run digest (bump when the shared record validator's rules change).</summary>
    public const int ValidatorRuleSetVersion = 1;

    public static string? StepUp(bool useDevelopmentStepUp) => useDevelopmentStepUp ? StepUpMarker : null;

    public static void Move(ImportJob job, string to, DateTimeOffset now, string? reasonCode = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!ImportJobStates.CanTransition(job.ImportJobState, to))
        {
            throw new InvalidOperationException($"import job state {job.ImportJobState} cannot become {to}");
        }

        job.ImportJobState = to;
        job.TerminalOn = ImportJobStates.IsTerminal(to) ? now : null;
        if (reasonCode is not null)
        {
            job.StateReasonCode = reasonCode;
        }

        Touch(job, now);
    }

    public static void Touch(ImportJob job, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        job.ImportJobRevision++;
        job.JobModifiedOn = now;
    }

    public static string ETag(ImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return "\"" + job.ImportJobId.ToString("D") + ":" + job.ImportJobRevision.ToString(CultureInfo.InvariantCulture) + "\"";
    }

    /// <summary>Parses <c>If-Match: "{id}:{revision}"</c> (or a bare revision); 428 when missing, 412 when it does not name this job's revision.</summary>
    public static void RequireIfMatch(ImportJob job, string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(job);
        var value = (ifMatch ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            throw new BusinessException("PRECONDITION_REQUIRED", 428, "If-Match with the import job ETag is required");
        }

        if (value != ETag(job) && value.Trim('"') != job.ImportJobRevision.ToString(CultureInfo.InvariantCulture))
        {
            throw new BusinessException("PRECONDITION_FAILED", 412, "the import job changed; reload it and try again");
        }
    }

    public static string RequireSession(RequestContext context) =>
        context.SessionDigestBase64 is { Length: > 0 } digest ? digest : throw new BusinessException(ImportErrorCodes.SessionRequired, 401, "imports need a browser session (bearer callers cannot import)");

    /// <summary>The storage key of a job object (server-generated, opaque, under the staging area's <c>imports/</c> prefix).</summary>
    public static string ObjectKey(Guid organizationId, Guid importJobId, string objectKind, int sequence, Guid attemptId) =>
        string.Create(CultureInfo.InvariantCulture, $"imports/{organizationId:N}/{importJobId:N}/{objectKind}/{sequence}-{attemptId:N}");

    public static ImportObjectIdentity Identity(ImportJob job, string objectKind, int sequence, Guid attemptId) => new(job.TenantId, job.ImportJobId, objectKind, sequence, attemptId);
}
