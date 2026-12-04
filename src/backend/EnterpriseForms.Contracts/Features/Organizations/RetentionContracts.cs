namespace EnterpriseForms.Contracts.Features;

// Phase C16 (OD-AI-9, PG-067): retention, legal holds and the two-person purge workflow (/api/v1/organizations/current/retention/*).
// Counts, identifiers, categories and states only; never record values or file names.

public sealed record RetentionPolicyResponse(string RetentionCategoryName, int? RetentionPeriodDays, bool IsPolicyEnabled, long PolicyRevision, DateTimeOffset? ModifiedOn);

/// <remarks>C16-AIR-R07: the list is the Authority's holds (state, scope and times); the reason text and the placer come from the business copy, which
/// may be missing (<paramref name="BusinessDetailsMissing"/>): such a hold still blocks every purge in its scope and can still be released.</remarks>
public sealed record LegalHoldResponse(Guid LegalHoldId, string HoldScopeName, Guid? FormDefinitionId, string? FormDefinitionName, Guid? FormRecordId, string HoldReasonText, string HoldStatusName,
    Guid PlacedByUserId, string? PlacedByDisplayName, DateTimeOffset PlacedOn, DateTimeOffset? ReleasedOn, long HoldRevision, bool BusinessDetailsMissing = false);

/// <summary>C16-AIR-R04: one category's cut-off in the Authority-held scope.</summary>
public sealed record RetentionScopeCutoffResponse(string CategoryName, DateTimeOffset CutoffOn);

/// <summary>
/// C16-AIR-R04: the scope the Authority holds for a proposal, shown to the approver before deciding. <paramref name="MatchesProposal"/> is false
/// when it differs from the proposal as recorded; approval is then refused.
/// </summary>
public sealed record RetentionAuthorityScopeResponse(Guid RetentionPurgeProposalId, string ScopeKind, Guid? FormDefinitionId, string? FormDefinitionName, IReadOnlyList<RetentionScopeCutoffResponse> Cutoffs,
    string AuthorizationStatus, bool MatchesProposal);

public sealed record RetentionPurgeProposalResponse(Guid RetentionPurgeProposalId, string ProposalScopeName, Guid? FormDefinitionId, string? FormDefinitionName, IReadOnlyList<string> CategoryNames,
    string ProposalStatusName, string ProposalReasonText, int EstimatedItemCount, Guid ProposedByUserId, string? ProposedByDisplayName, DateTimeOffset ProposedOn, DateTimeOffset ProposalExpiresOn,
    Guid? DecidedByUserId, string? DecidedByDisplayName, DateTimeOffset? DecidedOn, bool IsCallerProposer, Guid? RetentionPurgeRunId);

public sealed record RetentionCategoryCountsResponse(string RetentionCategoryName, int DeletedCount, int RetainedByLegalHoldCount, int RetainedByImmutableAuditPolicyCount, int ExceptionRequiresManualReviewCount);

public sealed record RetentionPurgeRunResponse(Guid RetentionPurgeRunId, Guid? RetentionPurgeProposalId, string DispositionBasisName, string RunStatusName, DateTimeOffset RunQueuedOn,
    DateTimeOffset? RunStartedOn, DateTimeOffset? RunCompletedOn, string? LastErrorCode, IReadOnlyList<RetentionCategoryCountsResponse> Categories);

public sealed record RetentionDispositionItemResponse(string RetentionCategoryName, string DisposedEntityTypeName, Guid DisposedEntityId, string DispositionOutcomeName, string? DispositionReasonCode, DateTimeOffset DispositionRecordedOn);

public sealed record RetentionRunReportResponse(RetentionPurgeRunResponse Run, IReadOnlyList<RetentionDispositionItemResponse> Items, bool ItemsTruncated);

public sealed record RetentionOverviewResponse(bool CanManagePolicies, bool CanAdminister, IReadOnlyList<RetentionPolicyResponse> Policies, IReadOnlyList<LegalHoldResponse> Holds,
    IReadOnlyList<RetentionPurgeProposalResponse> Proposals, IReadOnlyList<RetentionPurgeRunResponse> Runs);

/// <summary>A null period with <c>IsPolicyEnabled=false</c> means "retain indefinitely" (no policy).</summary>
public sealed record UpdateRetentionPolicyRequest(int? RetentionPeriodDays, bool IsPolicyEnabled, long? ExpectedPolicyRevision);

/// <summary>C16-AIR-01: legal holds are Authority-held; placing and releasing need step-up.</summary>
public sealed record PlaceLegalHoldRequest(string HoldScopeName, Guid? FormDefinitionId, Guid? FormRecordId, string HoldReasonText, bool? UseDevelopmentStepUp = null);

public sealed record ReleaseLegalHoldRequest(string ReleaseReasonText, long ExpectedHoldRevision, bool? UseDevelopmentStepUp = null);

public sealed record RetentionEligibilityRequest(string ProposalScopeName, Guid? FormDefinitionId, IReadOnlyList<string> CategoryNames);

public sealed record RetentionEligibilityCategoryResponse(string RetentionCategoryName, bool HasPolicy, int EligibleCount, int RetainedByLegalHoldCount, bool CountIsCapped, DateTimeOffset? Cutoff);

public sealed record RetentionEligibilityResponse(IReadOnlyList<RetentionEligibilityCategoryResponse> Categories, int RetainedAuditEventCount);

public sealed record ProposeRetentionPurgeRequest(string ProposalScopeName, Guid? FormDefinitionId, IReadOnlyList<string> CategoryNames, string ProposalReasonText);

public sealed record DecideRetentionPurgeRequest(bool Approve, string? DecisionReasonText, bool? UseDevelopmentStepUp);
