using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Exports;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>Phase C12 WP1: EF Core implementation of <see cref="IExportAuthorizationStore"/> on the scope's own context and transaction (tracked reads).</summary>
internal sealed class ExportAuthorizationStore(AuthorityDbContext context) : IExportAuthorizationStore
{
    public async Task<ExportAuthorization?> FindAsync(Guid exportAuthorizationId, CancellationToken cancellationToken) =>
        context.ExportAuthorizations.Local.FirstOrDefault(a => a.ExportAuthorizationId == exportAuthorizationId)
        ?? await context.ExportAuthorizations.AsTracking().FirstOrDefaultAsync(a => a.ExportAuthorizationId == exportAuthorizationId, cancellationToken).ConfigureAwait(false);

    public async Task<ExportAuthorization?> FindByJobAsync(Guid organizationId, Guid exportJobId, CancellationToken cancellationToken) =>
        context.ExportAuthorizations.Local.FirstOrDefault(a => a.OrganizationId == organizationId && a.ExportJobId == exportJobId)
        ?? await context.ExportAuthorizations.AsTracking().FirstOrDefaultAsync(a => a.OrganizationId == organizationId && a.ExportJobId == exportJobId, cancellationToken).ConfigureAwait(false);

    public void Add(ExportAuthorization authorization) => context.ExportAuthorizations.Add(authorization);

    public async Task<ExportDownloadAuthorization?> FindDownloadAuthorizationAsync(Guid exportDownloadAuthorizationId, CancellationToken cancellationToken) =>
        context.ExportDownloadAuthorizations.Local.FirstOrDefault(d => d.ExportDownloadAuthorizationId == exportDownloadAuthorizationId)
        ?? await context.ExportDownloadAuthorizations.AsTracking().FirstOrDefaultAsync(d => d.ExportDownloadAuthorizationId == exportDownloadAuthorizationId, cancellationToken).ConfigureAwait(false);

    public void AddDownloadAuthorization(ExportDownloadAuthorization downloadAuthorization) => context.ExportDownloadAuthorizations.Add(downloadAuthorization);

    public async Task<DataGovernanceGrant?> FindGrantAsync(Guid dataGovernanceGrantId, CancellationToken cancellationToken) =>
        context.DataGovernanceGrants.Local.FirstOrDefault(g => g.DataGovernanceGrantId == dataGovernanceGrantId)
        ?? await context.DataGovernanceGrants.AsTracking().FirstOrDefaultAsync(g => g.DataGovernanceGrantId == dataGovernanceGrantId, cancellationToken).ConfigureAwait(false);

    public Task<List<DataGovernanceGrant>> ListGrantsAsync(Guid organizationId, int limit, CancellationToken cancellationToken) =>
        context.DataGovernanceGrants.AsNoTracking().Where(g => g.OrganizationId == organizationId || g.TargetOrganizationId == organizationId)
            .OrderByDescending(g => g.GrantRequestedOn).ThenByDescending(g => g.DataGovernanceGrantId).Take(limit).ToListAsync(cancellationToken);

    public void AddGrant(DataGovernanceGrant grant) => context.DataGovernanceGrants.Add(grant);

    public async Task<PublishedExportDocumentInventory?> GetPublishedExportDocumentInventoryAsync(Guid organizationId, Guid exportAuthorizationId, CancellationToken cancellationToken) =>
        PublishedExportDocumentInventory.Of(await context.ExportAuthorizations.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ExportAuthorizationId == exportAuthorizationId && a.OrganizationId == organizationId, cancellationToken).ConfigureAwait(false), organizationId);
}
