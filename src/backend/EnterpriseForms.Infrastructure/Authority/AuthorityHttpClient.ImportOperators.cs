using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// Phase C16: the import operator approval calls (workload credential plus the user's assertion) and the record-registration abandonment
/// call (workload credential alone) of the private Authority contract.
/// </summary>
public sealed partial class AuthorityHttpClient : IImportOperatorAuthority
{
    private const string ImportOperatorApprovals = "internal/v1/import-operator-approvals";

    public Task<AuthorityImportOperatorApproval> RequestApprovalAsync(DelegatedUserContext user, AuthorityRequestImportOperatorApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportOperatorApproval>(HttpMethod.Post, ImportOperatorApprovals, user, request, null, cancellationToken);
    }

    public Task<AuthorityImportOperatorApprovalList> ListApprovalsAsync(DelegatedUserContext user, AuthorityImportOperatorApprovalsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportOperatorApprovalList>(HttpMethod.Post, ImportOperatorApprovals + "/list", user, query, null, cancellationToken);
    }

    public Task<AuthorityImportOperatorApproval> GetApprovalAsync(DelegatedUserContext user, Guid importOperatorApprovalId, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportOperatorApproval>(HttpMethod.Post, $"{ImportOperatorApprovals}/{importOperatorApprovalId:D}/state", user, new AuthorityDecideImportOperatorApprovalRequest(organizationId), null, cancellationToken);
    }

    public Task<AuthorityImportOperatorApproval> ApproveAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportOperatorApproval>(HttpMethod.Post, $"{ImportOperatorApprovals}/{importOperatorApprovalId:D}/approve", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportOperatorApproval> RejectAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportOperatorApproval>(HttpMethod.Post, $"{ImportOperatorApprovals}/{importOperatorApprovalId:D}/reject", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportOperatorApproval> WithdrawAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportOperatorApproval>(HttpMethod.Post, $"{ImportOperatorApprovals}/{importOperatorApprovalId:D}/withdraw", user, request, null, cancellationToken);
    }

    public Task<AuthorityImportOperatorApproval> CompleteAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityCompleteImportOperatorApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityImportOperatorApproval>(HttpMethod.Post, $"{ImportOperatorApprovals}/{importOperatorApprovalId:D}/complete", user, request, null, cancellationToken);
    }

    public Task<AuthorityAbandonRecordRegistrationsResult> AbandonRecordRegistrationsAsync(AuthorityAbandonRecordRegistrationsRequest request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityAbandonRecordRegistrationsResult>(HttpMethod.Post, "internal/v1/record-registrations/abandon", null, request, null, cancellationToken);
}
