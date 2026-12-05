using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>BL-DOCSEC-01 DS-1: EF Core implementation of <see cref="IDocumentSecurityStore"/> on the scope's own context and transaction.</summary>
internal sealed class DocumentSecurityStore(AuthorityDbContext context) : IDocumentSecurityStore
{
    /// <summary>The manifest item kind code of an attachment leaf (ManifestItemKind.Attachment).</summary>
    private const byte AttachmentKindCode = (byte)AuthorizationAuthority.Contracts.V1.ManifestItemKind.Attachment;

    public async Task<OrganizationDocumentSecurityPolicy?> FindPolicyAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.OrganizationDocumentSecurityPolicies.Local.FirstOrDefault(p => p.OrganizationId == organizationId)
        ?? await context.OrganizationDocumentSecurityPolicies.AsTracking().FirstOrDefaultAsync(p => p.OrganizationId == organizationId, cancellationToken).ConfigureAwait(false);

    public void AddPolicy(OrganizationDocumentSecurityPolicy policy) => context.OrganizationDocumentSecurityPolicies.Add(policy);

    public async Task<DocumentAttachmentIntent?> FindIntentAsync(Guid organizationId, Guid documentAttachmentIntentId, CancellationToken cancellationToken) =>
        context.DocumentAttachmentIntents.Local.FirstOrDefault(i => i.OrganizationId == organizationId && i.DocumentAttachmentIntentId == documentAttachmentIntentId)
        ?? await context.DocumentAttachmentIntents.AsTracking().FirstOrDefaultAsync(i => i.OrganizationId == organizationId && i.DocumentAttachmentIntentId == documentAttachmentIntentId, cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentAttachmentIntent>> GetOpenIntentsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        if (fileAttachmentIds.Count == 0)
        {
            return [];
        }

        var ids = fileAttachmentIds.Distinct().ToList();
        return await context.DocumentAttachmentIntents.AsTracking()
            .Where(i => i.OrganizationId == organizationId && i.IntentStateName == DocumentIntentStateNames.Open && ids.Contains(i.FileAttachmentId))
            .OrderBy(i => i.DocumentAttachmentIntentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<DocumentAttachmentIntent>> GetConsumedIntentsForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
        await context.DocumentAttachmentIntents.AsNoTracking()
            .Where(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId && i.IntentStateName == DocumentIntentStateNames.Consumed)
            .OrderBy(i => i.DocumentAttachmentIntentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentAttachmentIntent>> GetConsumedImportIntentsAsync(Guid organizationId, Guid importAuthorizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        await context.DocumentAttachmentIntents.AsNoTracking()
            .Where(i => i.OrganizationId == organizationId && i.ImportAuthorizationId == importAuthorizationId && i.FormRecordId == formRecordId
                && i.IntentKindName == AuthorizationAuthority.Contracts.V1.DocumentIntentKinds.Import && i.IntentStateName == DocumentIntentStateNames.Consumed)
            .OrderBy(i => i.DocumentAttachmentIntentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> AnyIntentForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
        context.DocumentAttachmentIntents.AnyAsync(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId, cancellationToken);

    public Task<bool> NewAttachmentIntentExistsAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
        context.DocumentAttachmentIntents.AnyAsync(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId && i.ReplacedAttachmentVersionNumber == null, cancellationToken);

    public void AddIntent(DocumentAttachmentIntent intent) => context.DocumentAttachmentIntents.Add(intent);

    public async Task<List<DocumentAttachmentIntent>> GetOpenIntentsExpiredBeforeAsync(DateTimeOffset expiredBefore, int limit, CancellationToken cancellationToken) =>
        await context.DocumentAttachmentIntents.AsTracking()
            .Where(i => i.IntentStateName == DocumentIntentStateNames.Open && i.IntentExpiresOn < expiredBefore)
            .OrderBy(i => i.IntentExpiresOn).ThenBy(i => i.DocumentAttachmentIntentId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentSecurityRegistration>> GetRegistrationsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        if (fileAttachmentIds.Count == 0)
        {
            return [];
        }

        var ids = fileAttachmentIds.Distinct().ToList();
        var stored = await context.DocumentSecurityRegistrations.AsTracking()
            .Where(r => r.OrganizationId == organizationId && ids.Contains(r.FileAttachmentId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        // Registrations added in this transaction and not yet saved (a commit creating several) are visible too.
        var added = context.DocumentSecurityRegistrations.Local.Where(r => r.OrganizationId == organizationId && ids.Contains(r.FileAttachmentId) && !stored.Contains(r));
        return [.. stored, .. added];
    }

    public void AddRegistration(DocumentSecurityRegistration registration) => context.DocumentSecurityRegistrations.Add(registration);

    public async Task<HashSet<Guid>> GetLegacyAttachmentIdsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        if (fileAttachmentIds.Count == 0)
        {
            return [];
        }

        var ids = fileAttachmentIds.Distinct().ToList();
        return [.. await context.DocumentSecurityLegacyAttachments
            .Where(l => l.OrganizationId == organizationId && ids.Contains(l.FileAttachmentId))
            .Select(l => l.FileAttachmentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false)];
    }

    public void AddLegacyAttachments(IEnumerable<DocumentSecurityLegacyAttachment> rows) => context.DocumentSecurityLegacyAttachments.AddRange(rows);

    public async Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetCurrentAttachmentLeavesAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var rows = await (from head in context.ContentHeads
                          join leaf in context.ManifestLeaves on head.CurrentRecordManifestCommitId equals leaf.RecordManifestCommitId
                          where head.OrganizationId == organizationId && leaf.ManifestItemKindCode == AttachmentKindCode
                          select new { head.FormRecordId, leaf.ManifestItemId })
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => (r.FormRecordId, r.ManifestItemId))];
    }

    public async Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetAcceptedAttachmentLeavesPageAsync(Guid organizationId, (Guid FileAttachmentId, Guid FormRecordId)? after, int limit, CancellationToken cancellationToken)
    {
        var pairs = (from commit in context.ManifestCommits
                     join leaf in context.ManifestLeaves on commit.RecordManifestCommitId equals leaf.RecordManifestCommitId
                     where commit.OrganizationId == organizationId && leaf.ManifestItemKindCode == AttachmentKindCode
                     select new { commit.FormRecordId, FileAttachmentId = leaf.ManifestItemId })
            .Distinct();
        if (after is { } last)
        {
            pairs = pairs.Where(p => p.FileAttachmentId.CompareTo(last.FileAttachmentId) > 0 || (p.FileAttachmentId == last.FileAttachmentId && p.FormRecordId.CompareTo(last.FormRecordId) > 0));
        }

        var rows = await pairs.OrderBy(p => p.FileAttachmentId).ThenBy(p => p.FormRecordId).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => (r.FormRecordId, r.FileAttachmentId))];
    }

    public async Task<(int AttachmentCount, int RecordCount)> CountCurrentAttachmentsWithoutVersionEvidenceAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var rows = await (from head in context.ContentHeads
                          join leaf in context.ManifestLeaves on head.CurrentRecordManifestCommitId equals leaf.RecordManifestCommitId
                          where head.OrganizationId == organizationId && head.ContentHeadPurgedOn == null && leaf.ManifestItemKindCode == AttachmentKindCode && leaf.AttachmentVersionNumber == null
                          select new { head.FormRecordId, leaf.ManifestItemId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return (rows.Select(r => r.ManifestItemId).Distinct().Count(), rows.Select(r => r.FormRecordId).Distinct().Count());
    }

    public async Task<List<DocumentSecurityRegistration>> GetOrganizationRegistrationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await context.DocumentSecurityRegistrations.Where(r => r.OrganizationId == organizationId).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentSecurityLegacyAttachment>> GetOrganizationLegacyAttachmentsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await context.DocumentSecurityLegacyAttachments.Where(l => l.OrganizationId == organizationId).OrderBy(l => l.FileAttachmentId).ToListAsync(cancellationToken).ConfigureAwait(false);
}
