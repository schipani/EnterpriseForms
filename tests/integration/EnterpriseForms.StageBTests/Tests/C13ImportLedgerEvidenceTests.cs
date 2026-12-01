using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §3.9, §3.12, §3.14; owner decision 2026-11-29 item 4, commit d93e13e5; AC-C13-10, -06, -11): duplicate-
/// ledger evidence of committed records survives whatever ends the job. At approval the business stores, on every approved keyed row, the
/// keyed source-key MAC (and on the job the keyed source digest); every ledger write — a step's start, the transaction that ends the job
/// (completion, cancellation, a stop, the sweeper's expiry) and the sweeper's later reconciliation — takes the entries from those stored MACs
/// and the Authority's evidence (<c>FirstContentCommittedUnderImport</c>, the deterministic derived record id), under the organization's
/// import lock, needing no source, seed or MAC key and creating nothing.
/// <para>
/// A lost entry is simulated without a crash: a hostile DBA deletes the job's ledger entries between steps (the genuine API crash between a
/// record commit and its entry is <see cref="C13ImportCrashRecoveryTests"/>). "MAC key unusable" is a tampered wrapped key (one byte flipped by
/// a DBA; the business key provider on this stack is the local keyring and its Vault is dev-mode, in-memory and the Authority's only, so
/// neither can be stopped safely). Since the duplicate-ledger review corrections (4cb8b9ab) a step that needs the key fails the job closed
/// (<c>IMPORT_DUPLICATE_MAC_KEY_TAMPERED</c>, asserted in <see cref="C13ImportDryRunTests"/>), so the <c>*-mac-key-unusable</c> rows tamper
/// with the key and go straight to the cancellation or the expiry, which must not need it. "The Authority down when the job stops" is driven
/// by a superuser lock on <c>import_job_parts</c> that holds a step after its Authority check, the Authority stopped meanwhile, and a rewritten
/// staged-part digest that then stops the job (integrity) with no readable evidence; the sweeper's failed reconciliations while the Authority
/// is down are counted on the job (review M3) and, once the job is erased and reconciled, the stored MACs of its rows that did not commit
/// are cleared (review minor 5). Release-testing only (C-131).
/// </para>
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportLedgerEvidenceTests(StageBFixture fixture)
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

    /// <summary>The committed records' entries, the source digest entry and the marker; then a second import of the same source is flagged on exactly the committed rows.</summary>
    private static async Task AssertLedgerKeptAndASecondImportIsFlaggedAsync(C13ImportHarness h, Guid job, List<Guid> committed, string prefix)
    {
        var s = h.Scenario;
        Assert.Equal(committed.Order(), h.LedgerRecordIds(job));
        Assert.Equal(1, h.LedgerEntries(job, "SourceDigest"));
        Assert.Equal(h.BusinessScalar($"SELECT source_keyed_digest_hex FROM import_jobs WHERE import_job_id = '{job:D}';"),
            h.BusinessScalar($"SELECT source_key_mac_hex FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = 'SourceDigest';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys k WHERE k.import_job_id = '{job:D}' AND k.duplicate_key_kind_name = 'RecordKey' AND NOT EXISTS (SELECT 1 FROM import_job_rows r WHERE r.import_job_id = k.import_job_id AND r.source_key_mac_hex = k.source_key_mac_hex AND r.duplicate_mac_key_version = k.duplicate_mac_key_version AND r.created_form_record_id = k.form_record_id);"));
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(job));

        var committedRows = h.BusinessScalar($"SELECT string_agg(row_number::text, ',' ORDER BY row_number) FROM import_job_rows WHERE import_job_id = '{job:D}' AND created_form_record_id IN ({string.Join(",", committed.Select(c => "'" + c.ToString("D") + "'"))});")
            .Split(',').Select(r => int.Parse(r, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var (_, later) = await h.PreparedAsync(s.Clerk, await h.SessionAsync(s.Clerk), s.AccusedFormId, C13ImportHarness.Rows(40, prefix), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(later.IsSuccess, later.Body);
        Assert.Equal("ReviewRequired", later.Root.GetProperty("importJobState").GetString());
        var ledgerRows = later.Root.GetProperty("collisionGroups").EnumerateArray().Where(g => g.GetProperty("collisionKind").GetString() == "Ledger")
            .SelectMany(g => g.GetProperty("rowNumbers").EnumerateArray().Select(r => r.GetInt32())).Order().ToList();
        Assert.Equal(committedRows, ledgerRows); // exactly the committed rows collide with the ledger
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("cancel")]
    [InlineData("expiry")]
    [InlineData("cancel-mac-key-unusable")]
    [InlineData("expiry-mac-key-unusable")]
    public async Task ALostLedgerEntryIsWrittenFromTheStoredMacByAStepCancellationOrExpiryEvenWithoutAUsableMacKey(string recovery)
    {
        var (h, session) = await WorkspaceAsync("c13-ledger-lost-" + recovery);
        using var _ = h;
        var s = h.Scenario;
        var (job, committed) = await h.PartlyCommittedKeyedAsync(s.Clerk, session, "Lost");
        var registered = h.AuthorityRegistered(job);
        var commands = h.EffectiveRegistrationCommands();
        Action? restore = null;
        if (recovery.EndsWith("-mac-key-unusable", StringComparison.Ordinal))
        {
            // The key cannot be unwrapped any more (a DBA flipped a byte). No step is taken: since 4cb8b9ab a step needing the key fails the
            // job closed (C13ImportDryRunTests); the cancellation and the expiry below must end the job and keep the ledger without it.
            restore = h.TamperMacKeys();
            Assert.DoesNotContain(h.State(job), C13ImportHarness.TerminalStates);
        }

        // The entries are lost (a DBA deletes them; nothing in the business would otherwise re-derive them without the source).
        h.DeleteLedgerEntries(job);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}';"));

        try
        {
            switch (recovery)
            {
                case "resume":
                    // The next step writes the missing entries before it commits anything else; the job's end writes the rest.
                    var ran = await h.RunAsync(s.Clerk, session, job);
                    Assert.Equal("Completed", ran.Root.GetProperty("importJobState").GetString());
                    committed = h.AuthorityCommittedIds(job);
                    Assert.Equal(40, committed.Count);
                    Assert.Equal(40, h.AccusedRecordCount());
                    break;

                case "cancel" or "cancel-mac-key-unusable":
                    var cancelled = await h.CancelAsync(s.Clerk, session, job);
                    Assert.True(cancelled.IsSuccess, cancelled.Body);
                    Assert.Equal("Cancelled", cancelled.Root.GetProperty("importJobState").GetString());
                    Assert.Equal(committed.Count, cancelled.Root.GetProperty("committedItemCount").GetInt32());
                    Assert.Equal("CANCELLED", h.Authority($"SELECT authorization_revocation_reason_code FROM import_authorizations WHERE import_job_id = '{job:D}';"));
                    break;

                default:
                    // Time passes the approval window (the DBA moves the business expiry; triggers off for it): the real Worker's sweeper revokes
                    // the authorization as the workload, ends the job from Authority evidence (writing the entries) and crypto-erases.
                    var parts = h.Parts(job);
                    h.HostileSql($"UPDATE import_jobs SET expires_on = now() - interval '1 minute' WHERE import_job_id = '{job:D}';", "import_jobs");
                    await C13ImportHarness.WaitSweeperAsync(() => h.State(job) == "Failed" && h.ArtifactsErasedOn(job).Length > 0, TimeSpan.FromMinutes(5), "expire and erase the job");
                    Assert.Equal("IMPORT_EXPIRED", h.BusinessScalar($"SELECT state_reason_code FROM import_jobs WHERE import_job_id = '{job:D}';"));
                    Assert.Equal("STOPPED|BusinessWorkload", h.Authority($"SELECT authorization_revocation_reason_code || '|' || authorization_revoked_by_name FROM import_authorizations WHERE import_job_id = '{job:D}';")); // C-226 (R10): the business expiry was moved by the DBA; the Authority-held expiry has not passed
                    var blobs = new AzuriteProbe(fixture.Stack);
                    Assert.All(parts, p => Assert.Equal(404, blobs.GetBlob(C13ImportHarness.StagingContainer, p.Key).Status));
                    Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{job:D}' AND (sealed_job_seed_bytes IS NOT NULL OR job_seed_wrapped_key_bytes IS NOT NULL);"));

                    // Review minor 5: the job is reconciled (by the expiry's terminal transaction) and erased, so the sweeper clears the stored
                    // MACs of its rows that did not commit; the committed rows keep theirs (their ledger entries stay joinable to them).
                    await C13ImportHarness.WaitUntilAsync(() => h.RowsWithLedgerMac(job) == committed.Count, TimeSpan.FromMinutes(2), "the uncommitted rows' MACs cleared after erasure");
                    Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND source_key_mac_hex IS NOT NULL AND row_outcome_code <> 'Committed';"));
                    Assert.Equal(committed.Count, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND source_key_mac_hex IS NOT NULL AND row_outcome_code = 'Committed';"));
                    break;
            }

            if (recovery is "cancel" or "cancel-mac-key-unusable")
            {
                Assert.Equal(40, h.RowsWithLedgerMac(job)); // not erased yet: every stored MAC is kept
            }

            Assert.Equal((0, string.Empty), h.LedgerAttempts(job)); // reconciled by the terminal transaction, never by a failed sweep
            Assert.NotEqual(string.Empty, h.OutcomeEvidenceReadOn(job)); // bf2abf66: outcomes from complete evidence at the end

            // Nothing was created or registered to repair the ledger.
            if (recovery != "resume")
            {
                Assert.Equal(committed.Count, h.AuthorityCommitted(job));
                Assert.Equal(committed.Count, h.AccusedRecordCount());
                Assert.Equal(registered, h.AuthorityRegistered(job));
                Assert.Equal(commands, h.EffectiveRegistrationCommands());
            }
        }
        finally
        {
            restore?.Invoke(); // the second import's dry run needs the key again
        }

        // The entries exist (after the erasure in the expiry cases), from the stored MACs and the Authority-registered ids, and a second
        // import of the same source is flagged on exactly the committed rows.
        await AssertLedgerKeptAndASecondImportIsFlaggedAsync(h, job, committed, "Lost");
        Assert.Equal(0, h.ImportIncidents());
    }

    /// <summary>
    /// Item 4: a job that ends while the Authority cannot be read keeps <c>ledger_reconciled_on</c> unset; its artifacts are still erased on
    /// schedule (the retention window is simulated by moving <c>terminal_on</c> back 8 days, a DBA write) without waiting for the ledger;
    /// once the Authority is back the Worker's sweeper writes the committed records' entries once, from the stored MACs and the workload's
    /// evidence, and sets the marker.
    /// </summary>
    [Fact]
    public async Task AJobThatStopsWhileTheAuthorityIsDownIsErasedOnScheduleAndReconciledByTheSweeperLater()
    {
        var (h, session) = await WorkspaceAsync("c13-ledger-authority-down");
        using var _ = h;
        var s = h.Scenario;
        var (job, committed) = await h.PartlyCommittedKeyedAsync(s.Clerk, session, "Down");
        var registered = h.AuthorityRegistered(job);
        h.DeleteLedgerEntries(job);

        // A DBA rewrites the ciphertext digest of a staged source part, so the next step stops the job (IMPORT_PARTS_TAMPERED, an integrity
        // stop) after its Authority check, when its re-plan reads the parts. The stored MACs are left intact: the stop's cause is unrelated to
        // the ledger evidence, which must still be reconciled later.
        h.HostileSql($"UPDATE import_job_parts SET ciphertext_sha256_hex = repeat('a', 64) WHERE import_job_id = '{job:D}' AND part_content_kind_name = 'SourcePart' AND part_sequence_number = 1 AND part_committed_on IS NOT NULL;", "import_job_parts");

        // The step is held on import_job_parts (read by its re-plan, after CheckImport and the evidence read) while the Authority stops. No
        // other backend may be waiting on that table first (the Worker's erasure also reads it), so the waiter seen below is the step.
        Assert.Equal(0, h.LockWaiters("import_job_parts"));
        var holder = h.HoldTableLockAsync("import_job_parts");
        Task<HttpResult>? step = null;
        var authorityStopped = false;
        try
        {
            var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
            while (h.SleepingBackends() == 0)
            {
                Assert.True(DateTimeOffset.UtcNow < until, "the lock holder never took its lock");
                await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
            }

            for (var attempt = 0; ; attempt++)
            {
                step = h.AdvanceAsync(s.Clerk, session, job);
                var waitUntil = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
                while (h.LockWaiters("import_job_parts") == 0 && !step.IsCompleted)
                {
                    Assert.True(DateTimeOffset.UtcNow < waitUntil, "the step never reached the staged parts");
                    await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
                }

                if (!step.IsCompleted)
                {
                    break; // held on the lock, after its Authority check
                }

                // A step the organization's pacing budget held back did nothing (second AI review B6); any other outcome is a harness failure.
                var held = await step;
                Assert.True(held.IsSuccess && C13ImportHarness.RetryAfter(held) > 0 && attempt < 10, "the step ended before it reached the staged parts: " + (int)held.Status + " " + held.Body);
                await Task.Delay(TimeSpan.FromMilliseconds(C13ImportHarness.RetryAfter(held)), TestContext.Current.CancellationToken);
            }

            h.StopAuthority();
            authorityStopped = true;
            h.ReleaseSleepers();
            await holder;

            // The job stops: 423, Failed, the incident; the Authority could neither be told (revocation) nor read (evidence).
            var stopped = await step;
            Assert.Equal(423, (int)stopped.Status);
            Assert.Equal("Failed", h.State(job));
            Assert.Equal("IMPORT_PARTS_TAMPERED", h.LastError(job));
            Assert.True(h.ImportIncidents() >= 1);
            Assert.Equal(string.Empty, h.LedgerReconciledOn(job));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}';"));
            Assert.Equal(string.Empty, h.OutcomeEvidenceReadOn(job)); // bf2abf66: the outcomes are provisional (no evidence at the stop)

            // Erasure does not wait for the ledger: with the retention window passed, the sweeper erases while the Authority is still down.
            var parts = h.Parts(job);
            h.HostileSql($"UPDATE import_jobs SET terminal_on = terminal_on - interval '8 days' WHERE import_job_id = '{job:D}';", "import_jobs");
            await C13ImportHarness.WaitSweeperAsync(() => h.ArtifactsErasedOn(job).Length > 0, TimeSpan.FromMinutes(5), "erase the stopped job's artifacts");
            var blobs = new AzuriteProbe(fixture.Stack);
            Assert.All(parts, p => Assert.Equal(404, blobs.GetBlob(C13ImportHarness.StagingContainer, p.Key).Status));
            Assert.Equal(string.Empty, h.LedgerReconciledOn(job));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}';"));

            // Review M3: the pass that erased the job first tried to reconcile it and failed (the Authority is down): the failure is counted
            // on the job, with its instant; an outage is not an integrity incident. Every stored MAC is still kept (the job is unreconciled).
            var (attempts, attemptedOn) = h.LedgerAttempts(job);
            Assert.True(attempts >= 1, "the failed reconciliation while the Authority is down is counted");
            Assert.NotEqual(string.Empty, attemptedOn);
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND detection_source_name = 'ImportSweeper';"));
            Assert.Equal(40, h.RowsWithLedgerMac(job));
        }
        finally
        {
            h.ReleaseSleepers();
            if (authorityStopped)
            {
                await h.StartAuthorityAsync();
            }
        }

        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(120));
        C13ImportHarness.Note("authorization after the stop with the Authority down: " + h.Authority($"SELECT coalesce(authorization_revocation_reason_code, 'not revoked') FROM import_authorizations WHERE import_job_id = '{job:D}';"));

        // The sweeper reconciles once, from the stored MACs and the workload's evidence; nothing is created or registered.
        await C13ImportHarness.WaitSweeperAsync(() => h.LedgerReconciledOn(job).Length > 0, TimeSpan.FromMinutes(5), "reconcile the stopped job's ledger");
        var marker = h.LedgerReconciledOn(job);
        Assert.Equal(committed.Count, h.LedgerEntries(job, "RecordKey"));
        Assert.Equal(committed.Count, h.AuthorityCommitted(job));
        Assert.Equal(committed.Count, h.AccusedRecordCount());
        Assert.Equal(registered, h.AuthorityRegistered(job));
        await AssertLedgerKeptAndASecondImportIsFlaggedAsync(h, job, committed, "Down");
        Assert.Equal(marker, h.LedgerReconciledOn(job)); // set once

        // Late outcome reconciliation (bf2abf66), in the same pass as the ledger and after the erasure: the outcomes and counts are derived from
        // the evidence (registered items no longer reported as not started), one IMPORT_OUTCOMES_RECONCILED event, no report regenerated.
        Assert.NotEqual(string.Empty, h.OutcomeEvidenceReadOn(job));
        Assert.Equal(h.RowCounts(job), h.JobCounts(job));
        Assert.Equal($"{committed.Count}|{registered - committed.Count}|{40 - registered}", h.JobCounts(job));
        Assert.Equal(1, h.JobAuditEvents(job, "IMPORT_OUTCOMES_RECONCILED"));
        Assert.Equal("false", h.BusinessScalar($"SELECT event_metadata_json->>'reportRegenerated' FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_OUTCOMES_RECONCILED' AND event_metadata_json->>'importJobId' = '{job:D}';"));
        Assert.Equal(0, h.UnpurgedParts(job));

        // Review minor 5: the job was already erased when it was reconciled, so the MACs of its rows that did not commit are cleared; the
        // committed rows keep theirs. The failed attempts stay counted (forward-only); no sweeper integrity incident was recorded.
        await C13ImportHarness.WaitUntilAsync(() => h.RowsWithLedgerMac(job) == committed.Count, TimeSpan.FromMinutes(2), "the uncommitted rows' MACs cleared");
        Assert.True(h.LedgerAttempts(job).Count >= 1);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND detection_source_name = 'ImportSweeper';"));
    }
}
