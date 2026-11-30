using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §3.6 "Evidence-derived results", §3.12, §3.14; AC-C13-06, -11, -18): the late outcome reconciliation of
/// bf2abf66 on the real stack. A job that ends without readable Authority evidence takes its outcomes, counts and execution report from no
/// evidence; they are provisional (<c>outcome_evidence_read_on</c> NULL, <c>outcomesProvisional</c> true, the report's outcome source
/// <c>ProvisionalNoAuthorityEvidence</c>) until the Worker's sweeper reads the evidence and corrects them, only toward it, with one
/// <c>IMPORT_OUTCOMES_RECONCILED</c> event (ids and counts only).
/// <para>
/// The provisional ending is produced as it happens in the product: a one-row job (no duplicate detection) commits its record at the
/// Authority, and the API is killed while the step's row update to Committed is held (the C12-VF1 R1 pattern; the row stays Valid); after the
/// dead lease the Authority is stopped and the job is advanced until the consecutive-failure cap fails it, so the stop's evidence read fails
/// and the record is reported NotStarted. The Worker is stopped throughout, so no sweep runs before the test lets it. Row
/// <c>artifacts</c>: the sweeper corrects the outcomes while the artifacts exist and writes the evidence-derived report; two later sweeps
/// (each proven by the erasure of a sentinel job) change nothing. Row <c>erased-first</c>: the sweeper erases the job while the Authority is
/// still down (its reconciliation attempt fails and is counted), then corrects the outcomes without a report; no part is left and the
/// report endpoint answers <c>IMPORT_REPORT_NOT_READY</c>. Release-testing only (C-131).
/// </para>
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportLateOutcomeReconciliationTests(StageBFixture fixture)
{
    private static readonly TimeSpan DeadLease = TimeSpan.FromSeconds(240);

    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    /// <summary>The report's data rows (header excluded) as dictionaries keyed by column name.</summary>
    private static List<Dictionary<string, string>> ReportRows(byte[] report)
    {
        var rows = C13ImportHarness.CsvRows(report);
        var header = rows[0];
        return rows.Skip(1).Select(r => header.Select((name, i) => (name, value: i < r.Length ? r[i] : string.Empty)).ToDictionary(x => x.name, x => x.value, StringComparer.Ordinal)).ToList();
    }

    [Theory]
    [InlineData("artifacts")]
    [InlineData("erased-first")]
    public async Task AJobThatEndsWithoutAuthorityEvidenceHasItsOutcomesCorrectedByTheSweeperFromTheEvidence(string order)
    {
        var (h, session) = await WorkspaceAsync("c13-late-outcomes-" + order);
        using var _ = h;
        var s = h.Scenario;

        // Sentinels for "a later sweep ran": completed jobs made due for erasure one after the other.
        var sentinels = order == "artifacts"
            ? new[] { await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "SentinelA"), C13ImportHarness.AccusedCsvMapping()),
                      await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "SentinelB"), C13ImportHarness.AccusedCsvMapping()) }
            : Array.Empty<Guid>();
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Late"), C13ImportHarness.AccusedCsvMapping());
        var recordId = h.DerivedRecordIds(job).Single();
        var startWorker = h.StopWorker();
        var workerStopped = true;
        var authorityStopped = false;
        const string Hold = "c13_late_outcome_row_hold";
        try
        {
            // The record commits at the Authority; the API dies while the row update to Committed is held, so the row stays Valid.
            h.HoldInsert(Hold, "import_job_rows", $"NEW.import_job_id = '{job:D}' AND NEW.row_outcome_code = 'Committed' AND OLD.row_outcome_code IS DISTINCT FROM 'Committed'", "UPDATE");
            Task<HttpResult> step;
            try
            {
                step = h.AdvanceAsync(s.Clerk, session, job);
                await h.WaitHeldAsync(step, TimeSpan.FromSeconds(120), "the committed row update");
            }
            catch
            {
                h.DropHold(Hold, "import_job_rows");
                throw;
            }

            Assert.Equal(1, h.AuthorityCommitted(job));
            await h.KillApiAndReleaseAsync(Hold, "import_job_rows", step);
            h.RestartApi();
            Assert.StartsWith("Valid|", h.RowOutcome(job, 0), StringComparison.Ordinal);

            // After the dead lease the Authority is down: each step pauses retryably until the failure cap fails the job, and the stop's
            // evidence read fails too.
            fixture.Stack.Compose("stop authority", 120);
            authorityStopped = true;
            await h.WaitLeaseExpiredAsync(job, DeadLease);
            var until = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(4);
            while (h.State(job) != "Failed")
            {
                Assert.True(DateTimeOffset.UtcNow < until, "the failure cap never failed the job; last state " + h.State(job));
                var advanced = await h.AdvanceAsync(s.Clerk, session, job);
                Assert.False(advanced.IsSuccess && h.State(job) == "Completed", "the job cannot complete without the Authority: " + advanced.Body);
                await Task.Delay(TimeSpan.FromSeconds(advanced.ErrorCode == "IMPORT_STEP_IN_PROGRESS" ? 5 : 1), TestContext.Current.CancellationToken);
            }

            C13ImportHarness.Note($"failure-cap stop: last_error_code {h.LastError(job)}");
            Assert.Equal(string.Empty, h.OutcomeEvidenceReadOn(job));
            Assert.StartsWith("NotStarted|", h.RowOutcome(job, 0), StringComparison.Ordinal); // from no evidence
            Assert.Equal("0|0|1", h.JobCounts(job));
            Assert.Equal(1, h.AuthorityCommitted(job)); // the Authority still shows the commit

            // The Authority back (the Worker still stopped, so nothing reconciles yet): the job and its report say the outcomes are provisional.
            fixture.Stack.Compose("start authority", 180);
            authorityStopped = false;
            await s.WaitGateReadyAsync(TimeSpan.FromSeconds(120));
            var provisional = await h.GetAsync(s.Clerk, session, job);
            Assert.True(provisional.IsSuccess, provisional.Body);
            Assert.True(provisional.Root.GetProperty("outcomesProvisional").GetBoolean());
            var (reportStatus, _, _, provisionalReport) = await h.ReportAsync(s.Clerk, session, job, "Execution");
            Assert.Equal(200, reportStatus);
            var provisionalRow = Assert.Single(ReportRows(provisionalReport));
            Assert.Equal("NotStarted", provisionalRow["outcome"]);
            Assert.Equal("ProvisionalNoAuthorityEvidence", provisionalRow["outcome_source"]);
            Assert.Equal(string.Empty, h.OutcomeEvidenceReadOn(job));

            if (order == "erased-first")
            {
                // The Authority down again, the Worker back and the retention window passed (a DBA moves terminal_on back 8 days): the sweeper's
                // reconciliation attempt fails (counted) and the erasure goes ahead without waiting for it.
                fixture.Stack.Compose("stop authority", 120);
                authorityStopped = true;
                h.HostileSql($"UPDATE import_jobs SET terminal_on = terminal_on - interval '8 days' WHERE import_job_id = '{job:D}';", "import_jobs");
                startWorker();
                workerStopped = false;
                await C13ImportHarness.WaitSweeperAsync(() => h.ArtifactsErasedOn(job).Length > 0, TimeSpan.FromMinutes(5), "erase the provisional job while the Authority is down");
                Assert.Equal(string.Empty, h.OutcomeEvidenceReadOn(job));
                Assert.True(h.LedgerAttempts(job).Count >= 1, "the failed reconciliation is counted");
                Assert.Equal(0, h.UnpurgedParts(job));
                fixture.Stack.Compose("start authority", 180);
                authorityStopped = false;
                await s.WaitGateReadyAsync(TimeSpan.FromSeconds(120));
            }
            else
            {
                startWorker();
                workerStopped = false;
            }
        }
        finally
        {
            h.DropTrigger(Hold, "import_job_rows");
            if (authorityStopped)
            {
                fixture.Stack.Compose("start authority", 180);
            }

            if (workerStopped)
            {
                startWorker();
            }
        }

        // The sweeper reads the evidence and corrects the outcomes, only toward it, once.
        await C13ImportHarness.WaitSweeperAsync(() => h.OutcomeEvidenceReadOn(job).Length > 0, TimeSpan.FromMinutes(5), "derive the provisional outcomes from the Authority's evidence");
        Assert.Equal("Failed", h.State(job)); // the terminal state is unchanged
        Assert.StartsWith("Committed|", h.RowOutcome(job, 0), StringComparison.Ordinal);
        Assert.Equal("1|0|0", h.JobCounts(job));
        Assert.Equal(h.RowCounts(job), h.JobCounts(job));
        Assert.Equal("1", h.BusinessScalar($"SELECT committed_item_count FROM import_jobs WHERE import_job_id = '{job:D}';"));
        var corrected = await h.GetAsync(s.Clerk, session, job);
        Assert.True(corrected.IsSuccess, corrected.Body);
        Assert.False(corrected.Root.GetProperty("outcomesProvisional").GetBoolean());
        Assert.Equal(1, corrected.Root.GetProperty("committedItemCount").GetInt32());

        // Exactly one IMPORT_OUTCOMES_RECONCILED event, with ids and counts only (no source value, no field key or value).
        Assert.Equal(1, h.JobAuditEvents(job, "IMPORT_OUTCOMES_RECONCILED"));
        var metadata = h.BusinessScalar($"SELECT event_metadata_json::text FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_OUTCOMES_RECONCILED' AND event_metadata_json->>'importJobId' = '{job:D}';");
        Assert.DoesNotContain("Late1", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain("Family1", metadata, StringComparison.Ordinal);
        var keys = h.BusinessScalar($"SELECT string_agg(k, ',' ORDER BY k) FROM audit_events, jsonb_object_keys(event_metadata_json::jsonb) k WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_OUTCOMES_RECONCILED' AND event_metadata_json->>'importJobId' = '{job:D}';").Split(',');
        C13ImportHarness.Note("IMPORT_OUTCOMES_RECONCILED metadata keys: " + string.Join(",", keys));
        Assert.All(new[] { "committedItemCount", "correctedRowCount", "importJobId", "notStartedItemCount", "registeredOnlyItemCount", "reportRegenerated" }, k => Assert.Contains(k, keys));
        Assert.DoesNotContain(keys, k => k.Contains("value", StringComparison.OrdinalIgnoreCase) || k.Contains("field", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("1|1|0|0|" + (order == "artifacts" ? "true" : "false"), h.BusinessScalar(
            $"SELECT concat_ws('|', event_metadata_json->>'correctedRowCount', event_metadata_json->>'committedItemCount', event_metadata_json->>'registeredOnlyItemCount', event_metadata_json->>'notStartedItemCount', event_metadata_json->>'reportRegenerated') FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_OUTCOMES_RECONCILED' AND event_metadata_json->>'importJobId' = '{job:D}';"));
        Assert.Equal(1, h.AuthorityCommitted(job));
        Assert.Equal(1, h.AccusedRecordCount() - sentinels.Length); // nothing created by the reconciliation

        if (order == "artifacts")
        {
            // The newest execution report is the evidence-derived one, naming the committed record.
            var (status, _, _, report) = await h.ReportAsync(s.Clerk, session, job, "Execution");
            Assert.Equal(200, status);
            var row = Assert.Single(ReportRows(report));
            Assert.Equal("Committed", row["outcome"]);
            Assert.Equal("AuthorityEvidence", row["outcome_source"]);
            Assert.Equal(recordId.ToString("D"), row["form_record_id"]);

            // Two later sweeps, each proven by a sentinel's erasure, change nothing: same revision, still one event.
            var revision = h.Revision(job);
            foreach (var sentinel in sentinels)
            {
                h.HostileSql($"UPDATE import_jobs SET terminal_on = terminal_on - interval '8 days' WHERE import_job_id = '{sentinel:D}';", "import_jobs");
                await C13ImportHarness.WaitSweeperAsync(() => h.ArtifactsErasedOn(sentinel).Length > 0, TimeSpan.FromMinutes(4), "erase a sentinel (a later sweep)");
            }

            Assert.Equal(revision, h.Revision(job));
            Assert.Equal(1, h.JobAuditEvents(job, "IMPORT_OUTCOMES_RECONCILED"));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_parts WHERE import_job_id = '{job:D}' AND part_content_kind_name = 'Report' AND report_kind_name = 'Execution' AND part_purged_on IS NULL AND part_committed_on IS NULL;")); // no half-written report left
        }
        else
        {
            // Erased before the correction: the corrected rows and counts are readable, no part is left and no report is served.
            Assert.Equal(0, h.UnpurgedParts(job));
            var (_, _, _, notReady) = await h.ReportAsync(s.Clerk, session, job, "Execution");
            Assert.Contains("IMPORT_REPORT_NOT_READY", System.Text.Encoding.UTF8.GetString(notReady), StringComparison.Ordinal);
        }

        Assert.Equal(0, h.ImportIncidents()); // an outage and a crash are not integrity incidents
    }
}
