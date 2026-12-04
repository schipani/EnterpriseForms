namespace EnterpriseForms.Domain.Features.Organizations.Retention;

// Phase C16 (OD-AI-9, G16, PG-067): organization-configured retention, legal holds and the two-person purge workflow. Retention values are
// organization configuration, never product constants: an absent or disabled policy means "retain indefinitely" and nothing is eligible.
// Holds block every disposition in their scope, observed at execution time (a hold placed after approval still blocks).

public static class LegalHoldScopes
{
    public const string Organization = "Organization";
    public const string Form = "Form";
    public const string Record = "Record";
}

public static class LegalHoldStates
{
    public const string Active = "Active";
    public const string Released = "Released";
}

public static class RetentionPurgeProposalStates
{
    public const string Proposed = "Proposed";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
    public const string Expired = "Expired";
}

public static class RetentionPurgeRunStates
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
}

/// <summary>One organization's retention period for one category (unique per organization and category).</summary>
public sealed class RetentionPolicy
{
    public Guid RetentionPolicyId { get; set; }

    public Guid TenantId { get; set; }

    public string RetentionCategoryName { get; set; } = string.Empty;

    /// <summary>Days after the category's reference time (archived, removed, terminal or resolved) an item becomes eligible. 1..36500.</summary>
    public int RetentionPeriodDays { get; set; }

    /// <summary>A disabled policy keeps its period but makes nothing eligible (retain indefinitely).</summary>
    public bool IsPolicyEnabled { get; set; }

    public long PolicyRevision { get; set; } = 1;

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset ModifiedOn { get; set; }

    public Guid ModifiedByUserId { get; set; }
}

/// <summary>A legal hold: blocks every disposition in its scope (organization, a form's records, or one record) while Active.</summary>
public sealed class LegalHold
{
    public Guid LegalHoldId { get; set; }

    public Guid TenantId { get; set; }

    public string HoldScopeName { get; set; } = LegalHoldScopes.Organization;

    public Guid? FormDefinitionId { get; set; }

    public Guid? FormRecordId { get; set; }

    /// <summary>Administrative reason (matter reference); never record content.</summary>
    public string HoldReasonText { get; set; } = string.Empty;

    public string HoldStatusName { get; set; } = LegalHoldStates.Active;

    public Guid PlacedByUserId { get; set; }

    public DateTimeOffset PlacedOn { get; set; }

    public Guid? ReleasedByUserId { get; set; }

    public DateTimeOffset? ReleasedOn { get; set; }

    public string? ReleaseReasonText { get; set; }

    public long HoldRevision { get; set; } = 1;
}

/// <summary>
/// A proposed purge (two-person rule). Its id is also the Authority purge authorization id and the disposition operation id of its run.
/// The scope (categories, form, per-category cut-offs computed at proposal) is frozen and bound to the Authority by its digest.
/// </summary>
public sealed class RetentionPurgeProposal
{
    public Guid RetentionPurgeProposalId { get; set; }

    public Guid TenantId { get; set; }

    public string DispositionBasisName { get; set; } = "RetentionPolicy";

    public string ProposalScopeName { get; set; } = LegalHoldScopes.Organization;

    public Guid? FormDefinitionId { get; set; }

    /// <summary>JSON object: category name → eligibility cut-off (ISO 8601 UTC); items whose reference time is before it are eligible.</summary>
    public string ProposalCutoffsJson { get; set; } = "{}";

    public string ProposalScopeDigestHex { get; set; } = string.Empty;

    public string ProposalStatusName { get; set; } = RetentionPurgeProposalStates.Proposed;

    public string ProposalReasonText { get; set; } = string.Empty;

    /// <summary>Eligible item count when proposed (holds excluded); informational, recomputed at execution.</summary>
    public int EstimatedItemCount { get; set; }

    public Guid ProposedByUserId { get; set; }

    public DateTimeOffset ProposedOn { get; set; }

    public DateTimeOffset ProposalExpiresOn { get; set; }

    public long ProposalRevision { get; set; } = 1;

    public DateTimeOffset ProposalModifiedOn { get; set; }
}

/// <summary>The decision of a second, different administrator on a proposal (one per proposal).</summary>
public sealed class RetentionPurgeApproval
{
    public Guid RetentionPurgeApprovalId { get; set; }

    public Guid TenantId { get; set; }

    public Guid RetentionPurgeProposalId { get; set; }

    public Guid ApproverUserId { get; set; }

    public string ApprovalDecisionName { get; set; } = RetentionPurgeProposalStates.Approved;

    public string? ApprovalReasonText { get; set; }

    public DateTimeOffset ApprovalRecordedOn { get; set; }
}

/// <summary>One execution of the purge engine (a retention run or an offboarding disposition), leased and resumable.</summary>
public sealed class RetentionPurgeRun
{
    public Guid RetentionPurgeRunId { get; set; }

    public Guid TenantId { get; set; }

    /// <summary>Idempotency identity (the proposal id, or the offboarding operation id); unique.</summary>
    public Guid DispositionOperationId { get; set; }

    public Guid? RetentionPurgeProposalId { get; set; }

    public string DispositionBasisName { get; set; } = "RetentionPolicy";

    public string RunScopeName { get; set; } = LegalHoldScopes.Organization;

    public Guid? FormDefinitionId { get; set; }

    public Guid? FormRecordId { get; set; }

    /// <summary>JSON array of the category names of the run.</summary>
    public string RunCategoryNamesJson { get; set; } = "[]";

    public string RunStatusName { get; set; } = RetentionPurgeRunStates.Queued;

    public DateTimeOffset RunQueuedOn { get; set; }

    public DateTimeOffset? RunStartedOn { get; set; }

    public DateTimeOffset? RunCompletedOn { get; set; }

    public string? RunLeaseOwnerText { get; set; }

    public DateTimeOffset? RunLeaseExpiresOn { get; set; }

    public int RunAttemptCount { get; set; }

    public string? LastErrorCode { get; set; }

    public Guid? RequestedByUserId { get; set; }
}

/// <summary>The recorded outcome of one item of a run (unique per run, category and entity): the disposition report row.</summary>
public sealed class RetentionDispositionItem
{
    public Guid RetentionDispositionItemId { get; set; }

    public Guid TenantId { get; set; }

    public Guid RetentionPurgeRunId { get; set; }

    public string RetentionCategoryName { get; set; } = string.Empty;

    public string DisposedEntityTypeName { get; set; } = string.Empty;

    public Guid DisposedEntityId { get; set; }

    public string DispositionOutcomeName { get; set; } = string.Empty;

    public string? DispositionReasonCode { get; set; }

    public DateTimeOffset DispositionRecordedOn { get; set; }
}

/// <summary>
/// C16-AIR-R08: the failed business disposal attempts of one item of a run (an item the Authority already accepted but whose business rows
/// could not be deleted). Counted per item, not per run lease; once the limit is reached the item is recorded for manual review.
/// </summary>
public sealed class RetentionItemAttempt
{
    public Guid RetentionItemAttemptId { get; set; }

    public Guid TenantId { get; set; }

    public Guid RetentionPurgeRunId { get; set; }

    public string RetentionCategoryName { get; set; } = string.Empty;

    public Guid DisposedEntityId { get; set; }

    public int FailedAttemptCount { get; set; }

    public DateTimeOffset LastFailedOn { get; set; }
}
