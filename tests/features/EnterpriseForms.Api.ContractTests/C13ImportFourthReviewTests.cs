using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, fourth AI review of the Import Center (WP-0 §3.9, §3.14; one Claude Code subagent, not an independent human review):
/// <list type="bullet">
/// <item>F1: a row whose create path refused after the Authority committed its record is never invisible to another import's duplicate
/// check: the refusal reads the item's Authority evidence under the organization's import lock and records a commit (with its ledger entry)
/// when there is one, and a data error that is not a yield still holds its key for other imports while its import is open or unreconciled.</item>
/// <item>F2: the approval's yield check computes each keyed item's MAC under every retained key version, as the commit check does.</item>
/// <item>F3: the total order compares approval times at storage precision (microseconds), whether read back or still in memory.</item>
/// <item>F4: the late correction never counts more items than the job approved (Invalid and Excluded rows never become committed).</item>
/// <item>F5: a key held by an import whose reconciliation stopped yields with its own code (a security administrator resolves it).</item>
/// <item>F6: the yield loads only the yielding row. F7: an unexpected sweeper failure is reported per job with its exception type name.</item>
/// </list>
/// </summary>
public sealed class C13ImportFourthReviewTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static ImportJob Job(C13ImportWorld world, Guid jobId) => world.Store.Jobs.Single(j => j.ImportJobId == jobId);

    private static Task<ImportJobResponse> AdvanceAsync(C13ImportWorld world, Guid jobId) => world.Execution.AdvanceAsync(Importer, jobId, new AdvanceImportRequest(), Ct);

    private static async Task<Guid> ApprovedAsync(C13ImportWorld world, byte[] source, string key, bool duplicates = true)
    {
        var job = await world.DryRunAsync(source, C13ImportWorld.StandardCsvMapping(duplicates), key);
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        await world.ApproveAsync(job.ImportJobId);
        return job.ImportJobId;
    }

    private static byte[] Rows(params (string Name, string Key)[] rows) =>
        C13ImportWorld.Csv([.. Enumerable.Repeat("name,amount,due,status,key", 1), .. rows.Select((r, i) => $"{r.Name},{i + 1},2026-01-0{i + 1},open,{r.Key}")]);

    private static ImportJobRow Row(C13ImportWorld world, Guid jobId, int rowNumber) => world.Store.Rows.Single(r => r.ImportJobId == jobId && r.RowNumber == rowNumber);

    private static List<string> Codes(C13ImportWorld world, Guid jobId, int rowNumber) => [.. ImportRowIssues.Parse(Row(world, jobId, rowNumber).RowIssueCodesJson).Codes];

    // ------------------------------------------------------------------ F1: a refused create path that committed

    [Fact]
    public async Task F1ARefusalAfterTheAuthorityCommittedIsRecordedCommittedWithItsLedgerEntryBeforeTheLockIsReleased()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("b-shared", "K1")), "import-key-0001");
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0002");

        // The first import's create path commits K1 at the Authority and then answers a 4xx (for example a read-back refusal).
        world.Records.CrashAfterNext = new BusinessException("NOT_FOUND", 404, "refused after the commit");
        await AdvanceAsync(world, first);
        var firstRow = (Row(world, first, 1).RowOutcomeCode, world.Store.DuplicateKeys.Count(k => k.ImportJobId == first && k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey));

        // The second import runs before the first one's next step: it never creates a second record for K1.
        var done = await world.RunToEndAsync(second);
        Assert.Single(world.Records.Created);
        Assert.Equal("b-shared", world.Records.Created.Single().Values["name"]);
        Assert.Equal(0, done.CommittedItemCount);

        // The refusal was recorded as the commit it is, with its ledger entry, under the lock: the second import met the ledger entry.
        Assert.Equal((ImportRowOutcomes.Committed, 1), firstRow);
        Assert.Contains(ImportErrorCodes.DuplicateDetectedAtCommit, Codes(world, second, 1));
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(first)).ImportJobState);
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task F1ARefusedDataErrorWhoseEvidenceCannotBeReadStillHoldsItsKeyForOtherImports()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("b-shared", "K1")), "import-key-0001");
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0002");

        // As above, but the Authority's evidence cannot be read at the refusal: the row stays a data error with the create path's code.
        world.Records.DuringNext = _ =>
        {
            world.Authority.FailNextEvidence = 1;
            return null;
        };
        world.Records.CrashAfterNext = new BusinessException("NOT_FOUND", 404, "refused after the commit");
        await AdvanceAsync(world, first);
        world.Authority.FailNextEvidence = 0;
        Assert.Equal(ImportRowOutcomes.DataError, Row(world, first, 1).RowOutcomeCode);
        Assert.Contains("NOT_FOUND", Codes(world, first, 1));
        Assert.DoesNotContain(world.Store.DuplicateKeys, k => k.ImportJobId == first && k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey);

        // The second import yields to that data error (it may hold a commit) instead of creating a second record for K1.
        var done = await world.RunToEndAsync(second);
        Assert.Single(world.Records.Created);
        Assert.Equal(0, done.CommittedItemCount);
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, Codes(world, second, 1));

        // The first import's end derives the commit from the evidence and writes its ledger entry.
        var firstDone = await world.RunToEndAsync(first);
        Assert.Equal(1, firstDone.CommittedItemCount);
        Assert.Single(world.Store.DuplicateKeys, k => k.ImportJobId == first && k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey);
        Assert.Single(world.Records.Created);
    }

    // ------------------------------------------------------------------ F1 (a): only a yield is not a holder

    [Fact]
    public void F1OnlyADataErrorWithADuplicateYieldCodeIsAYield()
    {
        static string Issues(params string[] codes) => ImportRowIssues.From(codes.Select(c => new ImportIssue(c))).Serialize()!;
        Assert.True(ImportErrorCodes.IsDuplicateYield(ImportRowOutcomes.DataError, Issues(ImportErrorCodes.DuplicateInActiveImport)));
        Assert.True(ImportErrorCodes.IsDuplicateYield(ImportRowOutcomes.DataError, Issues(ImportErrorCodes.DuplicateDetectedAtCommit)));
        Assert.True(ImportErrorCodes.IsDuplicateYield(ImportRowOutcomes.DataError, Issues(ImportErrorCodes.DuplicateHeldByStoppedImport)));
        Assert.False(ImportErrorCodes.IsDuplicateYield(ImportRowOutcomes.DataError, Issues("NOT_FOUND")));
        Assert.False(ImportErrorCodes.IsDuplicateYield(ImportRowOutcomes.DataError, null));
        Assert.False(ImportErrorCodes.IsDuplicateYield(ImportRowOutcomes.NotStarted, Issues(ImportErrorCodes.DuplicateInActiveImport)));
        Assert.DoesNotContain(ImportRowOutcomes.DataError, ImportRowOutcomes.NeverCommitted);

        // A data error that is not a yield is always yielded to, whatever the order of the two imports (it may hold a commit).
        var at = DateTimeOffset.UnixEpoch;
        Assert.True(ImportExecutionService.MustYieldTo(at, Guid.CreateVersion7(), new ImportLedgerMacHolder(Guid.CreateVersion7(), at.AddDays(1), true, ImportRowOutcomes.DataError, 1, new string('0', 64))));
    }

    // ------------------------------------------------------------------ F2: every retained key version at approval

    [Fact]
    public async Task F2AnApprovalYieldsToALaterVisibleImportWhoseMacIsUnderAnotherKeyVersion()
    {
        var world = new C13ImportWorld();
        var earlier = await world.DryRunAsync(Rows(("a-shared", "K1"), ("a-own", "KA")), C13ImportWorld.StandardCsvMapping(duplicates: true), "import-key-0001");
        var later = await world.DryRunAsync(Rows(("b-shared", "K1")), C13ImportWorld.StandardCsvMapping(duplicates: true), "import-key-0002");

        // The earlier import's MACs are computed under key version 1. While it is being approved at the Authority, a MAC key version 2 is
        // added, and the later import is approved under it, commits K1 at the Authority and crashes before its row and ledger entry exist.
        world.Authority.DuringNextApproval = () =>
        {
            var macKey = new byte[32];
            System.Security.Cryptography.RandomNumberGenerator.Fill(macKey);
            var wrapped = world.Cipher.WrapDuplicateMacKeyAsync(C13ImportWorld.Organization, macKey, Ct).GetAwaiter().GetResult();
            world.Store.MacKeys.Add(new ImportDuplicateMacKey { ImportDuplicateMacKeyId = Guid.CreateVersion7(), TenantId = C13ImportWorld.Organization, DuplicateMacKeyVersion = 2, WrappedMacKeyBytes = wrapped.WrappedKeyBytes, MacKeyReference = wrapped.KeyReference });
            world.Clock.Advance(TimeSpan.FromMinutes(1));
            world.ApproveAsync(later.ImportJobId).GetAwaiter().GetResult();
            world.Records.CrashAfterNext = new HttpRequestException("connection lost");
            Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, later.ImportJobId)).GetAwaiter().GetResult();
            world.Clock.Advance(TimeSpan.FromMinutes(-1));
        };
        await world.ApproveAsync(earlier.ImportJobId);
        Assert.Equal(1, Row(world, earlier.ImportJobId, 1).DuplicateMacKeyVersion);
        Assert.Equal(2, Row(world, later.ImportJobId, 1).DuplicateMacKeyVersion);
        Assert.True(ImportExecutionService.Precedes(Job(world, earlier.ImportJobId).ApprovedOn, earlier.ImportJobId, Job(world, later.ImportJobId).ApprovedOn, later.ImportJobId));

        // The earlier approval found the later import's row under version 2 and yielded K1 to it.
        Assert.Equal(ImportRowOutcomes.DataError, Row(world, earlier.ImportJobId, 1).RowOutcomeCode);
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, Codes(world, earlier.ImportJobId, 1));
        world.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await world.RunToEndAsync(earlier.ImportJobId)).CommittedItemCount);
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(later.ImportJobId)).ImportJobState);
        Assert.Single(world.Records.Created, c => c.Values["name"] is "a-shared" or "b-shared");
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ F3: the order at storage precision

    [Fact]
    public void F3TwoApprovalsInOneMicrosecondAreOrderedByJobIdWhetherReadBackOrInMemory()
    {
        var stored = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero); // a whole microsecond, as PostgreSQL holds it
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var (a, b) = first.CompareTo(second) < 0 ? (first, second) : (second, first);
        foreach (var inMemory in new[] { stored.AddTicks(3), stored.AddTicks(9) })
        {
            // Job a evaluates with its approval time still in memory (100 ns ticks), job b with the value read back from the database; both
            // holders' times come from the database. Exactly one yields: the later in (time at microseconds, job id), here b.
            var aYields = ImportExecutionService.MustYieldTo(inMemory, a, new ImportLedgerMacHolder(b, stored, true, ImportRowOutcomes.Valid, 1, new string('0', 64)));
            var bYields = ImportExecutionService.MustYieldTo(stored, b, new ImportLedgerMacHolder(a, stored, true, ImportRowOutcomes.Valid, 1, new string('0', 64)));
            Assert.False(aYields);
            Assert.True(bYields);
            Assert.Equal(stored, ImportExecutionService.StoredPrecision(inMemory));
        }

        Assert.True(ImportExecutionService.Precedes(stored.AddTicks(9), a, stored.AddTicks(10), b));
        Assert.False(ImportExecutionService.Precedes(stored.AddTicks(10), a, stored.AddTicks(9), b));
    }

    [Fact]
    public async Task F3TheStoredApprovalTimeHasStoragePrecision()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(Rows(("a", "K1")), C13ImportWorld.StandardCsvMapping(duplicates: true));
        var offset = world.Clock.GetUtcNow().UtcTicks % 10;
        world.Clock.Advance(TimeSpan.FromTicks(offset == 0 ? 3 : 10 - offset + 3));
        Assert.NotEqual(0, world.Clock.GetUtcNow().UtcTicks % 10);
        await world.ApproveAsync(job.ImportJobId);
        Assert.Equal(0, Job(world, job.ImportJobId).ApprovedOn!.Value.UtcTicks % 10);
    }

    // ------------------------------------------------------------------ F4: never more than the approved items

    [Fact]
    public async Task F4TheLateCorrectionNeverCountsInvalidOrExcludedRowsAsCommitted()
    {
        var world = new C13ImportWorld();
        var source = C13ImportWorld.Csv("name,amount,due,status,key", "good,1.50,2026-01-02,open,K1", "bad-1,not-a-number,2026-01-03,open,K2", "bad-2,not-a-number,2026-01-04,open,K3");
        var dryRun = await world.DryRunAsync(source, C13ImportWorld.StandardCsvMapping());
        Assert.Equal(ImportJobStates.Validated, dryRun.ImportJobState);
        var jobId = dryRun.ImportJobId;
        await world.ApproveAsync(jobId);
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        world.Authority.Unavailable = true;
        for (var i = 0; i < 10 && !ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState); i++)
        {
            await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        }

        var stopped = Job(world, jobId);
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(stopped));
        Assert.Equal((3, 1), (stopped.ItemCount, stopped.ValidItemCount));

        // Within the item count but beyond the approved count: refused (the guard emulation; the real guard in C13ImportMigrationTests).
        await AssertRefusedAsync(world, jobId, j => { j.OutcomeEvidenceReadOn = world.Clock.GetUtcNow(); j.CommittedItemCount = 3; j.NotStartedItemCount = 0; }, "IMPORT_JOB_TERMINAL");
        await AssertRefusedAsync(world, jobId, j => { j.OutcomeEvidenceReadOn = world.Clock.GetUtcNow(); j.CommittedItemCount = 2; j.NotStartedItemCount = 0; }, "IMPORT_JOB_TERMINAL");

        // The legitimate correction (the one approved item committed) is still made.
        world.Authority.Unavailable = false;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);
        Assert.Equal(1, Job(world, jobId).CommittedItemCount);
    }

    private static async Task AssertRefusedAsync(C13ImportWorld world, Guid jobId, Action<ImportJob> rewrite, string code)
    {
        await using var scope = await world.Store.BeginScopeAsync(Ct);
        var job = (await scope.FindImportJobAsync(C13ImportWorld.Organization, C13ImportWorld.Importer, jobId, Ct))!;
        rewrite(job);
        ImportJobLifecycle.Touch(job, world.Clock.GetUtcNow());
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CommitAsync(Ct));
        Assert.StartsWith(code, refused.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ F6: the yield loads one row

    [Fact]
    public async Task F6TheYieldLoadsOnlyTheYieldingRow()
    {
        var world = new C13ImportWorld();
        var earlier = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        var later = await ApprovedAsync(world, Rows(("b-shared", "K1"), ("b-own", "KB")), "import-key-0002");

        // The later import's step meets the earlier import's open row and yields K1: after the holder lookup, only that row is loaded.
        var calls = new List<string>();
        world.Store.BeforeCall = (method, _) =>
        {
            calls.Add(method);
            return null;
        };
        await AdvanceAsync(world, later);
        world.Store.BeforeCall = null;
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, Codes(world, later, 1));
        var lookup = calls.IndexOf(nameof(IBusinessScope.FindImportRowsHoldingLedgerMacAsync));
        Assert.True(lookup >= 0);
        var afterLookup = calls.Skip(lookup + 1).TakeWhile(c => c != nameof(IBusinessScope.CommitAsync)).ToList();
        Assert.Equal([nameof(IBusinessScope.FindImportJobRowAsync)], afterLookup);
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(earlier)).ImportJobState);
    }

    // ------------------------------------------------------------------ F7: unexpected sweeper failures by job and type

    [Fact]
    public async Task F7AnUnexpectedSweeperFailureIsReportedWithItsJobPhaseAndExceptionTypeOnly()
    {
        var world = new C13ImportWorld();
        var failing = await ApprovedAsync(world, C13ImportWorld.StandardCsv(1, "f"), "import-key-0001", duplicates: false);
        var healthy = await ApprovedAsync(world, C13ImportWorld.StandardCsv(1, "h"), "import-key-0002", duplicates: false);
        world.Clock.Advance(TimeSpan.FromHours(25));
        world.Store.JobCommitFault = j => j.ImportJobId == failing && ImportJobStates.IsTerminal(j.ImportJobState) ? new InvalidOperationException("payload that must not be logged") : null;

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.UnexpectedJobFailures);
        var failure = Assert.Single(swept.UnexpectedFailures!);
        Assert.Equal(new ImportSweepUnexpectedFailure(failing, ImportSweepPhases.Expiry, nameof(InvalidOperationException)), failure);
        Assert.Equal(ImportJobStates.Failed, Job(world, healthy).ImportJobState);

        // An expected failure (a store failure) is counted but not reported as unexpected.
        world.Store.JobCommitFault = j => j.ImportJobId == failing && ImportJobStates.IsTerminal(j.ImportJobState) ? new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("conflict") : null;
        var again = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, again.ExpiryFailures);
        Assert.Empty(again.UnexpectedFailures!);
    }
}
