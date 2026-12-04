using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Application.Features.Organizations.Retention.Ports;

/// <summary>A record candidate of the record categories (untrusted business hint; the Authority purge is authoritative).</summary>
/// <remarks>C16-AIR-01: <c>AcceptedOperationId</c> is the business hint of the accepted head; the Authority verifies the rows read for it.</remarks>
/// <summary>C16-AIR-R01: one attachment-version row as stored (canonical signed bytes; the Authority decides whether its object key may be deleted).</summary>
/// <remarks>C16-AIR2-N01: <paramref name="StorageObjectKey"/> is the business-held key, used only inside a record purge the Authority already accepted, and
/// only within the record's own key space (every object of the record is disposed, including those of rows the Authority never accepted).</remarks>
public sealed record RetentionAttachmentVersionRow(Guid FileAttachmentVersionId, string CanonicalBytesBase64, string StorageObjectKey = "");

public sealed record RetentionRecordCandidate(Guid FormRecordId, Guid FormDefinitionId, string RecordStatus, bool HasLiveChildren, Guid? AcceptedOperationId = null);

/// <summary>A disposable attachment version: its ciphertext object is deleted; the signed metadata row stays (history verification needs it).</summary>
public sealed record RetentionAttachmentVersionCandidate(Guid FileAttachmentVersionId, Guid FormRecordId, Guid FormDefinitionId, string StorageObjectKey, Guid FileAttachmentId = default, int VersionNumber = 0);

/// <summary>A terminal import or export job whose artifacts are already purged; only its metadata rows remain to be deleted.</summary>
public sealed record RetentionJobCandidate(Guid JobId, Guid? FormDefinitionId, bool ArtifactsPurged);

/// <summary>A resolved access request.</summary>
public sealed record RetentionAccessRequestCandidate(Guid RecordAccessRequestId, Guid FormRecordId, Guid FormDefinitionId);

/// <summary>Earlier-revision plaintext rows of a field that is now application-encrypted, for one record.</summary>
public sealed record RetentionPlaintextHistoryCandidate(Guid FormRecordId, Guid FormDefinitionId, Guid FieldDefinitionId);

/// <summary>
/// C17-M4: an entity of an offboarding-only class (a form definition, a migration import job, the organization's settings, a user, a team,
/// a retention policy or a business hold row). <c>RecordIds</c> and <c>FormDefinitionIds</c> are the records and forms the entity still
/// references (holds covering them retain it); <c>StorageObjectKeys</c> are staged objects deleted before the rows.
/// </summary>
public sealed record RetentionOffboardingCandidate(
    Guid EntityId,
    string EntityTypeName,
    IReadOnlyList<Guid> FormDefinitionIds,
    IReadOnlyList<Guid> RecordIds,
    IReadOnlyList<string> StorageObjectKeys,
    bool IsActiveHold = false);

/// <summary>
/// C17-M4: a disposal refused by the database because retained rows still reference the entity (a foreign key or a guard). The engine
/// retries it after the other entities of the class and otherwise reports it for manual review; nothing was changed.
/// </summary>
public sealed class RetentionDisposalBlockedException(string reasonCode, Exception? inner = null) : InvalidOperationException("the disposal is blocked by retained rows: " + reasonCode, inner)
{
    public string ReasonCode { get; } = reasonCode;
}

/// <summary>Eligibility filter: the organization, an optional form, an optional record, and the reference-time cut-off (null: no cut-off, offboarding).</summary>
public sealed record RetentionCandidateFilter(Guid TenantId, Guid? FormDefinitionId, Guid? FormRecordId, DateTimeOffset? Cutoff)
{
    /// <summary>C17 re-review R-8: an export job never offered as a candidate (the offboarding case's bound export).</summary>
    public Guid? ExcludedExportJobId { get; init; }
}

/// <summary>
/// Phase C16 (OD-AI-9): the business PostgreSQL port of the retention feature. Administrative reads/writes use the runtime credential; the
/// disposition statements (<c>Delete*</c>, <c>MarkRecordPurged*</c>) run through a separate least-privilege purge credential (the runtime role
/// has no DELETE, G08) and throw <see cref="RetentionPurgeCredentialUnavailableException"/> when it is not configured (fail closed).
/// Candidate queries return at most <c>limit</c> items not yet recorded for the run, in a stable order.
/// </summary>
public interface IRetentionStore
{
    Task<List<RetentionPolicy>> GetPoliciesAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<List<LegalHold>> GetHoldsAsync(Guid tenantId, bool activeOnly, CancellationToken cancellationToken);

    Task<List<RetentionPurgeProposal>> GetProposalsAsync(Guid tenantId, int limit, CancellationToken cancellationToken);

    Task<List<RetentionPurgeApproval>> GetApprovalsAsync(Guid tenantId, IReadOnlyCollection<Guid> proposalIds, CancellationToken cancellationToken);

    Task<List<RetentionPurgeRun>> GetRunsAsync(Guid tenantId, int limit, CancellationToken cancellationToken);

    Task<RetentionPurgeRun?> FindRunByOperationAsync(Guid dispositionOperationId, CancellationToken cancellationToken);

    /// <summary>Counts per (category, outcome) of a run's recorded items.</summary>
    Task<List<(string Category, string Outcome, int Count)>> GetItemCountsAsync(Guid retentionPurgeRunId, CancellationToken cancellationToken);

    Task<List<RetentionDispositionItem>> GetItemsAsync(Guid tenantId, Guid retentionPurgeRunId, int limit, CancellationToken cancellationToken);

    Task<Dictionary<Guid, string>> GetUserDisplayNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    Task<Dictionary<Guid, string>> GetFormNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken);

    /// <summary>Whether the record exists in the organization (a hold may only name an existing record of the organization).</summary>
    Task<bool> RecordExistsAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>Number of audit events of the organization (immutable evidence, never purged; reported, never disposed).</summary>
    Task<int> CountAuditEventsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Applies the tracked changes and additions of <paramref name="change"/> in one transaction (optimistic revisions are checked by the caller's loads).</summary>
    Task SaveAsync(RetentionChangeSet change, CancellationToken cancellationToken);

    /// <summary>Leases the oldest Queued (or lease-expired Running) run; null when none.</summary>
    Task<RetentionPurgeRun?> TryLeaseNextRunAsync(string leaseOwner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken);

    // ---- candidates (eligible by reference time, not yet recorded in the run) ----

    Task<List<RetentionRecordCandidate>> GetRecordCandidatesAsync(RetentionCandidateFilter filter, bool archivedOnly, Guid runId, string category, int limit, CancellationToken cancellationToken);

    Task<List<RetentionAttachmentVersionCandidate>> GetAttachmentVersionCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken);

    Task<List<RetentionJobCandidate>> GetImportJobCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken);

    Task<List<RetentionJobCandidate>> GetExportJobCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken);

    Task<List<RetentionAccessRequestCandidate>> GetAccessRequestCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken);

    Task<List<RetentionPlaintextHistoryCandidate>> GetPlaintextHistoryCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// C16-AIR-R01: the signed canonical rows of the record's attachment versions (all of them, or the one version). The worker never deletes
    /// a business-held object key: it submits these rows and deletes only the keys the Authority verified against its accepted leaves.
    /// </summary>
    /// <summary>C16-AIR-R08: counts one failed business disposal of the item (per run, category and entity); returns the item's failures so far.</summary>
    Task<int> RecordItemFailureAsync(Guid tenantId, Guid retentionPurgeRunId, string categoryName, Guid entityId, DateTimeOffset failedOn, CancellationToken cancellationToken);

    Task<List<RetentionAttachmentVersionRow>> GetAttachmentVersionRowsAsync(Guid tenantId, Guid formRecordId, Guid? fileAttachmentVersionId, CancellationToken cancellationToken);

    // ---- dispositions (purge credential; each also records the item outcome in the same transaction) ----

    /// <summary>Deletes every content row of the record (revisions, values, groups, attachments and versions, upload sessions and their jobs) and marks the record Purged.</summary>
    Task DeleteRecordContentAsync(Guid tenantId, Guid formRecordId, RetentionDispositionItem item, CancellationToken cancellationToken);

    /// <summary>Deletes the record's plaintext value rows of the field in revisions strictly below <paramref name="beforeContentRevision"/> (never encrypted rows, never the head).</summary>
    Task DeletePlaintextHistoryAsync(Guid tenantId, Guid formRecordId, Guid fieldDefinitionId, long beforeContentRevision, RetentionDispositionItem item, CancellationToken cancellationToken);

    Task DeleteImportJobMetadataAsync(Guid tenantId, Guid importJobId, RetentionDispositionItem item, CancellationToken cancellationToken);

    Task DeleteExportJobMetadataAsync(Guid tenantId, Guid exportJobId, RetentionDispositionItem item, CancellationToken cancellationToken);

    Task DeleteAccessRequestAsync(Guid tenantId, Guid recordAccessRequestId, RetentionDispositionItem item, CancellationToken cancellationToken);

    /// <summary>Records an item outcome that changes no data (retained, manual review, or a deletion that needed no row change).</summary>
    Task RecordItemAsync(RetentionDispositionItem item, CancellationToken cancellationToken);

    // ---- C17-M4: offboarding-only classes (organization scope, OrganizationOffboarding basis only) ----

    /// <summary>The entities of an offboarding-only class not yet recorded for the run, in a stable order.</summary>
    Task<List<RetentionOffboardingCandidate>> GetOffboardingCandidatesAsync(Guid tenantId, string category, Guid runId, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Disposes one entity of an offboarding-only class in one purge-credential transaction that also records the item (users are reduced to
    /// their identifiers; every other class is deleted). Throws <see cref="RetentionDisposalBlockedException"/> when retained rows reference it.
    /// </summary>
    Task DisposeOffboardingEntityAsync(Guid tenantId, string category, RetentionOffboardingCandidate candidate, RetentionDispositionItem item, CancellationToken cancellationToken);
}

/// <summary>Entities to add and tracked entities to update in one transaction.</summary>
public sealed class RetentionChangeSet
{
    public List<object> Added { get; } = [];

    public List<object> Updated { get; } = [];
}

/// <summary>The purge credential is not configured: dispositions fail closed (the run is marked Failed, nothing is deleted).</summary>
public sealed class RetentionPurgeCredentialUnavailableException() : InvalidOperationException("the retention purge credential is not configured");

