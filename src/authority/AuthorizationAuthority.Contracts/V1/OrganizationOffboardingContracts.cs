namespace AuthorizationAuthority.Contracts.V1;

// C17 organization offboarding (ADR-PB-013, PB-13 standard, OD-AI-17). Wire names are snake_case (AuthorityJson).

// ---- business plane (workload credential + the delegated Organization Owner's assertion) ----

/// <summary>Request offboarding of the caller's organization: enabled Organization Owner, fresh step-up, Idempotency-Key header.</summary>
public sealed record OffboardingRequestInput(Guid OrganizationId, string? Reason, string? StepUpEvidence)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", Reason = ").Append(Reason)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>Withdraw the organization's case before it is frozen (any enabled owner; fresh step-up).</summary>
public sealed record OffboardingWithdrawInput(Guid OrganizationId, Guid CaseId, string? Reason, string? StepUpEvidence)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", CaseId = ").Append(CaseId)
            .Append(", Reason = ").Append(Reason)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

public sealed record OffboardingStatusQuery(Guid OrganizationId);

public sealed record OffboardingReceiptQuery(Guid OrganizationId, Guid CaseId);

/// <summary>The case as the organization's owners see it (no operator identities, no evidence).</summary>
public sealed record OffboardingCaseStatus(
    Guid CaseId,
    Guid OrganizationId,
    string State,
    string? InterruptedState,
    string? NextStage,
    bool CanWithdraw,
    Guid RequestedByAuthorityUserId,
    string Reason,
    DateTimeOffset RequestedOn,
    DateTimeOffset? VerifiedOn,
    DateTimeOffset? ApprovedOn,
    DateTimeOffset? FrozenOn,
    DateTimeOffset? ExportedOn,
    Guid? ExportJobId,
    DateTimeOffset? HoldsEvaluatedOn,
    string? LegalHoldDetermination,
    DateTimeOffset? RevokedOn,
    DateTimeOffset? DispositionAuthorizedOn,
    DateTimeOffset? DispositionReportedOn,
    DateTimeOffset? CompletedOn,
    DateTimeOffset? ClosedOn,
    string? ClosureReason,
    bool ReceiptAvailable,
    long CaseRevision);

/// <summary>The organization's latest case (null when it never requested offboarding) and whether the caller may request one.</summary>
public sealed record OffboardingStatusResponse(OffboardingCaseStatus? Case, bool CanRequest, bool StepUpOperational, Guid CorrelationId);

/// <summary>One retained or disposed class on the receipt.</summary>
public sealed record OffboardingReceiptClass(string ClassName, string Status, DateTimeOffset? ScheduledDeletionOn, string EvidenceSource, int? DeletedCount, int? RetainedCount, string? NoteCode);

/// <summary>One operator attestation of the receipt (the operator signed the receipt digest with their registered key).</summary>
public sealed record OffboardingReceiptAttestation(Guid PlatformOperatorId, string EvidenceKind, string EvidenceSha256, DateTimeOffset RecordedOn);

/// <summary>The signed receipt: canonical JSON, its SHA-256, the operator attestations and the platform journal anchoring.</summary>
public sealed record OffboardingReceipt(
    Guid CaseId,
    Guid OrganizationId,
    string ReceiptJson,
    string ReceiptSha256,
    IReadOnlyList<OffboardingReceiptClass> Classes,
    IReadOnlyList<OffboardingReceiptAttestation> Attestations,
    DateTimeOffset CompletedOn,
    Guid CorrelationId);

// ---- business workload only (no user assertion): the disposition the business deployment performs ----

public sealed record OffboardingDispositionPendingQuery(int? Limit);

/// <remarks>C17 re-review R-8: <c>RetainedExportJobId</c> is the bound export the run keeps (its package stays available to the case owners until it expires).</remarks>
public sealed record OffboardingDispositionPendingItem(Guid CaseId, Guid OrganizationId, DateTimeOffset DispositionAuthorizedOn, Guid? RetainedExportJobId = null);

public sealed record OffboardingDispositionPending(IReadOnlyList<OffboardingDispositionPendingItem> Items, Guid CorrelationId);

/// <summary>Counts per retention category and outcome (never identifiers or content), as the retention purge engine returned them.</summary>
public sealed record OffboardingDispositionCategory(string CategoryName, int DeletedCount, int RetainedByLegalHoldCount, int RetainedByImmutableAuditPolicyCount, int ExceptionRequiresManualReviewCount);

/// <summary><c>IsComplete</c> false records nothing but progress; the business deployment calls again (the engine resumes by case id).</summary>
public sealed record OffboardingDispositionReportInput(Guid OrganizationId, bool IsComplete, IReadOnlyList<OffboardingDispositionCategory>? Categories);

public sealed record OffboardingDispositionReportResult(Guid CaseId, string State, bool Recorded, Guid CorrelationId);

// ---- platform plane (Platform Console credential + an active operator's assertion) ----

public sealed record OffboardingSearchRequest(string? Status, string? Cursor, int? Limit);

public sealed record OffboardingListItem(Guid CaseId, Guid OrganizationId, string OrganizationDisplayName, string State, string? NextStage, int ApprovalsRecorded, int ApprovalsRequired, DateTimeOffset RequestedOn, long CaseRevision);

public sealed record OffboardingPage(IReadOnlyList<OffboardingListItem> Items, string? NextCursor, int Limit, string Status, string ApprovalAssurance, Guid CorrelationId);

public sealed record OffboardingApprovalView(Guid ApprovalId, string Stage, Guid PlatformOperatorId, string OperatorDisplayName, bool IsMine, string Justification, DateTimeOffset RecordedOn, string State, string? ClosureReason);

public sealed record OffboardingCaseDetail(
    OffboardingCaseStatus Case,
    string OrganizationDisplayName,
    int ApprovalsRecorded,
    int ApprovalsRequired,
    IReadOnlyList<OffboardingApprovalView> Approvals,
    int? RevokedSessionCount,
    int? RevokedUnlockCount,
    int? RevokedExportAuthorizationCount,
    int? RemovedRelationshipCount,
    Guid? RevocationSecurityCommandId,
    string? DispositionReportJson,
    string? ReceiptSha256,
    string? LastFailureCode,
    bool OrganizationWriteFenceEnabled,
    Guid CorrelationId);

/// <summary>
/// One operator decision on one case. <c>Decision</c>: <c>approve</c> (the stage named by <c>Stage</c>, which must be the one the case
/// awaits), <c>withdraw</c> (the operator's own pending approval of that stage), <c>pause</c>, <c>resume</c>, <c>fail</c> and
/// <c>cancel</c>. Export needs <c>ExportJobId</c> and <c>ExportManifestSha256</c>; EvaluateHolds needs <c>LegalHoldDetermination</c> and
/// <c>LegalHoldReference</c>; ReevaluateHolds (C17 re-review R-4, two operators) needs the same and may place one hold
/// (<c>PlaceHoldScope</c> Organization, Form with <c>PlaceHoldFormDefinitionId</c>, or Record with <c>PlaceHoldFormRecordId</c>). The statement
/// (and its SHA-256 every evidence signs) binds those inputs.
/// </summary>
public sealed record OffboardingDecisionRequest(
    string? Decision,
    string? Stage,
    string? ExpectedStatementSha256,
    string? Justification,
    string? EvidenceKind,
    string? Evidence,
    bool DryRun = false,
    Guid? ExportJobId = null,
    string? ExportManifestSha256 = null,
    string? LegalHoldDetermination = null,
    string? LegalHoldReference = null,
    string? PlaceHoldScope = null,
    Guid? PlaceHoldFormDefinitionId = null,
    Guid? PlaceHoldFormRecordId = null);

public sealed record OffboardingDecisionResponse(
    bool DryRun,
    bool Eligible,
    string? RefusalCode,
    string? RefusalDetail,
    Guid CaseId,
    Guid OrganizationId,
    string Decision,
    string? Stage,
    string StatementJson,
    string StatementSha256,
    string Outcome,
    OffboardingCaseDetail? Case,
    string? ArchiveState,
    Guid CorrelationId);

public static class OffboardingDecisions
{
    public const string Approve = "approve";
    public const string Withdraw = "withdraw";
    public const string Pause = "pause";
    public const string Resume = "resume";
    public const string Fail = "fail";
    public const string Cancel = "cancel";

    public static readonly IReadOnlyList<string> All = [Approve, Withdraw, Pause, Resume, Fail, Cancel];
}
