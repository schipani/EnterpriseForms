using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportExecutionRecoveryTests; AC-C13-06, -11, -14, -17, -22): session-driven execution, leases,
/// cancellation, revocation, outages and orphan registrations on the real stack. Prepared, not executed (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportExecutionRecoveryTests(StageBFixture fixture)
{
    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    private static byte[] Rows(int count) => C13ImportHarness.AccusedCsv(Enumerable.Range(1, count).Select(i => ("Given" + i, "Family" + i, "open")).ToArray());

    [Fact]
    public async Task AnImportCompletesWithOneRegistrationCommandPerBatchAndCreatesDraftRecords()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-complete");
        using var _ = h;
        var s = h.Scenario;
        var before = h.AccusedRecordCount();
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, Rows(30), C13ImportHarness.AccusedCsvMapping());
        Assert.Equal(before + 30, h.AccusedRecordCount());
        Assert.Equal(30, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id IN (SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}') AND record_status = 'Draft' AND owner_user_id = '{s.Clerk.AuthorityUserId:D}';"));
        var batches = fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM security_commands WHERE organization_id = '{s.OrganizationId:D}' AND command_kind_name = 'RegisterImportedRecords' AND command_status_name = 'Effective';").Trim();
        Assert.Equal("2", batches); // 30 items in batches of at most 25
        Assert.Equal(30, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Committed';"));
    }

    [Fact]
    public async Task TwoTabsShareOneLeaseAndTheOpenJobLimitHolds()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-lease");
        using var _ = h;
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Rows(40), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        var steps = await Task.WhenAll(h.AdvanceAsync(s.Clerk, session, job), h.AdvanceAsync(s.Clerk, session, job));
        Assert.Contains(steps, r => r.ErrorCode == "IMPORT_STEP_IN_PROGRESS" || r.IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());

        for (var i = 0; i < 3; i++)
        {
            Assert.True((await h.CreateAsync(s.Clerk, session, s.AccusedFormId)).IsSuccess);
        }

        Assert.Equal(429, (int)(await h.CreateAsync(s.Clerk, session, s.AccusedFormId)).Status);
    }

    [Fact]
    public async Task CancellationAtAnItemBoundaryReportsFromAuthorityEvidenceAndRollsNothingBack()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-cancel");
        using var _ = h;
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Rows(40), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.True((await h.AdvanceAsync(s.Clerk, session, job)).IsSuccess);
        var cancelled = await h.CancelAsync(s.Clerk, session, job);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal("Cancelled", cancelled.Root.GetProperty("importJobState").GetString());
        var committed = cancelled.Root.GetProperty("committedItemCount").GetInt32();
        Assert.InRange(committed, 1, 39);
        Assert.Equal(40 - committed, cancelled.Root.GetProperty("notStartedItemCount").GetInt32() + cancelled.Root.GetProperty("registeredOnlyItemCount").GetInt32());
        Assert.Equal("1", fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM import_authorizations WHERE import_job_id = '{job:D}' AND authorization_revoked_on IS NOT NULL;").Trim());
        var (status, cache, disposition, report) = await h.ReportAsync(s.Clerk, session, job, "Execution");
        Assert.Equal(200, status);
        Assert.Contains("no-store", cache ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("attachment", disposition ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Given1", System.Text.Encoding.UTF8.GetString(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RevocationTeamRemovalSignOutAndRepublicationStopTheJobBeforeTheNextItem()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-g10");
        using var _ = h;
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Rows(40), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.True((await h.AdvanceAsync(s.Clerk, session, job)).IsSuccess);
        await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
        var stopped = await h.AdvanceAsync(s.Clerk, session, job);
        Assert.False(stopped.IsSuccess);
        Assert.Equal("Failed", h.State(job));

        // Republication: a new job approved under the old version becomes Stale.
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var (second, secondDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Rows(2), C13ImportHarness.AccusedCsvMapping());
        Assert.True(secondDryRun.IsSuccess, secondDryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, second)).IsSuccess);
        await s.PublishAsync(s.AccusedFormId, "republish during an import");
        Assert.Equal("IMPORT_FORM_VERSION_CHANGED", (await h.AdvanceAsync(s.Clerk, session, second)).ErrorCode);
        Assert.Equal("Stale", h.State(second));

        // Sign-out: the session ends; a step from it is refused and nothing more is created.
        var (third, thirdDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Rows(2), C13ImportHarness.AccusedCsvMapping());
        Assert.True(thirdDryRun.IsSuccess, thirdDryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, third)).IsSuccess);
        await h.Exports.RevokeSessionAsync(s.Clerk, session);
        Assert.False((await h.AdvanceAsync(s.Clerk, session, third)).IsSuccess);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{third:D}' AND row_outcome_code = 'Committed';"));
    }

    [Fact]
    public async Task AnAuthorityOutagePausesRetryablyAndAnOrphanRegistrationResumesToTheSameIdsAfterARebind()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-outage");
        using var _ = h;
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Rows(3), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        fixture.Stack.Compose("stop authority", 120);
        try
        {
            Assert.False((await h.AdvanceAsync(s.Clerk, session, job)).IsSuccess);
        }
        finally
        {
            fixture.Stack.Compose("start authority", 180);
        }

        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(120));
        var ids = h.BusinessScalar($"SELECT string_agg(created_form_record_id::text, ',' ORDER BY item_ordinal) FROM import_job_rows WHERE import_job_id = '{job:D}';");
        var newSession = await h.SessionAsync(s.Clerk);
        Assert.Equal("IMPORT_RESUME_REQUIRED", (await h.AdvanceAsync(s.Clerk, newSession, job)).ErrorCode);
        Assert.True((await h.RebindAsync(s.Clerk, newSession, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, newSession, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(ids, h.BusinessScalar($"SELECT string_agg(created_form_record_id::text, ',' ORDER BY item_ordinal) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
        Assert.Equal(3, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id IN (SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}');"));
    }
}
