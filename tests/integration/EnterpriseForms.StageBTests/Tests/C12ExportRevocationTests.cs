using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §4, §12; G10, AC-C12-04): revocation, content change and session end at each moment of an export, with
/// BusinessDb and blob inspection. Runs only under an explicit release-testing authorization (C-131; executed under C-211).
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

    // ---- C-211 focused Stage B additions (WP-0 §4 at each moment; G10; AC-C12-04) ----

    private static async Task<C12ExportHarness> HarnessAsync(StageBFixture fixture, string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return new C12ExportHarness(s);
    }

    private static void AssertInvalidatedWithoutPublication(C12ExportHarness h, Guid job, params string[] reasons)
    {
        Assert.Equal("Invalidated", h.State(job));
        Assert.Contains(h.BusinessScalar($"SELECT coalesce(invalidation_reason_code, '') FROM export_jobs WHERE export_job_id = '{job:D}';"), reasons);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_content_kind_name = 'Manifest' AND part_committed_on IS NOT NULL;"));
        Assert.Equal(string.Empty, h.Fixture.Stack.AuthorityObserverSql($"SELECT coalesce(published_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim());
    }

    private static async Task AssertNotDownloadableAsync(C12ExportHarness h, TestUser user, string session, Guid job)
    {
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", user, session, new { useDevelopmentStepUp = true });
        Assert.False(authorization.IsSuccess, authorization.Body);
        Assert.Contains(authorization.ErrorCode, new[] { "EXPORT_INVALIDATED", "EXPORT_NOT_READY", "EXPORT_EXPIRED" });
    }

    /// <summary>Issuing a download authorization needs no export_records (§3.4); the admission's Authority Check refuses the content.</summary>
    private static async Task AssertNoFurtherDownloadAsync(C12ExportHarness h, TestUser user, string session, Guid job)
    {
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", user, session, new { useDevelopmentStepUp = true });
        if (authorization.IsSuccess)
        {
            var download = await h.DownloadAsync(user, session, job, authorization.Root.GetProperty("downloadAuthorizationId").GetGuid());
            Assert.NotEqual(200, download.Status);
            Assert.False(download.Bytes.Length >= 2 && download.Bytes[0] == (byte)'P' && download.Bytes[1] == (byte)'K');
        }
    }

    private static async Task<long> ContentRevisionAsync(StageBScenario s, Guid record) =>
        (await s.WaitProjectionAsync(s.Clerk, record)).Root.GetProperty("record").GetProperty("contentRevision").GetInt64();

    private static async Task EditRecordAsync(StageBScenario s, Guid record)
    {
        var edited = await s.Fixture.Api.PatchAsync($"/api/v1/form-records/{record:D}", s.Token(s.Clerk),
            new { expectedContentRevision = await ContentRevisionAsync(s, record), values = new Dictionary<string, string> { ["given_name"] = "Edited" + Guid.NewGuid().ToString("N")[..6] } });
        Assert.True(edited.IsSuccess, edited.Body);
        await s.WaitProjectionAsync(s.Clerk, record);
    }

    private static async Task WaitPurgedAsync(C12ExportHarness h, Guid job)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(150);
        while (DateTimeOffset.UtcNow < deadline && h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND (part_purged_on IS NULL OR wrapped_data_key_bytes IS NOT NULL);") > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND (part_purged_on IS NULL OR wrapped_data_key_bytes IS NOT NULL);"));
    }

    /// <summary>26 records (more than one 25-record step), each shared to the Reader (given_name).</summary>
    private async Task<(C12ExportHarness H, List<Guid> Records, List<Guid> Shares, string Session)> ManySharedAsync(string name, int count = 26)
    {
        var h = await HarnessAsync(fixture, name);
        var s = h.Scenario;
        var records = new List<Guid>();
        var shares = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var record = await s.CreateAccusedAsync(s.Clerk, StageBScenario.AccusedValues("Many" + i));
            records.Add(record);
            shares.Add(await h.ShareAsync(record, s.Reader, ["given_name"]));
        }

        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        return (h, records, shares, await h.SessionAsync(s.Reader));
    }

    private static async Task<Guid> SubmitStepAsync(C12ExportHarness h, TestUser user, string session, object scope)
    {
        var submitted = await h.SubmitAsync(user, session, scope);
        Assert.True(submitted.IsSuccess, submitted.Body);
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        var step = await h.AdvanceAsync(user, session, job);
        Assert.True(step.IsSuccess, step.Body);
        Assert.Equal("Generating", step.Root.GetProperty("exportJobState").GetString());
        Assert.InRange(step.Root.GetProperty("processedRecordCount").GetInt32(), 1, step.Root.GetProperty("totalRecordCount").GetInt32() - 1);
        return job;
    }

    [Fact]
    public async Task AShareRevokedBetweenGenerationStepsInvalidatesTheJobAndItsPartsArePurged()
    {
        var (h, records, shares, session) = await ManySharedAsync("c12-rev-generation");
        var reader = h.Scenario.Reader;
        var job = await SubmitStepAsync(h, reader, session, C12ExportHarness.Scope(Guid.Empty, records: records));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL;") >= 1);
        await h.RevokeShareAsync(records[^1], shares[^1]); // a record the first step did not reach
        var next = await h.AdvanceAsync(reader, session, job);
        Assert.Equal("EXPORT_INVALIDATED", next.ErrorCode);
        AssertInvalidatedWithoutPublication(h, job, "AUTHORIZATION_CHANGED", "SCOPE_CHANGED");
        await AssertNotDownloadableAsync(h, reader, session, job);
        await WaitPurgedAsync(h, job);
    }

    [Fact]
    public async Task RevokingRecordExporterMidJobInvalidatesIt()
    {
        var h = await HarnessAsync(fixture, "c12-rev-exporter");
        var s = h.Scenario;
        for (var i = 0; i < 26; i++)
        {
            await s.CreateAccusedAsync(s.Clerk);
        }

        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await SubmitStepAsync(h, s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        await h.RevokeExporterAsync(s.AccusedFormId, s.Clerk);
        Assert.Equal("EXPORT_INVALIDATED", (await h.AdvanceAsync(s.Clerk, session, job)).ErrorCode);
        AssertInvalidatedWithoutPublication(h, job, "AUTHORIZATION_CHANGED");
        await AssertNotDownloadableAsync(h, s.Clerk, session, job);
    }

    [Fact]
    public async Task RemovalFromTheSharedTeamBeforeProcessingInvalidatesTheJob()
    {
        var h = await HarnessAsync(fixture, "c12-rev-team");
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        var team = await h.CreateTeamAsync(s.Reader);
        await h.ShareAsync(record, s.Reader, ["given_name"], team: team);
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        var session = await h.SessionAsync(s.Reader);
        var submitted = await h.SubmitAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        Assert.True(submitted.IsSuccess, submitted.Body);
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        await h.RemoveTeamMemberAsync(team, s.Reader);
        Assert.Equal("EXPORT_INVALIDATED", (await h.RunAsync(s.Reader, session, job)).ErrorCode);
        AssertInvalidatedWithoutPublication(h, job, "AUTHORIZATION_CHANGED", "SCOPE_CHANGED");
    }

    [Fact]
    public async Task RevocationAndAContentChangeBetweenGenerationAndPublicationAreNeverPublished()
    {
        var (h, record, share, session) = await SharedAsync("c12-rev-prepublish");
        var s = h.Scenario;
        var submitted = await h.SubmitAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        Assert.Equal("Publishing", (await h.RunUntilAsync(s.Reader, session, job, "Publishing")).Root.GetProperty("exportJobState").GetString());
        await RevokeAsync(h, record, share);
        Assert.Equal("EXPORT_INVALIDATED", (await h.AdvanceAsync(s.Reader, session, job)).ErrorCode);
        AssertInvalidatedWithoutPublication(h, job, "AUTHORIZATION_CHANGED", "SCOPE_CHANGED");

        // Content change: the Clerk's own export reaches Publishing, then the record moves on; publication re-verifies at the exported operation.
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var clerkSession = await h.SessionAsync(s.Clerk);
        var own = (await h.SubmitAsync(s.Clerk, clerkSession, C12ExportHarness.Scope(Guid.Empty, records: [record]))).Root.GetProperty("exportJobId").GetGuid();
        Assert.Equal("Publishing", (await h.RunUntilAsync(s.Clerk, clerkSession, own, "Publishing")).Root.GetProperty("exportJobState").GetString());
        await EditRecordAsync(s, record);
        Assert.Equal("EXPORT_INVALIDATED", (await h.AdvanceAsync(s.Clerk, clerkSession, own)).ErrorCode);
        AssertInvalidatedWithoutPublication(h, own, "CONTENT_CHANGED");
    }

    [Fact]
    public async Task AContentChangeAfterPublicationInvalidatesAtDownloadAndTheInvalidatedArtifactStaysUnavailable()
    {
        var h = await HarnessAsync(fixture, "c12-rev-content");
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var early = await h.AuthorizeDownloadAsync(s.Clerk, session, job); // issued before the change
        await EditRecordAsync(s, record);
        var download = await h.DownloadAsync(s.Clerk, session, job, early);
        Assert.Equal(409, download.Status);
        Assert.False(download.Bytes.Length >= 2 && download.Bytes[0] == (byte)'P' && download.Bytes[1] == (byte)'K');
        Assert.Equal("Invalidated", h.State(job));
        Assert.Equal("CONTENT_CHANGED", h.BusinessScalar($"SELECT invalidation_reason_code FROM export_jobs WHERE export_job_id = '{job:D}';"));
        await AssertNotDownloadableAsync(h, s.Clerk, session, job);
        Assert.Equal(409, (int)(await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}/manifest-signature", s.Clerk, session, null)).Status);
        Assert.NotEqual(string.Empty, h.Fixture.Stack.AuthorityObserverSql($"SELECT coalesce(authorization_revoked_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim());
    }

    [Fact]
    public async Task AnAuthorityOutageMidJobFailsTheStepRetryablyReleasesNothingAndTheJobCompletesAfterRecovery()
    {
        var h = await HarnessAsync(fixture, "c12-rev-authority");
        var s = h.Scenario;
        for (var i = 0; i < 26; i++)
        {
            await s.CreateAccusedAsync(s.Clerk);
        }

        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var ready = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [await s.CreateAccusedAsync(s.Clerk)]));
        var readyAuthorization = await h.AuthorizeDownloadAsync(s.Clerk, session, ready);
        var job = await SubmitStepAsync(h, s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var processed = h.BusinessCount($"SELECT processed_record_count FROM export_jobs WHERE export_job_id = '{job:D}';");
        h.Fixture.Stack.Compose("stop authority", 120);
        try
        {
            var failed = await h.AdvanceAsync(s.Clerk, session, job);
            Assert.False(failed.IsSuccess, failed.Body);
            Assert.InRange((int)failed.Status, 500, 599); // retryable outage, never a partial result
            Assert.NotEqual(500, (int)failed.Status); // classified (503), not an unhandled error
            var download = await h.DownloadAsync(s.Clerk, session, ready, readyAuthorization);
            Assert.NotEqual(200, download.Status);
            Assert.False(download.Bytes.Length >= 2 && download.Bytes[0] == (byte)'P' && download.Bytes[1] == (byte)'K');
            Assert.Equal(processed, h.BusinessCount($"SELECT processed_record_count FROM export_jobs WHERE export_job_id = '{job:D}';"));
            Assert.Equal("Generating", h.State(job));
        }
        finally
        {
            h.Fixture.Stack.Compose("start authority", 120);
            await h.Fixture.Authority.WaitReadyAsync(TimeSpan.FromSeconds(120));
        }

        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(60));
        var resumed = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("Ready", resumed.Root.GetProperty("exportJobState").GetString());
        Assert.Equal(27, resumed.Root.GetProperty("publishedRecordCount").GetInt32());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM (SELECT part_sequence_number FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL GROUP BY part_sequence_number HAVING count(*) > 1) d;"));
        await h.DownloadReadyAsync(s.Clerk, session, job);
    }

    // ---- during an active download: the stream is aborted by the re-check; cutoffs recorded (bytes already sent are not recalled) ----

    private sealed record Streaming(C12ExportHarness H, Guid Record, Guid Share, Guid Job, string Session, long DocumentBytes, Guid? Team);

    private async Task<Streaming> StreamingAsync(string name, bool viaTeam = false)
    {
        var h = await HarnessAsync(fixture, name);
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        var bytes = StageBScenario.SyntheticBytes(12 * 1024 * 1024, name.Length);
        var attachment = await h.UploadAsync(record, "c12-stream.bin", bytes);
        Guid? team = viaTeam ? await h.CreateTeamAsync(s.Reader) : null;
        var share = await h.ShareAsync(record, s.Reader, ["given_name"], [C12ExportHarness.Document(attachment)], DateTimeOffset.UtcNow.AddHours(2), team);
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        var session = await h.SessionAsync(s.Reader);
        var job = await h.ReadyExportAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, documents: true, records: [record]));
        return new Streaming(h, record, share, job, session, bytes.Length, team);
    }

    /// <summary>
    /// Starts a throttled in-network download (about 420 KiB/s), performs <paramref name="action"/> once some bytes arrived and records the
    /// cutoff: bytes received when the action was accepted, bytes received in total, and the time from acceptance to the end of the stream.
    /// </summary>
    private static async Task<long> StreamAndActAsync(Streaming x, string caseName, Func<Task<DateTimeOffset>> action, string notes = "")
    {
        var h = x.H;
        var authorization = await h.AuthorizeDownloadAsync(h.Scenario.Reader, x.Session, x.Job);
        var download = h.StartInNetworkDownload(h.Scenario.Reader, x.Session, x.Job, authorization, secondsPer64KiB: 0.15);
        var ended = Task.Run(async () => (Total: await download.TotalAsync(), At: DateTimeOffset.UtcNow));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (download.Received() < 512 * 1024 && DateTimeOffset.UtcNow < deadline && !ended.IsCompleted)
        {
            await Task.Delay(500);
        }

        Assert.False(ended.IsCompleted, "the download ended before the action");
        var before = download.Received();
        var accepted = await action();
        var (total, at) = await ended;
        var artifactBytes = h.BusinessCount($"SELECT artifact_plaintext_bytes FROM export_jobs WHERE export_job_id = '{x.Job:D}';");
        // The server's own abort instant: its EXPORT_DOWNLOAD_FAILED audit event (the client keeps draining socket buffers after it).
        var failure = h.BusinessScalar($"SELECT to_char(event_occurred_on AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') || '|' || coalesce(event_metadata_json->>'reasonCode', '') FROM audit_events WHERE event_action = 'EXPORT_DOWNLOAD_FAILED' AND event_metadata_json::text LIKE '%{x.Job:D}%' ORDER BY event_occurred_on DESC LIMIT 1;");
        Assert.True(failure.Contains('|', StringComparison.Ordinal), "no EXPORT_DOWNLOAD_FAILED audit event for the aborted stream");
        var serverAbort = DateTimeOffset.Parse(failure.Split('|')[0], System.Globalization.CultureInfo.InvariantCulture) - accepted;
        C12ExportHarness.RecordCutoff(caseName, artifactBytes, before, total, at - accepted, total >= artifactBytes, notes, serverAbort, failure.Split('|')[1]);
        Assert.True(total < x.DocumentBytes, $"the stream was not aborted: {total} of {artifactBytes} bytes delivered");
        Assert.True(serverAbort < TimeSpan.FromSeconds(20), $"the server stopped the stream {serverAbort.TotalSeconds:F1} s after the action");
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'EXPORT_DOWNLOADED' AND event_metadata_json::text LIKE '%{x.Job:D}%';"));
        return total;
    }

    [Fact]
    public async Task AShareRevokedDuringADownloadAbortsTheStreamAndInvalidatesTheExport()
    {
        var x = await StreamingAsync("c12-rev-stream-share");
        await StreamAndActAsync(x, "share revoked during download", () => x.H.RevokeShareAsync(x.Record, x.Share));
        Assert.Equal("Invalidated", x.H.State(x.Job));
        await AssertNotDownloadableAsync(x.H, x.H.Scenario.Reader, x.Session, x.Job);
    }

    [Fact]
    public async Task RecordExporterRevokedDuringADownloadAbortsTheStream()
    {
        var x = await StreamingAsync("c12-rev-stream-exporter");
        await StreamAndActAsync(x, "record_exporter revoked during download", () => x.H.RevokeExporterAsync(x.H.Scenario.AccusedFormId, x.H.Scenario.Reader));
        await AssertNoFurtherDownloadAsync(x.H, x.H.Scenario.Reader, x.Session, x.Job);
    }

    [Fact]
    public async Task TeamRemovalDuringADownloadAbortsTheStream()
    {
        var x = await StreamingAsync("c12-rev-stream-team", viaTeam: true);
        await StreamAndActAsync(x, "team removal during download", () => x.H.RemoveTeamMemberAsync(x.Team!.Value, x.H.Scenario.Reader));
        await AssertNotDownloadableAsync(x.H, x.H.Scenario.Reader, x.Session, x.Job);
    }

    [Fact]
    public async Task LogoutDuringAnActiveDownloadAbortsTheStream()
    {
        var x = await StreamingAsync("c12-rev-stream-logout");
        await StreamAndActAsync(x, "session revoked (logout) during download", () => x.H.RevokeSessionAsync(x.H.Scenario.Reader, x.Session));
    }

    [Fact]
    public async Task CancellationFromAnotherTabDuringADownloadAbortsTheStream()
    {
        var x = await StreamingAsync("c12-rev-stream-cancel");
        await StreamAndActAsync(x, "cancelled from another tab during download", async () =>
        {
            var cancelled = await x.H.CancelAsync(x.H.Scenario.Reader, x.Session, x.Job);
            var accepted = DateTimeOffset.UtcNow;
            Assert.True(cancelled.IsSuccess, cancelled.Body);
            return accepted;
        });
        Assert.Equal("Cancelled", x.H.State(x.Job));
    }

    [Fact]
    public async Task NaturalShareExpiryDuringADownloadAbortsTheStreamAtTheExpiryInstant()
    {
        var x = await StreamingAsync("c12-rev-stream-expiry");
        await StreamAndActAsync(x, "natural share expiry during download (measured from the expiry instant)", async () =>
        {
            // The share ends naturally a few seconds from now (the convergence loop has not run): the re-check's Authority Check lowers
            // scopeExpiresOn and the stream stops at that instant (DR-8).
            var at = x.H.Fixture.Stack.AuthorityAdministratorSql($"UPDATE share_resource_metadata SET share_expires_on = now() + interval '4 seconds' WHERE record_share_id = '{x.Share:D}' RETURNING to_char(share_expires_on AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
            return DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture);
        }, "share_resource_metadata.share_expires_on moved to now()+4 s by the AuthorityDb administrator (as C10ShareLifecycleTests does)");
        await AssertNotDownloadableAsync(x.H, x.H.Scenario.Reader, x.Session, x.Job);
    }

    [Fact]
    public async Task AShortenedShareExpiryLowersTheExportScopeExpiryAndAfterItTheDownloadIsRefused()
    {
        var h = await HarnessAsync(fixture, "c12-rev-shortened");
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        var share = await h.ShareAsync(record, s.Reader, ["given_name"], expiresOn: DateTimeOffset.UtcNow.AddHours(3));
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        var session = await h.SessionAsync(s.Reader);
        var job = await h.ReadyExportAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        DateTimeOffset ScopeExpiry() => DateTimeOffset.Parse(h.Fixture.Stack.AuthorityObserverSql($"SELECT to_char(scope_expires_on AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim(), System.Globalization.CultureInfo.InvariantCulture);
        var before = ScopeExpiry();
        Assert.True(before > DateTimeOffset.UtcNow.AddHours(2.5));

        var details = await s.Fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/shares/{share:D}", s.Token(s.Clerk));
        Assert.True(details.IsSuccess, details.Body);
        var shortened = DateTimeOffset.UtcNow.AddMinutes(65);
        var updated = await s.Fixture.Api.SendAsync(HttpMethod.Patch, $"/api/v1/form-records/{record:D}/shares/{share:D}", s.Token(s.Clerk),
            new { recipientRole = "Reader", fieldKeys = new[] { "given_name" }, shareExpiresOn = shortened, useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"),
            "\"" + share.ToString("D") + ":" + details.Root.GetProperty("shareRevision").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"");
        Assert.True(updated.IsSuccess, updated.Body);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        await h.DownloadReadyAsync(s.Reader, session, job); // still inside the shortened window: admitted, and the admission Check lowered the scope
        var after = ScopeExpiry();
        Assert.True(after < before && after <= shortened.AddSeconds(1), $"scope expiry not lowered: {before:O} -> {after:O}");

        // The share now ends naturally: a download after the instant is refused (410), nothing released.
        h.Fixture.Stack.AuthorityAdministratorSql($"UPDATE share_resource_metadata SET share_expires_on = now() + interval '2 seconds' WHERE record_share_id = '{share:D}';");
        await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", s.Reader, session, new { useDevelopmentStepUp = true });
        if (authorization.IsSuccess)
        {
            var download = await h.DownloadAsync(s.Reader, session, job, authorization.Root.GetProperty("downloadAuthorizationId").GetGuid());
            Assert.Contains(download.Status, new[] { 409, 410 });
        }
        else
        {
            Assert.Contains(authorization.ErrorCode, new[] { "EXPORT_EXPIRED", "EXPORT_INVALIDATED" });
        }
    }
}
