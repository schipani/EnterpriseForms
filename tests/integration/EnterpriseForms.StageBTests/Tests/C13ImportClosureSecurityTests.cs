using System.Security.Cryptography;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 final closure (C-221; WP-0 §18) on the real stack:
/// <list type="bullet">
/// <item>Residual review (b): a hostile BusinessDb rewrite of <c>import_jobs.tenant_id</c> (and then of the requester) leaves the real
/// Authority authorization live until its own expiry, but it authorizes nothing more: no further registration or commit, no other principal
/// or organization, no reopened item set, the job reported to the real organization; and (delta review m2) its rows keep holding their
/// source keys, so another import of the same key in the real organization yields.</item>
/// <item>AC-C13-12: the Authority's own approval expiry (its clock moved past the 24 h by the Authority administrator, a test-only time
/// shift) stops the job, refuses registration and rebind, and changes nothing.</item>
/// <item>AC-C13-18/-22: a crash right after a registration batch (before the attempt counter is reset) leaves registered records without
/// content that the business shows in record lists and search (<c>RecordsWithoutContent</c>); the resumed step retries the batch under the
/// next attempt number (<c>IMPORT_RETRIED</c>), idempotently, to the same ids.</item>
/// <item>AC-C13-13: <c>CheckImportPermission</c>'s 50-form bound.</item>
/// </list>
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportClosureSecurityTests(StageBFixture fixture)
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

    private static object Item(C13ImportHarness h, string authorization, int ordinal, Guid? recordId = null)
    {
        var row = h.Authority($"SELECT item_path || '|' || derived_form_record_id || '|' || form_definition_id || '|' || form_version_id || '|' || encode(item_candidate_digest, 'hex') FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND item_ordinal = {ordinal};").Split('|');
        return new { item_path = row[0], form_record_id = recordId ?? Guid.Parse(row[1]), form_definition_id = Guid.Parse(row[2]), form_version_id = Guid.Parse(row[3]), item_candidate_digest_hex = row[4], parent_form_record_id = (Guid?)null, form_relationship_definition_id = (Guid?)null, owner_team_id = (Guid?)null };
    }

    /// <summary>A direct RegisterImportedRecords command on the real Authority as <paramref name="user"/>; the final command status and reason.</summary>
    private async Task<(string? Status, string? Code)> RawRegisterAsync(StageBScenario s, Guid organization, TestUser user, string authorization, object[] items, string sessionDigest)
    {
        var gate = await fixture.Authority.GateAsync(organization);
        var submitted = await fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/security-commands", TestIdentity.WorkloadToken(), new
        {
            organization_id = organization,
            command_kind = "RegisterImportedRecords",
            resource = new { resource_kind = "Organization", resource_id = organization },
            expected_authorization_revision = gate.GetProperty("authorization_revision").GetInt64(),
            command_payload = new { import_authorization_id = Guid.Parse(authorization), attempt_number = 1, session_digest_base64 = sessionDigest, items },
            change_reason = "harness: direct import registration",
        }, StageBScenario.TokenFor(user, organization), "c13-closure-" + Guid.NewGuid().ToString("N"));
        if (!submitted.IsSuccess)
        {
            return (null, submitted.ErrorCode);
        }

        var id = submitted.Root.GetProperty("command_id").GetGuid();
        var status = submitted.Root.GetProperty("command_status").GetString();
        var until = DateTimeOffset.UtcNow.AddSeconds(40);
        while (status is not ("Effective" or "Rejected" or "FailedReconciliation") && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(500, TestContext.Current.CancellationToken);
            var polled = await fixture.Authority.SendAsync(HttpMethod.Get, $"/internal/v1/security-commands/{id:D}", TestIdentity.WorkloadToken(), null, StageBScenario.TokenFor(user, organization));
            status = polled.IsSuccess ? polled.Root.GetProperty("command_status").GetString() : status;
        }

        var h = new C13ImportHarness(s);
        return (status, h.Authority($"SELECT coalesce(rejection_reason_code, '') FROM security_commands WHERE security_command_id = '{id:D}';"));
    }

    private Task<HttpResult> RawCheckAsync(Guid organization, TestUser user, string authorization, string sessionDigest) =>
        fixture.Authority.SendAsync(HttpMethod.Post, $"/internal/v1/import-authorizations/{authorization}/check", TestIdentity.WorkloadToken(),
            new { organization_id = organization, session_digest_base64 = sessionDigest, item_paths = Array.Empty<string>() }, StageBScenario.TokenFor(user, organization));

    // ------------------------------------------------------------------ residual (b) and delta review m2: a rewritten organization

    [Fact]
    public async Task ARewrittenJobOrganizationLeavesALiveAuthorizationThatAuthorizesNothingMoreAndKeepsItsKeysHeld()
    {
        var (h, session) = await WorkspaceAsync("c13-closure-tenant-a");
        using var _ = h;
        var s = h.Scenario;
        var other = new StageBScenario(fixture, "c13-closure-tenant-b");
        await other.BootstrapAsync();
        await other.BuildAccusedWorkspaceAsync();
        using var otherHarness = new C13ImportHarness(other);
        var otherSession = await otherHarness.SessionAsync(other.Clerk);

        var (job, committed) = await h.PartlyCommittedKeyedAsync(s.Clerk, session, "Tenant");
        var authorization = h.AuthorizationId(job);
        var registered = h.AuthorityRegistered(job);
        var approvedItems = h.AuthorityCount($"SELECT count(*) FROM import_authorization_items WHERE import_authorization_id = '{authorization}';");
        var records = h.AccusedRecordCount();
        Assert.Equal(committed.Count, records);

        // The attacker (a BusinessDb administrator, triggers off) moves the job to another organization.
        h.HostileSql($"UPDATE import_jobs SET tenant_id = '{other.OrganizationId:D}' WHERE import_job_id = '{job:D}';", "import_jobs");

        // (1) The importer, another member of the real organization and a member of the chosen organization: one 404 each; nothing changes.
        Assert.Equal(404, (int)(await h.AdvanceAsync(s.Clerk, session, job)).Status);
        Assert.Equal(404, (int)(await h.GetAsync(s.Clerk, session, job)).Status);
        Assert.Equal(404, (int)(await h.CancelAsync(s.Clerk, session, job)).Status);
        Assert.Equal(404, (int)(await h.AdvanceAsync(s.Reader, await h.SessionAsync(s.Reader), job)).Status);
        Assert.Equal(404, (int)(await otherHarness.AdvanceAsync(other.Clerk, otherSession, job)).Status);

        // (2) The Authority authorization is still live (the residual) but bound to the real organization, the importer and the importer's
        // session: the importer's own check passes; another member, another organization's member and another session are refused.
        Assert.True((await RawCheckAsync(s.OrganizationId, s.Clerk, authorization, session)).IsSuccess);
        Assert.False((await RawCheckAsync(s.OrganizationId, s.Reader, authorization, await h.SessionAsync(s.Reader))).IsSuccess);
        Assert.False((await RawCheckAsync(other.OrganizationId, other.Clerk, authorization, otherSession)).IsSuccess);
        Assert.Equal("IMPORT_RESUME_REQUIRED", (await RawCheckAsync(s.OrganizationId, s.Clerk, authorization, await h.SessionAsync(s.Clerk))).ErrorCode);

        // (3) No additional record creation: an item outside the approved set, an expanded record id, the right item from another principal or
        // another organization are not registered; a replay of an already registered item registers nothing new.
        var outsider = new { item_path = "r9999", form_record_id = Guid.CreateVersion7(), form_definition_id = s.AccusedFormId, form_version_id = Guid.Parse(h.Authority($"SELECT form_version_id FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND item_ordinal = 0;")), item_candidate_digest_hex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), parent_form_record_id = (Guid?)null, form_relationship_definition_id = (Guid?)null, owner_team_id = (Guid?)null };
        foreach (var (label, organization, user, items, digest) in new[]
        {
            ("outside the approved set", s.OrganizationId, s.Clerk, new[] { (object)outsider }, session),
            ("an expanded record id", s.OrganizationId, s.Clerk, new[] { Item(h, authorization, 39, Guid.CreateVersion7()) }, session),
            ("another member", s.OrganizationId, s.Reader, new[] { Item(h, authorization, 39) }, await h.SessionAsync(s.Reader)),
            ("another organization", other.OrganizationId, other.Clerk, new[] { Item(h, authorization, 39) }, otherSession),
        })
        {
            var forged = await RawRegisterAsync(s, organization, user, authorization, items, digest);
            C13ImportHarness.Note($"tenant rewrite, direct registration ({label}): {forged.Status ?? "refused at submission"} {forged.Code}");
            Assert.NotEqual("Effective", forged.Status);
        }

        var replay = await RawRegisterAsync(s, s.OrganizationId, s.Clerk, authorization, [Item(h, authorization, 0)], session);
        Assert.Equal("Effective", replay.Status); // idempotent: the item was registered by the import before the rewrite
        Assert.Equal(registered, h.AuthorityRegistered(job));
        Assert.Equal(approvedItems, h.AuthorityCount($"SELECT count(*) FROM import_authorization_items WHERE import_authorization_id = '{authorization}';")); // no reopened set
        Assert.Equal(1, h.AuthorityCount($"SELECT count(*) FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        Assert.Equal(0, otherHarness.AuthorityCount($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{other.OrganizationId:D}';"));
        Assert.Equal(records, h.AccusedRecordCount());
        Assert.Equal(0, otherHarness.AccusedRecordCount());

        // (4) Delta review m2: the rewritten job's rows still hold their source keys in the real organization. Another import of an approved
        // key the rewritten job has not committed yields (IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT); nothing is created twice.
        var lastKey = "K40";
        Assert.DoesNotContain(h.AuthorityCommittedIds(job), id => id == h.DerivedRecordIds(job)[39]); // the 40th item is not committed
        var csv = System.Text.Encoding.UTF8.GetString(C13ImportHarness.AccusedCsv(("Yield", "Holder", "open"))).Replace(",K1\r\n", "," + lastKey + "\r\n", StringComparison.Ordinal);
        Assert.Contains(lastKey, csv, StringComparison.Ordinal);
        var (second, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, System.Text.Encoding.UTF8.GetBytes(csv), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        var approved = await h.ApproveAsync(s.Clerk, session, second);
        C13ImportHarness.Note($"second import approval: {(int)approved.Status} {approved.ErrorCode}");
        if (approved.IsSuccess)
        {
            await h.RunAsync(s.Clerk, session, second);
        }

        Assert.Equal(0, h.AuthorityCommitted(second));
        Assert.Equal(records, h.AccusedRecordCount());
        var yielded = h.RowOutcome(second, 0);
        C13ImportHarness.Note($"second import row: {yielded}");
        Assert.Contains("IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT", yielded, StringComparison.Ordinal);

        // (5) Another principal in the chosen organization made the requester: the Authority binds the approval to the real importer and
        // organization; the job stops, nothing is registered or created anywhere.
        h.HostileSql($"UPDATE import_jobs SET requested_by_user_id = '{other.Clerk.AuthorityUserId:D}' WHERE import_job_id = '{job:D}';", "import_jobs");
        var hijack = await otherHarness.AdvanceAsync(other.Clerk, otherSession, job);
        Assert.False(hijack.IsSuccess, hijack.Body);
        Assert.Equal(registered, h.AuthorityRegistered(job));
        Assert.Equal(records, h.AccusedRecordCount());
        Assert.Equal(0, otherHarness.AccusedRecordCount());

        // (6) Reported: the sweeper's workload revocation by job in the chosen organization finds no authorization there (an integrity
        // failure): the incident reaches the real organization (the rows' tenant), the reconciliation stops with an
        // IMPORT_RECONCILIATION_UNRESOLVED event. The real authorization stays unrevoked, bounded by the Authority's own expiry.
        await C13ImportHarness.WaitSweeperAsync(() => h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND detection_source_name = 'ImportSweeper';") >= 1,
            TimeSpan.FromMinutes(5), "report the rewritten job to the real organization");
        await C13ImportHarness.WaitSweeperAsync(() => h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{job:D}' AND evidence_reconciliation_stopped_on IS NOT NULL;") == 1,
            TimeSpan.FromMinutes(5), "stop the rewritten job's reconciliation");
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'IMPORT_RECONCILIATION_UNRESOLVED' AND target_entity_id = '{job:D}';") >= 1);
        Assert.Equal(string.Empty, h.Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        Assert.Equal("t", h.Authority($"SELECT (authorization_expires_on <= approved_on + interval '48 hours')::text FROM import_authorizations WHERE import_job_id = '{job:D}';")[..1]);
        Assert.Equal(registered, h.AuthorityRegistered(job));
        Assert.Equal(records, h.AccusedRecordCount());
    }

    // ------------------------------------------------------------------ AC-C13-12: the Authority's own expiry

    [Fact]
    public async Task TheAuthoritysOwnApprovalExpiryStopsTheJobAndRefusesRegistrationAndRebind()
    {
        var (h, session) = await WorkspaceAsync("c13-closure-authority-expiry");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(40, "Expiry"), C13ImportHarness.AccusedCsvMapping());
        await h.RunUntilAsync(s.Clerk, session, job, () => h.AuthorityCommitted(job) > 0);
        Assert.DoesNotContain(h.State(job), C13ImportHarness.TerminalStates);
        var authorization = h.AuthorizationId(job);
        var (registered, committed) = (h.AuthorityRegistered(job), h.AuthorityCommitted(job));

        // Test-only time shift of the Authority's clock for this authorization (25 h earlier; the binding's own checks still hold), as the
        // Authority administrator: equivalent to waiting past the 24 h approval lifetime. Nothing in BusinessDb changes.
        fixture.Stack.AuthorityAdministratorSql(
            $"BEGIN; SET LOCAL session_replication_role = replica; UPDATE import_authorizations SET approved_on = approved_on - interval '25 hours', session_bound_on = session_bound_on - interval '25 hours', " +
            $"original_expires_on = original_expires_on - interval '25 hours', authorization_expires_on = authorization_expires_on - interval '25 hours' WHERE import_authorization_id = '{authorization}'; COMMIT;");
        Assert.Equal("t", h.Authority($"SELECT (authorization_expires_on < now())::text FROM import_authorizations WHERE import_authorization_id = '{authorization}';")[..1]);

        var check = await RawCheckAsync(s.OrganizationId, s.Clerk, authorization, session);
        Assert.Equal("IMPORT_EXPIRED", check.ErrorCode);
        var unregistered = h.AuthorityCount($"SELECT min(item_ordinal) FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND registered_by_security_command_id IS NULL;");
        var raw = await RawRegisterAsync(s, s.OrganizationId, s.Clerk, authorization, [Item(h, authorization, unregistered)], session);
        Assert.NotEqual("Effective", raw.Status);

        var stopped = await h.AdvanceAsync(s.Clerk, session, job);
        Assert.False(stopped.IsSuccess, stopped.Body);
        Assert.Equal("Failed", h.State(job));
        C13ImportHarness.Note($"after the Authority's expiry: {(int)stopped.Status} {stopped.ErrorCode}, last error {h.LastError(job)}");
        var rebind = await h.RebindAsync(s.Clerk, await h.SessionAsync(s.Clerk), job);
        Assert.False(rebind.IsSuccess, rebind.Body);
        Assert.Equal((registered, committed), (h.AuthorityRegistered(job), h.AuthorityCommitted(job)));
        Assert.Equal(committed, h.AccusedRecordCount());
        Assert.Equal(0, h.ImportIncidents()); // an expiry is not an integrity incident
    }

    // ------------------------------------------------------------------ AC-C13-18 and -22: a crash after a registration batch

    [Fact]
    public async Task ACrashAfterARegistrationBatchLeavesOrphansVisibleInRecordListsAndSearchAndTheResumeCompletesToTheSameIds()
    {
        var (h, session) = await WorkspaceAsync("c13-closure-retry");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(10, "Retry"), C13ImportHarness.AccusedCsvMapping());
        var ids = h.DerivedRecordIds(job);
        var authorization = h.AuthorizationId(job);

        // The batch is Effective at the Authority; the business update that resets the attempt counter is held, and the API dies with it.
        const string Hold = "c13_hold_attempt_reset";
        h.HoldInsert(Hold, "import_jobs", $"NEW.import_job_id = '{job:D}' AND OLD.registration_attempt_number >= 1 AND NEW.registration_attempt_number = 0", "UPDATE");
        Task<HttpResult> step;
        try
        {
            step = h.AdvanceAsync(s.Clerk, session, job);
            await h.WaitHeldAsync(step, TimeSpan.FromSeconds(120), "the attempt counter reset after the registration batch");
        }
        catch
        {
            h.DropHold(Hold, "import_jobs");
            throw;
        }

        Assert.Equal(10, h.AuthorityRegistered(job));
        Assert.Equal(0, h.AuthorityCommitted(job));
        await h.KillApiAndReleaseAsync(Hold, "import_jobs", step);
        h.RestartApi();
        Assert.Equal("1", h.BusinessScalar($"SELECT registration_attempt_number FROM import_jobs WHERE import_job_id = '{job:D}';"));

        // §3.6 visibility on the business side: the registered records without content are counted in the importer's record list (listed as
        // unavailable) and reported by the search scope as RecordsWithoutContent; there is no business record row yet.
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id IN ({string.Join(",", ids.Select(i => "'" + i.ToString("D") + "'"))});"));
        HttpResult list = null!;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            list = await fixture.Api.GetAsync($"/api/v1/form-records?formDefinitionId={s.AccusedFormId:D}&pageSize=50", s.Token(s.Clerk));
            if (list.IsSuccess)
            {
                break;
            }

            await Task.Delay(2000, TestContext.Current.CancellationToken);
        }

        Assert.True(list.IsSuccess, list.Body);
        C13ImportHarness.Note("record list after the crash: " + list.Body);
        var unavailable = list.Root.TryGetProperty("unavailableRecordIds", out var listed) && listed.ValueKind == System.Text.Json.JsonValueKind.Array
            ? listed.EnumerateArray().Select(e => e.GetGuid()).ToList() : [];
        Assert.Equal(10, list.Root.GetProperty("unavailableRecordCount").GetInt32());
        Assert.Equal(ids.Order(), unavailable.Order());
        HttpResult scope = null!;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            scope = await fixture.Api.PostAsync("/api/v1/testing/search-scope-verification", s.Token(s.Clerk), new { formDefinitionId = s.AccusedFormId });
            if (scope.IsSuccess)
            {
                break;
            }

            await Task.Delay(2000, TestContext.Current.CancellationToken);
        }

        Assert.True(scope.IsSuccess, scope.Body);
        Assert.Equal(10, scope.Root.GetProperty("recordsWithoutContent").GetInt32());

        // The resumed step (after the dead lease) does not register again (the batch is in the Authority's evidence) and completes the job to
        // the same ids without a duplicate.
        var ran = await h.RunPastDeadLeaseAsync(s.Clerk, session, job, TimeSpan.FromMinutes(5));
        Assert.Equal("Completed", ran.Root.GetProperty("importJobState").GetString());
        Assert.Equal(ids, h.DerivedRecordIds(job));
        Assert.Equal(10, h.AuthorityCommitted(job));
        Assert.Equal(10, h.AccusedRecordCount());
        Assert.Equal("1", h.Authority($"SELECT count(DISTINCT registered_by_security_command_id) FROM import_authorization_items WHERE import_authorization_id = '{authorization}';"));
        Assert.Equal(0, h.ImportIncidents());
    }

    // ------------------------------------------------------------------ AC-C13-18: a retried registration batch is audited

    [Fact]
    public async Task ARegistrationBatchThatNeverReachedTheAuthorityIsRetriedUnderTheNextAttemptAndAudited()
    {
        var (h, session) = await WorkspaceAsync("c13-closure-retried");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(5, "Retried"), C13ImportHarness.AccusedCsvMapping());
        var ids = h.DerivedRecordIds(job);
        const string Gate = "c13_closure_attempt_gate";
        const string GateHolder = "c13-closure-attempt-gate-holder";
        const int GateKey = 21;
        Task? holder = null;
        var stopped = false;
        try
        {
            // The step's registration attempt (number 1) is recorded, then parked by a gate before the batch is sent; the Authority goes down;
            // the gate opens: the batch never reaches the Authority and the step pauses with the attempt number recorded.
            holder = h.HoldAdvisoryLockAsync(C13ImportHarness.TestGateLockClass, GateKey, GateHolder);
            await C13ImportHarness.WaitUntilAsync(() => h.AdvisoryHeld(C13ImportHarness.TestGateLockClass, GateKey), TimeSpan.FromSeconds(60), "the gate holder's lock");
            h.GateUpdate(Gate, "import_jobs", $"NEW.import_job_id = '{job:D}' AND OLD.registration_attempt_number = 0 AND NEW.registration_attempt_number = 1", GateKey);
            var step = h.AdvanceAsync(s.Clerk, session, job);
            await C13ImportHarness.WaitUntilAsync(() => step.IsCompleted || h.AdvisoryWaiters(C13ImportHarness.TestGateLockClass, GateKey) > 0, TimeSpan.FromSeconds(120), "the step parked at its attempt number");
            Assert.False(step.IsCompleted, "the step ended before the gate");
            h.StopAuthority();
            stopped = true;
            h.ReleaseSleeper(GateHolder);
            var paused = await step;
            Assert.False(paused.IsSuccess, paused.Body);
            C13ImportHarness.Note($"registration during the outage: {(int)paused.Status} {paused.ErrorCode}");
        }
        finally
        {
            h.ReleaseSleeper(GateHolder);
            h.DropTrigger(Gate, "import_jobs");
            if (stopped)
            {
                await h.StartAuthorityAsync();
            }
        }

        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(120));
        Assert.Equal("1", h.BusinessScalar($"SELECT registration_attempt_number FROM import_jobs WHERE import_job_id = '{job:D}';"));
        Assert.Equal(0, h.AuthorityRegistered(job));
        Assert.Equal(0, h.JobAuditEvents(job, "IMPORT_RETRIED"));

        // The next step retries the batch under attempt 2 (a new idempotency key): IMPORT_RETRIED is recorded; the job completes once, to the
        // same ids, with one Effective registration of the batch.
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("Completed", ran.Root.GetProperty("importJobState").GetString());
        Assert.True(h.JobAuditEvents(job, "IMPORT_RETRIED") >= 1);
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_RETRIED' AND event_metadata_json->>'importJobId' = '{job:D}' AND (event_metadata_json->>'attemptNumber')::int = 2;"));
        Assert.Equal(ids, h.DerivedRecordIds(job));
        Assert.Equal(5, h.AuthorityCommitted(job));
        Assert.Equal(5, h.AccusedRecordCount());
        Assert.Equal(1, h.EffectiveRegistrationCommands());
        Assert.Equal(0, h.ImportIncidents());
    }

    // ------------------------------------------------------------------ I-12: ignored ownership columns are reported, not discarded

    [Fact]
    public async Task AnIgnoredOwnershipColumnIsReportedInTheDryRunAndExecutionReportsAndConfersNothing()
    {
        var (h, session) = await WorkspaceAsync("c13-closure-ignored-owner");
        using var _ = h;
        var s = h.Scenario;
        var reader = s.Reader.AuthorityUserId.ToString("D");
        var csv = System.Text.Encoding.UTF8.GetBytes("given_name,family_name,owner_user_id\r\nAda,Lovelace," + reader + "\r\nAlan,Turing," + reader + "\r\n");
        var mapping = new
        {
            columns = new[] { new { columnIndex = 0, target = "Field", fieldKey = (string?)"given_name" }, new { columnIndex = 1, target = "Field", fieldKey = (string?)"family_name" }, new { columnIndex = 2, target = "DoNotImport", fieldKey = (string?)null } },
            excludedSourceKeys = (string[]?)null, excludeFieldsNotInTargetVersion = false, presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
            ownerSubjectKind = "User", ownerTeamId = (Guid?)null, duplicateDetection = false,
        };
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, csv, mapping);
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        var rows = dryRun.Root.GetProperty("rowIssues").EnumerateArray().ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Contains("IMPORT_OWNER_CLAIM_IGNORED", r.GetProperty("codes").EnumerateArray().Select(c => c.GetString()));
            Assert.Contains(2, r.GetProperty("columnIndexes").EnumerateArray().Select(c => c.GetInt32()));
        });
        var (dryStatus, _, _, dryReport) = await h.ReportAsync(s.Clerk, session, job, "DryRun");
        Assert.Equal(200, dryStatus);
        Assert.Equal(2, C13ImportHarness.CsvRows(dryReport).Count(r => r.Any(c => c.Contains("IMPORT_OWNER_CLAIM_IGNORED", StringComparison.Ordinal))));
        Assert.DoesNotContain(s.Reader.AuthorityUserId.ToString("D"), System.Text.Encoding.UTF8.GetString(dryReport), StringComparison.OrdinalIgnoreCase);

        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        var (status, _, _, report) = await h.ReportAsync(s.Clerk, session, job, "Execution");
        Assert.Equal(200, status);
        Assert.Equal(2, C13ImportHarness.CsvRows(report).Count(r => r.Any(c => c.Contains("IMPORT_OWNER_CLAIM_IGNORED", StringComparison.Ordinal))));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND owner_user_id = '{s.Reader.AuthorityUserId:D}';"));
        Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND owner_user_id = '{s.Clerk.AuthorityUserId:D}';"));
    }

    // ------------------------------------------------------------------ AC-C13-13: the permission check's bound

    [Fact]
    public async Task ThePermissionCheckRefusesMoreThanFiftyFormsAndRecordsNothing()
    {
        var (h, _) = await WorkspaceAsync("c13-closure-permission-bound");
        using var __ = h;
        var s = h.Scenario;
        var revision = h.Authority($"SELECT authorization_revision FROM organization_authorization_states WHERE organization_id = '{s.OrganizationId:D}';");
        var forms = new[] { s.AccusedFormId }.Concat(Enumerable.Range(0, 50).Select(_ => Guid.CreateVersion7())).ToArray();
        var refused = await h.RawPermissionAsync(s.Clerk, s.OrganizationId, forms);
        Assert.False(refused.IsSuccess);
        Assert.Equal(422, (int)refused.Status);
        var single = await h.RawPermissionAsync(s.Clerk, s.OrganizationId, s.AccusedFormId);
        Assert.True(single.IsSuccess, single.Body);
        Assert.Equal(revision, h.Authority($"SELECT authorization_revision FROM organization_authorization_states WHERE organization_id = '{s.OrganizationId:D}';"));
    }
}
