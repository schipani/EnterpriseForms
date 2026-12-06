namespace AuthorizationAuthority.Contracts.V1;

// Phase C16 (C13 WP-0 §18 R4 and R14; OD-AI-10) — import operator approvals and record-registration abandonment. Private internal
// contract (snake_case on the wire). Approvals: business workload credential plus the delegated user assertion; every transition is
// journaled on the audit stream, none is a security command and none advances the authorization revision. Abandonment: the business
// workload alone; one AbandonRecordRegistration security command per abandoned record (the Authority decides eligibility from its own
// facts; the request only nominates record ids).

/// <summary>
/// Requests a two-person import operator approval (step-up). <c>OperatorActionName</c> is <c>ReleaseImportSourceKeys</c> (with
/// <c>ImportJobId</c>) or <c>RotateImportDuplicateMacKey</c> (with <c>ExpectedMacKeyVersion</c>, the current version the requester saw).
/// The reason is 10..500 characters of administrative text (never record content).
/// </summary>
public sealed record RequestImportOperatorApprovalRequest(Guid OrganizationId, string OperatorActionName, Guid? ImportJobId, int? ExpectedMacKeyVersion, string ApprovalRequestReason, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", OperatorActionName = ").Append(OperatorActionName)
            .Append(", ImportJobId = ").Append(ImportJobId)
            .Append(", ExpectedMacKeyVersion = ").Append(ExpectedMacKeyVersion)
            .Append(", ApprovalRequestReason = ").Append(ApprovalRequestReason)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>Approve, reject or withdraw (approve and reject: step-up, by a different authorized person; withdraw: the requester).</summary>
public sealed record DecideImportOperatorApprovalRequest(Guid OrganizationId, string? StepUpEvidence = null)
{
    /// <summary>AI review m-8: never prints a PIN, a secret, step-up evidence or a command payload (ToString, logs, test output).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("OrganizationId = ").Append(OrganizationId)
            .Append(", StepUpEvidence = ").Append(StepUpEvidence is null ? "null" : "[redacted]");
        return true;
    }
}

/// <summary>The business reports the execution of an approved action (requester or approver); counts only.</summary>
public sealed record CompleteImportOperatorApprovalRequest(Guid OrganizationId, int? CompletedMacKeyVersion, int? ReleasedLedgerEntryCount);

public sealed record ImportOperatorApprovalsQuery(Guid OrganizationId, bool OpenOnly = true);

public sealed record ImportOperatorApprovalState(
    Guid ImportOperatorApprovalId,
    string OperatorActionName,
    Guid? ImportJobId,
    int? ExpectedMacKeyVersion,
    Guid RequestedByUserId,
    string ApprovalRequestReason,
    DateTimeOffset ApprovalRequestedOn,
    DateTimeOffset ApprovalExpiresOn,
    string ApprovalStatusName,
    Guid? DecidedByUserId,
    DateTimeOffset? ApprovalDecidedOn,
    DateTimeOffset? ApprovalCompletedOn,
    int? CompletedMacKeyVersion,
    int? ReleasedLedgerEntryCount,
    bool IsCallerRequester,
    Guid CorrelationId,
    bool IsCallerDecider = false);

public sealed record ImportOperatorApprovalList(IReadOnlyList<ImportOperatorApprovalState> Items, bool CanRequestAndDecide, Guid CorrelationId);

/// <summary>
/// The business workload nominates up to 100 record ids for abandonment. The Authority abandons only a form_record that is Active, has no
/// accepted content (revision 0, not quarantined), was registered before the configured minimum age, has no child record, and — when it
/// was registered by an import — whose import authorization is revoked or past its expiry. Anything else is reported, never changed.
/// </summary>
public sealed record AbandonRecordRegistrationsRequest(Guid OrganizationId, IReadOnlyList<Guid> FormRecordIds);

/// <summary>Per record: <c>Abandoned</c> (by this call, with its command), <c>AlreadyAbandoned</c> or <c>NotEligible</c> with a reason code.</summary>
public sealed record AbandonedRecordRegistration(Guid FormRecordId, string OutcomeName, string ReasonCode, Guid? SecurityCommandId);

public sealed record AbandonRecordRegistrationsResult(IReadOnlyList<AbandonedRecordRegistration> Items, Guid CorrelationId);

public static class RecordRegistrationAbandonmentOutcomes
{
    public const string Abandoned = "Abandoned";
    public const string AlreadyAbandoned = "AlreadyAbandoned";
    public const string NotEligible = "NotEligible";
}
