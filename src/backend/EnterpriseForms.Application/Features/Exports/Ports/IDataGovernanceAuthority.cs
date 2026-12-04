using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Features.Exports.Ports;

// Phase C17 (OD-AI-15): the business API's port to the Authority data-governance grants of the governance export intents. Every decision
// (roles, self-approval, expiry, target approval, single use, revocation) is the Authority's; DTOs mirror the private contract.

public static class AuthorityDataGovernanceErrorCodes
{
    public const string Required = "DATA_GOVERNANCE_GRANT_REQUIRED";
    public const string NotAvailable = "DATA_GOVERNANCE_GRANT_NOT_AVAILABLE";
    public const string SelfApproval = "DATA_GOVERNANCE_GRANT_SELF_APPROVAL";
    public const string Conflict = "DATA_GOVERNANCE_GRANT_CONFLICT";
}

public sealed record AuthorityRequestDataGovernanceGrant(Guid OrganizationId, string ExportIntent, string GrantScopeKind, Guid? FormDefinitionId, Guid? TargetOrganizationId,
    bool RecordHistoryIncluded, string GrantRequestReason, string? StepUpEvidence = null);

public sealed record AuthorityDecideDataGovernanceGrant(Guid OrganizationId, string? StepUpEvidence = null, string? ReasonCode = null);

public sealed record AuthorityDataGovernanceGrant(
    Guid DataGovernanceGrantId,
    Guid OrganizationId,
    string ExportIntent,
    string GrantScopeKind,
    Guid? FormDefinitionId,
    Guid? TargetOrganizationId,
    bool RecordHistoryIncluded,
    string GrantRequestReason,
    Guid RequestedByUserId,
    DateTimeOffset GrantRequestedOn,
    DateTimeOffset GrantExpiresOn,
    string GrantStatus,
    Guid? ApprovedByUserId,
    DateTimeOffset? GrantDecidedOn,
    Guid? TargetApprovedByUserId,
    DateTimeOffset? TargetApprovedOn,
    Guid? ExecutedExportJobId,
    DateTimeOffset? GrantExecutedOn,
    DateTimeOffset? GrantRevokedOn,
    bool IsCallerRequester,
    bool CanDecide,
    bool CanApproveAsTarget,
    bool CanRevoke,
    long GrantRevision);

public sealed record AuthorityDataGovernanceGrantList(Guid OrganizationId, IReadOnlyList<AuthorityDataGovernanceGrant> Items, Guid CorrelationId);

/// <summary>Grant decisions the business forwards (route chosen by trusted code; never a body value).</summary>
public static class AuthorityDataGovernanceDecisions
{
    public const string Approve = "approve";
    public const string ApproveTarget = "approve-target";
    public const string Reject = "reject";
    public const string Withdraw = "withdraw";
    public const string Revoke = "revoke";
}

public interface IDataGovernanceAuthority
{
    Task<AuthorityDataGovernanceGrant> RequestDataGovernanceGrantAsync(DelegatedUserContext user, AuthorityRequestDataGovernanceGrant request, CancellationToken cancellationToken);

    Task<AuthorityDataGovernanceGrantList> ListDataGovernanceGrantsAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken);

    Task<AuthorityDataGovernanceGrant> GetDataGovernanceGrantAsync(DelegatedUserContext user, Guid organizationId, Guid dataGovernanceGrantId, CancellationToken cancellationToken);

    /// <summary><paramref name="decision"/> is one of <see cref="AuthorityDataGovernanceDecisions"/> (validated by the client).</summary>
    Task<AuthorityDataGovernanceGrant> DecideDataGovernanceGrantAsync(DelegatedUserContext user, Guid dataGovernanceGrantId, string decision, AuthorityDecideDataGovernanceGrant request, CancellationToken cancellationToken);
}
