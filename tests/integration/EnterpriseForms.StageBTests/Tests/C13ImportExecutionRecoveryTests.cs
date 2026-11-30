using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportExecutionRecoveryTests; §3.6, §4; AC-C13-06, -07, -11, -14, -17, -22): session-driven
/// execution with just-in-time batches of at most 25 items (one authorization revision each), per-record atomicity, cancellation with an
/// evidence-derived report, G10 stops (revocation, team removal, sign-out, republication) before the next item, an Authority outage as a
/// retryable pause and resumption after a rebind. Crashes of the API are in <see cref="C13ImportCrashRecoveryTests"/>; leases across two API
/// instances and pacing in <see cref="C13ImportConcurrencyAndPacingTests"/>. Release-testing only (C-131).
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

    /// <summary>
    /// Advances after a G10 event until the job refuses. A step the organization's pacing budget held back (success with
    /// <c>retryAfterMilliseconds</c>) did nothing and is retried after the hint; any other successful step after the event is a failure.
    /// </summary>
    private static async Task<HttpResult> AdvanceUntilRefusedAsync(C13ImportHarness h, string session, Guid job)
    {
        for (var i = 0; i < 20; i++)
        {
            var step = await h.AdvanceAsync(h.Scenario.Clerk, session, job);
            if (!step.IsSuccess)
            {
                return step;
            }

            var wait = C13ImportHarness.RetryAfter(step);
            Assert.True(wait > 0, "a step that was not held back by pacing succeeded after the G10 event: " + step.Body);
            await Task.Delay(TimeSpan.FromMilliseconds(wait), TestContext.Current.CancellationToken);
        }

        Assert.Fail("the job never refused a step after the G10 event");
        return null!;
    }

    [Fact]
    public async Task AnImportCompletesInBatchesOfAtMost25WithOneRevisionEachAndCreatesDraftRecordsAtomically()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-complete");
        using var _ = h;
        var s = h.Scenario;
        var before = h.AccusedRecordCount();
        var revisionBefore = long.Parse(h.Authority($"SELECT authorization_revision FROM organization_authorization_states WHERE organization_id = '{s.OrganizationId:D}';"), System.Globalization.CultureInfo.InvariantCulture);
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(30), C13ImportHarness.AccusedCsvMapping());
        Assert.Equal(before + 30, h.AccusedRecordCount());
        Assert.Equal(30, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id IN (SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}') AND record_status = 'Draft' AND owner_user_id = '{s.Clerk.AuthorityUserId:D}';"));

        // Registration batching (OD-C13-4 B) under pacing: at least two Effective RegisterImportedRecords commands, none larger than 25 items,
        // together exactly the 30 approved items; each advanced the authorization revision once.
        var commands = h.EffectiveRegistrationCommands();
        Assert.InRange(commands, 2, 30);
        Assert.InRange(h.LargestRegistrationBatch(), 1, 25);
        Assert.Equal("30", h.Authority($"SELECT coalesce(sum(jsonb_array_length(command_payload_json->'items')), 0) FROM security_commands WHERE organization_id = '{s.OrganizationId:D}' AND command_kind_name = 'RegisterImportedRecords' AND command_state_name = 'Effective';"));
        Assert.Equal(commands.ToString(System.Globalization.CultureInfo.InvariantCulture), h.Authority($"SELECT count(DISTINCT committed_authorization_revision) FROM security_commands WHERE organization_id = '{s.OrganizationId:D}' AND command_kind_name = 'RegisterImportedRecords' AND command_state_name = 'Effective' AND committed_authorization_revision > {revisionBefore};"));
        Assert.Equal(30, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Committed';"));

        // Per-record atomicity: every committed item has exactly one accepted content head at revision 1 and its business rows carry it.
        Assert.Equal(30, h.AuthorityCommitted(job));
        var ids = string.Join(",", h.DerivedRecordIds(job).Select(i => "'" + i.ToString("D") + "'"));
        Assert.Equal("30", h.Authority($"SELECT count(*) FROM record_content_heads WHERE form_record_id IN ({ids}) AND committed_content_revision = 1 AND content_head_quarantined = false;"));
        Assert.Equal(30, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'RECORD_CREATED' AND event_metadata_json->>'importJobId' = '{job:D}';"));
        Assert.Equal(0, h.ImportIncidents());
    }

    [Fact]
    public async Task CancellationAtAnItemBoundaryReportsFromAuthorityEvidenceAndRollsNothingBack()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-cancel");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(40), C13ImportHarness.AccusedCsvMapping());
        Assert.True((await h.AdvanceAsync(s.Clerk, session, job)).IsSuccess);
        var cancelled = await h.CancelAsync(s.Clerk, session, job);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal("Cancelled", cancelled.Root.GetProperty("importJobState").GetString());
        var committed = cancelled.Root.GetProperty("committedItemCount").GetInt32();
        Assert.InRange(committed, 1, 39);
        Assert.Equal(h.AuthorityCommitted(job), committed); // from the Authority's evidence
        Assert.Equal(h.AuthorityRegistered(job) - committed, cancelled.Root.GetProperty("registeredOnlyItemCount").GetInt32());
        Assert.Equal(40 - committed, cancelled.Root.GetProperty("notStartedItemCount").GetInt32() + cancelled.Root.GetProperty("registeredOnlyItemCount").GetInt32());
        Assert.Equal("1", h.Authority($"SELECT count(*) FROM import_authorizations WHERE import_job_id = '{job:D}' AND authorization_revoked_on IS NOT NULL;"));
        Assert.Equal(committed, h.AccusedRecordCount()); // nothing rolled back, nothing more created
        var (status, cache, disposition, report) = await h.ReportAsync(s.Clerk, session, job, "Execution");
        Assert.Equal(200, status);
        Assert.Contains("no-store", cache ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("attachment", disposition ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Given1", System.Text.Encoding.UTF8.GetString(report), StringComparison.Ordinal);
        var rows = C13ImportHarness.CsvRows(report);
        Assert.Equal(committed, rows.Count(r => r.Contains("Committed")));
        Assert.Equal(40, rows.Count - 1);

        // Advancing a cancelled job does nothing; the revocation is final.
        Assert.Equal("Cancelled", (await h.AdvanceAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(committed, h.AuthorityCommitted(job));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_CANCELLED';") >= 1);
    }

    [Fact]
    public async Task RevocationTeamRemovalSignOutAndRepublicationStopTheJobBeforeTheNextItem()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-g10");
        using var _ = h;
        var s = h.Scenario;

        // Revocation of import_records: the next step is refused by CheckImport and the job fails; no further registration.
        var revokedJob = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(40, "Revoke"), C13ImportHarness.AccusedCsvMapping());
        Assert.True((await h.AdvanceAsync(s.Clerk, session, revokedJob)).IsSuccess);
        var registeredAtRevocation = h.AuthorityRegistered(revokedJob);
        var committedAtRevocation = h.AuthorityCommitted(revokedJob);
        await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
        Assert.False((await AdvanceUntilRefusedAsync(h, session, revokedJob)).IsSuccess);
        Assert.Equal("Failed", h.State(revokedJob));
        Assert.Equal("IMPORT_PERMISSION_REQUIRED", h.LastError(revokedJob));
        Assert.Equal(registeredAtRevocation, h.AuthorityRegistered(revokedJob));
        Assert.Equal(committedAtRevocation, h.AuthorityCommitted(revokedJob));

        // Republication: a job approved under the old version becomes Stale at its next step.
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var staleJob = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Stale"), C13ImportHarness.AccusedCsvMapping());
        await h.RepublishAccusedAsync("republish during an import");
        Assert.Equal("IMPORT_FORM_VERSION_CHANGED", (await h.AdvanceAsync(s.Clerk, session, staleJob)).ErrorCode);
        Assert.Equal("Stale", h.State(staleJob));
        Assert.Equal(0, h.AuthorityRegistered(staleJob));

        // Team removal (team owner): the importer leaves the owning team mid-run; the next step fails, nothing more is registered.
        var team = await h.Exports.CreateTeamAsync(s.Clerk);
        var teamJob = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(40, "Team"), C13ImportHarness.AccusedCsvMapping(owner: "Team", team: team));
        Assert.True((await h.AdvanceAsync(s.Clerk, session, teamJob)).IsSuccess);
        var registeredAtRemoval = h.AuthorityRegistered(teamJob);
        await h.Exports.RemoveTeamMemberAsync(team, s.Clerk);
        Assert.False((await AdvanceUntilRefusedAsync(h, session, teamJob)).IsSuccess);
        Assert.Equal("Failed", h.State(teamJob));
        Assert.Equal("IMPORT_OWNER_NOT_AVAILABLE", h.LastError(teamJob));
        Assert.Equal(registeredAtRemoval, h.AuthorityRegistered(teamJob));

        // Sign-out: the session ends; a step from it is refused and nothing is created.
        var signedOut = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "SignOut"), C13ImportHarness.AccusedCsvMapping());
        await h.Exports.RevokeSessionAsync(s.Clerk, session);
        Assert.False((await h.AdvanceAsync(s.Clerk, session, signedOut)).IsSuccess);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{signedOut:D}' AND row_outcome_code = 'Committed';"));
        Assert.Equal(0, h.AuthorityRegistered(signedOut));
        Assert.NotEqual("Completed", h.State(signedOut));
        Assert.Equal(0, h.ImportIncidents()); // G10 stops are not integrity incidents
    }

    [Fact]
    public async Task AnAuthorityOutagePausesRetryablyAndTheJobResumesToTheSameIdsAfterARebind()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-outage");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(3), C13ImportHarness.AccusedCsvMapping());
        var ids = h.DerivedRecordIds(job);
        fixture.Stack.Compose("stop authority", 120);
        try
        {
            var paused = await h.AdvanceAsync(s.Clerk, session, job);
            Assert.False(paused.IsSuccess);
            Assert.Contains(paused.ErrorCode, new[] { "AUTHORITY_UNAVAILABLE", "AUTHORITY_NOT_READY" });
        }
        finally
        {
            fixture.Stack.Compose("start authority", 180);
        }

        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(120));
        Assert.Contains(h.State(job), new[] { "Paused", "Approved" }); // retryable, never failed
        Assert.Equal(0, h.AuthorityRegistered(job));
        var newSession = await h.SessionAsync(s.Clerk);
        Assert.Equal("IMPORT_RESUME_REQUIRED", (await h.AdvanceAsync(s.Clerk, newSession, job)).ErrorCode);
        Assert.True((await h.RebindAsync(s.Clerk, newSession, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, newSession, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(ids, h.DerivedRecordIds(job));
        Assert.Equal(3, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id IN (SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}');"));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_PAUSED';") >= 1);
        Assert.Equal(0, h.ImportIncidents());
    }

    [Fact]
    public async Task IndependentJobsDuplicateSourceKeysAndRepeatedSubmissionsStayAccurateAndDeterministic()
    {
        var (h, session) = await WorkspaceAsync("c13-exec-independent");
        using var _ = h;
        var s = h.Scenario;

        // The same source submitted twice without duplicate detection: two independent jobs, two sets of records with different
        // deterministic ids (the id derives from each job's own seed); retries of a step never change an id.
        var source = C13ImportHarness.Rows(3, "Twice");
        var first = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, source, C13ImportHarness.AccusedCsvMapping());
        var second = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, source, C13ImportHarness.AccusedCsvMapping());
        var firstIds = h.DerivedRecordIds(first);
        var secondIds = h.DerivedRecordIds(second);
        Assert.Empty(firstIds.Intersect(secondIds));
        var runs = await Task.WhenAll(h.RunAsync(s.Clerk, session, first), h.RunAsync(s.Clerk, session, second));
        Assert.All(runs, r => Assert.Equal("Completed", r.Root.GetProperty("importJobState").GetString()));
        Assert.Equal(firstIds, h.DerivedRecordIds(first));
        Assert.Equal(6, h.AccusedRecordCount());
        Assert.Equal(3, h.AuthorityCommitted(first));
        Assert.Equal(3, h.AuthorityCommitted(second));

        // A partially valid source: per-row data errors are the only partial outcome and the counts are exact.
        var partial = System.Text.Encoding.UTF8.GetBytes("given_name,family_name,date_of_birth,case_status,source_key\r\nAda,Lovelace,1990-01-01,open,P1\r\nAlan,Turing,not-a-date,open,P2\r\nGrace,Hopper,1990-01-03,no_such_option,P3\r\nEdsger,Dijkstra,1990-01-04,open,P4\r\n");
        var (partialJob, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, partial, C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal(2, dryRun.Root.GetProperty("validItemCount").GetInt32());
        Assert.Equal(2, dryRun.Root.GetProperty("errorItemCount").GetInt32());
        Assert.True((await h.ApproveAsync(s.Clerk, session, partialJob)).IsSuccess);
        var ran = await h.RunAsync(s.Clerk, session, partialJob);
        Assert.Equal(2, ran.Root.GetProperty("committedItemCount").GetInt32());
        Assert.Equal(2, h.AuthorityApproved(partialJob));
        Assert.Equal(2, h.AuthorityCommitted(partialJob));
        Assert.Equal(8, h.AccusedRecordCount());
        Assert.Equal(0, h.ImportIncidents()); // concurrent legitimate jobs never raise an integrity incident
    }
}
