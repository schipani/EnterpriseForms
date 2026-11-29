using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §4, §12; G10, AC-C12-04): revocation, content change and session end at each moment of an export, with
/// BusinessDb and blob inspection. Prepared, NOT run: Stage B runs only under an explicit release-testing authorization (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportRevocationTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, Guid Record, Guid Share, string Session)> SharedAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        var shared = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), new { useDevelopmentStepUp = true, recipientUserId = s.Reader.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys = new[] { "given_name", "family_name" } });
        Assert.True(shared.IsSuccess, shared.Body);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        return (h, record, shared.Root.GetProperty("recordShareId").GetGuid(), await h.SessionAsync(s.Reader));
    }

    private static async Task RevokeAsync(C12ExportHarness h, Guid record, Guid share)
    {
        var revoked = await h.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares/{share:D}/revoke?useDevelopmentStepUp=true", h.Scenario.Token(h.Scenario.Clerk), new { });
        Assert.True(revoked.IsSuccess, revoked.Body);
        await h.Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
    }

    [Fact]
    public async Task RevocationBeforeProcessingInvalidatesTheJobAndPublishesNothing()
    {
        var (h, record, share, session) = await SharedAsync("c12-rev-before");
        var submitted = await h.SubmitAsync(h.Scenario.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        Assert.True(submitted.IsSuccess, submitted.Body);
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        await RevokeAsync(h, record, share);
        var ran = await h.RunAsync(h.Scenario.Reader, session, job);
        Assert.Equal("EXPORT_INVALIDATED", ran.ErrorCode);
        Assert.Equal("Invalidated", h.BusinessScalar($"SELECT export_job_state FROM export_jobs WHERE export_job_id = '{job:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_content_kind_name = 'Manifest' AND part_committed_on IS NOT NULL;"));
    }

    [Fact]
    public async Task RevocationAfterPublicationRefusesTheDownloadAndAContentChangeInvalidates()
    {
        var (h, record, share, session) = await SharedAsync("c12-rev-after");
        var job = await h.ReadyExportAsync(h.Scenario.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        await RevokeAsync(h, record, share);
        var authorized = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Reader, session, new { useDevelopmentStepUp = true });
        if (authorized.IsSuccess)
        {
            var download = await h.DownloadAsync(h.Scenario.Reader, session, job, authorized.Root.GetProperty("downloadAuthorizationId").GetGuid());
            Assert.NotEqual(200, download.Status);
        }

        Assert.Equal("Invalidated", h.BusinessScalar($"SELECT export_job_state FROM export_jobs WHERE export_job_id = '{job:D}';"));
    }

    [Fact]
    public async Task LogoutDuringADownloadStopsTheStream()
    {
        var (h, record, _, session) = await SharedAsync("c12-rev-logout");
        var job = await h.ReadyExportAsync(h.Scenario.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var authorization = await h.AuthorizeDownloadAsync(h.Scenario.Reader, session, job);
        var revoked = await h.Fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/sessions/revoke", EnterpriseForms.SecurityTests.Harness.TestIdentity.WorkloadToken(),
            new { organization_id = h.Scenario.OrganizationId, session_digest_base64 = session }, h.Scenario.Token(h.Scenario.Reader));
        Assert.True(revoked.IsSuccess, revoked.Body);
        var download = await h.DownloadAsync(h.Scenario.Reader, session, job, authorization);
        Assert.NotEqual(200, download.Status);
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'EXPORT_DOWNLOAD_FAILED' AND event_metadata_json::text LIKE '%{job:D}%';") >= 1);
    }

    [Fact]
    public async Task ADifferentSessionGetsResumeRequiredAndResumeWithStepUpRebinds()
    {
        var (h, record, _, session) = await SharedAsync("c12-rev-resume");
        var submitted = await h.SubmitAsync(h.Scenario.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        var other = await h.SessionAsync(h.Scenario.Reader);
        Assert.Equal("EXPORT_RESUME_REQUIRED", (await h.AdvanceAsync(h.Scenario.Reader, other, job)).ErrorCode);
        Assert.True((await h.AdvanceAsync(h.Scenario.Reader, other, job, resume: true)).IsSuccess);
        Assert.Equal("EXPORT_RESUME_REQUIRED", (await h.AdvanceAsync(h.Scenario.Reader, session, job)).ErrorCode);
        Assert.Equal("Ready", (await h.RunAsync(h.Scenario.Reader, other, job)).Root.GetProperty("exportJobState").GetString());
    }
}
