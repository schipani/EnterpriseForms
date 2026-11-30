using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Teams.ManageTeam;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Teams;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, owner decision 2026-11-29 (item 3): <c>GET /api/v1/teams/mine</c> (<see cref="MyTeamsHandler"/>) gives the PG-076 import owner
/// picker only the ownership targets eligible under the approved rule (a team owner only when the importer is an active member of that team;
/// WP-0 §3.7): the active teams of the active organization of which the caller is an active member, ids and names only. It exposes nothing
/// about any other team. It is not an authorization control: the Authority still refuses a team the importer is not a member of
/// (<c>C13ImportJobTests</c> owner tests, Authority <c>ImportAuthorizationServiceTests</c> and <c>RegisterImportedRecordsTests</c>).
/// </summary>
public sealed class C13ImportOwnerTeamsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Me = Guid.CreateVersion7();
    private static readonly Guid Colleague = Guid.CreateVersion7();

    private readonly List<Team> teams = [];
    private readonly List<TeamMembership> memberships = [];
    private readonly List<string> calls = [];

    private MyTeamsHandler Handler => new(new Store(this));

    private static RequestContext As(Guid user, Guid? organization = null) =>
        new(organization ?? Organization, user, "https://issuer.invalid", "subject-" + user.ToString("N"), "Person", "assertion-" + user.ToString("N"), Guid.CreateVersion7());

    private Guid AddTeam(string name, Guid? organization = null, bool active = true)
    {
        var team = new Team { TeamId = Guid.CreateVersion7(), TenantId = organization ?? Organization, TeamName = name, IsActive = active, CreatedOn = DateTimeOffset.UtcNow, ModifiedOn = DateTimeOffset.UtcNow };
        teams.Add(team);
        return team.TeamId;
    }

    private void Join(Guid team, Guid user, Guid? organization = null, bool removed = false) => memberships.Add(new TeamMembership
    {
        TeamMembershipId = Guid.CreateVersion7(), TenantId = organization ?? Organization, TeamId = team, UserId = user, CreatedOn = DateTimeOffset.UtcNow, CreatedByUserId = user,
        AuthorityCommandId = Guid.CreateVersion7(), RemovedOn = removed ? DateTimeOffset.UtcNow : null,
    });

    [Fact]
    public async Task OnlyActiveTeamsOfWhichTheCallerIsAnActiveMemberAreListed()
    {
        var mineB = AddTeam("Bravo");
        var mineA = AddTeam("alpha");
        var colleagues = AddTeam("Colleagues only");
        var left = AddTeam("Left");
        var retired = AddTeam("Retired", active: false);
        var foreignOrganization = Guid.CreateVersion7();
        var foreign = AddTeam("Foreign", foreignOrganization);
        Join(mineB, Me);
        Join(mineA, Me);
        Join(mineA, Colleague);
        Join(colleagues, Colleague);
        Join(left, Me, removed: true);
        Join(retired, Me);
        Join(foreign, Me, foreignOrganization);

        var listed = await Handler.GetMyTeamsAsync(As(Me), Ct);

        Assert.Equal([mineA, mineB], listed.Select(t => t.TeamId)); // ordered by name, ignoring case
        Assert.Equal(["alpha", "Bravo"], listed.Select(t => t.TeamName));
        Assert.DoesNotContain(listed, t => t.TeamId == colleagues || t.TeamId == left || t.TeamId == retired || t.TeamId == foreign);

        // The colleague sees their own two teams, never mine alone.
        Assert.Equal([mineA, colleagues], (await Handler.GetMyTeamsAsync(As(Colleague), Ct)).Select(t => t.TeamId));

        // Another organization's context lists that organization's memberships only.
        Assert.Equal([foreign], (await Handler.GetMyTeamsAsync(As(Me, foreignOrganization), Ct)).Select(t => t.TeamId));
    }

    [Fact]
    public async Task TheResponseCarriesTeamIdsAndNamesOnly()
    {
        Assert.Equal(["TeamId", "TeamName"], typeof(DirectoryTeamResponse).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));
        var team = AddTeam("Mine");
        Join(team, Me);
        Join(team, Colleague);
        var listed = Assert.Single(await Handler.GetMyTeamsAsync(As(Me), Ct));
        Assert.Equal(new DirectoryTeamResponse(team, "Mine"), listed);
    }

    [Fact]
    public async Task APersonWithNoTeamGetsNothingAndNoTeamIsRead()
    {
        var colleagues = AddTeam("Colleagues only");
        Join(colleagues, Colleague);
        Join(AddTeam("Left"), Me, removed: true);

        Assert.Empty(await Handler.GetMyTeamsAsync(As(Me), Ct));
        Assert.DoesNotContain(nameof(IBusinessScope.GetTeamsAsync), calls);
        Assert.DoesNotContain(nameof(IBusinessScope.GetActiveTeamMembershipsAsync), calls);
        Assert.Contains(nameof(IBusinessScope.GetActiveTeamMembershipsOfUserAsync), calls);
    }

    private sealed class Store(C13ImportOwnerTeamsTests test) : IBusinessStore
    {
        public Task<IBusinessScope> BeginScopeAsync(CancellationToken cancellationToken) => Task.FromResult(C12ExportWorld.Create<IBusinessScope>((method, args) =>
        {
            test.calls.Add(method.Name);
            return method.Name switch
            {
                // The real queries (BusinessStore): the organization's teams, and one person's memberships that are not removed (filtered in
                // SQL; review minor 7: the organization's other memberships are never read, so the organization-wide query is not served here).
                nameof(IBusinessScope.GetTeamsAsync) => Task.FromResult(test.teams.Where(t => t.TenantId == (Guid)args[0]!).OrderBy(t => t.TeamName, StringComparer.Ordinal).ToList()),
                nameof(IBusinessScope.GetActiveTeamMembershipsOfUserAsync) => Task.FromResult(test.memberships.Where(m => m.TenantId == (Guid)args[0]! && m.UserId == (Guid)args[1]! && m.RemovedOn == null).ToList()),
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ => throw new NotSupportedException("the my-teams read must not call " + method.Name),
            };
        }));
    }
}
