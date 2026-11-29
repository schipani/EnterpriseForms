using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportAuthorizationTests; AC-C13-04, -05, -13): who may import, ownership and tenant isolation on
/// the real stack. Prepared, not executed: Stage B runs only under an explicit release-testing authorization (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportAuthorizationTests(StageBFixture fixture)
{
    private async Task<C13ImportHarness> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return new C13ImportHarness(s);
    }

    [Fact]
    public async Task WithoutTheImportPermissionAnImportIsRefusedAndOwnersOrDesignersGetNothing()
    {
        using var h = await WorkspaceAsync("c13-auth-permission");
        var s = h.Scenario;
        foreach (var user in new[] { s.Clerk, s.Designer, s.Administrator })
        {
            var session = await h.SessionAsync(user);
            var refused = await h.CreateAsync(user, session, s.AccusedFormId);
            Assert.Equal(403, (int)refused.Status);
            Assert.Equal("IMPORT_PERMISSION_REQUIRED", refused.ErrorCode);
        }

        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE tenant_id = '{s.OrganizationId:D}';"));

        // The permission alone, without record creation on the form, is not enough either.
        await h.GrantImporterAsync(s.AccusedFormId, s.DesignerOnly);
        var designerSession = await h.SessionAsync(s.DesignerOnly);
        Assert.Equal(403, (int)(await h.CreateAsync(s.DesignerOnly, designerSession, s.AccusedFormId)).Status);
    }

    [Fact]
    public async Task SelfGrantAndTeamSubjectsAreRefused()
    {
        using var h = await WorkspaceAsync("c13-auth-self-grant");
        var s = h.Scenario;
        var self = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{s.AccusedFormId:D}/record-importers", s.Token(s.Administrator),
            new { grantUserIds = new[] { s.Administrator.AuthorityUserId }, revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.False(self.IsSuccess);
        var team = await h.Exports.CreateTeamAsync(s.Clerk);
        var teamGrant = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{s.AccusedFormId:D}/record-importers", s.Token(s.Administrator),
            new { grantUserIds = new[] { team }, revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.False(teamGrant.IsSuccess);
    }

    [Fact]
    public async Task ForgedOwnerColumnsAreIgnoredAndATeamOwnerOnlyWhenTheImporterIsAMember()
    {
        using var h = await WorkspaceAsync("c13-auth-owner");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var csv = Encoding.UTF8.GetBytes($"given_name,family_name,owner_user_id\r\nAda,Lovelace,{s.Reader.AuthorityUserId:D}\r\n");
        var forged = new
        {
            columns = new object[] { new { columnIndex = 0, target = "Field", fieldKey = "given_name" }, new { columnIndex = 1, target = "Field", fieldKey = "family_name" }, new { columnIndex = 2, target = "Field", fieldKey = "given_name" } },
            excludedSourceKeys = (string[]?)null, excludeFieldsNotInTargetVersion = false, presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
            ownerSubjectKind = "User", ownerTeamId = (Guid?)null, duplicateDetection = false,
        };
        var (job, refused) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, csv, forged);
        Assert.Equal("IMPORT_OWNER_CLAIM_MAPPING_REFUSED", refused.ErrorCode);

        var ignored = new
        {
            columns = new object[] { new { columnIndex = 0, target = "Field", fieldKey = "given_name" }, new { columnIndex = 1, target = "Field", fieldKey = "family_name" }, new { columnIndex = 2, target = "DoNotImport", fieldKey = (string?)null } },
            excludedSourceKeys = (string[]?)null, excludeFieldsNotInTargetVersion = false, presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
            ownerSubjectKind = "User", ownerTeamId = (Guid?)null, duplicateDetection = false,
        };
        Assert.True((await h.MapAsync(s.Clerk, session, job, ignored)).IsSuccess);
        Assert.True((await h.DryRunAsync(s.Clerk, session, job)).IsSuccess);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND owner_user_id = '{s.Reader.AuthorityUserId:D}';"));

        // A team the importer is not a member of is refused at approval.
        var foreignTeam = await h.Exports.CreateTeamAsync(s.Reader);
        var (teamJob, teamDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping(owner: "Team", team: foreignTeam));
        Assert.True(teamDryRun.IsSuccess, teamDryRun.Body);
        Assert.Equal("IMPORT_OWNER_NOT_AVAILABLE", (await h.ApproveAsync(s.Clerk, session, teamJob)).ErrorCode);
    }

    [Fact]
    public async Task AnotherOrganizationsJobIsOneNotFound()
    {
        using var h = await WorkspaceAsync("c13-auth-tenant");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var created = await h.CreateAsync(s.Clerk, session, s.AccusedFormId);
        var job = created.Root.GetProperty("importJobId").GetGuid();
        var other = new StageBScenario(fixture, "c13-auth-tenant-other");
        await other.BootstrapAsync();
        using var otherHarness = new C13ImportHarness(other);
        var otherSession = await otherHarness.SessionAsync(other.Clerk);
        Assert.Equal(404, (int)(await otherHarness.SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", other.Clerk, otherSession, null)).Status);
        Assert.Equal(404, (int)(await otherHarness.AdvanceAsync(other.Clerk, otherSession, job)).Status);
        var readerSession = await h.SessionAsync(s.Reader);
        Assert.Equal(404, (int)(await h.SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", s.Reader, readerSession, null)).Status);
    }
}
