using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Imports;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>Phase C13 WP1: EF Core implementation of <see cref="IImportAuthorizationStore"/> on the scope's own context and transaction (tracked reads).</summary>
internal sealed class ImportAuthorizationStore(AuthorityDbContext context) : IImportAuthorizationStore
{
    public async Task<ImportAuthorization?> FindAsync(Guid importAuthorizationId, CancellationToken cancellationToken) =>
        context.ImportAuthorizations.Local.FirstOrDefault(a => a.ImportAuthorizationId == importAuthorizationId)
        ?? await context.ImportAuthorizations.AsTracking().FirstOrDefaultAsync(a => a.ImportAuthorizationId == importAuthorizationId, cancellationToken).ConfigureAwait(false);

    public async Task<ImportAuthorization?> FindByJobAsync(Guid organizationId, Guid importJobId, CancellationToken cancellationToken) =>
        context.ImportAuthorizations.Local.FirstOrDefault(a => a.OrganizationId == organizationId && a.ImportJobId == importJobId)
        ?? await context.ImportAuthorizations.AsTracking().FirstOrDefaultAsync(a => a.OrganizationId == organizationId && a.ImportJobId == importJobId, cancellationToken).ConfigureAwait(false);

    public void Add(ImportAuthorization authorization) => context.ImportAuthorizations.Add(authorization);

    public void AddIdentityMappingApproval(ImportIdentityMappingApproval approval) => context.ImportIdentityMappingApprovals.Add(approval);

    public async Task<List<ImportIdentityMappingApproval>> GetIdentityMappingApprovalsAsync(Guid organizationId, Guid migrationImportJobId, CancellationToken cancellationToken) =>
        await context.ImportIdentityMappingApprovals.AsNoTracking().Where(a => a.OrganizationId == organizationId && a.MigrationImportJobId == migrationImportJobId)
            .OrderByDescending(a => a.ApprovedOn).ThenByDescending(a => a.ImportIdentityMappingApprovalId).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<ImportIdentityMappingApproval?> FindLatestIdentityMappingApprovalAsync(Guid organizationId, Guid migrationImportJobId, CancellationToken cancellationToken) =>
        await context.ImportIdentityMappingApprovals.AsNoTracking().Where(a => a.OrganizationId == organizationId && a.MigrationImportJobId == migrationImportJobId)
            .OrderByDescending(a => a.ApprovedOn).ThenByDescending(a => a.ImportIdentityMappingApprovalId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public void AddItems(IEnumerable<ImportAuthorizationItem> items) => context.ImportAuthorizationItems.AddRange(items);

    public Task<List<ImportAuthorizationItem>> GetItemsAsync(Guid importAuthorizationId, int offset, int limit, CancellationToken cancellationToken) =>
        context.ImportAuthorizationItems.AsNoTracking().Where(i => i.ImportAuthorizationId == importAuthorizationId).OrderBy(i => i.ItemOrdinal).Skip(offset).Take(limit).ToListAsync(cancellationToken);

    public Task<List<ImportAuthorizationItem>> FindItemsByPathAsync(Guid importAuthorizationId, IReadOnlyCollection<string> itemPaths, CancellationToken cancellationToken) =>
        context.ImportAuthorizationItems.AsTracking().Where(i => i.ImportAuthorizationId == importAuthorizationId && itemPaths.Contains(i.ItemPath)).ToListAsync(cancellationToken);

    public Task<List<ImportAuthorizationItem>> FindItemsByRecordAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
        context.ImportAuthorizationItems.AsTracking().Where(i => i.OrganizationId == organizationId && formRecordIds.Contains(i.DerivedFormRecordId)).ToListAsync(cancellationToken);

    public Task<int> CountRegisteredItemsAsync(Guid importAuthorizationId, CancellationToken cancellationToken) =>
        context.ImportAuthorizationItems.CountAsync(i => i.ImportAuthorizationId == importAuthorizationId && i.RegisteredBySecurityCommandId != null, cancellationToken);

    public Task<int> CountFirstContentItemsAsync(Guid importAuthorizationId, CancellationToken cancellationToken) =>
        context.ImportAuthorizationItems.CountAsync(i => i.ImportAuthorizationId == importAuthorizationId && i.FirstContentOperationId != null, cancellationToken);

    public Task<FormVersionPublication?> FindLatestRegisteredPublicationAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
        context.FormVersionPublications.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && p.FormDefinitionId == formDefinitionId && p.PublicationStateName == FormVersionPublicationStates.Registered)
            .OrderByDescending(p => p.FormVersionNumber).FirstOrDefaultAsync(cancellationToken);

    public async Task<ImportOperatorApproval?> FindOperatorApprovalAsync(Guid importOperatorApprovalId, CancellationToken cancellationToken) =>
        context.ImportOperatorApprovals.Local.FirstOrDefault(a => a.ImportOperatorApprovalId == importOperatorApprovalId)
        ?? await context.ImportOperatorApprovals.AsTracking().FirstOrDefaultAsync(a => a.ImportOperatorApprovalId == importOperatorApprovalId, cancellationToken).ConfigureAwait(false);

    public Task<List<ImportOperatorApproval>> GetOperatorApprovalsAsync(Guid organizationId, bool openOnly, int limit, CancellationToken cancellationToken)
    {
        var query = context.ImportOperatorApprovals.AsTracking().Where(a => a.OrganizationId == organizationId);
        if (openOnly)
        {
            query = query.Where(a => a.ApprovalStatusName == ImportOperatorApprovalStates.Requested || a.ApprovalStatusName == ImportOperatorApprovalStates.Approved);
        }

        return query.OrderByDescending(a => a.ApprovalRequestedOn).ThenByDescending(a => a.ImportOperatorApprovalId).Take(limit).ToListAsync(cancellationToken);
    }

    public void AddOperatorApproval(ImportOperatorApproval approval) => context.ImportOperatorApprovals.Add(approval);
}
