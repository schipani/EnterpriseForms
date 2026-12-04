using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>Phase C15: EF Core implementation of <see cref="IRecordChallengeStore"/> on the scope's own context and transaction (tracked reads).</summary>
internal sealed class RecordChallengeStore(AuthorityDbContext context) : IRecordChallengeStore
{
    public async Task<RecordAccessChallenge?> FindChallengeAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        context.RecordAccessChallenges.Local.FirstOrDefault(c => c.OrganizationId == organizationId && c.FormRecordId == formRecordId)
        ?? await context.RecordAccessChallenges.AsTracking().FirstOrDefaultAsync(c => c.OrganizationId == organizationId && c.FormRecordId == formRecordId, cancellationToken).ConfigureAwait(false);

    public async Task<List<RecordAccessChallenge>> GetEnabledChallengesAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        if (formRecordIds.Count == 0)
        {
            return [];
        }

        var ids = formRecordIds.Distinct().ToList();
        return await context.RecordAccessChallenges.AsTracking()
            .Where(c => c.OrganizationId == organizationId && c.IsChallengeEnabled && ids.Contains(c.FormRecordId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> OrganizationHasEnabledChallengesAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.RecordAccessChallenges.AnyAsync(c => c.OrganizationId == organizationId && c.IsChallengeEnabled, cancellationToken);

    public void AddChallenge(RecordAccessChallenge challenge) => context.RecordAccessChallenges.Add(challenge);

    public async Task<List<RecordAccessUnlock>> GetUnrevokedUnlocksAsync(Guid organizationId, Guid authorityUserId, Guid authenticatedSessionId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        if (formRecordIds.Count == 0)
        {
            return [];
        }

        var ids = formRecordIds.Distinct().ToList();
        return await context.RecordAccessUnlocks.AsTracking()
            .Where(u => u.OrganizationId == organizationId && u.AuthorityUserId == authorityUserId && u.AuthenticatedSessionId == authenticatedSessionId && u.UnlockRevokedOn == null && ids.Contains(u.FormRecordId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<RecordAccessUnlock>> GetUnrevokedUnlocksOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        await context.RecordAccessUnlocks.AsTracking()
            .Where(u => u.OrganizationId == organizationId && u.FormRecordId == formRecordId && u.UnlockRevokedOn == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public void AddUnlock(RecordAccessUnlock unlock) => context.RecordAccessUnlocks.Add(unlock);

    public async Task<RecordChallengeAttempt?> FindAttemptAsync(Guid organizationId, Guid formRecordId, string attemptScopeName, Guid? authorityUserId, CancellationToken cancellationToken) =>
        context.RecordChallengeAttempts.Local.FirstOrDefault(a => a.OrganizationId == organizationId && a.FormRecordId == formRecordId && a.AttemptScopeName == attemptScopeName && a.AuthorityUserId == authorityUserId)
        ?? await context.RecordChallengeAttempts.AsTracking()
            .FirstOrDefaultAsync(a => a.OrganizationId == organizationId && a.FormRecordId == formRecordId && a.AttemptScopeName == attemptScopeName && a.AuthorityUserId == authorityUserId, cancellationToken)
            .ConfigureAwait(false);

    public void AddAttempt(RecordChallengeAttempt attempt) => context.RecordChallengeAttempts.Add(attempt);

    public async Task<List<RecordChallengeAttempt>> GetAttemptsOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        await context.RecordChallengeAttempts.AsTracking()
            .Where(a => a.OrganizationId == organizationId && a.FormRecordId == formRecordId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<(Guid ChildFormRecordId, Guid ParentFormRecordId)>> GetActiveParentEdgesAsync(Guid organizationId, IReadOnlyCollection<Guid> childFormRecordIds, CancellationToken cancellationToken)
    {
        if (childFormRecordIds.Count == 0)
        {
            return [];
        }

        var ids = childFormRecordIds.Distinct().ToList();
        var edges = await context.RelationshipEdges.AsNoTracking()
            .Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId == null && e.ResourceTypeName == ResourceTypeNames.FormRecord
                        && e.RelationshipName == "parent" && e.SubjectTypeName == ResourceTypeNames.FormRecord && ids.Contains(e.ResourceEntityId))
            .Select(e => new { e.ResourceEntityId, e.SubjectEntityId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return edges.Select(e => (e.ResourceEntityId, e.SubjectEntityId)).ToList();
    }
}
