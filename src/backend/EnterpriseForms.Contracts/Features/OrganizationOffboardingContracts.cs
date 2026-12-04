namespace EnterpriseForms.Contracts.Features;

// C17 organization offboarding (PB-13): the owner's view. Every state comes from the Authority; the business database holds none.

/// <summary>Request offboarding of the current organization (enabled Organization Owner; step-up; Idempotency-Key header).</summary>
public sealed record RequestOrganizationOffboardingRequest(string Reason, bool UseDevelopmentStepUp);

/// <summary>Withdraw the case while the organization is not frozen (any enabled owner; step-up).</summary>
public sealed record WithdrawOrganizationOffboardingRequest(string Reason, bool UseDevelopmentStepUp);

/// <summary>
/// The case as the Authority reports it. <c>State</c>: Requested, Verified, Approved, Frozen, Exported, HoldsEvaluated, Revoked, Disposed,
/// Retained, Completed, Paused, Failed, Withdrawn or Cancelled; <c>NextStage</c> is the platform stage it awaits (null when none).
/// </summary>
public sealed record OrganizationOffboardingCaseResponse(
    Guid CaseId,
    string State,
    string? InterruptedState,
    string? NextStage,
    bool CanWithdraw,
    Guid RequestedByUserId,
    string RequestedByDisplayName,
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

/// <summary>The organization's latest case (null when none, or for anyone who is not an owner of the case) and whether the caller may request one.</summary>
public sealed record OrganizationOffboardingStatusResponse(OrganizationOffboardingCaseResponse? Case, bool CanRequest, bool StepUpOperational);

/// <summary>One retained or disposed class (status one of Deleted, ScheduledForDeletion, RetainedByLegalHold, RetainedByImmutableAuditPolicy, ProviderBackupPendingExpiry, ExceptionRequiresManualReview).</summary>
public sealed record OrganizationOffboardingReceiptClassResponse(string ClassName, string Status, DateTimeOffset? ScheduledDeletionOn, string EvidenceSource, int? DeletedCount, int? RetainedCount, string? NoteCode);

public sealed record OrganizationOffboardingAttestationResponse(Guid PlatformOperatorId, string EvidenceSha256, DateTimeOffset RecordedOn);

/// <summary>The operator-signed receipt: its canonical JSON and SHA-256, its classes and the operator attestations.</summary>
public sealed record OrganizationOffboardingReceiptResponse(
    Guid CaseId,
    string ReceiptJson,
    string ReceiptSha256,
    IReadOnlyList<OrganizationOffboardingReceiptClassResponse> Classes,
    IReadOnlyList<OrganizationOffboardingAttestationResponse> Attestations,
    DateTimeOffset CompletedOn);
