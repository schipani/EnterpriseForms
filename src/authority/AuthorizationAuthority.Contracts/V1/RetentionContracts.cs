namespace AuthorizationAuthority.Contracts.V1;

// Phase C16 (OD-AI-9, G16, DR-C7-4): retention purge authorizations and content dispositions. Private internal contract (/internal/v1),
// snake_case JSON. Proposal, decision and withdrawal carry the delegated user; the disposition routes are business-workload only (the
// retention worker) and require an Approved, unexpired authorization of the same organization. Nothing here returns record content.

/// <summary>Error codes of the retention routes and the content read answer of a purged record.</summary>
public static class RetentionErrorCodes
{
    /// <summary>The record's content was disposed by an approved retention purge (410 on head/history/prepare; a verification result code).</summary>
    public const string RecordPurged = "RECORD_PURGED";

    /// <summary>The approver is the proposer (two-person rule, 403).</summary>
    public const string SelfApprovalRefused = "RETENTION_PURGE_SELF_APPROVAL_REFUSED";

    /// <summary>The caller holds neither manage_configuration nor administer_security in the organization (403).</summary>
    public const string PermissionRequired = "RETENTION_PURGE_PERMISSION_REQUIRED";

    /// <summary>The authorization is not in the state the request needs (not Proposed for a decision, not Approved or expired for a disposition; 409).</summary>
    public const string AuthorizationConflict = "RETENTION_PURGE_AUTHORIZATION_CONFLICT";

    /// <summary>The record's content head is quarantined; a quarantined record is never disposed automatically (409, manual review).</summary>
    public const string RecordQuarantined = "RETENTION_RECORD_QUARANTINED";
}

public static class RetentionPurgeDecisions
{
    public const string Approve = "Approve";
    public const string Reject = "Reject";
}

/// <summary>Propose a purge (idempotent per id: the same proposer and scope digest replays the state).</summary>
public sealed record ProposeRetentionPurgeRequest(Guid OrganizationId, Guid RetentionPurgeAuthorizationId, string DispositionBasis, string AuthorizationScopeDigestHex);

/// <summary>Approve (step-up) or Reject a proposed purge; the decider must differ from the proposer.</summary>
public sealed record DecideRetentionPurgeRequest(Guid OrganizationId, string Decision, string? StepUpEvidence = null);

public sealed record WithdrawRetentionPurgeRequest(Guid OrganizationId);

public sealed record RetentionPurgeAuthorizationState(
    Guid RetentionPurgeAuthorizationId,
    Guid OrganizationId,
    string DispositionBasis,
    string AuthorizationStatus,
    string AuthorizationScopeDigestHex,
    Guid ProposedByAuthorityUserId,
    DateTimeOffset AuthorizationProposedOn,
    Guid? DecidedByAuthorityUserId,
    DateTimeOffset? AuthorizationDecidedOn,
    DateTimeOffset AuthorizationExpiresOn);

/// <summary>Workload: purge one record's content under an Approved authorization.</summary>
public sealed record PurgeRecordContentRequest(Guid OrganizationId, Guid FormRecordId);

public sealed record PurgeRecordContentResult(Guid FormRecordId, bool AlreadyPurged, long PurgedContentRevision, DateTimeOffset ContentPurgedOn);

/// <summary>Workload: dispose one field's values in every accepted revision before the current head (DR-C7-4).</summary>
public sealed record DisposeFieldHistoryRequest(Guid OrganizationId, Guid FormRecordId, Guid FieldDefinitionId);

/// <summary>Revisions strictly below <c>DisposedBeforeContentRevision</c> may now lack the field's value rows; the current head is never affected.</summary>
public sealed record DisposeFieldHistoryResult(Guid FormRecordId, Guid FieldDefinitionId, long DisposedBeforeContentRevision, Guid? CurrentCommittedOperationId, bool AlreadyDisposed);
