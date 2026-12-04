using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.Ports;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>Phase C17 (OD-AI-15): the data-governance grant calls of the private Authority contract (workload credential plus the user's assertion).</summary>
public sealed partial class AuthorityHttpClient : IDataGovernanceAuthority
{
    private const string DataGovernanceGrants = "internal/v1/data-governance-grants";

    private static readonly HashSet<string> GrantDecisions = new(StringComparer.Ordinal)
    {
        AuthorityDataGovernanceDecisions.Approve, AuthorityDataGovernanceDecisions.ApproveTarget, AuthorityDataGovernanceDecisions.Reject,
        AuthorityDataGovernanceDecisions.Withdraw, AuthorityDataGovernanceDecisions.Revoke,
    };

    public Task<AuthorityDataGovernanceGrant> RequestDataGovernanceGrantAsync(DelegatedUserContext user, AuthorityRequestDataGovernanceGrant request, CancellationToken cancellationToken) =>
        SendAsync<AuthorityDataGovernanceGrant>(HttpMethod.Post, DataGovernanceGrants, user, request, null, cancellationToken);

    public Task<AuthorityDataGovernanceGrantList> ListDataGovernanceGrantsAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityDataGovernanceGrantList>(HttpMethod.Get, $"{DataGovernanceGrants}?organizationId={organizationId:D}", user, null, null, cancellationToken);

    public Task<AuthorityDataGovernanceGrant> GetDataGovernanceGrantAsync(DelegatedUserContext user, Guid organizationId, Guid dataGovernanceGrantId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityDataGovernanceGrant>(HttpMethod.Get, $"{DataGovernanceGrants}/{dataGovernanceGrantId:D}?organizationId={organizationId:D}", user, null, null, cancellationToken);

    public Task<AuthorityDataGovernanceGrant> DecideDataGovernanceGrantAsync(DelegatedUserContext user, Guid dataGovernanceGrantId, string decision, AuthorityDecideDataGovernanceGrant request, CancellationToken cancellationToken)
    {
        if (!GrantDecisions.Contains(decision))
        {
            throw new ArgumentException("unknown data-governance decision", nameof(decision));
        }

        return SendAsync<AuthorityDataGovernanceGrant>(HttpMethod.Post, $"{DataGovernanceGrants}/{dataGovernanceGrantId:D}/{decision}", user, request, null, cancellationToken);
    }
}
