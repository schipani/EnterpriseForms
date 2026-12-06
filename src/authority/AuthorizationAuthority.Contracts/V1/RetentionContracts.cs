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

    /// <summary>C16-AIR-01: an Active Authority-held legal hold covers the record, its form or the organization (409; the item is retained).</summary>
    public const string LegalHoldActive = "RETENTION_LEGAL_HOLD_ACTIVE";

    /// <summary>C16-AIR-01: the item is outside the authorization's scope (form, category or basis) (409, manual review).</summary>
    public const string OutOfScope = "RETENTION_OUT_OF_SCOPE";

    /// <summary>C16-AIR-01: the Authority-held facts do not make the item eligible (status, cut-off, protection upgrade, current version) (409).</summary>
    public const string NotEligible = "RETENTION_NOT_ELIGIBLE";

    /// <summary>C16-AIR-01: the record's head moved since the worker read it (409, retried).</summary>
    public const string HeadChanged = "RETENTION_HEAD_CHANGED";

    /// <summary>C16-AIR-R04: the approver's displayed scope is not the scope the Authority holds.</summary>
    public const string ScopeMismatch = "RETENTION_SCOPE_MISMATCH";
}

public static class RetentionPurgeDecisions
{
    public const string Approve = "Approve";
    public const string Reject = "Reject";
}

/// <summary>Propose a purge (idempotent per id: the same proposer and scope digest replays the state).</summary>
/// <summary>
/// C16-AIR-01: the approved scope is held by the Authority as structured, immutable fields: scope kind (Organization or Form), the form,
/// the categories and, per category, the eligibility cut-off (UTC). Every later disposition is checked against these fields and Authority-held
/// facts only. <c>AuthorizationScopeDigestHex</c> is the business proposal's digest, kept for correlation.
/// </summary>
public sealed record ProposeRetentionPurgeRequest(
    Guid OrganizationId,
    Guid RetentionPurgeAuthorizationId,
    string DispositionBasis,
    string AuthorizationScopeDigestHex,
    string ScopeKind,
    Guid? FormDefinitionId,
    IReadOnlyList<string> CategoryNames,
    IReadOnlyList<RetentionCategoryCutoff> Cutoffs);

/// <summary>C16-AIR-01: the eligibility cut-off of one authorized category (a list on the wire: category names stay exact identifiers).</summary>
public sealed record RetentionCategoryCutoff(string CategoryName, DateTimeOffset CutoffOn);

/// <summary>Approve (step-up) or Reject a proposed purge; the decider must differ from the proposer.</summary>
/// <remarks>C16-AIR-R04: an approval carries the scope the approver was shown (<paramref name="ExpectedScope"/>); the Authority refuses it unless it is exactly the
/// structured scope it holds (409 RETENTION_SCOPE_MISMATCH).</remarks>
public sealed record DecideRetentionPurgeRequest(Guid OrganizationId, string Decision, string? StepUpEvidence = null, RetentionApprovedScope? ExpectedScope = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", Decision = ").Append(Decision)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]")
            .Append(", ExpectedScope = ").Append(ExpectedScope);
        return true;
    }
}

/// <summary>C16-AIR-R04: a purge scope as an approver sees it (scope kind, form, categories and their cut-offs).</summary>
public sealed record RetentionApprovedScope(string ScopeKind, Guid? FormDefinitionId, IReadOnlyList<string> CategoryNames, IReadOnlyList<RetentionCategoryCutoff> Cutoffs);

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
    DateTimeOffset AuthorizationExpiresOn,
    string ScopeKind,
    Guid? FormDefinitionId,
    IReadOnlyList<string> CategoryNames,
    IReadOnlyList<RetentionCategoryCutoff> Cutoffs,
    Guid? DecidedByPlatformOperatorId = null);

/// <summary>Workload: purge one record's content under an Approved authorization.</summary>
/// <remarks>
/// C16-AIR-01: <c>ObservedItems</c> are the record's current accepted rows as the worker read them; the Authority verifies them against
/// the accepted head in the same call (tampering quarantines instead of purging) and reads the signed header status from them.
/// </remarks>
/// <remarks>C16-AIR-R01: <paramref name="AttachmentVersionRowsBase64"/> are the canonical bytes of every attachment-version row the worker would delete the
/// ciphertext of; the Authority returns only the object keys of rows it accepted at some revision of this record.</remarks>
public sealed record PurgeRecordContentRequest(Guid OrganizationId, Guid FormRecordId, string CategoryName, Guid ExpectedCommittedOperationId, IReadOnlyList<StagedContentItem> ObservedItems,
    IReadOnlyList<string>? AttachmentVersionRowsBase64 = null);

/// <remarks>C16-AIR-R01: the worker deletes exactly <paramref name="VerifiedStorageObjectKeys"/>; rows the Authority never accepted are counted, never deleted.</remarks>
public sealed record PurgeRecordContentResult(Guid FormRecordId, bool AlreadyPurged, long PurgedContentRevision, DateTimeOffset ContentPurgedOn,
    IReadOnlyList<string>? VerifiedStorageObjectKeys = null, int UnverifiedAttachmentRowCount = 0);

/// <summary>Workload: dispose one field's values in every accepted revision before the current head (DR-C7-4).</summary>
public sealed record DisposeFieldHistoryRequest(Guid OrganizationId, Guid FormRecordId, Guid FieldDefinitionId);

/// <summary>Revisions strictly below <c>DisposedBeforeContentRevision</c> may now lack the field's value rows; the current head is never affected.</summary>
public sealed record DisposeFieldHistoryResult(Guid FormRecordId, Guid FieldDefinitionId, long DisposedBeforeContentRevision, Guid? CurrentCommittedOperationId, bool AlreadyDisposed);

/// <summary>C16-AIR-02: workload: dispose one attachment version's ciphertext (never a version of the current head).</summary>
/// <remarks>C16-AIR-R01: <paramref name="AttachmentVersionCanonicalBytesBase64"/> is the version row; its digest must equal the accepted leaf.</remarks>
public sealed record DisposeAttachmentVersionRequest(Guid OrganizationId, Guid FormRecordId, Guid FileAttachmentId, int AttachmentVersionNumber, string? AttachmentVersionCanonicalBytesBase64 = null);

/// <remarks>C16-AIR-R01: the only object the worker may delete: the storage key of the accepted version row.</remarks>
public sealed record DisposeAttachmentVersionResult(Guid FormRecordId, Guid FileAttachmentId, int AttachmentVersionNumber, bool AlreadyDisposed, string? VerifiedStorageObjectKey = null);

/// <summary>C16-AIR-02: an attachment version whose ciphertext an approved purge disposed (Authority-recorded).</summary>
public sealed record DisposedAttachmentVersion(Guid FileAttachmentId, int AttachmentVersionNumber);

/// <summary>C16-AIR-01: place an Authority-held legal hold (Organization Owner or Security Administrator, step-up).</summary>
public sealed record PlaceRetentionLegalHoldRequest(Guid OrganizationId, Guid RetentionLegalHoldId, string HoldScopeName, Guid? FormDefinitionId, Guid? FormRecordId, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", RetentionLegalHoldId = ").Append(RetentionLegalHoldId)
            .Append(", HoldScopeName = ").Append(HoldScopeName)
            .Append(", FormDefinitionId = ").Append(FormDefinitionId)
            .Append(", FormRecordId = ").Append(FormRecordId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

public sealed record ReleaseRetentionLegalHoldRequest(Guid OrganizationId, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

public sealed record RetentionLegalHoldState(
    Guid RetentionLegalHoldId,
    Guid OrganizationId,
    string HoldScopeName,
    Guid? FormDefinitionId,
    Guid? FormRecordId,
    string HoldStatusName,
    Guid? PlacedByAuthorityUserId,
    DateTimeOffset HoldPlacedOn,
    Guid? ReleasedByAuthorityUserId,
    DateTimeOffset? HoldReleasedOn,
    Guid? PlacedByPlatformOperatorId = null);
