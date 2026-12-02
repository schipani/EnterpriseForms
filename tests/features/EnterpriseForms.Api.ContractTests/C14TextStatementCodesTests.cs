using EnterpriseForms.Application.Features.Dashboard;
using EnterpriseForms.Application.Features.Organizations;
using EnterpriseForms.Application.Features.Teams.ManageTeam;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 (R-L-WEB-3-5): the dashboard record scope statement, the team directory source and the organization overview statements carry
/// stable codes beside their deprecated English (listed in the handoff file's presentation codes).
/// </summary>
public sealed class C14TextStatementCodesTests
{
    [Fact]
    public void TheOrganizationOverviewAuthenticationStatusCarriesItsCode()
    {
        var status = OrganizationOverviewHandler.AuthenticationStatus();
        Assert.Equal(OrganizationOverviewHandler.AuthenticationStatusCode, status.StatusExplanationCode);
        Assert.False(string.IsNullOrEmpty(status.StatusExplanation)); // the deprecated English fallback stays
    }

    [Theory]
    [InlineData("Dashboard/DashboardSectionHandlers.cs", "RecordScopeStatement, RecordScopeStatementCode);")]
    [InlineData("Teams/ManageTeam/TeamDirectoryHandlers.cs", ".ToList(), SourceCode);")]
    [InlineData("Organizations/OrganizationOverviewHandler.cs", "\"the business projection could not be read\", ProjectionUnreadableCode)")]
    [InlineData("Organizations/OrganizationOverviewHandler.cs", "new OverviewPartStatus(membersReason is null, membersReason, membersReasonCode), projectedMembers, ProjectionSource, administrators, canManageAdministrators, ProjectionSourceCode)")]
    public void EachProducerSendsTheCodeBesideItsEnglish(string file, string needle) =>
        Assert.Contains(needle, File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features", file)), StringComparison.Ordinal);

    [Fact]
    public void TheCodesAreDistinctUpperSnakeCodes()
    {
        string[] codes =
        [
            DashboardSectionHandlers.RecordScopeStatementCode, TeamDirectoryHandlers.SourceCode, OrganizationOverviewHandler.ProjectionSourceCode,
            OrganizationOverviewHandler.ProjectionUnreadableCode, OrganizationOverviewHandler.RosterUnavailableCode, OrganizationOverviewHandler.ProjectionAndRosterUnavailableCode,
            OrganizationOverviewHandler.AuthenticationStatusCode,
        ];
        Assert.All(codes, c => Assert.True(C14TextCodeScanner.IsCode(c), c));
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
    }
}
