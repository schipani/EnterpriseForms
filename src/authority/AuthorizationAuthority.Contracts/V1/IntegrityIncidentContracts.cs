namespace AuthorizationAuthority.Contracts.V1;

// ---- Phase C16 (SD-1; PB DASHBOARD_SECURITY_MONITORING_STATUS §4): journal-sourced integrity incidents and journaled incident
// dispositions. Codes, identifiers, revisions, digests and times only: never record content, note text or resolution text. ----

/// <summary>
/// One page of the organization's <c>IntegrityVerificationFailed</c> content-journal entries, newest first. Read-only; needs
/// <c>view_security_incidents</c> (Security Administrators and Security Auditors). <paramref name="BeforeStreamRevision"/> is the
/// previous page's <see cref="IntegrityIncidentPage.NextBeforeStreamRevision"/>.
/// </summary>
public sealed record IntegrityIncidentQueryRequest(Guid OrganizationId, int PageSize, long? BeforeStreamRevision, Guid CorrelationId);

/// <param name="ObserverKind"><c>user</c> (a delegated user's verified read) or <c>workload</c> (verifier census, index builder).</param>
/// <param name="ObservedByWorkloadName">The observing workload for <c>workload</c> observations; null otherwise.</param>
/// <param name="ArchiveDeliveryState">Pending, Anchored or VerificationFailed: the archive state of this journal entry.</param>
public sealed record IntegrityJournalIncident(
    Guid FormRecordId,
    long CommittedContentRevision,
    string FailureReasonCode,
    string ObserverKind,
    Guid? ObservedByUserId,
    string? ObservedByWorkloadName,
    Guid? CorrelationId,
    string JournalStreamName,
    long JournalStreamRevision,
    string JournalEntryDigestHex,
    string ArchiveDeliveryState,
    DateTimeOffset JournalCreatedOn);

/// <param name="TotalIncidentCount">All IntegrityVerificationFailed entries of the organization (not only this page).</param>
public sealed record IntegrityIncidentPage(
    Guid OrganizationId,
    IReadOnlyList<IntegrityJournalIncident> Items,
    long? NextBeforeStreamRevision,
    int TotalIncidentCount,
    long ContentIntegrityRevision,
    Guid CorrelationId);

/// <summary>
/// Records one investigation disposition of a business triage incident as an audit-journal entry (hash-chained and archived like
/// every journal entry), so the investigation history is tamper-evident independently of business PostgreSQL. Needs
/// <c>administer_security</c>. The resolution text never reaches the Authority: only its SHA-256 (lower-case hex) does.
/// </summary>
/// <param name="IncidentRevision">The business incident revision this disposition produces.</param>
public sealed record RecordIncidentDispositionRequest(
    Guid OrganizationId,
    Guid SecurityIncidentId,
    string IncidentStatusName,
    Guid? AssignedToUserId,
    string? ResolutionExplanationDigestHex,
    long IncidentRevision,
    Guid CorrelationId,
    Guid? SecurityIncidentNoteId = null,
    string? InvestigationNoteDigestHex = null);

public sealed record IncidentDispositionRecorded(Guid OrganizationId, Guid SecurityIncidentId, long JournalStreamRevision, string JournalEntryDigestHex, Guid CorrelationId);

/// <summary>The journaled dispositions of one incident, newest first (at most 100). Needs <c>view_security_incidents</c>.</summary>
public sealed record IncidentDispositionQueryRequest(Guid OrganizationId, Guid SecurityIncidentId, Guid CorrelationId);

public sealed record IncidentDispositionEntry(
    long JournalStreamRevision,
    DateTimeOffset RecordedOn,
    string IncidentStatusName,
    Guid? AssignedToUserId,
    bool ResolutionExplanationDigestPresent,
    string? ResolutionExplanationDigestHex,
    long IncidentRevision,
    Guid ActorUserId,
    string JournalEntryDigestHex,
    string ArchiveDeliveryState,
    Guid? SecurityIncidentNoteId = null,
    string? InvestigationNoteDigestHex = null);

public sealed record IncidentDispositionHistory(Guid OrganizationId, Guid SecurityIncidentId, IReadOnlyList<IncidentDispositionEntry> Items, Guid CorrelationId);

public static class IntegrityIncidentObserverKinds
{
    public const string User = "user";
    public const string Workload = "workload";
}
