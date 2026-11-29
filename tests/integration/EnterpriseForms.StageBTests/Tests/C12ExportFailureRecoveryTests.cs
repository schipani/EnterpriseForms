using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §3.5, §3.6, §12; AC-C12-10): two sessions advancing one job, cancellation during a step, an injected
/// storage outage with retry, and idempotent submission on the real stack. Prepared, NOT run (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportFailureRecoveryTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, string Session)> WorkspaceAsync(string name, int records)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C12ExportHarness(s);
        for (var i = 0; i < records; i++)
        {
            await s.CreateAccusedAsync(s.Clerk);
        }

        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    [Fact]
    public async Task ParallelStepsOfOneJobAreSerializedAndTheResultIsOneConsistentArtifact()
    {
        var (h, session) = await WorkspaceAsync("c12-fail-parallel", records: 30);
        var submitted = await h.SubmitAsync(h.Scenario.Clerk, session, C12ExportHarness.Scope(h.Scenario.AccusedFormId));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => h.AdvanceAsync(h.Scenario.Clerk, session, job)));
        Assert.Contains(results, r => r.IsSuccess);
        Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Contains(r.ErrorCode, new[] { "EXPORT_STEP_IN_PROGRESS", "EXPORT_STEP_CONFLICT" }));
        Assert.Equal("Ready", (await h.RunAsync(h.Scenario.Clerk, session, job)).Root.GetProperty("exportJobState").GetString());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM (SELECT part_sequence_number FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL GROUP BY part_sequence_number HAVING count(*) > 1) d;"));
    }

    [Fact]
    public async Task AReplayedSubmissionReturnsTheSameJobAndCancelDuringGenerationEndsIt()
    {
        var (h, session) = await WorkspaceAsync("c12-fail-cancel", records: 30);
        var key = "c12-" + Guid.NewGuid().ToString("N");
        var first = await h.SubmitAsync(h.Scenario.Clerk, session, C12ExportHarness.Scope(h.Scenario.AccusedFormId), key);
        var replay = await h.SubmitAsync(h.Scenario.Clerk, session, C12ExportHarness.Scope(h.Scenario.AccusedFormId), key);
        var job = first.Root.GetProperty("exportJobId").GetGuid();
        Assert.Equal(job, replay.Root.GetProperty("exportJobId").GetGuid());
        await h.AdvanceAsync(h.Scenario.Clerk, session, job);
        var current = await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", h.Scenario.Clerk, session, null);
        var etag = "\"" + job.ToString("D") + ":" + current.Root.GetProperty("jobRevision").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";
        Assert.True((await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/cancel", h.Scenario.Clerk, session, null, ifMatch: etag)).IsSuccess);
        Assert.Equal("Cancelled", (await h.RunAsync(h.Scenario.Clerk, session, job)).Root.GetProperty("exportJobState").GetString());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_content_kind_name = 'Manifest';"));
    }

    [Fact]
    public async Task AStorageOutageFailsTheStepRetryablyAndTheJobCompletesAfterRecovery()
    {
        var (h, session) = await WorkspaceAsync("c12-fail-storage", records: 2);
        var submitted = await h.SubmitAsync(h.Scenario.Clerk, session, C12ExportHarness.Scope(h.Scenario.AccusedFormId));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        h.Fixture.Stack.Compose("stop azurite", 120);
        try
        {
            var failed = await h.AdvanceAsync(h.Scenario.Clerk, session, job);
            Assert.Equal(503, (int)failed.Status);
            Assert.Equal("STORAGE_UNAVAILABLE", failed.ErrorCode);
        }
        finally
        {
            h.Fixture.Stack.Compose("start azurite", 120);
        }

        await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("Ready", (await h.RunAsync(h.Scenario.Clerk, session, job)).Root.GetProperty("exportJobState").GetString());
    }
}
