namespace EnterpriseForms.Contracts.Features;

// ---- Phase C16 (SD-1..SD-3, PG-057, PG-059; feature SecurityOperations). Counts, codes, identifiers, revisions, digests and times
// only: never record content, note text or resolution text. ----

/// <summary>
/// SD-2: the organization's security summary for Organization Owners and Security Administrators (Authority
/// <c>view_security_summary</c>). Counts only: no incident list, no record identifier, no investigator. Read from the business triage
/// store; zero incidents is not evidence that data was verified.
/// </summary>
public sealed record SecuritySummaryResponse(
    int OpenIncidentCount,
    int InvestigatingIncidentCount,
    int ActiveCriticalIncidentCount,
    int ActiveHighIncidentCount,
    int ConfirmedIntegrityFailureCount,
    int ClosedIncidentCount,
    DateTimeOffset ComputedOn,
    string CoverageStatementCode);

/// <summary>
/// SD-1: one journal-sourced integrity incident (an Authority <c>IntegrityVerificationFailed</c> content-journal entry). The record
/// identifier is shown only when the viewer may discover the record (<c>RecordWithheld</c> otherwise). <c>TriageIncidentId</c> links the
/// entry to the business triage incident that recorded the same request, when one exists; census and index-build detections have none.
/// </summary>
public sealed record JournalIntegrityIncidentResponse(
    long JournalStreamRevision,
    DateTimeOffset JournalCreatedOn,
    string FailureReasonCode,
    string ObserverKind,
    string? ObservedByWorkloadName,
    long CommittedContentRevision,
    bool RecordWithheld,
    Guid? FormRecordId,
    string? RecordReference,
    string JournalEntryDigestHex,
    string ArchiveDeliveryState,
    Guid? TriageIncidentId,
    string? TriageIncidentReference);

/// <param name="TotalIncidentCount">All journaled integrity failures of the organization (not only this page).</param>
/// <param name="NextBeforeStreamRevision">Pass as <c>before</c> for the next (older) page; null on the last page.</param>
public sealed record JournalIntegrityIncidentPageResponse(IReadOnlyList<JournalIntegrityIncidentResponse> Items, int TotalIncidentCount, long? NextBeforeStreamRevision, long ContentIntegrityRevision);

/// <summary>SD-1: one investigation disposition as journaled by the Authority (tamper-evident history of the triage incident).</summary>
public sealed record SecurityIncidentDispositionResponse(
    long JournalStreamRevision,
    DateTimeOffset RecordedOn,
    string IncidentStatusName,
    Guid? AssignedToUserId,
    string? AssignedToDisplayName,
    bool ResolutionDigestPresent,
    bool ResolutionDigestMatchesCurrent,
    long IncidentRevision,
    string ActorDisplayName,
    string JournalEntryDigestHex,
    string ArchiveDeliveryState);

/// <summary>PG-059: one state of a durable job queue. <c>RetriedJobCount</c> is null when the queue keeps no attempt counter.</summary>
public sealed record JobQueueStateResponse(string JobStateName, int JobCount, DateTimeOffset OldestCreatedOn, long OldestAgeSeconds, int? RetriedJobCount);

/// <summary>
/// PG-059 Job and queue operations: one durable queue of the organization (documents, exports or imports), per-state counts and the
/// age of the oldest job per state. Read-only, Security Administrators only. No job payload, file name, record id or error text.
/// </summary>
public sealed record JobQueueResponse(string QueueName, IReadOnlyList<JobQueueStateResponse> States, int TotalJobCount, DateTimeOffset ComputedOn);
