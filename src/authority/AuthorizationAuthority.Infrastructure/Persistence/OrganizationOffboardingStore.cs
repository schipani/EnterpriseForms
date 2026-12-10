using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Retention;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>C17: EF Core implementation of <see cref="IOrganizationOffboardingStore"/> on the scope's own context and transaction (tracked reads).</summary>
internal sealed class OrganizationOffboardingStore(AuthorityDbContext context) : IOrganizationOffboardingStore
{
    private static readonly string[] Closed = [OffboardingStates.Withdrawn, OffboardingStates.Cancelled];

    public async Task<OrganizationOffboardingCase?> FindCaseAsync(Guid organizationOffboardingCaseId, CancellationToken cancellationToken) =>
        context.OrganizationOffboardingCases.Local.FirstOrDefault(c => c.OrganizationOffboardingCaseId == organizationOffboardingCaseId)
        ?? await context.OrganizationOffboardingCases.AsTracking().FirstOrDefaultAsync(c => c.OrganizationOffboardingCaseId == organizationOffboardingCaseId, cancellationToken).ConfigureAwait(false);

    public Task<OrganizationOffboardingCase?> FindActiveCaseAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.OrganizationOffboardingCases.AsTracking().FirstOrDefaultAsync(c => c.OrganizationId == organizationId && !Closed.Contains(c.OffboardingStateName), cancellationToken);

    public Task<OrganizationOffboardingCase?> FindLatestCaseAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.OrganizationOffboardingCases.AsTracking().Where(c => c.OrganizationId == organizationId)
            .OrderByDescending(c => c.OffboardingRequestedOn).ThenByDescending(c => c.OrganizationOffboardingCaseId).FirstOrDefaultAsync(cancellationToken);

    public Task<OrganizationOffboardingCase?> FindCaseByIdempotencyKeyAsync(Guid organizationId, string requestIdempotencyKey, CancellationToken cancellationToken) =>
        context.OrganizationOffboardingCases.AsTracking().FirstOrDefaultAsync(c => c.OrganizationId == organizationId && c.RequestIdempotencyKey == requestIdempotencyKey, cancellationToken);

    public Task<List<OrganizationOffboardingCase>> SearchCasesAsync(string? stateName, (DateTimeOffset RequestedOn, Guid CaseId)? after, int limit, CancellationToken cancellationToken)
    {
        var query = context.OrganizationOffboardingCases.AsNoTracking().AsQueryable();
        if (stateName is not null)
        {
            query = query.Where(c => c.OffboardingStateName == stateName);
        }

        if (after is { } position)
        {
            var (requestedOn, caseId) = position;
            query = query.Where(c => c.OffboardingRequestedOn < requestedOn || (c.OffboardingRequestedOn == requestedOn && c.OrganizationOffboardingCaseId.CompareTo(caseId) < 0));
        }

        return query.OrderByDescending(c => c.OffboardingRequestedOn).ThenByDescending(c => c.OrganizationOffboardingCaseId).Take(limit).ToListAsync(cancellationToken);
    }

    public Task<List<OrganizationOffboardingCase>> GetCasesAwaitingDispositionAsync(int limit, CancellationToken cancellationToken) =>
        context.OrganizationOffboardingCases.AsNoTracking()
            .Where(c => c.OffboardingStateName == OffboardingStates.Revoked && c.DispositionAuthorizedOn != null && c.DispositionReportJson == null
                        // BL-DOCSEC-01 DS-2a (C-255): a case whose disposition evidence was invalidated awaits a fresh AuthorizeDisposition.
                        && (c.DispositionEvidenceInvalidatedGeneration == null || c.DispositionEvidenceInvalidatedGeneration != c.DispositionEvidenceGeneration))
            .OrderBy(c => c.DispositionAuthorizedOn).Take(limit).ToListAsync(cancellationToken);

    public void AddCase(OrganizationOffboardingCase offboardingCase) => context.OrganizationOffboardingCases.Add(offboardingCase);

    public Task<List<OrganizationOffboardingApproval>> GetApprovalsAsync(Guid organizationOffboardingCaseId, CancellationToken cancellationToken) =>
        context.OrganizationOffboardingApprovals.AsTracking().Where(a => a.OrganizationOffboardingCaseId == organizationOffboardingCaseId).OrderBy(a => a.ApprovalRecordedOn).ToListAsync(cancellationToken);

    public async Task<OrganizationOffboardingApproval?> FindApprovalAsync(Guid organizationOffboardingApprovalId, CancellationToken cancellationToken) =>
        context.OrganizationOffboardingApprovals.Local.FirstOrDefault(a => a.OrganizationOffboardingApprovalId == organizationOffboardingApprovalId)
        ?? await context.OrganizationOffboardingApprovals.AsTracking().FirstOrDefaultAsync(a => a.OrganizationOffboardingApprovalId == organizationOffboardingApprovalId, cancellationToken).ConfigureAwait(false);

    public void AddApproval(OrganizationOffboardingApproval approval) => context.OrganizationOffboardingApprovals.Add(approval);

    public Task<List<RecordAccessUnlock>> GetUnrevokedUnlocksOfOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.RecordAccessUnlocks.AsTracking().Where(u => u.OrganizationId == organizationId && u.UnlockRevokedOn == null).ToListAsync(cancellationToken);

    public Task<List<ExportAuthorization>> GetUnrevokedExportAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.ExportAuthorizations.AsTracking().Where(a => a.OrganizationId == organizationId && a.AuthorizationRevokedOn == null).ToListAsync(cancellationToken);

    private static readonly string[] OpenGrantStates = [DataGovernanceGrantStatuses.Requested, DataGovernanceGrantStatuses.Approved, DataGovernanceGrantStatuses.Executed];

    public Task<List<DataGovernanceGrant>> GetOpenDataGovernanceGrantsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.DataGovernanceGrants.AsTracking().Where(g => g.OrganizationId == organizationId && OpenGrantStates.Contains(g.GrantStatusName)).ToListAsync(cancellationToken);

    public Task<List<ImportAuthorization>> GetUnrevokedImportAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.ImportAuthorizations.AsTracking().Where(a => a.OrganizationId == organizationId && a.AuthorizationRevokedOn == null).ToListAsync(cancellationToken);

    public Task<List<RetentionPurgeAuthorization>> GetProposedPurgeAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.RetentionPurgeAuthorizations.AsTracking().Where(a => a.OrganizationId == organizationId && a.AuthorizationStatusName == RetentionPurgeAuthorizationStates.Proposed).ToListAsync(cancellationToken);
}
