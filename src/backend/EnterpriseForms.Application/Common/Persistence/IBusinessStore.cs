using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.RelatedForms;
using EnterpriseForms.Domain.Features.SecurityOperations;
using EnterpriseForms.Domain.Features.Sharing;
using EnterpriseForms.Domain.Features.Teams;
using EnterpriseForms.Domain.Features.UserPreferences;

namespace EnterpriseForms.Application.Common.Persistence;

/// <summary>
/// Business PostgreSQL store (untrusted for authorization). Feature handlers use only the methods of their owned
/// aggregate; cross-feature reads go through published application contracts (ADR-ARCH-001).
/// </summary>
public sealed record LegacyPlaintextRecord(Guid FormRecordId, int PlaintextValueCount);

/// <summary>
/// Local estimate of records holding rows of a field in the old form (Phase C6 M0, S3). <see cref="Holders"/> are records
/// whose accepted operation the local projection resolves (with the row count in that operation); <see cref="UnresolvedRecordIds"/>
/// are records with rows of the field whose accepted operation cannot be resolved locally (missing, dangling or uncorroborated
/// projection). Unresolved records are never guessed: they are reported separately and checked against the Authority by
/// the migration worker. Neither list is an authorization or completeness decision.
/// </summary>
public sealed record LegacyRecordEstimate(IReadOnlyList<LegacyPlaintextRecord> Holders, IReadOnlyList<Guid> UnresolvedRecordIds)
{
    public int HolderRecordCount => Holders.Count;

    public int HolderValueCount => Holders.Sum(h => h.PlaintextValueCount);

    /// <summary>Records a migration must visit: resolved holders and every unresolved record (a record is never skipped on a guess).</summary>
    public List<LegacyPlaintextRecord> RecordsToVisit() =>
        Holders.Concat(UnresolvedRecordIds.Where(id => Holders.All(h => h.FormRecordId != id)).Select(id => new LegacyPlaintextRecord(id, 0))).OrderBy(r => r.FormRecordId).ToList();
}

/// <summary>One protection-migration item of a record: the migration and the item's attempt counter (operation-identity attribution, Phase C6 M0 S4).</summary>
public sealed record ProtectionMigrationAttempt(Guid FieldProtectionMigrationId, int AttemptCount);

/// <summary>Dashboard upload filter (the caller's own sessions only). <c>FileNameContains</c> is matched case-insensitively as literal text.</summary>
public sealed record UploadSessionFilter(IReadOnlyCollection<string> States, string? FileNameContains, DateTimeOffset? CreatedFrom, DateTimeOffset? CreatedBefore);

/// <summary>Dashboard activity filter (the caller's own audit events only).</summary>
public sealed record ActorAuditEventFilter(string? EventCategory, string? EventOutcome, DateTimeOffset? OccurredFrom, DateTimeOffset? OccurredBefore);

/// <summary>
/// C8 M4-2 audit explorer filter (tenant-scoped; every member optional). <c>ExcludedActions</c> drops the explorer's own
/// delivery rows when the viewer asks to hide audit access. The position is the keyset of the last row of the previous page.
/// </summary>
public sealed record OrganizationAuditEventFilter(DateTimeOffset? OccurredFrom, DateTimeOffset? OccurredBefore, Guid? ActorUserId, string? EventAction, string? EventCategory, string? EventOutcome,
    string? TargetEntityType, Guid? TargetEntityId, Guid? FormRecordId, Guid? CorrelationIdentifier, IReadOnlyCollection<string> ExcludedActions);

/// <summary>Keyset position (event time, then sequence; newest first).</summary>
public sealed record AuditEventPosition(DateTimeOffset OccurredOn, long Sequence);

/// <summary>Security incident filter (tenant-scoped). <c>FormRecordIds</c>, when set, restricts to incidents of those records.</summary>
public sealed record SecurityIncidentFilter(string? IncidentTypeName, string? IncidentSeverityName, string? IncidentStatusName, DateTimeOffset? DetectedFrom, DateTimeOffset? DetectedBefore, string? IncidentIdSuffix, IReadOnlyCollection<Guid>? FormRecordIds, Guid? AssignedToUserId = null);

/// <summary>A page of rows plus the total matching the filter (computed in the same transaction).</summary>
public sealed record StorePage<T>(List<T> Items, int TotalCount);

/// <summary>
/// Third AI review M-C: a row of another import job that holds a stored duplicate-ledger MAC (<see cref="IBusinessScope.FindImportRowsHoldingLedgerMacAsync"/>):
/// its outcome, and its job's id, approval time and whether the job is open (not terminal). Fourth AI review F5: <c>ReconciliationStopped</c>
/// when the job's evidence reconciliation stopped on an integrity failure (its results will not be confirmed automatically).
/// </summary>
public sealed record ImportLedgerMacHolder(Guid ImportJobId, DateTimeOffset? ApprovedOn, bool JobOpen, string RowOutcomeCode, int MacKeyVersion, string MacHex, bool ReconciliationStopped = false);

/// <summary>Upload session state and creation time (statistics only; never the file name).</summary>
public sealed record UploadSessionStatistic(string SessionState, DateTimeOffset SessionCreatedOn);

/// <summary>Incident status, severity, type and detection times (statistics only; no identifiers).</summary>
/// <summary>Phase C16 (PG-059): one state of a durable job queue. <c>RetriedJobCount</c> is null for queues without an attempt counter.</summary>
public sealed record JobQueueTally(string JobStateName, int JobCount, DateTimeOffset OldestCreatedOn, int? RetriedJobCount);

public static class JobQueueNames
{
    public const string Documents = "documents";
    public const string Exports = "exports";
    public const string Imports = "imports";

    public static readonly IReadOnlyList<string> All = [Documents, Exports, Imports];
}

public sealed record SecurityIncidentStatistic(string IncidentStatusName, string IncidentSeverityName, string IncidentTypeName, DateTimeOffset FirstDetectedOn, DateTimeOffset LastDetectedOn);

public interface IBusinessStore
{
    Task<IBusinessScope> BeginScopeAsync(CancellationToken cancellationToken);
}

public interface IBusinessScope : IAsyncDisposable
{
    // Identity projections
    Task EnsureTenantAndUserProjectionAsync(Guid tenantId, Guid userId, string issuerUri, string subjectIdentifier, string displayName, CancellationToken cancellationToken);

    /// <summary>Stamps the user's last sign-in (display only). Call after <see cref="EnsureTenantAndUserProjectionAsync"/> in the same scope.</summary>
    Task RecordUserSignInAsync(Guid tenantId, Guid userId, DateTimeOffset signedInOn, CancellationToken cancellationToken);

    Task<List<User>> GetUsersAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Tracked user of this organization (profile edits); null when the person has no business directory row yet.</summary>
    Task<User?> FindUserAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Records an authenticated heartbeat atomically (insert or update); interaction time only moves forward. Informational only.</summary>
    Task TouchPresenceAsync(Guid tenantId, Guid userId, DateTimeOffset heartbeatOn, DateTimeOffset interactionOn, CancellationToken cancellationToken);

    /// <summary>Explicit sign-out: clears the heartbeat (the next heartbeat of another live session restores it).</summary>
    Task ClearPresenceAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Presence rows of the requested users of this organization (users without a row come back with null times; other organizations' users are never returned).</summary>
    Task<List<UserPresenceSnapshot>> GetPresenceAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    // FormDefinitions / FormDesigner
    /// <summary>Version may be null for a designer-created form that is not published yet (B-03).</summary>
    void AddFormDefinition(FormDefinition definition, FormVersion? version, IEnumerable<FieldDefinition> fields);

    Task<FormDefinition?> FindFormDefinitionAsync(Guid tenantId, Guid formDefinitionId, CancellationToken cancellationToken);

    /// <summary>
    /// Phase C14 (review M-1): the form definition (tracked) under <c>SELECT … FOR UPDATE</c>, held until the scope commits or rolls back.
    /// The name-translation map's aggregate token (<c>name_translations_revision</c>) is checked under this row lock instead of being an
    /// EF concurrency token, so concurrent map writes serialize (the later one sees the advanced revision: 412) while publish, rename and
    /// version-behaviour updates of the same row are never refused because the map changed.
    /// </summary>
    Task<FormDefinition?> LockFormDefinitionAsync(Guid tenantId, Guid formDefinitionId, CancellationToken cancellationToken);

    Task<List<FormDefinition>> GetFormDefinitionsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Phase C14 (WP-0 §3.5): the active (not soft-removed) name translations of the given forms of this organization. Tracked, so the
    /// map editor can change and soft-remove them; other organizations' rows are never returned.
    /// </summary>
    Task<List<FormDefinitionTranslation>> GetFormDefinitionTranslationsAsync(Guid tenantId, IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken);

    void AddFormDefinitionTranslation(FormDefinitionTranslation translation);

    Task<List<FieldDefinition>> GetFieldDefinitionsAsync(Guid formDefinitionId, CancellationToken cancellationToken);

    void AddFieldDefinition(FieldDefinition field);

    /// <summary>Tracked lookup for catalog metadata edits (display name/description only).</summary>
    Task<FieldDefinition?> FindFieldDefinitionAsync(Guid formDefinitionId, Guid fieldDefinitionId, CancellationToken cancellationToken);

    Task<List<FieldOption>> GetFieldOptionsAsync(Guid formDefinitionId, CancellationToken cancellationToken);

    void AddFieldOption(FieldOption fieldOption);

    // Repeating groups (Phase C3)
    Task<List<GroupDefinition>> GetGroupDefinitionsAsync(Guid formDefinitionId, CancellationToken cancellationToken);

    void AddGroupDefinition(GroupDefinition group);

    // Shared option lists (Phase C2): tenant-scoped templates copied into fields on bind.
    Task<List<OptionList>> GetOptionListsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Tracked lookup (the list is edited through it).</summary>
    Task<OptionList?> FindOptionListAsync(Guid tenantId, Guid optionListId, CancellationToken cancellationToken);

    /// <summary>Tracked items of one list ordered by sort order then key.</summary>
    Task<List<OptionListItem>> GetOptionListItemsAsync(Guid optionListId, CancellationToken cancellationToken);

    /// <summary>Items of every listed list (untracked), for the list catalog.</summary>
    Task<List<OptionListItem>> GetOptionListItemsAsync(IReadOnlyCollection<Guid> optionListIds, CancellationToken cancellationToken);

    /// <summary>How many fields were created from each list (informational, shown to designers).</summary>
    Task<Dictionary<Guid, int>> CountFieldsPerOptionListAsync(IReadOnlyCollection<Guid> optionListIds, CancellationToken cancellationToken);

    void AddOptionList(OptionList optionList);

    void AddOptionListItem(OptionListItem item);

    // Phase C16 (CLAUDE.md §2.2): organization field concepts and the fields mapped to them (search metadata; never record data).
    Task<List<FieldConcept>> GetFieldConceptsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Tracked lookup (the concept is edited through it).</summary>
    Task<FieldConcept?> FindFieldConceptAsync(Guid tenantId, Guid fieldConceptId, CancellationToken cancellationToken);

    /// <summary>The fields mapped to any of the given concepts, of forms of the organization only (untracked).</summary>
    Task<List<FieldDefinition>> GetFieldsMappedToConceptsAsync(Guid tenantId, IReadOnlyCollection<Guid> fieldConceptIds, CancellationToken cancellationToken);

    void AddFieldConcept(FieldConcept concept);

    Task<FormVersion?> FindFormVersionAsync(Guid formVersionId, CancellationToken cancellationToken);

    /// <summary>The given versions without their layout JSON (catalog summaries need only the version numbers).</summary>
    Task<List<FormVersion>> GetFormVersionSummariesAsync(IReadOnlyCollection<Guid> formVersionIds, CancellationToken cancellationToken);

    Task<List<FormVersion>> GetFormVersionsAsync(Guid formDefinitionId, CancellationToken cancellationToken);

    void AddFormVersion(FormVersion version);

    Task<FormDraft?> FindDraftAsync(Guid formDefinitionId, CancellationToken cancellationToken);

    /// <summary>
    /// C-188 BF-1: a transaction-scoped advisory lock on the form's publication (released at commit or rollback). Publishing holds it from
    /// before the Authority stages the version until the business commit ends, and registration recovery holds it while it decides, so
    /// recovery never sees a staged version whose business commit is still in flight: the version is either committed or never will be.
    /// </summary>
    Task LockFormPublicationAsync(Guid formDefinitionId, CancellationToken cancellationToken);

    /// <summary>Ids of the given forms that currently have a draft (one query for a catalog page).</summary>
    Task<HashSet<Guid>> GetFormDefinitionIdsWithDraftAsync(IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken);

    void AddDraft(FormDraft draft);

    // RelatedForms
    Task<List<FormRelationshipDefinition>> GetRelationshipDefinitionsAsync(Guid tenantId, Guid? parentFormDefinitionId, CancellationToken cancellationToken);

    Task<FormRelationshipDefinition?> FindRelationshipDefinitionAsync(Guid tenantId, Guid formRelationshipDefinitionId, CancellationToken cancellationToken);

    void AddRelationshipDefinition(FormRelationshipDefinition definition);

    Task<List<FormRecordRelationship>> GetActiveChildLinksAsync(Guid parentFormRecordId, Guid formRelationshipDefinitionId, CancellationToken cancellationToken);

    Task<FormRecordRelationship?> FindActiveChildLinkAsync(Guid childFormRecordId, CancellationToken cancellationToken);

    void AddChildLink(FormRecordRelationship link);

    // FormRecords
    Task<FormRecord?> FindFormRecordAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>
    /// Projects an Authority-accepted head onto form_records (Phase C6 M0, S2) in one conditional UPDATE, so concurrent
    /// writers can never move it backwards: applied only when <paramref name="acceptedContentRevision"/> is higher than the
    /// projected revision, or equal with a different operation (the Authority's answer wins over a stale or forged pointer).
    /// <paramref name="acceptedOperationId"/> null with revision 0 records "the Authority holds no accepted content", applied
    /// only while no accepted operation is projected. Returns true when the row changed. The caller commits.
    /// </summary>
    Task<bool> ProjectAcceptedHeadAsync(Guid tenantId, Guid formRecordId, long acceptedContentRevision, Guid? acceptedOperationId, CancellationToken cancellationToken);

    /// <summary>
    /// Projects the lifecycle status of the Authority-verified signed header onto form_records (record_status, submitted_on)
    /// only while the projected revision still equals <paramref name="atContentRevision"/>, so a slower writer never
    /// overwrites a newer revision's status. The projection serves listing and filtering only; every lifecycle decision
    /// uses the verified header. Returns true when the row changed. The caller commits.
    /// </summary>
    Task<bool> ProjectLifecycleAsync(Guid tenantId, Guid formRecordId, long atContentRevision, string recordStatus, DateTimeOffset? submittedOn, CancellationToken cancellationToken);

    /// <summary>Upload sessions of the record that could still add a document (open, completed or processed and not yet committed, within the session lifetime).</summary>
    Task<int> CountInFlightUploadSessionsAsync(Guid tenantId, Guid formRecordId, DateTimeOffset notBefore, CancellationToken cancellationToken);

    Task<List<FormRecord>> GetFormRecordsAsync(Guid tenantId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    void AddFormRecord(FormRecord record);

    /// <summary>F-C7-01: the creation fingerprint recorded for a derived record id, or null.</summary>
    Task<FormRecordCreationAttempt?> FindCreationAttemptAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>Inserts the attempt unless one already exists for the record (immediately, inside the scope's transaction); false when one exists.</summary>
    Task<bool> TryAddCreationAttemptAsync(FormRecordCreationAttempt attempt, CancellationToken cancellationToken);

    void StageCandidate(FormRecordRevision headerRevision, IEnumerable<ISignedContentRow> rows);

    Task<FormRecordRevision?> FindStagedHeaderAsync(Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken);

    /// <summary>Every staged non-header row of the operation (typed values and attachment versions), ordered by item id.</summary>
    Task<List<ISignedContentRow>> GetStagedRowsAsync(Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken);

    /// <summary>
    /// IX-2 O-2: the staged header and rows of several (record, operation) pairs with one query per row table — the set-based
    /// form of <see cref="FindStagedHeaderAsync"/> plus <see cref="GetStagedRowsAsync"/>, returning the same rows in the same order
    /// for each pair. A pair with nothing staged is present with a null header and no rows. The rows stay untrusted bytes.
    /// </summary>
    Task<Dictionary<(Guid FormRecordId, Guid ContentChangeOperationId), (FormRecordRevision? Header, List<ISignedContentRow> Rows)>> GetStagedContentBatchAsync(IReadOnlyCollection<(Guid FormRecordId, Guid ContentChangeOperationId)> pairs, CancellationToken cancellationToken);

    // Documents
    Task<UploadSession?> FindUploadSessionAsync(Guid tenantId, Guid uploadSessionId, CancellationToken cancellationToken);

    Task<UploadSession?> FindUploadSessionByIdempotencyAsync(Guid tenantId, Guid ownerUserId, string idempotencyKey, CancellationToken cancellationToken);

    Task<List<UploadSession>> GetUploadSessionsForUserAsync(Guid tenantId, Guid ownerUserId, IReadOnlyCollection<string> states, CancellationToken cancellationToken);

    /// <summary>Dashboard: a page of the caller's own sessions, newest first (created time, then id), with the filtered total.</summary>
    Task<StorePage<UploadSession>> QueryUploadSessionsForUserAsync(Guid tenantId, Guid ownerUserId, UploadSessionFilter filter, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>Dashboard: state and creation time of the caller's own sessions created at or after <paramref name="createdFrom"/>.</summary>
    Task<List<UploadSessionStatistic>> GetUploadSessionStatisticsAsync(Guid tenantId, Guid ownerUserId, DateTimeOffset createdFrom, CancellationToken cancellationToken);

    /// <summary>
    /// Sessions whose plaintext staging object must be purged (tracked for update): unpurged and either still open/received past
    /// their expiry, or terminal (processed, committed, rejected, cancelled, failed, expired) for longer than the grace period.
    /// </summary>
    Task<List<UploadSession>> GetSessionsDueForStagingPurgeAsync(DateTimeOffset now, DateTimeOffset terminalBefore, int limit, CancellationToken cancellationToken);

    void AddUploadSession(UploadSession session);

    void AddProcessingJob(DocumentProcessingJob job);

    Task<DocumentProcessingJob?> LeaseNextProcessingJobAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken);

    Task<DocumentProcessingJob?> FindProcessingJobAsync(Guid uploadSessionId, CancellationToken cancellationToken);

    Task<FileAttachment?> FindAttachmentAsync(Guid tenantId, Guid fileAttachmentId, CancellationToken cancellationToken);

    Task<List<FileAttachment>> GetAttachmentsAsync(Guid formRecordId, CancellationToken cancellationToken);

    void AddAttachment(FileAttachment attachment);

    Task<FileAttachmentVersion?> FindAttachmentVersionAsync(Guid fileAttachmentVersionId, CancellationToken cancellationToken);

    Task<List<FileAttachmentVersion>> GetAttachmentVersionsAsync(Guid fileAttachmentId, CancellationToken cancellationToken);

    void AddAttachmentVersion(FileAttachmentVersion version);

    // Sharing projections
    void AddShareProjection(RecordShare share, IEnumerable<RecordShareField> fields);

    Task<RecordShare?> FindShareProjectionAsync(Guid tenantId, Guid recordShareId, CancellationToken cancellationToken);

    Task<List<RecordShare>> GetSharesOfRecordAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken);

    Task<List<RecordShareField>> GetShareFieldsOfRecordAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>C10 M2: the tracked field rows of one share projection (for an authority-committed scope update).</summary>
    Task<List<RecordShareField>> GetShareFieldsOfShareAsync(Guid tenantId, Guid recordShareId, CancellationToken cancellationToken);

    void AddShareFields(IEnumerable<RecordShareField> fields);

    void RemoveShareFields(IEnumerable<RecordShareField> fields);

    // Teams projections
    void AddTeamProjection(Team team);

    Task<Team?> FindTeamProjectionAsync(Guid tenantId, Guid teamId, CancellationToken cancellationToken);

    Task<List<Team>> GetTeamsAsync(Guid tenantId, CancellationToken cancellationToken);

    void AddTeamMembershipProjection(TeamMembership membership);

    Task<TeamMembership?> FindActiveTeamMembershipProjectionAsync(Guid tenantId, Guid teamId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Phase C8 M1: active membership projection rows of the organization (all teams, or one when <paramref name="teamId"/> is given). Labels only; confers nothing.</summary>
    Task<List<TeamMembership>> GetActiveTeamMembershipsAsync(Guid tenantId, Guid? teamId, CancellationToken cancellationToken);

    /// <summary>Phase C13 (GET /teams/mine): the active membership projection rows of one person in the organization, filtered in SQL. Confers nothing.</summary>
    Task<List<TeamMembership>> GetActiveTeamMembershipsOfUserAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    // Audit projection
    void AddAuditEvent(AuditEvent auditEvent);

    Task<List<AuditEvent>> GetRecordAuditEventsAsync(Guid tenantId, Guid formRecordId, int limit, CancellationToken cancellationToken);

    Task<List<AuditEvent>> GetActorAuditEventsAsync(Guid tenantId, Guid actorUserId, int limit, CancellationToken cancellationToken);

    /// <summary>Dashboard: a page of the caller's own events, newest first (event time, then sequence), with the filtered total.</summary>
    Task<StorePage<AuditEvent>> QueryActorAuditEventsAsync(Guid tenantId, Guid actorUserId, ActorAuditEventFilter filter, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>Dashboard: the distinct categories of the caller's own events (filter choices).</summary>
    Task<List<string>> GetActorAuditCategoriesAsync(Guid tenantId, Guid actorUserId, CancellationToken cancellationToken);

    /// <summary>
    /// C8 M4-2 (PG-054): at most <paramref name="limit"/> events of the organization after <paramref name="after"/>, newest first
    /// (event time descending, then sequence descending). Always predicated on <paramref name="tenantId"/> (R-15: no business RLS).
    /// </summary>
    Task<List<AuditEvent>> QueryOrganizationAuditEventsAsync(Guid tenantId, OrganizationAuditEventFilter filter, AuditEventPosition? after, int limit, CancellationToken cancellationToken);

    /// <summary>C8 M4-2 (PG-055): one event of the organization; another organization's id and an unknown id are both null.</summary>
    Task<AuditEvent?> FindOrganizationAuditEventAsync(Guid tenantId, Guid auditEventId, CancellationToken cancellationToken);

    /// <summary>Events whose target is the given entity, oldest first (incident audit trail).</summary>
    Task<List<AuditEvent>> GetTargetAuditEventsAsync(Guid tenantId, string targetEntityType, Guid targetEntityId, int limit, CancellationToken cancellationToken);

    // Organizations / preferences
    Task<OrganizationBranding?> FindBrandingAsync(Guid tenantId, CancellationToken cancellationToken);

    void AddBranding(OrganizationBranding branding);

    Task<OrganizationSecurityPolicy?> FindSecurityPolicyAsync(Guid tenantId, CancellationToken cancellationToken);

    void AddSecurityPolicy(OrganizationSecurityPolicy policy);

    /// <summary>
    /// Local estimate of records whose projected accepted operation holds rows of the field in the old form: typed plaintext
    /// rows (<paramref name="encryptedForm"/> false) or encrypted rows (true). Phase C6 M0: unresolved records are reported
    /// separately, never guessed (see <see cref="LegacyRecordEstimate"/>).
    /// </summary>
    Task<LegacyRecordEstimate> EstimateOldFormRecordsAsync(Guid fieldDefinitionId, bool encryptedForm, CancellationToken cancellationToken);

    /// <summary>Plaintext rows of the field inside one operation's staged snapshot (used with the authority-accepted head operation for the verified post-check).</summary>
    Task<int> CountPlaintextRowsInOperationAsync(Guid fieldDefinitionId, Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken);

    Task<int> CountEncryptedRowsInOperationAsync(Guid fieldDefinitionId, Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken);

    void AddProtectionMigration(FieldProtectionMigration migration);

    void AddProtectionMigrationItem(FieldProtectionMigrationItem item);

    Task<FieldProtectionMigration?> FindProtectionMigrationAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken);

    /// <summary>The latest migration of a field (highest protection policy revision), tracked.</summary>
    Task<FieldProtectionMigration?> FindLatestProtectionMigrationAsync(Guid fieldDefinitionId, CancellationToken cancellationToken);

    Task<FieldProtectionMigration?> LeaseNextProtectionMigrationAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken);

    Task<List<FieldProtectionMigrationItem>> GetPendingProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, int limit, CancellationToken cancellationToken);

    Task<FieldProtectionMigrationItem?> FindProtectionMigrationItemAsync(Guid fieldProtectionMigrationItemId, CancellationToken cancellationToken);

    Task<HashSet<Guid>> GetProtectionMigrationItemRecordIdsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken);

    /// <summary>Every item of a migration, tracked (post-check results are written onto them).</summary>
    Task<List<FieldProtectionMigrationItem>> GetProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken);

    /// <summary>Items of one record across every protection migration of the form (operation-identity attribution).</summary>
    Task<List<ProtectionMigrationAttempt>> GetProtectionMigrationAttemptsForRecordAsync(Guid formDefinitionId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>Every business record of a form (migration post-check scope; untrusted list, verified record-by-record against the authority).</summary>
    Task<List<Guid>> GetFormRecordIdsOfFormAsync(Guid formDefinitionId, CancellationToken cancellationToken);

    Task<List<FieldProtectionMigrationItem>> GetFailedProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken);

    Task<int> CountPendingProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken);

    /// <summary>Phase C7 M4: the migration's item for one record (tracked), or null.</summary>
    Task<FieldProtectionMigrationItem?> FindProtectionMigrationItemForRecordAsync(Guid fieldProtectionMigrationId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>Phase C7 M4: business form_records rows that exist among the given ids (untrusted; for the bidirectional comparison and item FKs only).</summary>
    Task<HashSet<Guid>> GetExistingFormRecordIdsAsync(IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken);

    /// <summary>Phase C7 M4 (residual exposure, untrusted): rows of the field in the old form across every staged operation the business database holds.</summary>
    Task<int> CountOldFormRowsOfFieldAsync(Guid fieldDefinitionId, bool encryptedForm, CancellationToken cancellationToken);

    void AddProtectionReconciliation(FieldProtectionReconciliation reconciliation);

    Task<FieldProtectionReconciliation?> FindProtectionReconciliationAsync(Guid fieldProtectionReconciliationId, CancellationToken cancellationToken);

    /// <summary>The field's most recently requested reconciliation (tracked), or null.</summary>
    Task<FieldProtectionReconciliation?> FindLatestProtectionReconciliationAsync(Guid fieldDefinitionId, CancellationToken cancellationToken);

    /// <summary>The field's Queued, Running or Blocked reconciliation (tracked), or null.</summary>
    Task<FieldProtectionReconciliation?> FindActiveProtectionReconciliationAsync(Guid fieldDefinitionId, CancellationToken cancellationToken);

    Task<int> CountProtectionReconciliationsOfMigrationAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken);

    /// <summary>Leases the next due reconciliation (FOR UPDATE SKIP LOCKED), or null.</summary>
    Task<FieldProtectionReconciliation?> LeaseNextProtectionReconciliationAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken);

    // ---- Phase C8 (C8-M1-01/02): durable team-membership operations and the per-pair roster watermark ----

    void AddAuthorityCommandOperation(AuthorityCommandOperation operation);

    /// <summary>T1 insert; false when a concurrent request already recorded the same (tenant, key) — the first row wins.</summary>
    Task<bool> TryAddAuthorityCommandOperationAsync(AuthorityCommandOperation operation, CancellationToken cancellationToken);

    /// <summary>The tenant's operation with this exact Authority idempotency key (tracked), or null.</summary>
    Task<AuthorityCommandOperation?> FindAuthorityCommandOperationByKeyAsync(Guid tenantId, string authorityIdempotencyKey, CancellationToken cancellationToken);

    /// <summary>The operation (tracked); <paramref name="lockForUpdate"/> takes <c>SELECT … FOR UPDATE</c>.</summary>
    Task<AuthorityCommandOperation?> FindAuthorityCommandOperationAsync(Guid authorityCommandOperationId, bool lockForUpdate, CancellationToken cancellationToken);

    /// <summary>Leases the next due operation (FOR UPDATE SKIP LOCKED): a due state and a passed <c>next_attempt_on</c>, or a terminal NotCommitted row whose late-commit sweep is due.</summary>
    Task<AuthorityCommandOperation?> LeaseNextAuthorityCommandOperationAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken);

    /// <summary>The team's operations that are not terminal, plus unreviewed failures (read-only).</summary>
    Task<List<AuthorityCommandOperation>> GetOpenAuthorityCommandOperationsAsync(Guid tenantId, Guid teamId, CancellationToken cancellationToken);

    /// <summary>
    /// R-2: the pair's watermark row under <c>SELECT … FOR UPDATE</c>, created first (W = 0, absent) when missing. Concurrent
    /// writers of the same pair serialize on this lock for the rest of the transaction.
    /// </summary>
    Task<TeamMembershipProjectionState> LockTeamMembershipProjectionStateAsync(Guid tenantId, Guid teamId, Guid memberUserId, CancellationToken cancellationToken);

    // ---- Security monitoring (PG-056): incident triage store (untrusted projection class) ----

    /// <summary>
    /// Serializes detections of one problem: takes a transaction-scoped advisory lock on (tenant, key), then returns the
    /// most recent incident with that key (tracked, <c>FOR UPDATE</c>) or null. Concurrent detections wait for each other.
    /// </summary>
    Task<SecurityIncident?> LockLatestSecurityIncidentAsync(Guid tenantId, string deduplicationKey, CancellationToken cancellationToken);

    /// <summary>The tenant's incident (tracked); <paramref name="lockForUpdate"/> takes <c>SELECT … FOR UPDATE</c>.</summary>
    Task<SecurityIncident?> FindSecurityIncidentAsync(Guid tenantId, Guid securityIncidentId, bool lockForUpdate, CancellationToken cancellationToken);

    void AddSecurityIncident(SecurityIncident incident);

    void AddSecurityIncidentOccurrence(SecurityIncidentOccurrence occurrence);

    void AddSecurityIncidentNote(SecurityIncidentNote note);

    /// <summary>Time of the incident's most recent history row, or null.</summary>
    Task<DateTimeOffset?> GetLatestSecurityIncidentOccurrenceOnAsync(Guid securityIncidentId, CancellationToken cancellationToken);

    /// <summary>A page of the tenant's incidents, most recently detected first (last detection, then id), with the filtered total.</summary>
    Task<StorePage<SecurityIncident>> QuerySecurityIncidentsAsync(Guid tenantId, SecurityIncidentFilter filter, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>Incidents of the tenant whose record id ends with <paramref name="recordIdSuffix"/> (lowercase hex), most recent first (bounded).</summary>
    Task<List<SecurityIncident>> FindSecurityIncidentsByRecordSuffixAsync(Guid tenantId, string recordIdSuffix, int limit, CancellationToken cancellationToken);

    /// <summary>Statistics of all the tenant's incidents (no identifiers).</summary>
    Task<List<SecurityIncidentStatistic>> GetSecurityIncidentStatisticsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>The incident's detection history, newest first (bounded).</summary>
    Task<List<SecurityIncidentOccurrence>> GetSecurityIncidentOccurrencesAsync(Guid securityIncidentId, int limit, CancellationToken cancellationToken);

    /// <summary>The incident's notes, oldest first.</summary>
    Task<List<SecurityIncidentNote>> GetSecurityIncidentNotesAsync(Guid securityIncidentId, CancellationToken cancellationToken);

    /// <summary>Phase C16 (SD-1): (request correlation id, incident id) of the tenant's detections with one of the correlation ids.</summary>
    Task<List<(Guid CorrelationIdentifier, Guid SecurityIncidentId)>> FindSecurityIncidentsByCorrelationAsync(Guid tenantId, IReadOnlyCollection<Guid> correlationIdentifiers, CancellationToken cancellationToken);

    /// <summary>Phase C16 (PG-059): per-state job counts of one durable queue of the tenant (documents, exports or imports); counts and times only.</summary>
    Task<List<JobQueueTally>> GetJobQueueTalliesAsync(Guid tenantId, string queueName, CancellationToken cancellationToken);

    // C11 WP1 (WP-0 Section 3.1): access requests. Untrusted business state; every caller-visible use is Authority-filtered.
    Task<Domain.Features.Sharing.RecordAccessRequest?> FindAccessRequestAsync(Guid tenantId, Guid recordAccessRequestId, bool lockForUpdate, CancellationToken cancellationToken);

    /// <summary>The requester's open (Submitted) request for the record, if any.</summary>
    Task<Domain.Features.Sharing.RecordAccessRequest?> FindOpenAccessRequestAsync(Guid tenantId, Guid requesterUserId, Guid formRecordId, CancellationToken cancellationToken);

    /// <summary>Requests the requester submitted on or after <paramref name="since"/>, whatever their outcome (the rolling cap, R-4).</summary>
    Task<int> CountAccessRequestsSubmittedSinceAsync(Guid tenantId, Guid requesterUserId, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>The requester's own requests submitted on or after <paramref name="since"/>, newest first, skipping <paramref name="offset"/> rows.</summary>
    Task<List<Domain.Features.Sharing.RecordAccessRequest>> GetAccessRequestsOfRequesterAsync(Guid tenantId, Guid requesterUserId, DateTimeOffset since, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>Open requests of the given records submitted on or after <paramref name="submittedSince"/> (unexpired) or with a linked approval (which never expires), oldest first (bounded).</summary>
    Task<List<Domain.Features.Sharing.RecordAccessRequest>> GetOpenAccessRequestsOfRecordsAsync(Guid tenantId, IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset submittedSince, int limit, CancellationToken cancellationToken);

    void AddAccessRequest(Domain.Features.Sharing.RecordAccessRequest request);

    /// <summary>
    /// Review C11-R5: a transaction-scoped PostgreSQL advisory lock for one access request, held until this scope ends. It serializes approval,
    /// decline and cancel of the request across the external C10 command (which runs in other transactions). With <paramref name="wait"/> false it
    /// only tries and reports whether it was acquired.
    /// </summary>
    Task<bool> AcquireAccessRequestLockAsync(Guid recordAccessRequestId, bool wait, CancellationToken cancellationToken);

    // C11 WP2 (WP-0 Section 3.2): per-user notifications (no text column).
    /// <summary>
    /// Inserts the notification in this scope's transaction unless an equal one exists (<c>ON CONFLICT DO NOTHING</c>), so a concurrent or replayed
    /// producer never fails the producer's own commit (review C11-R2 #4).
    /// </summary>
    Task InsertNotificationIfAbsentAsync(Domain.Features.Notifications.UserNotification notification, CancellationToken cancellationToken);

    /// <summary>Whether a notification of this kind already exists for the recipient and command (deduplication of idempotent replays).</summary>
    Task<bool> NotificationExistsForCommandAsync(Guid tenantId, Guid recipientUserId, string notificationKindName, Guid sourceSecurityCommandId, CancellationToken cancellationToken);

    /// <summary>Whether a notification of this kind already exists for the recipient and upload session.</summary>
    Task<bool> NotificationExistsForUploadAsync(Guid tenantId, Guid recipientUserId, string notificationKindName, Guid uploadSessionId, CancellationToken cancellationToken);

    /// <summary>The recipient's notifications created on or after <paramref name="since"/>, not dismissed, newest first, skipping <paramref name="offset"/> rows.</summary>
    Task<List<Domain.Features.Notifications.UserNotification>> GetNotificationsAsync(Guid tenantId, Guid recipientUserId, DateTimeOffset since, int offset, int limit, CancellationToken cancellationToken);

    Task<Domain.Features.Notifications.UserNotification?> FindNotificationAsync(Guid tenantId, Guid recipientUserId, Guid userNotificationId, CancellationToken cancellationToken);

    /// <summary>Unread, not dismissed notifications of the recipient since <paramref name="since"/>, counted up to <paramref name="cap"/>.</summary>
    Task<int> CountUnreadNotificationsAsync(Guid tenantId, Guid recipientUserId, DateTimeOffset since, int cap, CancellationToken cancellationToken);

    Task<UserUiPreference?> FindUiPreferenceAsync(Guid userId, CancellationToken cancellationToken);

    void AddUiPreference(UserUiPreference preference);

    Task<OrganizationSetting?> FindOrganizationSettingAsync(Guid tenantId, CancellationToken cancellationToken);

    void AddOrganizationSetting(OrganizationSetting setting);

    Task<UserPreference?> FindUserPreferenceAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    void AddUserPreference(UserPreference preference);

    // Exports (Phase C12 WP2/WP3; untrusted hints, the Authority holds every binding)

    /// <summary>Transaction-scoped advisory lock of (organization, user): serializes the per-user open-job limit (WP-0 §3.5 step 2).</summary>
    Task AcquireExportSubmissionLockAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Non-terminal jobs (Admitted, Generating, Publishing) of the user.</summary>
    /// <summary>
    /// C12 review finding 4: the user's open jobs that hold an Authority authorization, plus Admitted jobs without one created at or after
    /// <paramref name="admittedSince"/> (a submission still being admitted); older unauthorized submissions do not count.
    /// </summary>
    Task<int> CountOpenExportJobsAsync(Guid tenantId, Guid userId, DateTimeOffset admittedSince, CancellationToken cancellationToken);

    Task<Domain.Features.Exports.ExportJob?> FindExportJobByIdempotencyKeyAsync(Guid tenantId, Guid userId, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>The user's own job (tracked); null for an absent id, another user's or another organization's job.</summary>
    Task<Domain.Features.Exports.ExportJob?> FindExportJobAsync(Guid tenantId, Guid userId, Guid exportJobId, CancellationToken cancellationToken);

    /// <summary>The user's own jobs, newest first, keyset after (createdOn, id); pre-authorization refusals excluded.</summary>
    Task<List<Domain.Features.Exports.ExportJob>> GetExportJobsOfRequesterAsync(Guid tenantId, Guid userId, DateTimeOffset? beforeCreatedOn, Guid? beforeExportJobId, int limit, CancellationToken cancellationToken);

    void AddExportJob(Domain.Features.Exports.ExportJob job);

    void AddExportJobRecords(IEnumerable<Domain.Features.Exports.ExportJobRecord> records);

    /// <summary>The job's records in sequence order (tracked).</summary>
    Task<List<Domain.Features.Exports.ExportJobRecord>> GetExportJobRecordsAsync(Guid exportJobId, CancellationToken cancellationToken);

    void AddExportJobPart(Domain.Features.Exports.ExportJobPart part);

    /// <summary>Every part attempt of the job (tracked), in sequence then creation order.</summary>
    Task<List<Domain.Features.Exports.ExportJobPart>> GetExportJobPartsAsync(Guid exportJobId, CancellationToken cancellationToken);

    /// <summary>Takes the job's step lease when it is free, expired or already held by <paramref name="leaseOwner"/> (one UPDATE; true when taken).</summary>
    Task<bool> TryAcquireExportJobLeaseAsync(Guid exportJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken);

    Task ReleaseExportJobLeaseAsync(Guid exportJobId, string leaseOwner, CancellationToken cancellationToken);

    /// <summary>C12 review finding 6: extends the step lease only while <paramref name="leaseOwner"/> still holds it unexpired at <paramref name="now"/>.</summary>
    Task<bool> RenewExportJobLeaseAsync(Guid exportJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken);

    /// <summary>Sweeper (service identity): jobs past their expiry or generation deadline, and stale pre-authorization submissions (tracked).</summary>
    Task<List<Domain.Features.Exports.ExportJob>> GetExportJobsDueForSweepAsync(DateTimeOffset now, DateTimeOffset staleSubmissionBefore, int limit, CancellationToken cancellationToken);

    /// <summary>Sweeper: unpurged parts of purgeable jobs and uncommitted attempts older than <paramref name="uncommittedBefore"/> (tracked).</summary>
    Task<List<Domain.Features.Exports.ExportJobPart>> GetExportPartsDueForPurgeAsync(DateTimeOffset now, DateTimeOffset uncommittedBefore, IReadOnlyCollection<string> retryableErrorCodes, int limit, CancellationToken cancellationToken);

    // Imports (Phase C13 WP2/WP3; untrusted hints, the Authority holds the approved item set, the bound digests and the evidence)

    /// <summary>Transaction-scoped advisory lock of (organization, user) for imports: serializes the per-user open-job limit (WP-0 §3.6).</summary>
    Task AcquireImportSubmissionLockAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Transaction-scoped advisory lock of the organization for imports: serializes the organization's pacing reservations (WP-0 §3.6, §8) and
    /// the duplicate-ledger check and write around a duplicate-detected commit (§3.9).
    /// </summary>
    Task AcquireImportOrganizationLockAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>The latest pacing reservation end over the organization's import jobs that is after <paramref name="now"/>, or null.</summary>
    Task<DateTimeOffset?> GetImportPacingHorizonAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The user's non-terminal import jobs.</summary>
    Task<int> CountOpenImportJobsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>The user's job created with this Idempotency-Key digest (tracked), or null.</summary>
    Task<Domain.Features.Imports.ImportJob?> FindImportJobByIdempotencyKeyDigestAsync(Guid tenantId, Guid userId, string idempotencyKeyDigest, CancellationToken cancellationToken);

    /// <summary>The user's own import job (tracked); null for an absent id, another user's or another organization's job.</summary>
    Task<Domain.Features.Imports.ImportJob?> FindImportJobAsync(Guid tenantId, Guid userId, Guid importJobId, CancellationToken cancellationToken);

    /// <summary>The user's own import jobs, newest first, keyset after (createdOn, id).</summary>
    Task<List<Domain.Features.Imports.ImportJob>> GetImportJobsOfRequesterAsync(Guid tenantId, Guid userId, DateTimeOffset? beforeCreatedOn, Guid? beforeImportJobId, int limit, CancellationToken cancellationToken);

    void AddImportJob(Domain.Features.Imports.ImportJob job);

    void AddImportJobPart(Domain.Features.Imports.ImportJobPart part);

    /// <summary>Every part of the job (tracked), in kind, sequence, then creation order.</summary>
    Task<List<Domain.Features.Imports.ImportJobPart>> GetImportJobPartsAsync(Guid importJobId, CancellationToken cancellationToken);

    // Phase C17 (OD-AI-15/16): migration import jobs, their staged package parts and the imported-revision provenance markers.

    /// <summary>The user's migration import created with this Idempotency-Key digest (tracked), or null.</summary>
    Task<Domain.Features.Imports.MigrationImportJob?> FindMigrationImportJobByIdempotencyKeyDigestAsync(Guid tenantId, Guid userId, string idempotencyKeyDigest, CancellationToken cancellationToken);

    /// <summary>The user's own migration import (tracked); null for an absent id, another user's or another organization's job.</summary>
    Task<Domain.Features.Imports.MigrationImportJob?> FindMigrationImportJobAsync(Guid tenantId, Guid userId, Guid migrationImportJobId, CancellationToken cancellationToken);

    /// <summary>The user's own migration imports, newest first (at most <paramref name="limit"/>).</summary>
    Task<List<Domain.Features.Imports.MigrationImportJob>> GetMigrationImportJobsOfRequesterAsync(Guid tenantId, Guid userId, int limit, CancellationToken cancellationToken);

    void AddMigrationImportJob(Domain.Features.Imports.MigrationImportJob job);

    void AddMigrationImportJobPart(Domain.Features.Imports.MigrationImportJobPart part);

    /// <summary>Every part of the migration import (tracked), in sequence, then creation order.</summary>
    Task<List<Domain.Features.Imports.MigrationImportJobPart>> GetMigrationImportJobPartsAsync(Guid migrationImportJobId, CancellationToken cancellationToken);

    void AddImportedRecordRevision(Domain.Features.Imports.ImportedRecordRevision revision);

    /// <summary>The provenance markers of a record (by content revision), or of none.</summary>
    Task<List<Domain.Features.Imports.ImportedRecordRevision>> GetImportedRecordRevisionsAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken);

    void AddImportJobRows(IEnumerable<Domain.Features.Imports.ImportJobRow> rows);

    /// <summary>The job's rows in item-ordinal order (tracked).</summary>
    Task<List<Domain.Features.Imports.ImportJobRow>> GetImportJobRowsAsync(Guid importJobId, CancellationToken cancellationToken);

    /// <summary>Fourth AI review F6: the job's one row with <paramref name="itemPath"/> (tracked; <c>uq_import_job_rows_path</c>), or null.</summary>
    Task<Domain.Features.Imports.ImportJobRow?> FindImportJobRowAsync(Guid importJobId, string itemPath, CancellationToken cancellationToken);

    /// <summary>Takes the job's step lease when it is free, expired or already held by <paramref name="leaseOwner"/> (one UPDATE; true when taken).</summary>
    Task<bool> TryAcquireImportJobLeaseAsync(Guid importJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken);

    /// <summary>Extends the step lease only while <paramref name="leaseOwner"/> still holds it unexpired at <paramref name="now"/>.</summary>
    Task<bool> RenewImportJobLeaseAsync(Guid importJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken);

    Task ReleaseImportJobLeaseAsync(Guid importJobId, string leaseOwner, CancellationToken cancellationToken);

    /// <summary>Sweeper (service identity): open jobs past <c>expires_on</c>, and terminal jobs whose artifacts are due for erasure at <paramref name="erasableTerminalBefore"/> (tracked).</summary>
    Task<List<Domain.Features.Imports.ImportJob>> GetImportJobsDueForSweepAsync(DateTimeOffset now, DateTimeOffset erasableTerminalBefore, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Sweeper (service identity), owner decision 2026-11-29 (item 4) and the late outcome reconciliation (WP-0 §3.14): terminal, approved jobs
    /// whose outcomes were not yet derived from the Authority's evidence (<c>outcome_evidence_read_on</c> unset: the job ended without readable
    /// evidence), or, with duplicate detection, whose duplicate ledger has not yet been reconciled (<c>ledger_reconciled_on</c> unset), least
    /// recently attempted first (never attempted first, then by the last failed attempt), then oldest first (tracked; review M3: a job that keeps
    /// failing never blocks the others). Independent of erasure. A job whose reconciliation stopped on an integrity failure
    /// (<c>evidence_reconciliation_stopped_on</c>) is not returned (third AI review minor 4). The predicate is the partial index's filter.
    /// </summary>
    Task<List<Domain.Features.Imports.ImportJob>> GetImportJobsAwaitingEvidenceReconciliationAsync(int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Sweeper (service identity), duplicate-ledger review M2 (b): open, approved jobs with duplicate detection whose step lease expired without
    /// being released (a step that crashed), by lease expiry (not tracked: the sweeper writes only ledger entries and releases that lease).
    /// </summary>
    Task<List<Domain.Features.Imports.ImportJob>> GetOpenImportJobsWithExpiredLeaseAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>Phase C16: one import job of the organization, whoever requested it (tracked; the operator workflow), or null.</summary>
    Task<Domain.Features.Imports.ImportJob?> FindImportJobOfTenantAsync(Guid tenantId, Guid importJobId, CancellationToken cancellationToken);

    /// <summary>
    /// Phase C16 (R4): the organization's approved, terminal import jobs whose outcomes are still provisional or whose duplicate ledger is not
    /// reconciled (they may hold source keys), including those whose reconciliation stopped on an integrity failure; most recent end first.
    /// </summary>
    Task<List<Domain.Features.Imports.ImportJob>> GetUnresolvedImportJobsAsync(Guid tenantId, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Phase C16 (OD-AI-10): record ids to nominate to the Authority's AbandonRecordRegistration (untrusted hints; the Authority decides): a
    /// creation attempt older than <paramref name="registeredBefore"/> whose record has no projected accepted content, and an import row of a
    /// terminal job that ended before it with the evidence-derived outcome RegisteredNotCommitted; excluding ids with a terminal check or a
    /// check after <paramref name="recheckAfter"/>. Oldest first, across organizations (the Worker).
    /// </summary>
    Task<List<(Guid TenantId, Guid FormRecordId)>> GetRegistrationAbandonmentCandidatesAsync(DateTimeOffset registeredBefore, DateTimeOffset recheckAfter, int limit, CancellationToken cancellationToken);

    /// <summary>Phase C16: the abandonment bookkeeping row of one record (tracked), or null.</summary>
    Task<Domain.Features.Imports.RecordRegistrationAbandonmentCheck?> FindRegistrationAbandonmentCheckAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken);

    void AddRegistrationAbandonmentCheck(Domain.Features.Imports.RecordRegistrationAbandonmentCheck check);

    /// <summary>Phase C16: abandoned records whose business cleanup (child-list slot, audit event) is not done yet (tracked).</summary>
    Task<List<Domain.Features.Imports.RecordRegistrationAbandonmentCheck>> GetPendingAbandonmentCleanupsAsync(int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Duplicate-ledger review M2 (a), third AI review M-C: the rows of other import jobs of the organization than
    /// <paramref name="excludedImportJobId"/>, with duplicate detection, open or terminal without a reconciled ledger, of the form, whose stored
    /// (key version, MAC) is one of <paramref name="candidates"/> and whose outcome is not one that is never a commit
    /// (<c>ImportRowOutcomes.NeverCommitted</c>) and that is not a yield (a <c>DataError</c> row with a duplicate yield code,
    /// <c>ImportErrorCodes.IsDuplicateYield</c>; fourth AI review F1: any other data error may hold a commit the create path refused after),
    /// each with its job's approval time, id, whether that job is open and whether its evidence reconciliation stopped; the caller decides
    /// whether to yield (a deterministic order of the jobs). The MAC parameter is typed as the column (<c>character(64)[]</c>) so the partial index
    /// <c>ix_import_job_rows_ledger_mac</c> is usable (third AI review minor 2).
    /// </summary>
    Task<List<ImportLedgerMacHolder>> FindImportRowsHoldingLedgerMacAsync(Guid tenantId, Guid itemFormDefinitionId, IReadOnlyCollection<(int MacKeyVersion, string MacHex)> candidates, Guid excludedImportJobId, CancellationToken cancellationToken);

    /// <summary>The organization's duplicate-ledger MAC key versions, ascending.</summary>
    Task<List<Domain.Features.Imports.ImportDuplicateMacKey>> GetImportDuplicateMacKeysAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Inserts the key version unless that (organization, version) exists; true when inserted (committed by the caller).</summary>
    Task<bool> TryAddImportDuplicateMacKeyAsync(Domain.Features.Imports.ImportDuplicateMacKey key, CancellationToken cancellationToken);

    /// <summary>Ledger entries of the form and kind whose (key version, MAC) is in <paramref name="candidates"/>.</summary>
    Task<List<Domain.Features.Imports.ImportDuplicateKey>> FindImportDuplicateKeysAsync(Guid tenantId, Guid targetFormDefinitionId, string duplicateKeyKindName, IReadOnlyCollection<(int MacKeyVersion, string MacHex)> candidates, CancellationToken cancellationToken);

    /// <summary>Inserts the ledger entry unless an equal (organization, form, kind, key version, MAC) entry exists (idempotent).</summary>
    Task AddImportDuplicateKeyIfAbsentAsync(Domain.Features.Imports.ImportDuplicateKey key, CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);
}

public sealed record UserPresenceSnapshot(Guid UserId, DateTimeOffset? LastHeartbeatOn, DateTimeOffset? LastInteractionOn);
