using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §3.5, §3.6, §12; AC-C12-10): two sessions advancing one job, cancellation during a step, an injected
/// storage outage with retry, and idempotent submission on the real stack. Release-testing only (C-131; executed under C-211).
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

    // ---- C-211 focused Stage B additions (WP-0 §3.5, §3.6, §3.8; AC-C12-10) ----

    [Fact]
    public async Task AtMostThreeOpenJobsPerUserUnderTheRealAdvisoryLockAndAReusedIdempotencyKeyWithAnotherRequestIsRefused()
    {
        var (h, session) = await WorkspaceAsync("c12-fail-limit", records: 1);
        var s = h.Scenario;
        var open = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
            Assert.True(submitted.IsSuccess, submitted.Body);
            open.Add(submitted.Root.GetProperty("exportJobId").GetGuid());
        }

        var fourth = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.Equal((429, "EXPORT_LIMIT_REACHED"), ((int)fourth.Status, fourth.ErrorCode));
        foreach (var job in open)
        {
            Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess);
        }

        // Four concurrent submissions: the per-user advisory lock admits exactly three.
        var parallel = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId))));
        Assert.Equal(3, parallel.Count(r => r.IsSuccess));
        Assert.All(parallel.Where(r => !r.IsSuccess), r => Assert.Contains(r.ErrorCode, new[] { "EXPORT_LIMIT_REACHED", "EXPORT_BUSY" }));
        Assert.Equal(3, h.BusinessCount($"SELECT count(*) FROM export_jobs WHERE tenant_id = '{s.OrganizationId:D}' AND requested_by_user_id = '{s.Clerk.AuthorityUserId:D}' AND export_job_state IN ('Admitted','Generating','Publishing') AND authority_export_authorization_id IS NOT NULL;"));

        // The same Idempotency-Key with a different request never reaches a second Authority authorization.
        var key = "c12-" + Guid.NewGuid().ToString("N");
        var reused = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true), key);
        Assert.False(reused.IsSuccess); // the limit or the key refuses it; either way no fourth open job
        foreach (var job in parallel.Where(r => r.IsSuccess).Select(r => r.Root.GetProperty("exportJobId").GetGuid()))
        {
            Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess);
        }

        var original = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId), key + "-b");
        Assert.True(original.IsSuccess, original.Body);
        var different = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true), key + "-b");
        Assert.Equal((422, "IDEMPOTENCY_KEY_REUSED"), ((int)different.Status, different.ErrorCode));
    }

    /// <summary>Samples the job's lease (owner and expiry epoch) every 100 ms inside the attacker container for <paramref name="seconds"/> s.</summary>
    private static Task<List<(string Owner, double Expires)>> SampleLeaseAsync(C12ExportHarness h, Guid job, int seconds) => Task.Run(() =>
    {
        var script = $"i=0; while [ $i -lt {seconds * 10} ]; do psql -qAt -c \"SELECT coalesce(job_lease_owner_text, '-') || '|' || coalesce(extract(epoch FROM job_lease_expires_on)::text, '0') FROM export_jobs WHERE export_job_id = '{job:D}';\"; sleep 0.1; i=$((i+1)); done";
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(script));
        var output = h.Fixture.Stack.Compose($"exec -T attacker-sql sh -c \"echo {encoded} | base64 -d | sh\"", seconds + 60);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.Contains('|', StringComparison.Ordinal))
            .Select(l => (l.Split('|')[0], double.Parse(l.Split('|')[1], System.Globalization.CultureInfo.InvariantCulture))).ToList();
    });

    [Fact]
    public async Task AStepBlockedLongerThanAThirdOfItsLeaseRenewsTheLeaseAndKeepsOtherStepsOut()
    {
        var (h, session) = await WorkspaceAsync("c12-fail-lease", records: 0);
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        await h.UploadAsync(record, "c12-lease.bin", StageBScenario.SyntheticBytes(18 * 1024 * 1024, 11));
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, documents: true, records: [record]));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();

        // Storage stops answering before the step starts (its document read blocks) for longer than a third of the 120 s lease.
        h.Fixture.Stack.Compose("pause azurite", 60);
        Task<HttpResult> step;
        string lease;
        try
        {
            step = h.AdvanceAsync(s.Clerk, session, job);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
            do
            {
                lease = h.BusinessScalar($"SELECT coalesce(job_lease_owner_text, '') || '|' || coalesce(extract(epoch FROM job_lease_expires_on)::text, '0') FROM export_jobs WHERE export_job_id = '{job:D}';");
            }
            while (lease.StartsWith('|') && DateTimeOffset.UtcNow < deadline && !step.IsCompleted);
        }
        catch
        {
            h.Fixture.Stack.Compose("unpause azurite", 60, throwOnError: false);
            throw;
        }

        var (owner, firstExpiry) = (lease.Split('|')[0], double.Parse(lease.Split('|')[1], System.Globalization.CultureInfo.InvariantCulture));
        List<(string Owner, double Expires)> samples;
        try
        {
            Assert.True(owner.Length > 0, "the step took no lease"); // inside the try: storage is unpaused whatever happens
            await Task.Delay(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
            var concurrent = await h.AdvanceAsync(s.Clerk, session, job);
            Assert.Equal("EXPORT_STEP_IN_PROGRESS", concurrent.ErrorCode);
            var sampling = SampleLeaseAsync(h, job, 8);
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
            h.Fixture.Stack.Compose("unpause azurite", 60);
            samples = await sampling;
        }
        finally
        {
            h.Fixture.Stack.Compose("unpause azurite", 60, throwOnError: false);
        }

        var stepped = await step;
        Assert.True(stepped.IsSuccess, stepped.Body);
        TestContext.Current.TestOutputHelper?.WriteLine($"lease owner {owner}, first expiry {firstExpiry}, samples: " + string.Join(", ", samples.Select(x => x.Owner[..Math.Min(6, x.Owner.Length)] + "@" + x.Expires)));
        Assert.Contains(samples, x => x.Owner == owner && x.Expires > firstExpiry + 30); // renewed by the same step (about 45 s later)
        Assert.Equal("Ready", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("exportJobState").GetString());
        await h.DownloadReadyAsync(s.Clerk, session, job);
    }

    [Fact]
    public async Task ACrashDuringPublicationEndsInExactlyOneConsistentPublication()
    {
        var (h, session) = await WorkspaceAsync("c12-fail-publication", records: 30);
        var s = h.Scenario;
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        Assert.Equal("Publishing", (await h.RunUntilAsync(s.Clerk, session, job, "Publishing")).Root.GetProperty("exportJobState").GetString());

        var publish = h.AdvanceAsync(s.Clerk, session, job);
        await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
        h.Fixture.Stack.Compose("kill api", 60);
        try
        {
            await publish;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
        }

        h.Fixture.Stack.Compose("up -d --no-deps --wait api", 180);
        var afterKill = h.State(job);
        var publishedAfterKill = h.Fixture.Stack.AuthorityObserverSql($"SELECT coalesce(published_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim();
        TestContext.Current.TestOutputHelper?.WriteLine($"after the kill: business state {afterKill}, Authority published_on '{publishedAfterKill}'");

        var by = DateTimeOffset.UtcNow.AddSeconds(180);
        HttpResult last;
        do
        {
            last = await h.RunAsync(s.Clerk, session, job);
            if (last.ErrorCode != "EXPORT_STEP_IN_PROGRESS")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < by);
        Assert.True(last.IsSuccess, last.Body);
        Assert.Equal("Ready", last.Root.GetProperty("exportJobState").GetString());
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_content_kind_name = 'Manifest' AND part_committed_on IS NOT NULL;"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM (SELECT part_sequence_number FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL GROUP BY part_sequence_number HAVING count(*) > 1) d;"));
        var authorityDigest = h.Fixture.Stack.AuthorityObserverSql($"SELECT encode(published_manifest_sha256, 'hex') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim();
        Assert.Equal(authorityDigest, h.BusinessScalar($"SELECT manifest_sha256_hex FROM export_jobs WHERE export_job_id = '{job:D}';"));
        var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
        Assert.Equal(authorityDigest, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(entries["manifest.json"])));
        Assert.Equal(30, C12ExportHarness.JsonOf(entries["manifest.json"]).GetProperty("records").GetArrayLength());
    }
}
