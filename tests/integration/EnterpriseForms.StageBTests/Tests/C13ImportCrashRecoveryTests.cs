using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §3.6 "Registered but uncommitted", "Evidence-derived results", §3.9, §3.14 second review B2; AC-C13-06,
/// -10, -11, -22): real crashes of the business API on the real stack. A test-only superuser trigger holds one business INSERT (pg_sleep)
/// at a chosen commit boundary, the API container is killed with that transaction open, the sleeping backend is ended (it rolls back) and
/// the API is restarted — the C12-VF1 R1 pattern; no product seam exists for this. Recovery is then driven only through the product:
/// resume after the dead step's lease, rebind after a new sign-in, cancellation, or the Worker's sweeper expiry.
/// <para>
/// Owner decision 2026-11-29 (item 4, commit d93e13e5): the keyed source-key MAC of every approved keyed item is stored on its row at
/// approval, so every ledger write — after a commit, at a step's start, and in the transaction that ends the job (completion, cancellation,
/// a stop, the sweeper's expiry) — uses the stored MACs and the Authority's evidence and needs no source, seed or MAC key. The genuine crash
/// (the API killed while the first ledger INSERT after a record commit is held) is still reachable: the per-commit write is still a separate
/// INSERT after the record's commit. <see cref="ACrashBetweenARecordCommitAndItsLedgerEntryIsRecoveredByResumeCancellationOrExpiry"/>
/// asserts the corrected behaviour for resume, cancellation and expiry; the same repair without a crash (a DBA deletes the entries), with an
/// unusable MAC key, and the sweeper's later reconciliation after the Authority was down are in <see cref="C13ImportLedgerEvidenceTests"/>.
/// Duplicate-ledger review corrections (4cb8b9ab): the dead step's lease stays unreleased, so after its expiry (120 s) the Worker's sweeper
/// may stage the lost entry itself (review M2 b) before the resumed step does — the resume row asserts the outcome, not which writer
/// won; that the sweeper alone writes it, with the job unchanged and the lease released, and that another import of the same key meanwhile
/// is refused (review M2 a), is <see cref="C13ImportDuplicateLedgerReviewTests"/>. After the expiry's erasure the stored MACs of the rows that
/// did not commit are cleared (review minor 5).
/// </para>
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportCrashRecoveryTests(StageBFixture fixture)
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

    [Theory]
    [InlineData("resume-after-rebind")]
    [InlineData("cancel")]
    public async Task ACrashInTheMiddleOfABatchLeavesOrphanRegistrationsThatResumeToTheSameIdsOrAreReportedOnCancellation(string recovery)
    {
        var (h, session) = await WorkspaceAsync("c13-crash-batch-" + recovery);
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(10, "Orphan"), C13ImportHarness.AccusedCsvMapping());
        var ids = h.DerivedRecordIds(job);
        Assert.Equal(10, ids.Count);
        var authorization = h.AuthorizationId(job);

        // The third record's content commit is held inside its business transaction: the batch (all ten, within the pacing burst) is registered,
        // two records are committed, the third is mid-commit when the API dies.
        const string Hold = "c13_hold_record_insert";
        h.HoldInsert(Hold, "form_records", $"NEW.form_record_id = '{ids[2]:D}'");
        Task<HttpResult> step;
        try
        {
            step = h.AdvanceAsync(s.Clerk, session, job);
            await h.WaitHeldAsync(step, TimeSpan.FromSeconds(120), "the third record's content commit");
        }
        catch
        {
            h.DropHold(Hold, "form_records");
            throw;
        }

        Assert.Equal(10, h.AuthorityRegistered(job));
        Assert.Equal(2, h.AuthorityCommitted(job));
        await h.KillApiAndReleaseAsync(Hold, "form_records", step);

        // §3.6 visibility of the orphans (Authority side): registered form-record resources without a content head; no business record row.
        var orphanList = string.Join(",", ids.Skip(2).Select(i => "'" + i.ToString("D") + "'"));
        Assert.Equal(8, h.AuthorityCount($"SELECT count(*) FROM authority_resources WHERE organization_id = '{s.OrganizationId:D}' AND resource_type_name = 'form_record' AND resource_entity_id IN ({orphanList});"));
        Assert.Equal(0, h.AuthorityCount($"SELECT count(*) FROM record_content_heads WHERE form_record_id IN ({orphanList}) AND committed_content_revision > 0;"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id IN ({orphanList});"));
        var evidence = await h.RawEvidenceAsync(new { organization_id = s.OrganizationId, import_job_id = job, offset = 0, limit = 250 }, null);
        Assert.True(evidence.IsSuccess, evidence.Body);
        Assert.Equal(8, evidence.Root.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("registered").GetBoolean() && i.GetProperty("committed_content_revision").GetInt64() == 0));
        var registeredBy = h.Authority($"SELECT string_agg(DISTINCT registered_by_security_command_id::text, ',') FROM import_authorization_items WHERE import_authorization_id = '{authorization}';");
        Assert.DoesNotContain(",", registeredBy, StringComparison.Ordinal); // one registration command for the batch
        h.RestartApi();

        if (recovery == "cancel")
        {
            var cancelled = await h.CancelAsync(s.Clerk, session, job);
            Assert.True(cancelled.IsSuccess, cancelled.Body);
            Assert.Equal("Cancelled", cancelled.Root.GetProperty("importJobState").GetString());
            Assert.Equal(2, cancelled.Root.GetProperty("committedItemCount").GetInt32());
            Assert.Equal(8, cancelled.Root.GetProperty("registeredOnlyItemCount").GetInt32());
            Assert.Equal(0, cancelled.Root.GetProperty("notStartedItemCount").GetInt32());
            Assert.Equal(8, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'RegisteredNotCommitted';"));
            Assert.Equal("CANCELLED", h.Authority($"SELECT authorization_revocation_reason_code FROM import_authorizations WHERE import_job_id = '{job:D}';"));
            var (status, _, _, report) = await h.ReportAsync(s.Clerk, session, job, "Execution");
            Assert.Equal(200, status);
            Assert.Equal(8, C13ImportHarness.CsvRows(report).Count(r => r.Contains("RegisteredNotCommitted")));
            Assert.Equal(2, h.AccusedRecordCount()); // no rollback claimed, nothing more created
        }
        else
        {
            // A new sign-in: the approval belongs to the old session until rebound with step-up; the dead step's lease expires first.
            var fresh = await h.SessionAsync(s.Clerk);
            var until = DateTimeOffset.UtcNow + DeadLease;
            HttpResult refused;
            do
            {
                refused = await h.AdvanceAsync(s.Clerk, fresh, job);
                if (refused.ErrorCode == "IMPORT_RESUME_REQUIRED")
                {
                    break;
                }

                await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            }
            while (DateTimeOffset.UtcNow < until);
            Assert.Equal("IMPORT_RESUME_REQUIRED", refused.ErrorCode);
            Assert.Equal(2, h.AuthorityCommitted(job)); // the refused step committed nothing
            var rebound = await h.RebindAsync(s.Clerk, fresh, job);
            Assert.True(rebound.IsSuccess, rebound.Body);
            Assert.Equal("1", h.Authority($"SELECT session_rebind_count FROM import_authorizations WHERE import_job_id = '{job:D}';"));
            var ran = await h.RunAsync(s.Clerk, fresh, job);
            Assert.Equal("Completed", ran.Root.GetProperty("importJobState").GetString());
            Assert.Equal(10, ran.Root.GetProperty("committedItemCount").GetInt32());
            Assert.Equal(10, h.AuthorityCommitted(job));
            Assert.Equal(ids, h.DerivedRecordIds(job)); // the same deterministic ids
            Assert.Equal(10, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id IN ({string.Join(",", ids.Select(i => "'" + i.ToString("D") + "'"))});"));
            Assert.Equal(10, h.AccusedRecordCount()); // no duplicate
            Assert.Equal(registeredBy, h.Authority($"SELECT string_agg(DISTINCT registered_by_security_command_id::text, ',') FROM import_authorization_items WHERE import_authorization_id = '{authorization}';"));
            Assert.Equal(1, h.EffectiveRegistrationCommands()); // resume never re-registered
            foreach (var action in new[] { "IMPORT_SESSION_REBOUND", "IMPORT_RESUMED" })
            {
                Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = '{action}';") >= 1, action);
            }
        }

        Assert.Equal(0, h.ImportIncidents()); // a crash is not an integrity incident
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("cancel")]
    [InlineData("expiry")]
    public async Task ACrashBetweenARecordCommitAndItsLedgerEntryIsRecoveredByResumeCancellationOrExpiry(string recovery)
    {
        var (h, session) = await WorkspaceAsync("c13-crash-ledger-" + recovery);
        using var _ = h;
        var s = h.Scenario;
        var source = C13ImportHarness.Rows(3, "Ledger");
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, source, C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.Equal(3, h.RowsWithLedgerMac(job)); // item 4: stored at approval, before anything is committed
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}';"));

        // The first record commits (Authority head and business rows); its duplicate-ledger entry is held, then lost with the API.
        const string Hold = "c13_hold_ledger_insert";
        h.HoldInsert(Hold, "import_duplicate_keys", $"NEW.import_job_id = '{job:D}' AND NEW.duplicate_key_kind_name = 'RecordKey'");
        Task<HttpResult> step;
        try
        {
            step = h.AdvanceAsync(s.Clerk, session, job);
            await h.WaitHeldAsync(step, TimeSpan.FromSeconds(120), "the first ledger entry");
        }
        catch
        {
            h.DropHold(Hold, "import_duplicate_keys");
            throw;
        }

        Assert.Equal(1, h.AuthorityCommitted(job));
        var committed = Guid.Parse(h.Authority($"SELECT derived_form_record_id FROM import_authorization_items i JOIN import_authorizations a ON a.import_authorization_id = i.import_authorization_id WHERE a.import_job_id = '{job:D}' AND i.first_content_operation_id IS NOT NULL;"));
        await h.KillApiAndReleaseAsync(Hold, "import_duplicate_keys", step);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}';"));
        h.RestartApi();
        var registered = h.AuthorityRegistered(job);
        var commands = h.EffectiveRegistrationCommands();

        switch (recovery)
        {
            case "resume":
                // The next step writes the lost entry from the stored MAC before committing anything else; the job's end writes the rest.
                var ran = await h.RunPastDeadLeaseAsync(s.Clerk, session, job, DeadLease);
                Assert.Equal("Completed", ran.Root.GetProperty("importJobState").GetString());
                Assert.Equal(h.AuthorityCommittedIds(job).Order(), h.LedgerRecordIds(job));
                Assert.Equal(3, h.LedgerEntries(job, "RecordKey"));
                Assert.Equal(3, h.AccusedRecordCount());
                break;
            case "cancel":
                // Item 4: the cancellation's terminal transaction writes the committed record's entry from Authority evidence and the stored MAC.
                var cancelled = await h.CancelAsync(s.Clerk, session, job);
                Assert.True(cancelled.IsSuccess, cancelled.Body);
                Assert.Equal("Cancelled", cancelled.Root.GetProperty("importJobState").GetString());
                Assert.Equal(1, cancelled.Root.GetProperty("committedItemCount").GetInt32());
                Assert.Equal(registered - 1, cancelled.Root.GetProperty("registeredOnlyItemCount").GetInt32());
                Assert.Equal(1, h.AccusedRecordCount()); // nothing more created
                Assert.Equal(registered, h.AuthorityRegistered(job));
                Assert.Equal(commands, h.EffectiveRegistrationCommands());
                break;
            default:
                // Time moves past the approval window (the DBA moves the business expiry; triggers off for it): the real Worker's sweeper
                // revokes the authorization as the workload, ends the job from Authority evidence and crypto-erases its artifacts.
                var parts = h.Parts(job);
                h.HostileSql($"UPDATE import_jobs SET expires_on = now() - interval '1 minute' WHERE import_job_id = '{job:D}';", "import_jobs");
                await C13ImportHarness.WaitSweeperAsync(() => h.State(job) == "Failed" && h.BusinessScalar($"SELECT coalesce(artifacts_erased_on::text, '') FROM import_jobs WHERE import_job_id = '{job:D}';").Length > 0,
                    TimeSpan.FromMinutes(5), "expire and erase the crashed job");
                Assert.Equal("IMPORT_EXPIRED", h.BusinessScalar($"SELECT state_reason_code FROM import_jobs WHERE import_job_id = '{job:D}';"));
                Assert.Equal("STOPPED|BusinessWorkload", h.Authority($"SELECT authorization_revocation_reason_code || '|' || authorization_revoked_by_name FROM import_authorizations WHERE import_job_id = '{job:D}';")); // C-226 (R10): the business expiry was moved by the DBA; the Authority-held expiry has not passed
                Assert.Equal("1", h.BusinessScalar($"SELECT committed_item_count FROM import_jobs WHERE import_job_id = '{job:D}';"));
                var probe = new AzuriteProbe(fixture.Stack);
                Assert.All(parts, p => Assert.Equal(404, probe.GetBlob(C13ImportHarness.StagingContainer, p.Key).Status));
                Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{job:D}' AND (sealed_job_seed_bytes IS NOT NULL OR job_seed_wrapped_key_bytes IS NOT NULL);"));
                Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_parts WHERE import_job_id = '{job:D}' AND wrapped_data_key_bytes IS NOT NULL;"));
                foreach (var action in new[] { "IMPORT_EXPIRED", "IMPORT_ARTIFACTS_ERASED" })
                {
                    Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = '{action}';") >= 1, action);
                }

                Assert.Equal(1, h.AccusedRecordCount());
                Assert.Equal(registered, h.AuthorityRegistered(job));
                Assert.Equal(commands, h.EffectiveRegistrationCommands());

                // Review minor 5: reconciled at the expiry and erased, so only the committed row keeps its stored MAC.
                await C13ImportHarness.WaitUntilAsync(() => h.RowsWithLedgerMac(job) == 1, TimeSpan.FromMinutes(2), "the uncommitted rows' MACs cleared after erasure");
                Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND created_form_record_id = '{committed:D}' AND source_key_mac_hex IS NOT NULL;"));
                break;
        }

        if (recovery != "expiry")
        {
            Assert.Equal(3, h.RowsWithLedgerMac(job)); // not erased: every stored MAC is kept
        }

        // Item 4, every recovery: the committed record's entry exists with the Authority-registered derived id (read after the erasure in the
        // expiry case), the source digest entry exists, the job is marked reconciled, and a later import of the same source record key is
        // flagged for an explicit duplicate choice (a Ledger collision on that row).
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{s.OrganizationId:D}' AND duplicate_key_kind_name = 'RecordKey' AND form_record_id = '{committed:D}' AND import_job_id = '{job:D}';"));
        Assert.Equal(1, h.LedgerEntries(job, "SourceDigest"));
        Assert.Equal(h.BusinessScalar($"SELECT source_keyed_digest_hex FROM import_jobs WHERE import_job_id = '{job:D}';"),
            h.BusinessScalar($"SELECT source_key_mac_hex FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = 'SourceDigest';"));
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(job));
        var committedRow = int.Parse(h.BusinessScalar($"SELECT row_number FROM import_job_rows WHERE import_job_id = '{job:D}' AND created_form_record_id = '{committed:D}';"), System.Globalization.CultureInfo.InvariantCulture);
        var (_, later) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, source, C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(later.IsSuccess, later.Body);
        Assert.Equal("ReviewRequired", later.Root.GetProperty("importJobState").GetString());
        Assert.Contains(later.Root.GetProperty("collisionGroups").EnumerateArray(),
            g => g.GetProperty("collisionKind").GetString() == "Ledger" && g.GetProperty("rowNumbers").EnumerateArray().Any(r => r.GetInt32() == committedRow));
        Assert.Equal(0, h.ImportIncidents());
    }
}
