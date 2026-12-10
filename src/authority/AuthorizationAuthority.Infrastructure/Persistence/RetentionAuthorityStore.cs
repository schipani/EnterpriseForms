using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Retention;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>Phase C16: EF Core implementation of <see cref="IRetentionAuthorityStore"/> on the scope's own context and transaction.</summary>
internal sealed class RetentionAuthorityStore(AuthorityDbContext context) : IRetentionAuthorityStore
{
    public async Task<RetentionPurgeAuthorization?> FindAuthorizationAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
        context.RetentionPurgeAuthorizations.Local.FirstOrDefault(a => a.OrganizationId == organizationId && a.RetentionPurgeAuthorizationId == retentionPurgeAuthorizationId)
        ?? await context.RetentionPurgeAuthorizations.AsTracking()
            .FirstOrDefaultAsync(a => a.OrganizationId == organizationId && a.RetentionPurgeAuthorizationId == retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false);

    public void AddAuthorization(RetentionPurgeAuthorization authorization) => context.RetentionPurgeAuthorizations.Add(authorization);

    public async Task<List<RecordContentDisposition>> GetDispositionsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
    {
        var stored = await context.RecordContentDispositions.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && d.FormRecordId == formRecordId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var pending = context.RecordContentDispositions.Local.Where(d => d.OrganizationId == organizationId && d.FormRecordId == formRecordId
            && stored.All(s => s.RecordContentDispositionId != d.RecordContentDispositionId));
        return [.. stored, .. pending];
    }

    public void AddDisposition(RecordContentDisposition disposition) => context.RecordContentDispositions.Add(disposition);

    public async Task<Dictionary<Guid, int>> GetAttachmentDispositionCountsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        var ids = formRecordIds.ToList();
        var stored = await context.RecordContentDispositions.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && ids.Contains(d.FormRecordId) && d.DispositionKindName == RecordContentDispositionKinds.AttachmentVersionDisposed)
            .GroupBy(d => d.FormRecordId).Select(g => new { FormRecordId = g.Key, Count = g.Count() }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return stored.ToDictionary(s => s.FormRecordId, s => s.Count);
    }

    public async Task<List<RecordContentDisposition>> GetOrganizationDispositionsAsync(Guid organizationId, string dispositionKindName, CancellationToken cancellationToken)
    {
        var stored = await context.RecordContentDispositions.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && d.DispositionKindName == dispositionKindName).ToListAsync(cancellationToken).ConfigureAwait(false);
        var pending = context.RecordContentDispositions.Local.Where(d => d.OrganizationId == organizationId && d.DispositionKindName == dispositionKindName
            && stored.All(s => s.RecordContentDispositionId != d.RecordContentDispositionId));
        return [.. stored, .. pending];
    }

    public async Task<List<RetentionLegalHold>> GetLegalHoldsAsync(Guid organizationId, bool activeOnly, CancellationToken cancellationToken)
    {
        var stored = await context.RetentionLegalHolds.AsTracking()
            .Where(h => h.OrganizationId == organizationId && (!activeOnly || h.HoldStatusName == RetentionLegalHoldStates.Active)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var pending = context.RetentionLegalHolds.Local.Where(h => h.OrganizationId == organizationId && (!activeOnly || h.HoldStatusName == RetentionLegalHoldStates.Active)
            && stored.All(s => s.RetentionLegalHoldId != h.RetentionLegalHoldId));
        return [.. stored, .. pending];
    }

    public void AddLegalHold(RetentionLegalHold hold) => context.RetentionLegalHolds.Add(hold);

    public async Task<FieldProtectionFirstUpgrade?> FindFirstProtectionUpgradeAsync(Guid organizationId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
        context.FieldProtectionFirstUpgrades.Local.FirstOrDefault(u => u.OrganizationId == organizationId && u.FieldDefinitionId == fieldDefinitionId)
        ?? await context.FieldProtectionFirstUpgrades.AsNoTracking()
            .FirstOrDefaultAsync(u => u.OrganizationId == organizationId && u.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);

    public void AddFirstProtectionUpgrade(FieldProtectionFirstUpgrade upgrade) => context.FieldProtectionFirstUpgrades.Add(upgrade);
}
