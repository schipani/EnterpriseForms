namespace EnterpriseForms.Application.Common.Authority;

// C17 organization offboarding (ADR-PB-013, PB-13, OD-AI-17). The case, the write fence, the revocation and the receipt are Authority-held;
// the business plane only forwards an owner's request, withdrawal, status and receipt reads with the delegated assertion, and (business
// workload alone) runs the disposition the operators authorized and reports its counts. Wire shapes mirror the private Authority
// contract (snake_case on the wire). A business-database flag can never show a case as frozen, revoked or completed.

/// <summary>The Authority's offboarding error codes the business maps or passes through.</summary>
public static class OrganizationOffboardingErrorCodes
{
    /// <summary>423: the organization is frozen by an offboarding case; no content or security change is accepted.</summary>
    public const string WriteFrozen = "ORGANIZATION_WRITE_FROZEN";

    public const string CaseExists = "OFFBOARDING_CASE_EXISTS";

    public const string StageNotAvailable = "OFFBOARDING_STAGE_NOT_AVAILABLE";

    public const string Irreversible = "OFFBOARDING_IRREVERSIBLE";
}

public sealed record OffboardingRequestCommand(Guid OrganizationId, string Reason, string? StepUpEvidence);

public sealed record OffboardingWithdrawCommand(Guid OrganizationId, Guid CaseId, string Reason, string? StepUpEvidence);

public sealed record OffboardingStatusLookup(Guid OrganizationId);

public sealed record OffboardingReceiptLookup(Guid OrganizationId, Guid CaseId);

public sealed record AuthorityOffboardingCaseStatus(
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

public sealed record AuthorityOffboardingStatus(AuthorityOffboardingCaseStatus? Case, bool CanRequest, bool StepUpOperational, Guid CorrelationId);

public sealed record AuthorityOffboardingReceiptClass(string ClassName, string Status, DateTimeOffset? ScheduledDeletionOn, string EvidenceSource, int? DeletedCount, int? RetainedCount, string? NoteCode);

public sealed record AuthorityOffboardingReceiptAttestation(Guid PlatformOperatorId, string EvidenceKind, string EvidenceSha256, DateTimeOffset RecordedOn);

public sealed record AuthorityOffboardingReceipt(
    Guid CaseId,
    Guid OrganizationId,
    string ReceiptJson,
    string ReceiptSha256,
    IReadOnlyList<AuthorityOffboardingReceiptClass> Classes,
    IReadOnlyList<AuthorityOffboardingReceiptAttestation> Attestations,
    DateTimeOffset CompletedOn,
    Guid CorrelationId);

public sealed record OffboardingDispositionPendingLookup(int? Limit);

public sealed record AuthorityOffboardingDispositionItem(Guid CaseId, Guid OrganizationId, DateTimeOffset DispositionAuthorizedOn, Guid? RetainedExportJobId = null);

public sealed record AuthorityOffboardingDispositionPending(IReadOnlyList<AuthorityOffboardingDispositionItem> Items, Guid CorrelationId);

public sealed record OffboardingDispositionCategoryCounts(string CategoryName, int DeletedCount, int RetainedByLegalHoldCount, int RetainedByImmutableAuditPolicyCount, int ExceptionRequiresManualReviewCount);

public sealed record OffboardingDispositionReportCommand(Guid OrganizationId, bool IsComplete, IReadOnlyList<OffboardingDispositionCategoryCounts> Categories);

public sealed record AuthorityOffboardingDispositionReportResult(Guid CaseId, string State, bool Recorded, Guid CorrelationId);

/// <summary>The business plane's offboarding capabilities. There is no route that verifies, approves, freezes, revokes or completes a case.</summary>
public interface IOrganizationOffboardingAuthority
{
    Task<AuthorityOffboardingStatus> RequestOffboardingAsync(DelegatedUserContext user, OffboardingRequestCommand command, string idempotencyKey, CancellationToken cancellationToken);

    Task<AuthorityOffboardingStatus> WithdrawOffboardingAsync(DelegatedUserContext user, OffboardingWithdrawCommand command, CancellationToken cancellationToken);

    Task<AuthorityOffboardingStatus> GetOffboardingStatusAsync(DelegatedUserContext user, OffboardingStatusLookup lookup, CancellationToken cancellationToken);

    Task<AuthorityOffboardingReceipt> GetOffboardingReceiptAsync(DelegatedUserContext user, OffboardingReceiptLookup lookup, CancellationToken cancellationToken);
}

/// <summary>
/// C17 fix (C16-AIR-01 reconciliation): the offboarding disposition queue and report are the retention worker's own credential (the only
/// credential that may dispose); implemented by the retention worker client, never by the business API's workload client.
/// </summary>
public interface IOffboardingDispositionAuthority
{
    /// <summary>Cases whose disposition two operators authorized and no complete report was recorded.</summary>
    Task<AuthorityOffboardingDispositionPending> GetPendingOffboardingDispositionsAsync(OffboardingDispositionPendingLookup lookup, CancellationToken cancellationToken);

    /// <summary>The count-only disposition report of one case (the Authority verifies it against its own facts).</summary>
    Task<AuthorityOffboardingDispositionReportResult> ReportOffboardingDispositionAsync(Guid caseId, OffboardingDispositionReportCommand command, CancellationToken cancellationToken);
}
