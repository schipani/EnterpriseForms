using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Features.Imports.Ports;

// Phase C16 (C13 WP-0 §18 R4, R14; OD-AI-10): the business API's narrow port to the Authority import operator approvals and to the
// record-registration abandonment transition. DTOs mirror the private Authority contract (AuthorizationAuthority.Contracts.V1
// ImportOperatorContracts, snake_case on the wire). Every decision is the Authority's: who may request or decide (Security Administrator or
// Organization Owner), step-up, the two-person rule, expiry, and which registrations may be abandoned.

/// <summary>The Authority's operator-approval action names and states.</summary>
public static class AuthorityImportOperatorActions
{
    public const string ReleaseImportSourceKeys = "ReleaseImportSourceKeys";
    public const string RotateImportDuplicateMacKey = "RotateImportDuplicateMacKey";
}

public static class AuthorityImportOperatorApprovalStates
{
    public const string Requested = "Requested";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
    public const string Completed = "Completed";
    public const string Expired = "Expired";
}

/// <summary>The Authority's error codes of the operator approvals (passed through unchanged).</summary>
public static class AuthorityImportOperatorErrorCodes
{
    public const string NotAllowed = "IMPORT_OPERATOR_APPROVAL_NOT_ALLOWED";
    public const string NotFound = "IMPORT_OPERATOR_APPROVAL_NOT_FOUND";
    public const string Conflict = "IMPORT_OPERATOR_APPROVAL_CONFLICT";
    public const string Invalid = "IMPORT_OPERATOR_APPROVAL_INVALID";

    /// <summary>The Authority's final refusal of a content operation on an abandoned record registration.</summary>
    public const string RecordRegistrationAbandoned = "RECORD_REGISTRATION_ABANDONED";
}

public sealed record AuthorityRequestImportOperatorApprovalRequest(Guid OrganizationId, string OperatorActionName, Guid? ImportJobId, int? ExpectedMacKeyVersion, string ApprovalRequestReason, string? StepUpEvidence = null);

public sealed record AuthorityDecideImportOperatorApprovalRequest(Guid OrganizationId, string? StepUpEvidence = null);

public sealed record AuthorityCompleteImportOperatorApprovalRequest(Guid OrganizationId, int? CompletedMacKeyVersion, int? ReleasedLedgerEntryCount);

public sealed record AuthorityImportOperatorApprovalsQuery(Guid OrganizationId, bool OpenOnly = true);

public sealed record AuthorityImportOperatorApproval(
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

public sealed record AuthorityImportOperatorApprovalList(IReadOnlyList<AuthorityImportOperatorApproval> Items, bool CanRequestAndDecide, Guid CorrelationId);

public sealed record AuthorityAbandonRecordRegistrationsRequest(Guid OrganizationId, IReadOnlyList<Guid> FormRecordIds);

public sealed record AuthorityAbandonedRecordRegistration(Guid FormRecordId, string OutcomeName, string ReasonCode, Guid? SecurityCommandId);

public sealed record AuthorityAbandonRecordRegistrationsResult(IReadOnlyList<AuthorityAbandonedRecordRegistration> Items, Guid CorrelationId);

public static class AuthorityRecordRegistrationAbandonmentOutcomes
{
    public const string Abandoned = "Abandoned";
    public const string AlreadyAbandoned = "AlreadyAbandoned";
    public const string NotEligible = "NotEligible";
}

public interface IImportOperatorAuthority
{
    Task<AuthorityImportOperatorApproval> RequestApprovalAsync(DelegatedUserContext user, AuthorityRequestImportOperatorApprovalRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportOperatorApprovalList> ListApprovalsAsync(DelegatedUserContext user, AuthorityImportOperatorApprovalsQuery query, CancellationToken cancellationToken);

    Task<AuthorityImportOperatorApproval> GetApprovalAsync(DelegatedUserContext user, Guid importOperatorApprovalId, Guid organizationId, CancellationToken cancellationToken);

    Task<AuthorityImportOperatorApproval> ApproveAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportOperatorApproval> RejectAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportOperatorApproval> WithdrawAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken);

    Task<AuthorityImportOperatorApproval> CompleteAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityCompleteImportOperatorApprovalRequest request, CancellationToken cancellationToken);

    /// <summary>The business workload alone nominates record ids; the Authority decides and answers per record.</summary>
    Task<AuthorityAbandonRecordRegistrationsResult> AbandonRecordRegistrationsAsync(AuthorityAbandonRecordRegistrationsRequest request, CancellationToken cancellationToken);
}
