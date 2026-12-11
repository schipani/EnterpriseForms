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

/// <remarks>
/// BL-DOCSEC-01 DS-2a (C-255): <c>StatementSchemaVersion</c> 1 is an approval given before C-255 (it never authorizes a disposition);
/// <c>DestructionAcknowledged</c> and <c>AcknowledgedExclusionInventorySha256</c> are the operator's explicit acknowledgement, at
/// AuthorizeDisposition, of destroying the content the exclusion inventory lists as not transferred.
/// </remarks>
public sealed record OffboardingApprovalView(Guid ApprovalId, string Stage, Guid PlatformOperatorId, string OperatorDisplayName, bool IsMine, string Justification, DateTimeOffset RecordedOn, string State, string? ClosureReason,
    int StatementSchemaVersion = 2, bool DestructionAcknowledged = false, string? AcknowledgedExclusionInventorySha256 = null);

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255): an Authority-computed exclusion inventory (counts, classifications and identifiers only; never content, file
/// names, PINs or restricted values). <c>InventoryKind</c> <c>VerificationPreview</c> is the preview computed at Verify and Freeze: the
/// approvers of those stages see it (case detail and dry run) and its digest and counts are bound in their statements, labelled as a preview
/// (the export does not exist yet, so it is not the binding inventory). <c>Binding</c> is derived from the bound export's Authority publication
/// evidence at Export (shown to the Export approvers before they approve), and its <c>InventorySha256</c> is the exclusion inventory digest both
/// AuthorizeDisposition approvers acknowledge. <c>ExportFidelity</c> is <c>Partial</c> whenever anything is withheld or excluded,
/// <c>Unverified</c> while the retained-version evidence is not Authority-verified, and <c>Full</c> only when nothing is withheld or excluded
/// and that evidence is verified. <c>RetainedVersionEvidence</c> is <c>AuthorityVerified</c>, <c>NotVerified</c> (a disposition is refused
/// with <c>OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED</c>) or <c>NotEvaluatedInPreview</c>. <c>Stored</c> false means the Authority
/// computed it for display only. <c>RecordValueHistory*</c> count the superseded content revisions destroyed without transfer (an export
/// carries no record history). <c>InventoryJson</c> is the canonical JSON the digest covers. <c>FullFidelityPreservation</c> (re-review N2) is
/// true only when <c>ExportFidelity</c> is <c>Full</c>, <c>RetainedVersionEvidence</c> is <c>AuthorityVerified</c>, the stored inventory
/// has every member (round-2 re-review m1: an inventory stored by an earlier build that lacks one, such as the destroyed-without-transfer
/// count, is shown with zero counts but never as a full-fidelity preservation) and <c>DestroyedWithoutTransferCount</c> is zero: a
/// <c>Full</c> export whose disposition destroys value history or deleted-record content without transfer is not a full-fidelity preservation.
/// </summary>
public sealed record OffboardingExclusionInventoryView(
    string InventoryKind,
    string InventorySha256,
    bool Stored,
    string ExportFidelity,
    int IncludedRecordCount,
    int IncludedDocumentVersionCount,
    int WithheldProtectedDocumentCount,
    int WithheldProtectedDocumentVersionCount,
    int ExcludedChallengedRecordCount,
    int QuarantinedRecordCount,
    int UnexportableDocumentVersionCount,
    int OrganizationDeletedRecordCount,
    int DestroyedWithoutTransferCount,
    bool DestructionAcknowledgementRequired,
    string RetainedVersionEvidence,
    string InventoryJson,
    int? IncludedRetainedVersionCount = null,
    int? WithheldRetainedVersionCount = null,
    int RecordValueHistoryRecordCount = 0,
    int RecordValueHistoryRevisionCount = 0,
    bool FullFidelityPreservation = false);

/// <remarks>
/// BL-DOCSEC-01 DS-2a (C-255, review B2): <c>OpenStageInventory</c> is the inventory the approvers of the open stage review before approving:
/// the Authority's current preview while Verify or Freeze is open, or (while Export is open and the request names <c>exportJobId</c>) the
/// binding inventory that export would bind. <c>OpenStageInventoryUnavailableCode</c> names why it could not be computed (never shown as zero).
/// The case detail, including these record identifiers, is returned only to an active platform operator.
/// </remarks>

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
    Guid CorrelationId,
    OffboardingExclusionInventoryView? VerificationPreview = null,
    OffboardingExclusionInventoryView? ExclusionInventory = null,
    string? ExclusionInventoryUnavailableCode = null,
    string DispositionEvidenceState = "NotBound",
    int DispositionEvidenceGeneration = 0,
    string? DispositionEvidenceInvalidationCode = null,
    OffboardingExclusionInventoryView? OpenStageInventory = null,
    string? OpenStageInventoryUnavailableCode = null);

/// <summary>
/// One operator decision on one case. <c>Decision</c>: <c>approve</c> (the stage named by <c>Stage</c>, which must be the one the case
/// awaits), <c>withdraw</c> (the operator's own pending approval of that stage), <c>pause</c>, <c>resume</c>, <c>fail</c> and
/// <c>cancel</c>. Export needs <c>ExportJobId</c> and <c>ExportManifestSha256</c>; EvaluateHolds needs <c>LegalHoldDetermination</c> and
/// <c>LegalHoldReference</c>; ReevaluateHolds (C17 re-review R-4, two operators) needs the same and may place one hold
/// (<c>PlaceHoldScope</c> Organization, Form with <c>PlaceHoldFormDefinitionId</c>, or Record with <c>PlaceHoldFormRecordId</c>). The statement
/// (and its SHA-256 every evidence signs) binds those inputs. BL-DOCSEC-01 DS-2a (C-255): when the case's exclusion inventory destroys content
/// without transfer, AuthorizeDisposition needs <c>AcknowledgeDestructionWithoutTransfer</c> true and
/// <c>AcknowledgedExclusionInventorySha256</c> equal to the inventory digest (both operators acknowledge the same digest); otherwise both
/// stay empty.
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
    Guid? PlaceHoldFormRecordId = null,
    bool? AcknowledgeDestructionWithoutTransfer = null,
    string? AcknowledgedExclusionInventorySha256 = null);

/// <remarks>
/// BL-DOCSEC-01 DS-2a re-review N1: <c>InvalidatedApprovalIds</c> lists the open approvals this decision invalidated because the statement they
/// signed no longer holds (for Verify and Freeze, another verification preview: the organization changed between two approvals). Their
/// operators can approve the current statement. Empty or absent when none.
/// </remarks>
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
    Guid CorrelationId,
    OffboardingExclusionInventoryView? StageInventory = null,
    IReadOnlyList<Guid>? InvalidatedApprovalIds = null);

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
