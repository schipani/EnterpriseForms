using System.Diagnostics;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §3.9, §3.12, §3.14; AC-C13-06, -10, -11, -17): the duplicate-ledger review corrections of 4cb8b9ab on the
/// real stack (AI review of d93e13e5 by one Claude Code subagent; not an independent human review). The contract-level counterpart is
/// <c>C13ImportLedgerReviewTests</c> in the API contract tests; this class proves the same rules against real PostgreSQL locks, the real
/// Authority and the real Worker.
/// <list type="bullet">
/// <item><b>M1</b>: a refusal of the create path during a keyed commit (a republished form; a cancellation from another session that revokes
/// the import authorization) is handled after the guard scope — and with it the organization's import lock — is released, so the job ends
/// with its own error, never <c>IMPORT_BUSY</c> after the 20 s lock timeout. The window is opened with two releasable superuser holds: a
/// gate trigger parks the step after its batch registration (before the item's CheckImport), and another session holds the organization's
/// import lock, so the item passes CheckImport and waits for the lock in its guarded commit while the form is republished or the job
/// cancelled.</item>
/// <item><b>M2</b>: (a) a key that another open import may have committed at the Authority without its row or ledger update (the API killed
/// in between) is a per-item <c>IMPORT_DUPLICATE_IN_ACTIVE_IMPORT</c> for a later import, so it is imported once; (b) the Worker's sweeper
/// stages the ledger entry of an open job whose step lease expired unreleased, without changing the job, and releases the lease.</item>
/// <item><b>M3</b>: a terminal job whose stored duplicate-ledger evidence is not whole never blocks the sweep: a healthy unreconciled job is
/// reconciled, the broken one's failed attempts are counted forward-only with the integrity incident recorded once (repeats absorbed), and a
/// sweep with the organization's import lock held by another session for more than 20 s still completes and erases another job.</item>
/// </list>
/// The tampered MAC key (dry run, approval, step) is <see cref="C13ImportDryRunTests"/>; the new schema, check, indexes and guard rules are
/// <see cref="C13ImportMigrationTests"/>. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportDuplicateLedgerReviewTests(StageBFixture fixture)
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

    /// <summary>Fails with the step's answer when it has already ended (it must still be held).</summary>
    private static async Task AssertStillHeldAsync(Task<HttpResult> step, string what)
    {
        if (step.IsCompleted)
        {
            var ended = await step;
            Assert.Fail($"{what}: {(int)ended.Status} {ended.Body}");
        }
    }

    private static string RevokedOn(C13ImportHarness h, Guid job) =>
        h.Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM import_authorizations WHERE import_job_id = '{job:D}';");

    [Theory]
    [InlineData("republish")]
    [InlineData("cancel")]
    public async Task ARefusalDuringAKeyedCommitEndsTheJobWithItsOwnErrorNeverImportBusy(string refusal)
    {
        var (h, session) = await WorkspaceAsync("c13-review-m1-" + refusal);
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Busy"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        if (refusal == "republish")
        {
            await s.SaveDraftAsync(s.AccusedFormId, s.AccusedLayout(4)); // the draft now; its publication happens inside the window
        }

        const string Gate = "c13_review_m1_gate";
        const string GateHolder = "c13-review-m1-gate-holder";
        const string LockHolder = "c13-review-m1-lock-holder";
        const int GateKey = 1;
        var lockKey = h.OrganizationLockKey();
        Task? gateHolder = null;
        Task? lockHolder = null;
        Task<HttpResult>? step = null;
        Task<HttpResult>? cancel = null;
        try
        {
            gateHolder = h.HoldAdvisoryLockAsync(C13ImportHarness.TestGateLockClass, GateKey, GateHolder);
            await C13ImportHarness.WaitUntilAsync(() => h.AdvisoryHeld(C13ImportHarness.TestGateLockClass, GateKey), TimeSpan.FromSeconds(60), "the gate holder's lock");
            h.GateUpdate(Gate, "import_jobs", $"NEW.import_job_id = '{job:D}' AND OLD.registration_attempt_number > 0 AND NEW.registration_attempt_number = 0", GateKey);

            // The step registers its batch (both items) at the Authority and is parked by the gate at the reset of its registration attempt
            // number, before the first item's CheckImport.
            step = h.AdvanceAsync(s.Clerk, session, job);
            await C13ImportHarness.WaitUntilAsync(() => step.IsCompleted || h.AdvisoryWaiters(C13ImportHarness.TestGateLockClass, GateKey) > 0, TimeSpan.FromSeconds(120), "the step parked in the gate");
            await AssertStillHeldAsync(step, "the step ended before the gate");
            Assert.Equal(2, h.AuthorityRegistered(job));
            Assert.Equal(0, h.AuthorityCommitted(job));

            // Another session takes the organization's import lock; the gate opens; the first item passes CheckImport and waits for the lock
            // in its guarded (keyed) commit.
            lockHolder = h.HoldAdvisoryLockAsync(C13ImportHarness.ImportOrganizationLockClass, lockKey, LockHolder);
            await C13ImportHarness.WaitUntilAsync(() => h.AdvisoryHeld(C13ImportHarness.ImportOrganizationLockClass, lockKey), TimeSpan.FromSeconds(60), "the organization lock holder");
            h.ReleaseSleeper(GateHolder);
            await C13ImportHarness.WaitUntilAsync(() => step.IsCompleted || h.AdvisoryWaiters(C13ImportHarness.ImportOrganizationLockClass, lockKey) > 0, TimeSpan.FromSeconds(60), "the keyed commit waiting for the organization's import lock");
            await AssertStillHeldAsync(step, "the step ended before its guarded commit");
            var waiting = Stopwatch.StartNew(); // the guard's lock_timeout is 20 s: the refusal below must be in place well before it

            if (refusal == "republish")
            {
                // The form is published again after the item's CheckImport: the create path's expected-version check refuses the item.
                await s.PublishAsync(s.AccusedFormId, "republished during a keyed import commit");
            }
            else
            {
                // A cancellation from a second session revokes the import authorization at the Authority, then waits for the organization's
                // import lock to end the job (behind the step).
                var second = await h.SessionAsync(s.Clerk);
                cancel = h.CancelAsync(s.Clerk, second, job);
                await C13ImportHarness.WaitUntilAsync(() => cancel.IsCompleted || RevokedOn(h, job).Length > 0, TimeSpan.FromSeconds(12), "the cancellation's revocation at the Authority");
                Assert.NotEqual(string.Empty, RevokedOn(h, job));
            }

            Assert.True(waiting.Elapsed < TimeSpan.FromSeconds(16), $"harness timing: the refusal took {waiting.Elapsed.TotalSeconds:F1} s of the 20 s lock window");
            await AssertStillHeldAsync(step, "the step ended while the lock was held");
            h.ReleaseSleeper(LockHolder);
            var released = Stopwatch.StartNew();
            var stepped = await step;
            var elapsed = released.Elapsed;
            C13ImportHarness.Note($"M1 {refusal}: step {(int)stepped.Status} {stepped.ErrorCode} {elapsed.TotalSeconds:F1} s after the lock was released");

            Assert.NotEqual("IMPORT_BUSY", stepped.ErrorCode);
            Assert.NotEqual("IMPORT_BUSY", h.LastError(job));
            Assert.True(elapsed < TimeSpan.FromSeconds(12), $"the step ended {elapsed.TotalSeconds:F1} s after the lock was released (a 20 s lock wait means IMPORT_BUSY)");
            Assert.NotEqual(string.Empty, h.LedgerReconciledOn(job)); // ended with complete, whole evidence: reconciled in its terminal transaction
            Assert.NotEqual(string.Empty, h.OutcomeEvidenceReadOn(job)); // and its outcomes are not provisional (bf2abf66)
            Assert.NotEqual(string.Empty, RevokedOn(h, job));
            if (refusal == "republish")
            {
                Assert.Equal(409, (int)stepped.Status);
                Assert.Equal("IMPORT_FORM_VERSION_CHANGED", stepped.ErrorCode);
                Assert.Equal("Stale", h.State(job));
                Assert.Equal("IMPORT_FORM_VERSION_CHANGED", h.LastError(job));
            }
            else
            {
                var cancelled = await cancel!;
                Assert.True(cancelled.IsSuccess, cancelled.Body);
                Assert.Equal("Cancelled", cancelled.Root.GetProperty("importJobState").GetString());
                // The item passed CheckImport before the revocation (by construction above), so the refusal is the Authority's content
                // guard at the create path's commit ("afterwards content Prepare/Commit of its records without a first head is refused";
                // ImportContentGuard): the step answers that refusal's own code (a revocation that lands before an item's CheckImport is
                // refused there instead, with IMPORT_AUTHORIZATION_REVOKED).
                Assert.Equal(409, (int)stepped.Status);
                Assert.Equal("IMPORT_CONTENT_NOT_AUTHORIZED", stepped.ErrorCode);
                Assert.Equal("Cancelled", h.State(job));
                Assert.Equal("CANCELLED", h.Authority($"SELECT authorization_revocation_reason_code FROM import_authorizations WHERE import_job_id = '{job:D}';"));
            }

            // Nothing was committed under the stopped job; the ledger and the job's counts agree with the Authority's evidence.
            Assert.Equal(0, h.AuthorityCommitted(job));
            Assert.Equal(0, h.LedgerEntries(job, "RecordKey"));
            Assert.Equal("0", h.BusinessScalar($"SELECT committed_item_count FROM import_jobs WHERE import_job_id = '{job:D}';"));
            Assert.Equal(0, h.ImportIncidents());
        }
        finally
        {
            h.ReleaseSleeper(GateHolder);
            h.ReleaseSleeper(LockHolder);
            h.DropTrigger(Gate, "import_jobs");
            foreach (var pending in new Task?[] { gateHolder, lockHolder, step, cancel })
            {
                try
                {
                    if (pending is not null)
                    {
                        await pending;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                }
            }
        }
    }

    /// <summary>
    /// Review M2. Job A (one keyed row, K1) commits its record at the Authority and the API is killed while the step's row update to Committed
    /// is held, so neither the row nor the ledger shows the commit; the Worker is stopped meanwhile, so its sweeper cannot stage the entry
    /// first. Job B (K1 and K2, approved afterwards: the dry run sees no ledger entry for K1) runs: K1 is a per-item
    /// <c>IMPORT_DUPLICATE_IN_ACTIVE_IMPORT</c> (A is open and its row for the same form and key may be a commit), K2 is imported; one record
    /// exists for K1. The collision query's partial index and its <c>character(64)</c> comparison are checked with EXPLAIN. With the Worker
    /// back, once A's dead lease has expired, one sweeper pass stages A's ledger entry from its stored MAC and the Authority's evidence, the job
    /// state and revision unchanged and the lease released; a later dry run of K1 is ReviewRequired; A resumes to Completed and the ledger
    /// holds K1 once, A's.
    /// </summary>
    [Fact]
    public async Task AKeyCommittedByACrashedImportIsNotImportedAgainAndTheSweeperWritesItsLedgerEntry()
    {
        var (h, session) = await WorkspaceAsync("c13-review-m2-crashed-key");
        using var _ = h;
        var s = h.Scenario;
        var org = s.OrganizationId.ToString("D");
        var a = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Alpha"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        var macK1 = h.RowMac(a, 0);
        Assert.Matches("^[0-9a-f]{64}$", macK1);
        const string Hold = "c13_review_m2_row_hold";
        var startWorker = h.StopWorker();
        Guid b;
        string aBeforeSweep;
        try
        {
            h.HoldInsert(Hold, "import_job_rows", $"NEW.import_job_id = '{a:D}' AND NEW.row_outcome_code = 'Committed' AND OLD.row_outcome_code IS DISTINCT FROM 'Committed'", "UPDATE");
            Task<HttpResult> step;
            try
            {
                step = h.AdvanceAsync(s.Clerk, session, a);
                await h.WaitHeldAsync(step, TimeSpan.FromSeconds(120), "the committed row update of K1");
            }
            catch
            {
                h.DropHold(Hold, "import_job_rows");
                throw;
            }

            Assert.Equal(1, h.AuthorityCommitted(a));
            await h.KillApiAndReleaseAsync(Hold, "import_job_rows", step);
            h.RestartApi();

            // Only the Authority knows the commit: the row is still Valid, the ledger has no entry, the job is open with its dead lease.
            Assert.StartsWith("Valid|", h.RowOutcome(a, 0), StringComparison.Ordinal);
            Assert.Equal(0, h.LedgerEntries(a, "RecordKey"));
            aBeforeSweep = h.StateRevisionAndLease(a);
            Assert.StartsWith("Processing|", aBeforeSweep, StringComparison.Ordinal);
            Assert.NotEqual(string.Empty, aBeforeSweep.Split('|')[2]); // the lease owner of the killed step, unreleased

            // Job B, same form, K1 and K2: its dry run finds no ledger entry for K1 (A's was never written) and is approved.
            b = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Beta"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
            Assert.Equal(macK1, h.RowMac(b, 0)); // one key, one form, one MAC key version: the same MAC
            var ranB = await h.RunAsync(s.Clerk, session, b);
            Assert.True(ranB.IsSuccess, ranB.Body);
            var stateB = ranB.Root.GetProperty("importJobState").GetString();
            C13ImportHarness.Note($"job B ended {stateB}: {ranB.Body}");
            Assert.Contains(stateB, new[] { "Completed", "PartiallyCompleted" });

            var outcomeK1 = h.RowOutcome(b, 0);
            Assert.StartsWith("DataError|", outcomeK1, StringComparison.Ordinal);
            Assert.Contains("IMPORT_DUPLICATE_IN_ACTIVE_IMPORT", outcomeK1, StringComparison.Ordinal);
            Assert.StartsWith("Committed|", h.RowOutcome(b, 1), StringComparison.Ordinal);
            Assert.Equal(1, h.AuthorityCount($"SELECT count(*) FROM import_authorization_items i JOIN import_authorizations z ON z.import_authorization_id = i.import_authorization_id WHERE z.import_job_id = '{b:D}' AND i.item_ordinal = 0 AND i.registered_by_security_command_id IS NULL;")); // never registered
            Assert.Equal(1, h.AuthorityCommitted(a)); // K1: exactly one record, A's
            Assert.Equal(1, h.AuthorityCommitted(b)); // K2
            Assert.Equal(0, h.LedgerEntries(a, "RecordKey"));
            Assert.Equal(1, h.LedgerEntries(b, "RecordKey"));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}' AND duplicate_key_kind_name = 'RecordKey' AND source_key_mac_hex = '{macK1}';"));

            // The collision lookup's comparison of the character(64) column matches the stored MAC, and with a character(64)[] operand the
            // partial index (source_key_mac_hex, item_form_definition_id) is usable; the plan of a text[] operand is recorded.
            Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE tenant_id = '{org}' AND source_key_mac_hex = ANY (ARRAY['{macK1}']::bpchar[]);"));
            Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE tenant_id = '{org}' AND source_key_mac_hex = ANY (ARRAY['{macK1}']::text[]);"));
            var bpcharPlan = h.BusinessScalar($"SET enable_seqscan = off; EXPLAIN SELECT 1 FROM import_job_rows r WHERE r.source_key_mac_hex = ANY (ARRAY['{macK1}']::bpchar[]);");
            Assert.Contains("ix_import_job_rows_ledger_mac", bpcharPlan, StringComparison.Ordinal);
            C13ImportHarness.Note("collision lookup plan (character(64)[]): " + bpcharPlan.Replace('\n', ' '));
            C13ImportHarness.Note("collision lookup plan (text[]): " + h.BusinessScalar($"SET enable_seqscan = off; EXPLAIN SELECT 1 FROM import_job_rows r WHERE r.source_key_mac_hex = ANY (ARRAY['{macK1}']::text[]);").Replace('\n', ' '));
        }
        finally
        {
            h.DropTrigger(Hold, "import_job_rows");
            startWorker();
        }

        // Review M2 (b): once A's dead lease has expired, one sweeper pass stages A's ledger entry (stored MAC, Authority-registered id) and
        // releases the lease; the job itself is not changed (state and revision), and it is not reconciled (it is still open).
        await C13ImportHarness.WaitSweeperAsync(() => h.LedgerEntries(a, "RecordKey") == 1, TimeSpan.FromMinutes(6), "stage the crashed job's ledger entry");
        var parts = aBeforeSweep.Split('|');
        await C13ImportHarness.WaitUntilAsync(() => h.StateRevisionAndLease(a) == $"{parts[0]}|{parts[1]}||", TimeSpan.FromMinutes(1), "release the dead lease without changing the job");
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}' AND import_job_id = '{a:D}' AND duplicate_key_kind_name = 'RecordKey' AND source_key_mac_hex = '{macK1}' AND form_record_id = '{h.AuthorityCommittedIds(a).Single():D}';"));
        Assert.Equal(string.Empty, h.LedgerReconciledOn(a));
        Assert.StartsWith("Valid|", h.RowOutcome(a, 0), StringComparison.Ordinal);

        // A later dry run of K1 sees the ledger entry: an explicit duplicate choice is needed.
        var (_, later) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Gamma"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(later.IsSuccess, later.Body);
        Assert.Equal("ReviewRequired", later.Root.GetProperty("importJobState").GetString());
        Assert.Contains(later.Root.GetProperty("collisionGroups").EnumerateArray(),
            g => g.GetProperty("collisionKind").GetString() == "Ledger" && g.GetProperty("rowNumbers").EnumerateArray().Any(r => r.GetInt32() == 1));

        // A resumes and completes from the Authority's evidence; the ledger holds K1 once, A's; nothing more was created.
        var ranA = await h.RunPastDeadLeaseAsync(s.Clerk, session, a, DeadLease);
        Assert.Equal("Completed", ranA.Root.GetProperty("importJobState").GetString());
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}' AND duplicate_key_kind_name = 'RecordKey' AND source_key_mac_hex = '{macK1}';"));
        Assert.Equal(1, h.LedgerEntries(a, "RecordKey"));
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(a));
        Assert.Equal(1, h.AuthorityCommitted(a));
        Assert.Equal(1, h.AuthorityCommitted(b));
        Assert.Equal(0, h.ImportIncidents()); // a crash and an at-most-once refusal are not integrity incidents
    }

    private static string ReconciliationStoppedOn(C13ImportHarness h, Guid job) =>
        h.BusinessScalar($"SELECT coalesce(evidence_reconciliation_stopped_on::text, '') FROM import_jobs WHERE import_job_id = '{job:D}';");

    /// <summary>
    /// Review M3, with the third AI review's minor 4 (WP-0 §3.14 (4): "set once … by the sweeper's first failed reconciliation (with one
    /// incident and one counted attempt), and the job leaves the reconciliation queue … so it is no longer retried with an incident every
    /// sweep"). X: an approved duplicate-detecting job one of whose stored MACs a DBA removed, then cancelled — it ends, but its stored evidence
    /// is not whole, so it stays unreconciled. Y: a completed job whose reconciliation a DBA undid (marker unset, entries deleted). The
    /// Worker's sweeper reconciles Y within two passes despite X; X's first failed reconciliation is an integrity failure: one counted attempt,
    /// one ConfirmedIntegrityMismatch incident (source ImportSweeper), its reconciliation marked stopped, and later sweeps neither retry it nor
    /// raise another occurrence; its ledger stays unreconciled (its remaining MAC kept, its keys blocked: fail closed). Then, with the
    /// organization's import lock held by another session for more than 20 s, the sweep still completes: W (a completed job whose
    /// reconciliation a DBA undid while the lock is held) has its attempt under the busy lock counted (no incident), another job past its
    /// retention window is erased, and W is reconciled once the lock is released.
    /// </summary>
    [Fact]
    public async Task AnUnreconcilableJobNeverBlocksTheSweepAndItsRepeatedFailuresAreOneIncident()
    {
        const string Mismatch = "IMPORT_DIGEST_MISMATCH";
        const string LockHolder = "c13-review-m3-lock-holder";
        var (h, session) = await WorkspaceAsync("c13-review-m3-sweep");
        using var _ = h;
        var s = h.Scenario;
        var org = s.OrganizationId.ToString("D");

        // X: unreconcilable (its keys XK1, XK2 are its own).
        var x = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.KeyedRows(2, "Broken", "XK"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.Equal("2", h.BusinessScalar($"SELECT approved_keyed_item_count FROM import_jobs WHERE import_job_id = '{x:D}';"));
        h.HostileSql($"UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL WHERE import_job_id = '{x:D}' AND item_ordinal = 0;", "import_job_rows");
        var cancelled = await h.CancelAsync(s.Clerk, session, x);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal("Cancelled", h.State(x));
        Assert.Equal(string.Empty, h.LedgerReconciledOn(x)); // the stop does not reconcile evidence that is not whole
        Assert.Equal(0, h.ImportIncidents());

        // Y: healthy evidence (its keys YK1, YK2), reconciliation undone by a DBA.
        var y = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.KeyedRows(2, "Healthy", "YK"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        var yCommitted = h.AuthorityCommittedIds(y);
        Assert.Equal(2, yCommitted.Count);
        h.HostileSql($"DELETE FROM import_duplicate_keys WHERE import_job_id = '{y:D}'; UPDATE import_jobs SET ledger_reconciled_on = NULL WHERE import_job_id = '{y:D}';", "import_duplicate_keys", "import_jobs");
        Assert.Equal(string.Empty, h.LedgerReconciledOn(y));
        var xAttemptsWhenYDue = h.LedgerAttempts(x).Count;

        // Phase 1: Y is reconciled within two sweeps despite X; X's failures are counted, with one incident.
        await C13ImportHarness.WaitSweeperAsync(() => h.LedgerReconciledOn(y).Length > 0, TimeSpan.FromMinutes(4), "reconcile the healthy job");
        Assert.True(h.LedgerAttempts(x).Count <= xAttemptsWhenYDue + 2, "the healthy job was reconciled within two sweeps of becoming due");
        Assert.Equal(yCommitted.Order(), h.LedgerRecordIds(y));
        Assert.Equal(1, h.LedgerEntries(y, "SourceDigest"));
        Assert.Equal((0, string.Empty), h.LedgerAttempts(y));
        await C13ImportHarness.WaitSweeperAsync(() => h.LedgerAttempts(x).Count >= 1, TimeSpan.FromMinutes(3), "count the broken job's failed reconciliation");
        var first = h.LedgerAttempts(x);
        Assert.Equal(1, first.Count);
        Assert.NotEqual(string.Empty, first.AttemptedOn);
        Assert.NotEqual(string.Empty, ReconciliationStoppedOn(h, x)); // minor 4: stopped on the integrity failure, out of the queue
        Assert.Equal(string.Empty, h.LedgerReconciledOn(x));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{x:D}';"));
        Assert.Equal(1, h.Incidents("ImportSweeper", Mismatch));
        Assert.Equal(1, h.IncidentOccurrences(Mismatch));
        var stoppedOn = ReconciliationStoppedOn(h, x);

        // Two more sweeps (interval 60 s): X is not retried — no new attempt, no new occurrence, the stop marker unchanged.
        await Task.Delay(TimeSpan.FromSeconds(130), TestContext.Current.CancellationToken);
        Assert.Equal(first, h.LedgerAttempts(x));
        Assert.Equal(stoppedOn, ReconciliationStoppedOn(h, x));
        Assert.Equal(1, h.Incidents("ImportSweeper", Mismatch));
        Assert.Equal(1, h.IncidentOccurrences(Mismatch));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{org}';"));

        // Phase 2: another session holds the organization's import lock for more than 20 s. Meanwhile W's reconciliation is undone by a DBA (so
        // its next reconciliation needs that lock) and a completed job (no duplicate detection) is made due for erasure. The sweep still
        // completes: the job is erased, and W's attempt under the busy lock is counted, without an incident.
        var w = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.KeyedRows(2, "Busy", "WK"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        var wCommitted = h.AuthorityCommittedIds(w);
        Assert.Equal(2, wCommitted.Count);
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(w));
        var z = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.KeyedRows(1, "Erased", "ZK"), C13ImportHarness.AccusedCsvMapping());
        var zParts = h.Parts(z);
        var lockKey = h.OrganizationLockKey();
        var holder = h.HoldAdvisoryLockAsync(C13ImportHarness.ImportOrganizationLockClass, lockKey, LockHolder);
        try
        {
            await C13ImportHarness.WaitUntilAsync(() => h.AdvisoryHeld(C13ImportHarness.ImportOrganizationLockClass, lockKey), TimeSpan.FromSeconds(60), "the organization lock holder");
            var held = Stopwatch.StartNew();
            h.HostileSql($"DELETE FROM import_duplicate_keys WHERE import_job_id = '{w:D}'; UPDATE import_jobs SET ledger_reconciled_on = NULL WHERE import_job_id = '{w:D}';", "import_duplicate_keys", "import_jobs");
            h.HostileSql($"UPDATE import_jobs SET terminal_on = terminal_on - interval '8 days' WHERE import_job_id = '{z:D}';", "import_jobs");
            await C13ImportHarness.WaitSweeperAsync(() => h.ArtifactsErasedOn(z).Length > 0 && h.LedgerAttempts(w).Count > 0 && held.Elapsed > TimeSpan.FromSeconds(25),
                TimeSpan.FromMinutes(4), "erase a job and count the busy attempt while another session holds the organization's import lock");
            Assert.True(h.AdvisoryHeld(C13ImportHarness.ImportOrganizationLockClass, lockKey), "the lock was held throughout");
            Assert.Equal(string.Empty, h.LedgerReconciledOn(w));
            Assert.Equal(string.Empty, ReconciliationStoppedOn(h, w)); // a busy lock is an outage, not an integrity stop
            C13ImportHarness.Note($"M3: lock held {held.Elapsed.TotalSeconds:F0} s; W attempts {h.LedgerAttempts(w).Count}; X attempts {h.LedgerAttempts(x).Count} (stopped)");
        }
        finally
        {
            h.ReleaseSleeper(LockHolder);
            try
            {
                await holder;
            }
            catch (InvalidOperationException)
            {
            }
        }

        // With the lock released, W is reconciled by a later sweep (its entries rewritten from the stored MACs and the evidence).
        await C13ImportHarness.WaitSweeperAsync(() => h.LedgerReconciledOn(w).Length > 0, TimeSpan.FromMinutes(4), "reconcile the job whose attempt met the busy lock");
        Assert.Equal(wCommitted.Order(), h.LedgerRecordIds(w));
        Assert.Equal(first, h.LedgerAttempts(x)); // X still never retried

        var blobs = new AzuriteProbe(fixture.Stack);
        Assert.All(zParts, p => Assert.Equal(404, blobs.GetBlob(C13ImportHarness.StagingContainer, p.Key).Status));
        Assert.Equal(1, h.Incidents("ImportSweeper", Mismatch)); // a busy lock is not an integrity incident
        Assert.Equal(1, h.ImportIncidents());
        Assert.Equal(string.Empty, h.LedgerReconciledOn(x));
        Assert.Equal(1, h.RowsWithLedgerMac(x)); // the remaining stored MAC is kept: the job is unreconciled
    }
}
