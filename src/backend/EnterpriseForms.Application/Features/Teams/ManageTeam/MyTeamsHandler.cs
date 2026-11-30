using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Teams.ManageTeam;

/// <summary>
/// Phase C13, owner decision 2026-11-29 (item 3): the teams of the active organization of which the caller is an active member, ids and
/// names only, so an ownership picker (the PG-076 import owner) offers only the targets eligible under the approved ownership rule (a team
/// owner only when the person is an active member of that team; WP-0 §3.7). It reads the business projection of the Authority's team
/// commands for the caller's own memberships and returns nothing about any other team: no member list, no count, no other person.
/// <b>It confers nothing and is not an authorization control:</b> the Authority remains the final ownership validator and refuses a team
/// the person is not an active member of, whatever the client sends.
/// </summary>
public sealed class MyTeamsHandler(IBusinessStore store)
{
    public async Task<IReadOnlyList<DirectoryTeamResponse>> GetMyTeamsAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        // Only the caller's own memberships are read (filtered in SQL); the checks below repeat the filter over what was returned.
        var mine = (await scope.GetActiveTeamMembershipsOfUserAsync(context.OrganizationId, context.LocalUserId, cancellationToken).ConfigureAwait(false))
            .Where(m => m.TenantId == context.OrganizationId && m.UserId == context.LocalUserId && m.RemovedOn is null)
            .Select(m => m.TeamId)
            .ToHashSet();
        if (mine.Count == 0)
        {
            return [];
        }

        var teams = await scope.GetTeamsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        return teams.Where(t => t.TenantId == context.OrganizationId && t.IsActive && mine.Contains(t.TeamId))
            .Select(t => new DirectoryTeamResponse(t.TeamId, t.TeamName))
            .OrderBy(t => t.TeamName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.TeamId)
            .ToList();
    }
}
