using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Retention;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.RecordChallenges;

namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>
/// C17 organization offboarding: the Authority-held cases and stage approvals (tables organization_offboarding_cases and
/// organization_offboarding_approvals), plus the organization-wide reads the revocation stage needs. Reads are tracked: a change to a
/// returned row is written by the scope's commit.
/// </summary>
public interface IOrganizationOffboardingStore
{
    Task<OrganizationOffboardingCase?> FindCaseAsync(Guid organizationOffboardingCaseId, CancellationToken cancellationToken);

    /// <summary>The organization's case that is neither withdrawn nor cancelled (at most one), or null.</summary>
    Task<OrganizationOffboardingCase?> FindActiveCaseAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>The organization's most recent case of any state, or null.</summary>
    Task<OrganizationOffboardingCase?> FindLatestCaseAsync(Guid organizationId, CancellationToken cancellationToken);

    Task<OrganizationOffboardingCase?> FindCaseByIdempotencyKeyAsync(Guid organizationId, string requestIdempotencyKey, CancellationToken cancellationToken);

    /// <summary>Cases newest first, optionally of one state, after a keyset position; at most <paramref name="limit"/>.</summary>
    Task<List<OrganizationOffboardingCase>> SearchCasesAsync(string? stateName, (DateTimeOffset RequestedOn, Guid CaseId)? after, int limit, CancellationToken cancellationToken);

    /// <summary>Cases whose disposition two operators authorized and no business report completed yet.</summary>
    Task<List<OrganizationOffboardingCase>> GetCasesAwaitingDispositionAsync(int limit, CancellationToken cancellationToken);

    void AddCase(OrganizationOffboardingCase offboardingCase);

    Task<List<OrganizationOffboardingApproval>> GetApprovalsAsync(Guid organizationOffboardingCaseId, CancellationToken cancellationToken);

    Task<OrganizationOffboardingApproval?> FindApprovalAsync(Guid organizationOffboardingApprovalId, CancellationToken cancellationToken);

    void AddApproval(OrganizationOffboardingApproval approval);

    /// <summary>Every unrevoked record unlock of the organization (tracked; revocation is an update).</summary>
    Task<List<RecordAccessUnlock>> GetUnrevokedUnlocksOfOrganizationAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>
    /// Every export authorization of the organization that is not revoked (tracked). Revoking one also ends its download authorizations,
    /// which are immutable single-use rows checked against their export authorization and live session.
    /// </summary>
    Task<List<ExportAuthorization>> GetUnrevokedExportAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>C17 review C17-B1/M9: the organization's data-governance grants that are Requested, Approved or Executed (tracked).</summary>
    Task<List<DataGovernanceGrant>> GetOpenDataGovernanceGrantsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>C17 review C17-M9: the organization's import authorizations that are not revoked (tracked).</summary>
    Task<List<ImportAuthorization>> GetUnrevokedImportAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>C17 review C17-M9: the organization's retention purge authorizations still Proposed (tracked; decided ones are final).</summary>
    Task<List<RetentionPurgeAuthorization>> GetProposedPurgeAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken);
}
