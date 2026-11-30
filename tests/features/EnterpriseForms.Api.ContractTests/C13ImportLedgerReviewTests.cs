using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.SecurityOperations;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, AI review of the duplicate-ledger correction (WP-0 §3.9, §3.12, §3.14):
/// <list type="bullet">
/// <item>M1: a stop or pause of the job while a keyed commit holds the organization's import lock is handled after that lock is released, so
/// the job ends with its own error, never IMPORT_BUSY (the test store's lock now behaves as PostgreSQL's transaction advisory lock).</item>
/// <item>M2: a record key another open import may have committed (its approved row, a crash before its ledger entry) is never imported
/// again (IMPORT_DUPLICATE_IN_ACTIVE_IMPORT); the sweeper stages the ledger entries of an open job whose step crashed.</item>
/// <item>M3: one job's reconciliation failure (an outage, a busy lock, an integrity failure) never blocks the others or ends the sweep, is
/// counted on the job, and an integrity failure records the existing incident.</item>
/// <item>Minors: the frozen keyed item count, a missing MAC key list, the source digest of unkeyed items, clearing the MACs of rows that did
/// not commit after erasure, and an unauthenticated import-duplicate-mac key at the dry run, approval and a step.</item>
/// </list>
/// </summary>
public sealed class C13ImportLedgerReviewTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static Task<ImportJobResponse> AdvanceAsync(C13ImportWorld world, Guid importJobId) => world.Execution.AdvanceAsync(Importer, importJobId, new AdvanceImportRequest(), Ct);

    private static List<ImportDuplicateKey> Entries(C13ImportWorld world, Guid importJobId, string kind = ImportDuplicateKeyKinds.RecordKey) =>
        world.Store.DuplicateKeys.Where(k => k.DuplicateKeyKindName == kind && k.ImportJobId == importJobId).ToList();

    private static ImportJob Job(C13ImportWorld world, Guid importJobId) => world.Store.Jobs.Single(j => j.ImportJobId == importJobId);

    /// <summary>A standard CSV whose record keys carry <paramref name="prefix"/> (distinct keys per import).</summary>
    private static byte[] Keyed(string prefix, int rows) =>
        C13ImportWorld.Csv([.. Enumerable.Repeat("name,amount,due,status,key", 1), .. Enumerable.Range(1, rows).Select(i => $"{prefix}-{i},{i}.50,2026-01-{(i % 28) + 1:00},open,{prefix}K{i}")]);

    private static async Task<Guid> ApprovedAsync(C13ImportWorld world, byte[] source, string key = "import-key-0001")
    {
        var job = await world.DryRunAsync(source, C13ImportWorld.StandardCsvMapping(duplicates: true), key);
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        await world.ApproveAsync(job.ImportJobId);
        return job.ImportJobId;
    }

    // ------------------------------------------------------------------ M1: the organization lock

    [Fact]
    public async Task M1TheTestStoresOrganizationLockIsReentrantPerScopeAndBlocksAnotherScopeLikePostgres()
    {
        var world = new C13ImportWorld { OrganizationLockTimeout = TimeSpan.FromMilliseconds(100) };
        var holder = await world.Store.BeginScopeAsync(Ct);
        await holder.AcquireImportOrganizationLockAsync(C13ImportWorld.Organization, Ct);
        await holder.AcquireImportOrganizationLockAsync(C13ImportWorld.Organization, Ct); // reentrant in its own transaction

        var other = await world.Store.BeginScopeAsync(Ct);
        var busy = await Assert.ThrowsAsync<BusinessException>(() => other.AcquireImportOrganizationLockAsync(C13ImportWorld.Organization, Ct));
        Assert.Equal("IMPORT_BUSY", busy.ErrorCode);

        // Another organization's lock is independent; a waiter is granted when the holder's transaction ends.
        await other.AcquireImportOrganizationLockAsync(C13ImportWorld.OtherOrganization, Ct);
        var waiting = other.AcquireImportOrganizationLockAsync(C13ImportWorld.Organization, Ct);
        Assert.False(waiting.IsCompleted);
        await holder.DisposeAsync(); // rolled back
        Assert.True(waiting.IsCompletedSuccessfully);
        await other.CommitAsync(Ct); // a commit releases it too
        var third = await world.Store.BeginScopeAsync(Ct);
        await third.AcquireImportOrganizationLockAsync(C13ImportWorld.Organization, Ct);
        await third.DisposeAsync();
        await other.DisposeAsync();
    }

    [Fact]
    public async Task M1AFormRepublishedDuringAKeyedCommitEndsTheJobStaleWithItsOwnErrorNotImportBusy()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2));
        world.Records.DuringNext = _ =>
        {
            world.Catalog.Republish(); // the create path then refuses the bound version
            return null;
        };

        var stale = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));

        Assert.Equal(AuthorityImportErrorCodes.FormVersionChanged, stale.ErrorCode);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Stale, job.ImportJobState);
        Assert.Equal(AuthorityImportErrorCodes.FormVersionChanged, job.LastErrorCode);
        Assert.NotNull(job.LedgerReconciledOn); // the job ended in its own transaction, under the lock the commit no longer held
        Assert.NotNull(world.Authority.Authorizations.Single().RevokedOn);
        Assert.Equal(0, world.Store.OrganizationLockWaits);
        Assert.Empty(world.Records.Created);
    }

    [Fact]
    public async Task M1ACancellationFromAnotherTabDuringAKeyedCommitWaitsForTheLockAndEndsTheJobCancelled()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2));
        Task<ImportJobResponse>? cancellation = null;
        world.Records.DuringNext = _ =>
        {
            // The other tab revokes at once, then waits for the organization's import lock that this keyed commit holds.
            cancellation = world.Execution.CancelAsync(Importer, jobId, Ct);
            var waited = SpinWait.SpinUntil(() => world.Store.OrganizationLockWaits > 0 || cancellation.IsCompleted, TimeSpan.FromSeconds(5));
            Assert.True(waited);
            Assert.False(cancellation.IsCompleted);
            return new AuthorityClientException(AuthorityImportErrorCodes.AuthorizationRevoked, 409, false, "the import authorization was revoked");
        };

        var refused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));

        Assert.Equal(AuthorityImportErrorCodes.AuthorizationRevoked, refused.ErrorCode);
        Assert.NotNull(cancellation);
        var cancelled = await cancellation!; // granted the lock when the commit's guard ended: no IMPORT_BUSY
        Assert.Equal(ImportJobStates.Cancelled, cancelled.ImportJobState);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Cancelled, job.ImportJobState);
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.Equal(1, world.Store.OrganizationLockWaits);
        Assert.Empty(world.Records.Created);
    }

    [Fact]
    public async Task M1AnIntegrityRefusalAndAnOutageAtTheFailureCapDuringAKeyedCommitEndTheJobFailedNotBusy()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2));
        world.Records.Refuse = _ => new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "the record failed integrity verification");
        var integrity = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(423, integrity.HttpStatusCode);
        Assert.Equal(ImportJobStates.Failed, Job(world, jobId).ImportJobState);
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", Job(world, jobId).LastErrorCode);

        var outage = new C13ImportWorld(new ImportOptions { MaximumConsecutiveFailures = 1 });
        var outageJob = await ApprovedAsync(outage, C13ImportWorld.StandardCsv(2));
        outage.Records.Refuse = _ => new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable");
        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(outage, outageJob));
        Assert.Equal(ImportErrorCodes.StorageUnavailable, failed.ErrorCode);
        Assert.Equal(409, failed.HttpStatusCode); // the job failed after repeated outages
        Assert.Equal(ImportJobStates.Failed, Job(outage, outageJob).ImportJobState);
        Assert.Equal(0, world.Store.OrganizationLockWaits + outage.Store.OrganizationLockWaits);
    }

    // ------------------------------------------------------------------ M2: another open import's commit of the key

    [Fact]
    public async Task M2AKeyAnotherOpenImportCommittedBeforeItsLedgerEntryIsNeverImportedAgain()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, C13ImportWorld.StandardCsv(3));

        // The first import commits K1 at the Authority and crashes before its row and ledger entry are written.
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, first));
        Assert.Empty(world.Store.DuplicateKeys);
        Assert.Equal(ImportRowOutcomes.Valid, world.Store.Rows.Single(r => r.ImportJobId == first && r.RowNumber == 1).RowOutcomeCode);

        // A second import of K1 (and of a new key K9) is approved and runs before the first resumes: its dry run cannot see K1 in the ledger.
        var second = await ApprovedAsync(world, C13ImportWorld.Csv("name,amount,due,status,key", "again,9,2026-02-01,open,K1", "new,8,2026-02-02,open,K9"), "import-key-0002");
        var done = await world.RunToEndAsync(second);

        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Equal(1, done.CommittedItemCount);
        var issue = Assert.Single(done.RowIssues, r => r.RowNumber == 1);
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, issue.Codes);
        Assert.DoesNotContain(world.Records.Created, c => c.Values["name"] == "again");
        Assert.Single(world.Records.Created, c => c.Values["name"] == "new");
        Assert.Empty(world.Incidents.Observations);

        // The first import resumes and completes; K1 is in the ledger once, as the first import's record.
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(first)).ImportJobState);
        Assert.Single(world.Records.Created, c => c.Values["name"] == "row-1");
        Assert.Equal(3, Entries(world, first).Count);
    }

    [Fact]
    public async Task M2TheSweeperStagesTheLedgerEntriesOfAnOpenJobWhoseStepCrashedWithoutChangingTheJob()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(3));
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        var committed = world.Authority.Authorizations.Single().Items.Single(i => i.FirstHeadUnderImport).Approved.FormRecordId;

        // The process died inside a step: the lease stays behind, unreleased, and expires.
        var job = Job(world, jobId);
        job.JobLeaseOwnerText = "crashed-step-owner";
        job.JobLeaseExpiresOn = world.Clock.GetUtcNow().AddSeconds(world.Options.LeaseSeconds);
        var revision = job.ImportJobRevision;
        var state = job.ImportJobState;

        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).OpenJobLedgersStaged); // the lease has not expired yet
        Assert.Empty(Entries(world, jobId));

        world.Clock.Advance(TimeSpan.FromMinutes(3));
        var created = world.Records.Created.Count;
        var swept = await world.Sweeper.SweepAsync(Ct);

        Assert.Equal(1, swept.OpenJobLedgersStaged);
        Assert.Equal(committed, Assert.Single(Entries(world, jobId)).FormRecordId);
        Assert.Single(Entries(world, jobId, ImportDuplicateKeyKinds.SourceDigest));
        job = Job(world, jobId);
        Assert.Equal(state, job.ImportJobState); // not ended, not changed
        Assert.Equal(revision, job.ImportJobRevision);
        Assert.Null(job.LedgerReconciledOn);
        Assert.Null(job.JobLeaseOwnerText); // the crashed owner's lease is released, so the next sweep does not take the job again
        Assert.Equal(created, world.Records.Created.Count);
        Assert.Contains("Evidence", world.Authority.Calls);
        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).OpenJobLedgersStaged);

        // The importer's next step continues unchanged.
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(jobId)).ImportJobState);
        Assert.Equal(3, Entries(world, jobId).Count);
    }

    // ------------------------------------------------------------------ M3: the sweeper's reconciliation

    /// <summary>A terminal job that ended without readable evidence after its first record committed (ledger not reconciled).</summary>
    private static async Task<Guid> UnreconciledAsync(C13ImportWorld world, string prefix, string key)
    {
        var jobId = await ApprovedAsync(world, Keyed(prefix, 2), key);
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        var job = Job(world, jobId);
        await world.Reconciler.FinalizeAsync(Importer, jobId, job.TenantId, job.RequestedByUserId, [], ImportJobStates.Failed, ImportErrorCodes.AuthorityUnavailable, Ct);
        Assert.Null(Job(world, jobId).LedgerReconciledOn);
        return jobId;
    }

    /// <remarks>
    /// Third AI review minor 4 changed the second half: an integrity failure is not an outage, so the broken job's reconciliation is marked
    /// stopped with its first (counted) attempt and its one incident; it leaves the queue instead of being retried with an incident every sweep.
    /// </remarks>
    [Fact]
    public async Task M3AJobThatKeepsFailingIsCountedRecordsTheIncidentAndNeverBlocksTheOthers()
    {
        var world = new C13ImportWorld(new ImportOptions { SweepBatchSize = 1 });
        var broken = await UnreconciledAsync(world, "x", "import-key-0001");
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        var healthy = await UnreconciledAsync(world, "y", "import-key-0002");

        // A database administrator removed a stored MAC of the job that ended first (minor 1: the frozen count no longer matches).
        var row = world.Store.Rows.First(r => r.ImportJobId == broken && r.RowNumber == 2);
        row.SourceKeyMacHex = null;
        row.DuplicateMacKeyVersion = null;

        var first = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(0, first.LedgerReconciledJobs);
        Assert.Equal(0, first.EvidenceReconciliationFailures);
        Assert.Equal(1, first.EvidenceReconciliationsStopped);
        Assert.Equal(1, first.OutcomesReconciledJobs); // its outcomes came from the evidence before the ledger evidence was found broken
        Assert.Equal(1, Job(world, broken).EvidenceReconciliationAttemptCount);
        Assert.NotNull(Job(world, broken).EvidenceReconciliationAttemptedOn);
        Assert.NotNull(Job(world, broken).EvidenceReconciliationStoppedOn);
        var incident = Assert.Single(world.Incidents.Observations);
        Assert.Equal(SecurityIncidentTypes.ConfirmedIntegrityMismatch, incident.IncidentTypeName);
        Assert.Equal(ImportSweeperService.DetectionSource, incident.DetectionSourceName);
        Assert.Equal(ImportErrorCodes.DigestMismatch, incident.VerificationErrorCode);
        Assert.Empty(Entries(world, broken));

        // The next sweep takes the job never attempted first, although it ended later.
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).LedgerReconciledJobs);
        Assert.NotNull(Job(world, healthy).LedgerReconciledOn);
        Assert.Single(Entries(world, healthy));

        // The broken job is not retried: no further attempt, no further incident; its ledger stays unreconciled.
        var third = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(0, third.EvidenceReconciliationFailures);
        Assert.Equal(0, third.EvidenceReconciliationsStopped);
        Assert.Equal(1, Job(world, broken).EvidenceReconciliationAttemptCount);
        Assert.Null(Job(world, broken).LedgerReconciledOn);
        Assert.Single(world.Incidents.Observations);

        // An unreconciled job's approved rows keep counting as possible commits for other imports of the keys (fail closed); fourth AI review
        // F5: since its reconciliation stopped, the yield says so (a security administrator resolves it), not that the other import may finish.
        var later = await ApprovedAsync(world, C13ImportWorld.Csv("name,amount,due,status,key", "again,9,2026-02-01,open,xK1"), "import-key-0003");
        var done = await world.RunToEndAsync(later);
        Assert.Contains(done.RowIssues, r => r.Codes.Contains(ImportErrorCodes.DuplicateHeldByStoppedImport));
        Assert.DoesNotContain(done.RowIssues, r => r.Codes.Contains(ImportErrorCodes.DuplicateInActiveImport));
    }

    [Fact]
    public async Task M3ABusyOrganizationLockFailsOneJobsWorkAndTheSweepContinues()
    {
        var world = new C13ImportWorld { OrganizationLockTimeout = TimeSpan.FromMilliseconds(100) };
        var unreconciled = await UnreconciledAsync(world, "x", "import-key-0001");
        var expiring = await ApprovedAsync(world, Keyed("e", 1), "import-key-0002");
        world.Clock.Advance(TimeSpan.FromDays(8));

        // Another process holds the organization's import lock for the whole sweep.
        var holder = await world.Store.BeginScopeAsync(Ct);
        await holder.AcquireImportOrganizationLockAsync(C13ImportWorld.Organization, Ct);
        var busy = await world.Sweeper.SweepAsync(Ct); // IMPORT_BUSY in the expiry and the reconciliation never escapes

        Assert.Equal(0, busy.ExpiredJobs);
        Assert.Equal(1, busy.EvidenceReconciliationFailures);
        Assert.Equal(1, Job(world, unreconciled).EvidenceReconciliationAttemptCount);
        Assert.False(ImportJobStates.IsTerminal(Job(world, expiring).ImportJobState));
        Assert.Equal(1, busy.ErasedJobs); // the unreconciled job's artifacts were still erased in the same sweep (erasure takes no lock)
        Assert.Empty(world.Incidents.Observations);

        await holder.DisposeAsync();
        var free = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, free.ExpiredJobs);
        Assert.Equal(1, free.LedgerReconciledJobs);
        Assert.NotNull(Job(world, unreconciled).LedgerReconciledOn);
        Assert.Single(Entries(world, unreconciled));
    }

    // ------------------------------------------------------------------ minors

    [Fact]
    public async Task Minor1AMacPlantedOnAnUnkeyedRowOrRemovedFromACommittedRowIsDetectedAndTheLedgerIsNotMarkedReconciled()
    {
        // Planted before any creation: the first step stops the job with nothing created.
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,open,K1", "b,2,2026-01-02,open,"));
        Assert.Equal(1, Job(world, jobId).ApprovedKeyedItemCount);
        var unkeyed = world.Store.Rows.Single(r => r.ImportJobId == jobId && r.RowNumber == 2);
        Assert.Null(unkeyed.SourceKeyMacHex);
        unkeyed.SourceKeyMacHex = new string('b', 64);
        unkeyed.DuplicateMacKeyVersion = 1;
        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(423, failed.HttpStatusCode);
        Assert.Equal(ImportErrorCodes.DigestMismatch, Job(world, jobId).LastErrorCode);
        Assert.Empty(world.Records.Created);

        // Removed from a committed row after its commit: the cancellation ends the job but does not mark the ledger reconciled; the sweeper
        // records the integrity incident instead of claiming a complete ledger.
        var other = new C13ImportWorld();
        var second = await ApprovedAsync(other, C13ImportWorld.StandardCsv(2));
        other.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(other, second));
        var committedRow = other.Store.Rows.Single(r => r.ImportJobId == second && r.RowNumber == 1);
        committedRow.SourceKeyMacHex = null;
        committedRow.DuplicateMacKeyVersion = null;
        Assert.Equal(ImportJobStates.Cancelled, (await other.Execution.CancelAsync(Importer, second, Ct)).ImportJobState);
        Assert.Null(Job(other, second).LedgerReconciledOn);
        Assert.Equal(0, (await other.Sweeper.SweepAsync(Ct)).LedgerReconciledJobs);
        Assert.Contains(other.Incidents.Observations, o => o.DetectionSourceName == ImportSweeperService.DetectionSource && o.VerificationErrorCode == ImportErrorCodes.DigestMismatch);
    }

    [Fact]
    public async Task Minor1TheKeyedItemCountIsFrozenWithTheApproval()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2));
        Assert.Equal(2, Job(world, jobId).ApprovedKeyedItemCount);
        await using var scope = await world.Store.BeginScopeAsync(Ct);
        var tracked = await scope.FindImportJobAsync(C13ImportWorld.Organization, C13ImportWorld.Importer, jobId, Ct);
        tracked!.ApprovedKeyedItemCount = 3;
        ImportJobLifecycle.Touch(tracked, world.Clock.GetUtcNow());
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CommitAsync(Ct));
        Assert.Contains("APPROVAL_BINDING_IMMUTABLE", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Minor2AnEmptyMacKeyListAfterApprovalFailsClosed()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2));
        world.Store.MacKeys.Clear(); // removed outside the runtime role (insert-only for it)

        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));

        Assert.Equal(423, failed.HttpStatusCode);
        Assert.Equal(ImportErrorCodes.DigestMismatch, Job(world, jobId).LastErrorCode);
        Assert.Empty(world.Records.Created);
        Assert.Empty(world.Authority.Registrations);
    }

    [Fact]
    public async Task Minor3AnItemWithoutASourceKeyWritesTheSourceDigestEntryAtItsCommit()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,open,", "b,2,2026-01-02,open,K2"));
        bool? digestBeforeSecondCommit = null;
        world.Records.DuringNext = _ =>
        {
            world.Records.DuringNext = _ =>
            {
                digestBeforeSecondCommit = Entries(world, jobId, ImportDuplicateKeyKinds.SourceDigest).Count == 1;
                return null;
            };
            return null;
        };

        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(jobId)).ImportJobState);
        Assert.True(digestBeforeSecondCommit);
        Assert.Single(Entries(world, jobId));
    }

    [Fact]
    public async Task Minor5TheMacsOfRowsThatDidNotCommitAreClearedAfterErasureOnlyOnceTheLedgerIsReconciled()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(3));
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        await world.Execution.CancelAsync(Importer, jobId, Ct);
        Assert.NotNull(Job(world, jobId).LedgerReconciledOn);
        Assert.Equal(3, world.Store.Rows.Count(r => r.ImportJobId == jobId && r.SourceKeyMacHex is not null));

        // Before erasure the guard refuses clearing a MAC.
        await using (var scope = await world.Store.BeginScopeAsync(Ct))
        {
            var rows = await scope.GetImportJobRowsAsync(jobId, Ct);
            var uncommitted = rows.First(r => r.RowOutcomeCode != ImportRowOutcomes.Committed);
            Assert.Contains(uncommitted.RowOutcomeCode, ImportRowOutcomes.FinalNotCommitted);
            uncommitted.SourceKeyMacHex = null;
            uncommitted.DuplicateMacKeyVersion = null;
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CommitAsync(Ct));
        }

        world.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).ErasedJobs);

        var after = world.Store.Rows.Where(r => r.ImportJobId == jobId).ToList();
        Assert.NotNull(Assert.Single(after, r => r.RowOutcomeCode == ImportRowOutcomes.Committed).SourceKeyMacHex);
        Assert.All(after.Where(r => r.RowOutcomeCode != ImportRowOutcomes.Committed), r => Assert.Null(r.SourceKeyMacHex));
        Assert.Single(Entries(world, jobId)); // the ledger is unchanged

        // A committed row's MAC can never be cleared.
        await using (var scope = await world.Store.BeginScopeAsync(Ct))
        {
            var committed = (await scope.GetImportJobRowsAsync(jobId, Ct)).Single(r => r.RowOutcomeCode == ImportRowOutcomes.Committed);
            committed.SourceKeyMacHex = null;
            committed.DuplicateMacKeyVersion = null;
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CommitAsync(Ct));
        }
    }

    // ------------------------------------------------------------------ an unauthenticated import-duplicate-mac key (coordinator item)

    private static void TamperMacKey(C13ImportWorld world) => world.Store.MacKeys.Single().WrappedMacKeyBytes[^1] ^= 0x5A;

    [Fact]
    public async Task ATamperedMacKeyAtApprovalIsAnIntegrityFailureBeforeTheAuthorityIsAsked()
    {
        var world = new C13ImportWorld();
        await ApprovedAsync(world, C13ImportWorld.StandardCsv(1)); // creates key version 1
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(1, "other"), C13ImportWorld.StandardCsvMapping(duplicates: true), "import-key-0002");
        TamperMacKey(world);
        var approvals = world.Authority.Calls.Count(c => c == "Approve");

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.ApproveAsync(job.ImportJobId));

        Assert.Equal(423, refused.HttpStatusCode);
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", refused.ErrorCode);
        Assert.Equal(approvals, world.Authority.Calls.Count(c => c == "Approve"));
        Assert.Single(world.Authority.Authorizations); // nothing bound for the second job
        var stored = Job(world, job.ImportJobId);
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal(ImportErrorCodes.DuplicateMacKeyTampered, stored.LastErrorCode);
        Assert.Null(stored.AuthorityImportAuthorizationId);
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.VerificationErrorCode == ImportErrorCodes.DuplicateMacKeyTampered);
    }

    [Fact]
    public async Task ATamperedMacKeyInAStepStopsTheJobAsAnIntegrityFailureWithNothingCreated()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2));
        TamperMacKey(world);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));

        Assert.Equal(423, refused.HttpStatusCode);
        var stored = Job(world, jobId);
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState); // not Paused: not a retryable outage
        Assert.Equal(ImportErrorCodes.DuplicateMacKeyTampered, stored.LastErrorCode);
        Assert.Empty(world.Records.Created);
        Assert.Empty(world.Authority.Registrations);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.DuplicateMacKeyTampered);
    }

    [Fact]
    public async Task ATamperedMacKeyAtTheDryRunIsAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        await ApprovedAsync(world, C13ImportWorld.StandardCsv(1));
        TamperMacKey(world);
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(1, "other"), key: "import-key-0002");
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping(duplicates: true));

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));

        Assert.Equal(423, refused.HttpStatusCode);
        Assert.Equal(ImportJobStates.Failed, Job(world, job.ImportJobId).ImportJobState);
        Assert.Equal(ImportErrorCodes.DuplicateMacKeyTampered, Job(world, job.ImportJobId).LastErrorCode);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.DuplicateMacKeyTampered);
    }
}
