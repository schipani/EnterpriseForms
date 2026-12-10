namespace AuthorizationAuthority.Domain.Features.PlatformOperators;

/// <summary>
/// C17 organization offboarding (ADR-PB-013, PB-13 standard, OD-AI-17): one Authority-held case per offboarding of one organization.
/// Requested by an enabled Organization Owner (business plane, step-up); every later stage is a platform-plane decision, the
/// destructive ones (approve, freeze, revoke, authorize disposition, complete) by two distinct active Platform Operators with their
/// own signed evidence over the identical stage statement. States only move forward (<see cref="OffboardingStates"/>); Paused and
/// Failed return to the state they interrupted; nothing reopens after disposition. The write fence is held on the organization
/// state row (<see cref="Organizations.OrganizationAuthorizationState.OrganizationWriteFenceEnabled"/>) from Frozen on.
/// </summary>
public sealed class OrganizationOffboardingCase
{
    public Guid OrganizationOffboardingCaseId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary>One of <see cref="OffboardingStates"/>.</summary>
    public string OffboardingStateName { get; set; } = OffboardingStates.Requested;

    /// <summary>The state a Paused or Failed case resumes to (null otherwise).</summary>
    public string? InterruptedStateName { get; set; }

    public Guid RequestedByAuthorityUserId { get; set; }

    public Guid RequestedByIdentityBindingId { get; set; }

    public string OffboardingReasonText { get; set; } = string.Empty;

    public string RequestIdempotencyKey { get; set; } = string.Empty;

    public byte[] RequestDigestSha256 { get; set; } = [];

    /// <summary>JSON array of the owners (Authority user ids) enabled when the case was requested: they may read its status and receipt after revocation.</summary>
    public string ReceiptRecipientUserIdsJson { get; set; } = "[]";

    public DateTimeOffset OffboardingRequestedOn { get; set; }

    public DateTimeOffset? OffboardingVerifiedOn { get; set; }

    public DateTimeOffset? OffboardingApprovedOn { get; set; }

    public DateTimeOffset? OffboardingFrozenOn { get; set; }

    public DateTimeOffset? OffboardingExportedOn { get; set; }

    public Guid? ExportJobId { get; set; }

    public Guid? ExportAuthorizationId { get; set; }

    public byte[]? ExportManifestSha256 { get; set; }

    public DateTimeOffset? ExportArtifactExpiresOn { get; set; }

    public DateTimeOffset? HoldsEvaluatedOn { get; set; }

    /// <summary>One of <see cref="LegalHoldDeterminations"/> once evaluated.</summary>
    public string? LegalHoldDeterminationName { get; set; }

    public string? LegalHoldReferenceText { get; set; }

    /// <summary>
    /// C17-M5: the digest of the organization's Active Authority-held legal holds bound at EvaluateHolds (lower-case hex SHA-256 of the canonical
    /// hold list). AuthorizeDisposition, every case-backed disposition and the disposition report compare it again; a change fails closed.
    /// </summary>
    public string? LegalHoldSnapshotDigestHex { get; set; }

    /// <summary>C17-M5: how many Active Authority-held legal holds the snapshot contains.</summary>
    public int? LegalHoldSnapshotCount { get; set; }

    /// <summary>
    /// C17 re-review 2 N-1: the ids of the holds in the bound snapshot (canonical JSON array, sorted). A re-evaluation must keep every one of
    /// them: holds are not replayed after a restore, so a hold that disappeared is a reason for manual review, never a smaller snapshot.
    /// </summary>
    public string? LegalHoldSnapshotHoldIdsJson { get; set; }

    /// <summary>C17 re-review R-4: when two operators last re-evaluated the holds (the snapshot may change only together with this time).</summary>
    public DateTimeOffset? LegalHoldsReevaluatedOn { get; set; }

    /// <summary>
    /// C17-M3: the Authority's own verification of the disposition report (canonical JSON: the facts it counted and every mismatch code). A
    /// report with any mismatch moves the case to Failed for manual review and is never accepted as Disposed.
    /// </summary>
    public string? DispositionVerificationJson { get; set; }

    public DateTimeOffset? AccessRevokedOn { get; set; }

    public Guid? RevocationSecurityCommandId { get; set; }

    public long? RevocationAuthorizationRevision { get; set; }

    public int RevokedSessionCount { get; set; }

    public int RevokedUnlockCount { get; set; }

    public int RevokedExportAuthorizationCount { get; set; }

    public int RemovedRelationshipCount { get; set; }

    /// <summary>Data-governance grants withdrawn or revoked at Revoke (the case's bound export grant excepted).</summary>
    public int RevokedGovernanceGrantCount { get; set; }

    public int RevokedImportAuthorizationCount { get; set; }

    /// <summary>Proposed retention purges withdrawn at Revoke (decided ones are final and refused by the write fence).</summary>
    public int WithdrawnPurgeProposalCount { get; set; }

    public DateTimeOffset? DispositionAuthorizedOn { get; set; }

    public DateTimeOffset? DispositionReportedOn { get; set; }

    /// <summary>The business deployment's disposition report (category counts only, canonical JSON); never identifiers or content.</summary>
    public string? DispositionReportJson { get; set; }

    public DateTimeOffset? OffboardingCompletedOn { get; set; }

    /// <summary>The receipt every completing operator signed (canonical JSON, text) and its SHA-256.</summary>
    public string? ReceiptJson { get; set; }

    public byte[]? ReceiptSha256 { get; set; }

    public DateTimeOffset? CaseClosedOn { get; set; }

    /// <summary>One of <see cref="OffboardingClosureReasons"/> for Withdrawn and Cancelled cases.</summary>
    public string? CaseClosureReasonName { get; set; }

    public string? ClosureJustificationText { get; set; }

    public Guid? ClosedByAuthorityUserId { get; set; }

    public Guid? ClosedByPlatformOperatorId { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): the Authority-computed exclusion inventory preview (canonical JSON, kind <c>VerificationPreview</c>) the
    /// Verify and Freeze stages bound: what would be withheld or excluded if the organization were exported now. A preview only; it never
    /// authorizes anything and is replaced until the freeze.
    /// </summary>
    public string? VerificationInventoryJson { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: the SHA-256 of <see cref="VerificationInventoryJson"/>.</summary>
    public byte[]? VerificationInventorySha256 { get; set; }

    public DateTimeOffset? VerificationInventoryComputedOn { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): the binding exclusion inventory (canonical JSON, kind <c>Binding</c>) derived from the bound export's
    /// Authority publication evidence: included, withheld and excluded content and what would be destroyed without transfer. Written once
    /// (at Export, or at AuthorizeDisposition for a case exported before C-255).
    /// </summary>
    public string? ExclusionInventoryJson { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: the exclusion inventory digest (SHA-256 of <see cref="ExclusionInventoryJson"/>).</summary>
    public byte[]? ExclusionInventorySha256 { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: whether the binding inventory destroys content without transfer (both disposal approvers must acknowledge it).</summary>
    public bool? DestructionAcknowledgementRequired { get; set; }

    public DateTimeOffset? ExclusionInventoryBoundOn { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): the digest of the disposition evidence the current AuthorizeDisposition generation bound (organization,
    /// case, export identity and manifest, exclusion inventory, acknowledgement requirement, hold snapshot, revocation, generation). The
    /// Authority recomputes it before every case-backed disposition and at the report; a difference fails closed.
    /// </summary>
    public byte[]? DispositionEvidenceSha256 { get; set; }

    public DateTimeOffset? DispositionEvidenceBoundOn { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: how many times two operators bound disposition evidence (0 = never; each re-authorization adds one).</summary>
    public int DispositionEvidenceGeneration { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: the generation whose evidence was invalidated (equal to the current generation: re-authorization required).</summary>
    public int? DispositionEvidenceInvalidatedGeneration { get; set; }

    public DateTimeOffset? DispositionEvidenceInvalidatedOn { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: why the disposition evidence was invalidated (one of <see cref="OffboardingEvidenceInvalidationCodes"/>).</summary>
    public string? DispositionEvidenceInvalidationCode { get; set; }

    public string? LastFailureCode { get; set; }

    public DateTimeOffset? LastFailureOn { get; set; }

    public long CaseRowRevision { get; set; } = 1;
}

/// <summary>One operator's approval of one stage of one offboarding case (single use; closed rows never change again).</summary>
public sealed class OrganizationOffboardingApproval
{
    public Guid OrganizationOffboardingApprovalId { get; set; }

    public Guid OrganizationOffboardingCaseId { get; set; }

    /// <summary>One of <see cref="OffboardingStages"/>.</summary>
    public string OffboardingStageName { get; set; } = string.Empty;

    public Guid PlatformOperatorId { get; set; }

    public byte[] ApprovalStatementSha256 { get; set; } = [];

    public string ApprovalJustificationText { get; set; } = string.Empty;

    public string ApprovalEvidenceKindName { get; set; } = string.Empty;

    public byte[] ApprovalEvidenceSha256 { get; set; } = [];

    public string ApprovalEvidenceIdentifier { get; set; } = string.Empty;

    public DateTimeOffset ApprovalRecordedOn { get; set; }

    /// <summary>One of <see cref="OnboardingApprovalStates"/>.</summary>
    public string ApprovalStateName { get; set; } = OnboardingApprovalStates.Valid;

    public DateTimeOffset? ApprovalClosedOn { get; set; }

    public string? ApprovalClosureReasonName { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): the statement schema the approval signed: 2 since C-255 (<c>OrganizationOffboardingStatement/v2</c>); 1 for
    /// approvals recorded before it, which never count again (pre-change generic approvals). The default is 1 so an approval row without the
    /// column (an older platform journal body replayed after a restore) is never mistaken for a C-255 approval; new approvals set 2.
    /// </summary>
    public int ApprovalStatementSchemaVersion { get; set; } = OffboardingStatementSchemas.Legacy;

    /// <summary>BL-DOCSEC-01 DS-2a: the operator explicitly acknowledged destroying the content the bound inventory lists as not transferred.</summary>
    public bool DestructionAcknowledged { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: the exclusion inventory digest the operator acknowledged (null without an acknowledgement).</summary>
    public byte[]? AcknowledgedExclusionInventorySha256 { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: the disposition evidence digest an AuthorizeDisposition approval signed (null for other stages and before C-255).</summary>
    public byte[]? BoundDispositionEvidenceSha256 { get; set; }
}

/// <summary>BL-DOCSEC-01 DS-2a (C-255): the offboarding stage statement schemas.</summary>
public static class OffboardingStatementSchemas
{
    /// <summary>Before C-255: no exclusion inventory, no destruction acknowledgement.</summary>
    public const int Legacy = 1;

    /// <summary>C-255: statements bind the exclusion inventory, and AuthorizeDisposition the disposition evidence and acknowledgement.</summary>
    public const int Current = 2;
}

/// <summary>BL-DOCSEC-01 DS-2a (C-255): why a case's disposition evidence was invalidated (stable codes).</summary>
public static class OffboardingEvidenceInvalidationCodes
{
    /// <summary>Two operators re-evaluated the legal holds after the disposition was authorized: the bound hold snapshot changed.</summary>
    public const string LegalHoldsReevaluated = "LEGAL_HOLDS_REEVALUATED";

    /// <summary>The disposition was authorized before C-255 without an exclusion inventory or acknowledgement.</summary>
    public const string LegacyAuthorization = "DISPOSITION_EVIDENCE_MISSING";

    /// <summary>The bound export, its inventory, the revocation or the hold snapshot no longer matches the bound evidence.</summary>
    public const string EvidenceMismatch = "DISPOSITION_EVIDENCE_MISMATCH";

    public static readonly IReadOnlyList<string> All = [LegalHoldsReevaluated, LegacyAuthorization, EvidenceMismatch];

    /// <summary>
    /// Re-review (execution mismatch code): the bound inventory's retained-version evidence is not Authority-verified. A failure reason, not an
    /// invalidation code: the case's failure code, the journal and the alert carry it, and the invalidation column records it as
    /// <see cref="EvidenceMismatch"/> (<see cref="InvalidationCodeOf"/>; the column's check constraint admits only <see cref="All"/>).
    /// </summary>
    public const string RetainedVersionEvidenceUnverified = "OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED";

    /// <summary>The invalidation code recorded for a revalidation failure reason (one of <see cref="All"/>).</summary>
    public static string InvalidationCodeOf(string reason) => reason == RetainedVersionEvidenceUnverified ? EvidenceMismatch : reason;
}

public static class OffboardingStates
{
    public const string Requested = "Requested";
    public const string Verified = "Verified";
    public const string Approved = "Approved";
    public const string Frozen = "Frozen";
    public const string Exported = "Exported";
    public const string HoldsEvaluated = "HoldsEvaluated";
    public const string Revoked = "Revoked";
    public const string Disposed = "Disposed";
    public const string Retained = "Retained";
    public const string Completed = "Completed";
    public const string Paused = "Paused";
    public const string Failed = "Failed";
    public const string Withdrawn = "Withdrawn";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All = [Requested, Verified, Approved, Frozen, Exported, HoldsEvaluated, Revoked, Disposed, Retained, Completed, Paused, Failed, Withdrawn, Cancelled];

    /// <summary>The forward order of the main line (Disposed and Retained share a rank).</summary>
    public static int Rank(string state) => state switch
    {
        Requested => 1,
        Verified => 2,
        Approved => 3,
        Frozen => 4,
        Exported => 5,
        HoldsEvaluated => 6,
        Revoked => 7,
        Disposed or Retained => 8,
        Completed => 9,
        _ => 0,
    };

    public static bool IsTerminal(string state) => state is Completed or Withdrawn or Cancelled;

    /// <summary>From Revoked on the case can never be withdrawn or cancelled, and the write fence is never released.</summary>
    public static bool IsIrreversible(string state) => Rank(state) >= Rank(Revoked);
}

/// <summary>The platform-plane stages; each moves the case from exactly one state.</summary>
public static class OffboardingStages
{
    public const string Verify = "Verify";
    public const string Approve = "Approve";
    public const string Freeze = "Freeze";
    public const string Export = "Export";
    public const string EvaluateHolds = "EvaluateHolds";
    public const string Revoke = "Revoke";
    public const string AuthorizeDisposition = "AuthorizeDisposition";
    public const string Complete = "Complete";

    /// <summary>Not a main-line stage: the approvals of a Cancel once the organization is frozen (two distinct operators release the fence).</summary>
    public const string Cancel = "Cancel";

    /// <summary>
    /// C17 re-review R-4: not a main-line stage. Two distinct operators re-evaluate the legal holds of a case at HoldsEvaluated or Revoked whose
    /// disposition was not reported yet: optionally placing one hold (after revocation no organization user can), then binding a new
    /// determination and Authority hold snapshot. It never moves the case's state.
    /// </summary>
    public const string ReevaluateHolds = "ReevaluateHolds";

    public static readonly IReadOnlyList<string> All = [Verify, Approve, Freeze, Export, EvaluateHolds, Revoke, AuthorizeDisposition, Complete];

    /// <summary>Every name an approval row may carry (the main-line stages, Cancel and ReevaluateHolds).</summary>
    public static readonly IReadOnlyList<string> ApprovalStages = [.. All, Cancel, ReevaluateHolds];

    /// <summary>C17 re-review R-4: whether the holds of a case in this state can be re-evaluated (not interrupted, nothing reported yet).</summary>
    public static bool CanReevaluateHolds(OrganizationOffboardingCase c) =>
        c is not null && c.OffboardingStateName is OffboardingStates.HoldsEvaluated or OffboardingStates.Revoked && c.DispositionReportJson is null && c.InterruptedStateName is null;

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255): whether the case's disposition is authorized now: two operators authorized it against bound disposition
    /// evidence that was not invalidated since. A disposition authorized before C-255 (no evidence) or whose evidence was invalidated awaits a
    /// fresh AuthorizeDisposition.
    /// </summary>
    public static bool DispositionAuthorized(OrganizationOffboardingCase c) =>
        c is not null && c.DispositionAuthorizedOn is not null && c.DispositionEvidenceSha256 is not null && c.DispositionEvidenceGeneration > 0
        && c.DispositionEvidenceInvalidatedGeneration != c.DispositionEvidenceGeneration;

    /// <summary>The stage the case awaits in <paramref name="state"/> (null when none: Revoked with disposition authorized awaits the business report).</summary>
    public static string? Next(string state, bool dispositionAuthorized) => state switch
    {
        OffboardingStates.Requested => Verify,
        OffboardingStates.Verified => Approve,
        OffboardingStates.Approved => Freeze,
        OffboardingStates.Frozen => Export,
        OffboardingStates.Exported => EvaluateHolds,
        OffboardingStates.HoldsEvaluated => Revoke,
        OffboardingStates.Revoked => dispositionAuthorized ? null : AuthorizeDisposition,
        OffboardingStates.Disposed or OffboardingStates.Retained => Complete,
        _ => null,
    };

    /// <summary>Destructive or tenant-wide stages need two distinct operators; the others one.</summary>
    /// <remarks>C17 review C17-M6/m1: Export (it gates disposition) and a Cancel once frozen (it releases a tenant-wide fence) need two as well.</remarks>
    public static int RequiredApprovals(string stage) => stage is Approve or Freeze or Export or Revoke or AuthorizeDisposition or Complete or Cancel or ReevaluateHolds ? 2 : 1;
}

/// <summary>
/// C17-M3/M4: the categories an offboarding disposition report must contain (stable identifiers shared with the business retention engine).
/// The first eight are the retention engine's categories; the rest are the business data classes the engine disposes only under offboarding.
/// </summary>
public static class OffboardingDispositionCategories
{
    public const string DeletedRecords = "DeletedRecords";
    public const string ArchivedRecords = "ArchivedRecords";
    public const string SoftDeletedAttachmentVersions = "SoftDeletedAttachmentVersions";
    public const string ImportJobMetadata = "ImportJobMetadata";
    public const string ExportJobMetadata = "ExportJobMetadata";
    public const string ResolvedAccessRequests = "ResolvedAccessRequests";
    public const string PreEncryptionPlaintextHistory = "PreEncryptionPlaintextHistory";
    public const string ImmutableSecurityEvidence = "ImmutableSecurityEvidence";
    public const string FormDefinitions = "FormDefinitions";
    public const string DirectoryPersonalData = "DirectoryPersonalData";
    public const string DirectoryIdentifiers = "DirectoryIdentifiers";
    public const string OrganizationSettings = "OrganizationSettings";
    public const string RetentionPoliciesAndReleasedHolds = "RetentionPoliciesAndReleasedHolds";
    public const string MigrationImportJobs = "MigrationImportJobs";
    public const string ImportedRecordProvenance = "ImportedRecordProvenance";

    // C17 re-review R-6: operational rows the engine deletes, and kept classes it reports for manual review.
    public const string OperationalRecords = "OperationalRecords";
    public const string OrganizationRecord = "OrganizationRecord";
    public const string SecurityIncidents = "SecurityIncidents";
    public const string RetentionAdministration = "RetentionAdministration";

    /// <summary>
    /// C17 re-review R-2: the only classes whose retained counts do not keep a case Retained: the immutable security evidence and the users'
    /// identifiers that evidence references. Anything else not deleted means the case is Retained, never Disposed.
    /// </summary>
    public static readonly IReadOnlySet<string> DesignatedEvidence = new HashSet<string>(StringComparer.Ordinal) { ImmutableSecurityEvidence, DirectoryIdentifiers };

    public static readonly IReadOnlyList<string> Required =
    [
        DeletedRecords, ArchivedRecords, SoftDeletedAttachmentVersions, ImportJobMetadata, ExportJobMetadata, ResolvedAccessRequests, PreEncryptionPlaintextHistory,
        ImmutableSecurityEvidence, FormDefinitions, DirectoryPersonalData, DirectoryIdentifiers, OrganizationSettings, RetentionPoliciesAndReleasedHolds, MigrationImportJobs,
        ImportedRecordProvenance, OperationalRecords, OrganizationRecord, SecurityIncidents, RetentionAdministration,
    ];
}

public static class LegalHoldDeterminations
{
    /// <summary>No legal hold is known; the disposition engine still re-checks current holds when it runs.</summary>
    public const string NoHoldsKnown = "NoHoldsKnown";

    /// <summary>Holds apply: held items are retained and reported as RetainedByLegalHold.</summary>
    public const string HoldsPresent = "HoldsPresent";

    public static readonly IReadOnlyList<string> All = [NoHoldsKnown, HoldsPresent];
}

public static class OffboardingClosureReasons
{
    public const string WithdrawnByOwner = "WithdrawnByOwner";
    public const string CancelledByOperator = "CancelledByOperator";
}

/// <summary>PB-13 receipt statuses (standard, "Offboarding contract and retention").</summary>
public static class OffboardingReceiptStatuses
{
    public const string Deleted = "Deleted";
    public const string ScheduledForDeletion = "ScheduledForDeletion";
    public const string RetainedByLegalHold = "RetainedByLegalHold";
    public const string RetainedByImmutableAuditPolicy = "RetainedByImmutableAuditPolicy";
    public const string ProviderBackupPendingExpiry = "ProviderBackupPendingExpiry";
    public const string ExceptionRequiresManualReview = "ExceptionRequiresManualReview";

    public static readonly IReadOnlyList<string> All = [Deleted, ScheduledForDeletion, RetainedByLegalHold, RetainedByImmutableAuditPolicy, ProviderBackupPendingExpiry, ExceptionRequiresManualReview];
}
