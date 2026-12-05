using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>Phase C14b: EF Core implementation of <see cref="IOrganizationCatalogStore"/> on the scope's own context and transaction (tracked reads).</summary>
internal sealed class OrganizationCatalogStore(AuthorityDbContext context) : IOrganizationCatalogStore
{
    public async Task<List<OrganizationCatalogHead>> GetHeadsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var stored = await context.OrganizationCatalogHeads.AsTracking().Where(h => h.OrganizationId == organizationId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var added = context.OrganizationCatalogHeads.Local.Where(h => h.OrganizationId == organizationId && !stored.Contains(h)).ToList();
        return [.. stored, .. added];
    }

    public void AddHead(OrganizationCatalogHead head) => context.OrganizationCatalogHeads.Add(head);

    public async Task<OrganizationCatalogCommand?> FindCommandAsync(Guid organizationCatalogCommandId, CancellationToken cancellationToken) =>
        context.OrganizationCatalogCommands.Local.FirstOrDefault(c => c.OrganizationCatalogCommandId == organizationCatalogCommandId)
        ?? await context.OrganizationCatalogCommands.AsTracking().FirstOrDefaultAsync(c => c.OrganizationCatalogCommandId == organizationCatalogCommandId, cancellationToken).ConfigureAwait(false);

    public async Task<OrganizationCatalogCommand?> FindCommandByIdempotencyKeyAsync(Guid organizationId, string idempotencyKey, CancellationToken cancellationToken) =>
        context.OrganizationCatalogCommands.Local.FirstOrDefault(c => c.OrganizationId == organizationId && c.CommandIdempotencyKey == idempotencyKey)
        ?? await context.OrganizationCatalogCommands.AsTracking().FirstOrDefaultAsync(c => c.OrganizationId == organizationId && c.CommandIdempotencyKey == idempotencyKey, cancellationToken).ConfigureAwait(false);

    public void AddCommand(OrganizationCatalogCommand command) => context.OrganizationCatalogCommands.Add(command);

    public async Task<OrganizationCatalogHeadRevision?> FindRevisionAsync(Guid organizationCatalogCommandId, string catalogTypeKey, CancellationToken cancellationToken) =>
        context.OrganizationCatalogHeadRevisions.Local.FirstOrDefault(r => r.OrganizationCatalogCommandId == organizationCatalogCommandId && r.CatalogTypeKey == catalogTypeKey)
        ?? await context.OrganizationCatalogHeadRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.OrganizationCatalogCommandId == organizationCatalogCommandId && r.CatalogTypeKey == catalogTypeKey, cancellationToken).ConfigureAwait(false);

    public Task<List<OrganizationCatalogHeadRevision>> GetRevisionsAsync(Guid organizationId, string catalogTypeKey, long headRevision, CancellationToken cancellationToken) =>
        context.OrganizationCatalogHeadRevisions.AsNoTracking().Where(r => r.OrganizationId == organizationId && r.CatalogTypeKey == catalogTypeKey && r.HeadRevision == headRevision).ToListAsync(cancellationToken);

    public Task<List<OrganizationCatalogHeadRevision>> GetRevisionsOfCommandAsync(Guid organizationCatalogCommandId, CancellationToken cancellationToken) =>
        context.OrganizationCatalogHeadRevisions.AsNoTracking().Where(r => r.OrganizationCatalogCommandId == organizationCatalogCommandId).OrderBy(r => r.CatalogTypeKey).ToListAsync(cancellationToken);

    public void AddRevision(OrganizationCatalogHeadRevision revision) => context.OrganizationCatalogHeadRevisions.Add(revision);

    public async Task<OrganizationLanguageEntitlementRow?> GetLanguageEntitlementAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.OrganizationLanguageEntitlements.Local.FirstOrDefault(e => e.OrganizationId == organizationId)
        ?? await context.OrganizationLanguageEntitlements.AsTracking().FirstOrDefaultAsync(e => e.OrganizationId == organizationId, cancellationToken).ConfigureAwait(false);

    public void AddLanguageEntitlement(OrganizationLanguageEntitlementRow row) => context.OrganizationLanguageEntitlements.Add(row);

    public Task<List<string>> GetRegisteredFieldManifestsAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
        context.FormVersionPublications.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && p.FormDefinitionId == formDefinitionId && p.PublicationStateName == AuthorizationAuthority.Domain.Features.FieldSearch.FormVersionPublicationStates.Registered)
            .Select(p => p.FieldManifestJson).ToListAsync(cancellationToken);
}
