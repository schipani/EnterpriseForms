using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.SecurityOperations;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, third AI review of the Import Center (WP-0 §3.9, §3.12, §3.14; one Claude Code subagent, not an independent human review):
/// <list type="bullet">
/// <item>M-A: the erasure's final update loads the job before it checks the parts, so a late outcome correction that writes a report between
/// them never leaves that report alive on an erased job (the job revision fences it), and an erased job serves no report.</item>
/// <item>M-B: a store failure of one job (a concurrency conflict on the job revision, a guard refusal, a lost connection) or an unexpected
/// exception never ends the sweep: the other jobs are expired, reconciled and erased, and the failing job is counted.</item>
/// <item>M-C: two imports of one source key yield deterministically (approval time, then job id), so exactly one imports it whatever order
/// their steps run in, and an approval that became visible after a later import's yields to it.</item>
/// <item>Minors 3, 4 and 6: a data error the evidence shows committed is corrected to committed; an evidence integrity failure stops the job's
/// reconciliation once (one incident) and says the outcomes are not corrected automatically; evidence with a count other than the approved
/// count is not complete.</item>
/// </list>
/// </summary>
public sealed class C13ImportThirdReviewTests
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

    /// <summary>An approved job that ends Failed without readable evidence (the outcomes stay provisional, the artifacts exist).</summary>
    private static async Task<Guid> ProvisionalAsync(C13ImportWorld world, string key, string prefix = "row")
    {
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2, prefix), key, duplicates: false);
        var job = Job(world, jobId);
        await world.Reconciler.FinalizeAsync(Importer, jobId, job.TenantId, job.RequestedByUserId, [], ImportJobStates.Failed, ImportErrorCodes.AuthorityUnavailable, Ct);
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(Job(world, jobId)));
        return jobId;
    }

    /// <summary>A sweeper over the same world that only reconciles (its 30-day retention keeps it from erasing what the test sweeper erases).</summary>
    private static ImportSweeperService ReconcilingSweeper(C13ImportWorld world) =>
        new(world.Store, world.Authority, world.Reconciler, world.Sources, world.Incidents, world.Clock, new ImportOptions { ArtifactRetentionDays = 30 });

    private static bool AllPartsPurged(C13ImportWorld world, Guid jobId) => world.Store.Parts.Where(p => p.ImportJobId == jobId).All(p => p.PartPurgedOn is not null);

    // ------------------------------------------------------------------ M-A: the erasure and a concurrent late correction

    [Fact]
    public async Task MAACorrectionCommittedBetweenTheErasuresJobLoadAndItsPartCheckKeepsTheJobUnerasedUntilItsReportIsErased()
    {
        var world = new C13ImportWorld();
        var jobId = await ProvisionalAsync(world, "import-key-0001");
        world.Clock.Advance(TimeSpan.FromDays(8));
        world.Authority.Unavailable = true; // this sweeper's reconciliation fails; its erasure runs
        var second = ReconcilingSweeper(world);
        var interleaved = false;

        // A second sweeper's late correction runs right after this erasure's final job load: it writes the corrected report and commits.
        world.Store.BeforeCall = (method, args) => method == nameof(IBusinessScope.FindImportJobAsync) && (Guid)args[2]! == jobId && !interleaved && AllPartsPurged(world, jobId)
            && Job(world, jobId).ArtifactsErasedOn is null
            ? async () =>
            {
                interleaved = true;
                world.Authority.Unavailable = false;
                Assert.Equal(1, (await second.SweepAsync(Ct)).OutcomesReconciledJobs);
            }
            : null;

        var swept = await world.Sweeper.SweepAsync(Ct);
        world.Store.BeforeCall = null;
        Assert.True(interleaved);
        Assert.Equal(0, swept.ErasedJobs);
        Assert.Equal(1, swept.ErasureFailures);
        var job = Job(world, jobId);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.Null(job.ArtifactsErasedOn); // never marked erased while the corrected report keeps its wrapped key
        var report = Assert.Single(world.Store.Parts, p => p.ImportJobId == jobId && p.PartPurgedOn is null);
        Assert.Equal(ImportPartKinds.Report, report.PartContentKindName);
        Assert.NotNull(report.WrappedDataKeyBytes);

        // The next sweep erases that report first, then the job; no report is served afterwards.
        var next = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, next.ErasedJobs);
        Assert.NotNull(Job(world, jobId).ArtifactsErasedOn);
        Assert.All(world.Store.Parts.Where(p => p.ImportJobId == jobId), p => Assert.Null(p.WrappedDataKeyBytes));
        Assert.Equal(ImportErrorCodes.ReportNotReady, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.DownloadReportAsync(Importer, jobId, ImportReportKinds.Execution, Ct))).ErrorCode);
    }

    [Fact]
    public async Task MAACorrectionCommittedAfterTheErasuresPartCheckFencesTheErasureOnTheJobRevision()
    {
        var world = new C13ImportWorld();
        var jobId = await ProvisionalAsync(world, "import-key-0001");
        world.Clock.Advance(TimeSpan.FromDays(8));
        world.Authority.Unavailable = true;
        var second = ReconcilingSweeper(world);
        var interleaved = false;

        // The second sweeper's correction commits after this erasure checked the parts and before it commits its job update.
        world.Store.BeforeCall = (method, _) => method == nameof(IBusinessScope.CommitAsync) && !interleaved && AllPartsPurged(world, jobId) && Job(world, jobId) is { ArtifactsErasedOn: null, OutcomeEvidenceReadOn: null }
            ? async () =>
            {
                interleaved = true;
                world.Authority.Unavailable = false;
                Assert.Equal(1, (await second.SweepAsync(Ct)).OutcomesReconciledJobs);
            }
            : null;

        var swept = await world.Sweeper.SweepAsync(Ct);
        world.Store.BeforeCall = null;
        Assert.True(interleaved);
        Assert.Equal(0, swept.ErasedJobs);
        Assert.Equal(1, swept.ErasureFailures); // the stale job update lost (a concurrency conflict), confined to the job
        Assert.Equal(0, swept.UnexpectedJobFailures);
        Assert.Null(Job(world, jobId).ArtifactsErasedOn);
        Assert.Single(world.Store.Parts, p => p.ImportJobId == jobId && p.PartPurgedOn is null);

        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).ErasedJobs);
        Assert.True(AllPartsPurged(world, jobId));
    }

    [Fact]
    public async Task MAAnErasedJobServesNoReportEvenWithAPartLeft()
    {
        var world = new C13ImportWorld();
        var done = await world.ImportCsvAsync(2);
        world.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).ErasedJobs);

        // Defence in depth: a report part left unpurged on an erased job (whatever left it) is neither listed nor served.
        var part = world.Store.Parts.First(p => p.ImportJobId == done.ImportJobId && p.PartContentKindName == ImportPartKinds.Report);
        part.PartPurgedOn = null;
        var response = await world.Jobs.GetAsync(Importer, done.ImportJobId, Ct);
        Assert.Empty(response.AvailableReports);
        Assert.Equal(ImportErrorCodes.ReportNotReady, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.DownloadReportAsync(Importer, done.ImportJobId, ImportReportKinds.Execution, Ct))).ErrorCode);
    }

    // ------------------------------------------------------------------ M-B: one job's store failure never ends the sweep

    public static TheoryData<string> Faults => ["concurrency", "guard", "connection", "unexpected"];

    private static Exception Fault(string kind) => kind switch
    {
        "concurrency" => new DbUpdateConcurrencyException("the import job revision changed"),
        "guard" => new DbUpdateException("an error occurred while saving", new PostgresException("IMPORT_JOB_TERMINAL", "ERROR", "ERROR", "23514")),
        "connection" => new NpgsqlException("the connection was lost"),
        _ => new InvalidOperationException("an unexpected failure"),
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task MBAStoreFailureOfOneExpiringJobLeavesTheOthersExpiredAndIsCounted(string kind)
    {
        var world = new C13ImportWorld();
        var failing = await ApprovedAsync(world, C13ImportWorld.StandardCsv(1, "f"), "import-key-0001", duplicates: false);
        var healthy = await ApprovedAsync(world, C13ImportWorld.StandardCsv(1, "h"), "import-key-0002", duplicates: false);
        world.Clock.Advance(TimeSpan.FromHours(25));
        world.Store.JobCommitFault = j => j.ImportJobId == failing && ImportJobStates.IsTerminal(j.ImportJobState) ? Fault(kind) : null;

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        Assert.Equal(1, swept.ExpiryFailures);
        Assert.Equal(kind == "unexpected" ? 1 : 0, swept.UnexpectedJobFailures);
        Assert.Equal(ImportJobStates.Failed, Job(world, healthy).ImportJobState);
        Assert.False(ImportJobStates.IsTerminal(Job(world, failing).ImportJobState));

        world.Store.JobCommitFault = null;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).ExpiredJobs);
        Assert.Equal(ImportJobStates.Failed, Job(world, failing).ImportJobState);
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task MBAStoreFailureOfOneReconciliationLeavesTheOthersReconciledAndCountsTheFailingJob(string kind)
    {
        var world = new C13ImportWorld();
        var failing = await ProvisionalAsync(world, "import-key-0001", "f");
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        var healthy = await ProvisionalAsync(world, "import-key-0002", "h");
        world.Store.JobCommitFault = j => j.ImportJobId == failing && j.OutcomeEvidenceReadOn is not null ? Fault(kind) : null;

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.OutcomesReconciledJobs);
        Assert.Equal(1, swept.EvidenceReconciliationFailures);
        Assert.Equal(kind == "unexpected" ? 1 : 0, swept.UnexpectedJobFailures);
        Assert.NotNull(Job(world, healthy).OutcomeEvidenceReadOn);
        Assert.Null(Job(world, failing).OutcomeEvidenceReadOn);
        Assert.Equal(1, Job(world, failing).EvidenceReconciliationAttemptCount); // counted: it moves behind the jobs attempted less recently

        world.Store.JobCommitFault = null;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);
        Assert.NotNull(Job(world, failing).OutcomeEvidenceReadOn);
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task MBAStoreFailureOfOneErasureLeavesTheOthersErasedAndIsCounted(string kind)
    {
        var world = new C13ImportWorld();
        var failing = (await world.ImportCsvAsync(1, key: "import-key-0001")).ImportJobId;
        var healthy = (await world.ImportCsvAsync(1, key: "import-key-0002")).ImportJobId;
        world.Clock.Advance(TimeSpan.FromDays(8));
        world.Store.JobCommitFault = j => j.ImportJobId == failing && j.ArtifactsErasedOn is not null ? Fault(kind) : null;

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ErasedJobs);
        Assert.Equal(1, swept.ErasureFailures);
        Assert.Equal(kind == "unexpected" ? 1 : 0, swept.UnexpectedJobFailures);
        Assert.NotNull(Job(world, healthy).ArtifactsErasedOn);
        Assert.Null(Job(world, failing).ArtifactsErasedOn);

        world.Store.JobCommitFault = null;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).ErasedJobs);
        Assert.NotNull(Job(world, failing).ArtifactsErasedOn);
    }

    [Fact]
    public void MBStoreFailuresAreRecognisedByTypeName()
    {
        Assert.True(ImportSweeperService.IsStoreFailure(new DbUpdateConcurrencyException("x")));
        Assert.True(ImportSweeperService.IsStoreFailure(new DbUpdateException("x")));
        Assert.True(ImportSweeperService.IsStoreFailure(new PostgresException("x", "ERROR", "ERROR", "23514")));
        Assert.True(ImportSweeperService.IsStoreFailure(new NpgsqlException("x")));
        Assert.False(ImportSweeperService.IsStoreFailure(new InvalidOperationException("x")));
        Assert.True(ImportSweeperService.IsExpectedJobFailure(new DbUpdateConcurrencyException("x")));
        Assert.False(ImportSweeperService.IsExpectedJobFailure(new InvalidOperationException("x")));
    }

    // ------------------------------------------------------------------ M-C: a deterministic yield between two imports of one key

    private static byte[] Rows(params (string Name, string Key)[] rows) =>
        C13ImportWorld.Csv([.. Enumerable.Repeat("name,amount,due,status,key", 1), .. rows.Select((r, i) => $"{r.Name},{i + 1},2026-01-0{i + 1},open,{r.Key}")]);

    private static async Task RunAlternatelyAsync(C13ImportWorld world, params Guid[] order)
    {
        for (var round = 0; round < 100 && order.Any(id => !ImportJobStates.IsTerminal(Job(world, id).ImportJobState)); round++)
        {
            foreach (var id in order.Where(id => !ImportJobStates.IsTerminal(Job(world, id).ImportJobState)))
            {
                world.Documents.ProcessPending();
                await AdvanceAsync(world, id);
            }
        }

        Assert.All(order, id => Assert.True(ImportJobStates.IsTerminal(Job(world, id).ImportJobState)));
    }

    private static List<string> Codes(C13ImportWorld world, Guid jobId, int rowNumber) =>
        [.. ImportRowIssues.Parse(world.Store.Rows.Single(r => r.ImportJobId == jobId && r.RowNumber == rowNumber).RowIssueCodesJson).Codes];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MCTwoOpenImportsOfOneKeyImportItExactlyOnceInEitherStepOrder(bool earlierStepsFirst)
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 1 });
        var earlier = await ApprovedAsync(world, Rows(("a-shared", "K1"), ("a-own", "KA")), "import-key-0001");
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        var later = await ApprovedAsync(world, Rows(("b-shared", "K1"), ("b-own", "KB")), "import-key-0002");

        await RunAlternatelyAsync(world, earlierStepsFirst ? [earlier, later] : [later, earlier]);

        // Exactly one record for K1, and it is the earlier import's (the later one yields), whichever reached the key first.
        Assert.Single(world.Records.Created, c => c.Values["name"] is "a-shared" or "b-shared");
        Assert.Single(world.Records.Created, c => c.Values["name"] == "a-shared");
        Assert.Single(world.Records.Created, c => c.Values["name"] == "a-own");
        Assert.Single(world.Records.Created, c => c.Values["name"] == "b-own");
        Assert.Equal(ImportRowOutcomes.Committed, world.Store.Rows.Single(r => r.ImportJobId == earlier && r.RowNumber == 1).RowOutcomeCode);
        var yielded = world.Store.Rows.Single(r => r.ImportJobId == later && r.RowNumber == 1);
        Assert.Equal(ImportRowOutcomes.DataError, yielded.RowOutcomeCode);

        // The report says why: the earlier import still had the key in progress, or had committed it by the time the later one reached it.
        Assert.Contains(earlierStepsFirst ? ImportErrorCodes.DuplicateDetectedAtCommit : ImportErrorCodes.DuplicateInActiveImport, Codes(world, later, 1));
        Assert.Equal(ImportJobStates.Completed, Job(world, earlier).ImportJobState);
        Assert.Equal(ImportJobStates.PartiallyCompleted, Job(world, later).ImportJobState);
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task MCAnEarlierApprovedImportDoesNotYieldToALaterOneThatHasNotStarted()
    {
        var world = new C13ImportWorld();
        var earlier = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        var later = await ApprovedAsync(world, Rows(("b-shared", "K1")), "import-key-0002");

        // The earlier import runs to its end while the later one, approved after it, has not started: it imports the key.
        var done = await world.RunToEndAsync(earlier);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(1, done.CommittedItemCount);

        var after = await world.RunToEndAsync(later);
        Assert.Equal(0, after.CommittedItemCount);
        Assert.Contains(ImportErrorCodes.DuplicateDetectedAtCommit, Codes(world, later, 1));
        Assert.Single(world.Records.Created);
        Assert.Equal("a-shared", world.Records.Created.Single().Values["name"]);

        // Sequential the other way: a later import that runs first leaves the key to the earlier one, which imports it afterwards.
        var other = new C13ImportWorld();
        var first = await ApprovedAsync(other, Rows(("a-shared", "K1")), "import-key-0001");
        other.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await ApprovedAsync(other, Rows(("b-shared", "K1")), "import-key-0002");
        Assert.Equal(0, (await other.RunToEndAsync(second)).CommittedItemCount);
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, Codes(other, second, 1));
        Assert.Equal(1, (await other.RunToEndAsync(first)).CommittedItemCount);
        Assert.Equal("a-shared", other.Records.Created.Single().Values["name"]);
    }

    [Fact]
    public async Task MCAnApprovalThatBecameVisibleAfterALaterImportsCommitYieldsTheKeyToIt()
    {
        var world = new C13ImportWorld();
        var earlier = await world.DryRunAsync(Rows(("a-shared", "K1"), ("a-own", "KA")), C13ImportWorld.StandardCsvMapping(duplicates: true), "import-key-0001");
        var later = await world.DryRunAsync(Rows(("b-shared", "K1")), C13ImportWorld.StandardCsvMapping(duplicates: true), "import-key-0002");

        // While the earlier import is being approved at the Authority (its approval time is earlier), the later import is approved, commits K1
        // at the Authority and crashes before its row and ledger entry are written: its check could not see the earlier import's rows yet.
        world.Authority.DuringNextApproval = () =>
        {
            world.Clock.Advance(TimeSpan.FromMinutes(1));
            world.ApproveAsync(later.ImportJobId).GetAwaiter().GetResult();
            world.Records.CrashAfterNext = new HttpRequestException("connection lost");
            Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, later.ImportJobId)).GetAwaiter().GetResult();
            world.Clock.Advance(TimeSpan.FromMinutes(-1));
        };
        await world.ApproveAsync(earlier.ImportJobId);
        Assert.True(ImportExecutionService.Precedes(Job(world, earlier.ImportJobId).ApprovedOn, earlier.ImportJobId, Job(world, later.ImportJobId).ApprovedOn, later.ImportJobId));
        Assert.Equal(ImportRowOutcomes.Valid, world.Store.Rows.Single(r => r.ImportJobId == later.ImportJobId && r.RowNumber == 1).RowOutcomeCode);

        // The earlier approval yields K1 (the later import may hold it), so K1 exists once, as the later import's record.
        var row = world.Store.Rows.Single(r => r.ImportJobId == earlier.ImportJobId && r.RowNumber == 1);
        Assert.Equal(ImportRowOutcomes.DataError, row.RowOutcomeCode);
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, Codes(world, earlier.ImportJobId, 1));
        world.Clock.Advance(TimeSpan.FromMinutes(2)); // past the later import's pacing reservation (taken at the advanced clock)
        var earlierDone = await world.RunToEndAsync(earlier.ImportJobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, earlierDone.ImportJobState);
        Assert.Equal(1, earlierDone.CommittedItemCount);
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(later.ImportJobId)).ImportJobState);
        Assert.Single(world.Records.Created, c => c.Values["name"] is "a-shared" or "b-shared");
        Assert.Single(world.Records.Created, c => c.Values["name"] == "b-shared");
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public void MCOfTwoOpenImportsNotYetRegisteredExactlyOneYields()
    {
        var at = DateTimeOffset.UnixEpoch;
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        foreach (var (aOn, bOn) in new[] { (at, at.AddSeconds(1)), (at.AddSeconds(1), at), (at, at) })
        {
            foreach (var outcome in new[] { ImportRowOutcomes.Valid, ImportRowOutcomes.NotStarted })
            {
                var aYields = ImportExecutionService.MustYieldTo(aOn, a, new ImportLedgerMacHolder(b, bOn, true, outcome, 1, new string('0', 64)));
                var bYields = ImportExecutionService.MustYieldTo(bOn, b, new ImportLedgerMacHolder(a, aOn, true, outcome, 1, new string('0', 64)));
                Assert.NotEqual(aYields, bYields);
            }
        }

        // Always yielded to: a registered or committed row, and any row of an import that ended without a reconciled ledger.
        foreach (var outcome in new[] { ImportRowOutcomes.Committed, ImportRowOutcomes.RegisteredNotCommitted, ImportRowOutcomes.ChangedOutsideImport })
        {
            Assert.True(ImportExecutionService.MustYieldTo(at, a, new ImportLedgerMacHolder(b, at.AddDays(1), true, outcome, 1, new string('0', 64))));
        }

        Assert.True(ImportExecutionService.MustYieldTo(at, a, new ImportLedgerMacHolder(b, at.AddDays(1), false, ImportRowOutcomes.NotStarted, 1, new string('0', 64))));
        Assert.True(ImportExecutionService.MustYieldTo(at, a, new ImportLedgerMacHolder(b, null, true, ImportRowOutcomes.Valid, 1, new string('0', 64)))); // fail closed
    }

    // ------------------------------------------------------------------ minors

    [Fact]
    public async Task Minor3ADataErrorTheEvidenceShowsCommittedBecomesCommittedAtTheLateCorrection()
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 1 });
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2), "import-key-0001", duplicates: false);

        // The create path commits the first record at the Authority and then refuses it (a per-item data error); the Authority then goes
        // down and the failure cap stops the job without readable evidence.
        world.Records.CrashAfterNext = new BusinessException("RECORD_NOT_EDITABLE", 409, "refused after the commit");
        await AdvanceAsync(world, jobId);
        Assert.Equal(ImportRowOutcomes.DataError, world.Store.Rows.Single(r => r.ImportJobId == jobId && r.RowNumber == 1).RowOutcomeCode);
        world.Authority.Unavailable = true;
        for (var i = 0; i < 10 && !ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState); i++)
        {
            await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        }

        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(Job(world, jobId)));
        Assert.Equal(0, Job(world, jobId).CommittedItemCount);
        Assert.Equal(1, Job(world, jobId).NotStartedItemCount);

        // The late correction agrees with the job's end: the record is committed (the guard admits the count moving from failed to committed).
        world.Authority.Unavailable = false;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);
        Assert.Equal(ImportRowOutcomes.Committed, world.Store.Rows.Single(r => r.ImportJobId == jobId && r.RowNumber == 1).RowOutcomeCode);
        var job = Job(world, jobId);
        Assert.Equal(1, job.CommittedItemCount);
        Assert.Equal(1, job.NotStartedItemCount);
        Assert.Equal(0, job.RegisteredOnlyItemCount);
    }

    [Fact]
    public async Task Minor4AnEvidenceIntegrityFailureAtTheStopIsShownAsNotCorrectableAndIsNotRetried()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2), "import-key-0001", duplicates: true);

        // The Authority's evidence names another authorization (a re-pointed binding): the step stops the job, and the stop cannot read it.
        world.Authority.EvidenceRepointed = true;
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", (await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId))).ErrorCode);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Failed, job.ImportJobState);
        Assert.NotNull(job.EvidenceReconciliationStoppedOn);
        var response = await world.Jobs.GetAsync(Importer, jobId, Ct);
        Assert.True(response.OutcomesProvisional);
        Assert.True(response.OutcomesCorrectionStopped);
        var incidents = world.Incidents.Observations.Count;
        Assert.True(incidents >= 1);
        Assert.All(world.Incidents.Observations, o => Assert.Equal(SecurityIncidentTypes.ConfirmedIntegrityMismatch, o.IncidentTypeName));

        // The sweeper does not take it again: no attempt, no further incident; its ledger stays unreconciled (its keys stay blocked).
        world.Authority.EvidenceRepointed = false;
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(0, swept.OutcomesReconciledJobs + swept.EvidenceReconciliationFailures + swept.EvidenceReconciliationsStopped);
        Assert.Equal(0, Job(world, jobId).EvidenceReconciliationAttemptCount);
        Assert.Null(Job(world, jobId).LedgerReconciledOn);
        Assert.Equal(incidents, world.Incidents.Observations.Count);
    }

    [Fact]
    public async Task Minor4AnIntegrityFailureInTheSweepersReconciliationRecordsOneIncidentAndStopsIt()
    {
        var world = new C13ImportWorld();
        var jobId = await ProvisionalAsync(world, "import-key-0001");
        Assert.False((await world.Jobs.GetAsync(Importer, jobId, Ct)).OutcomesCorrectionStopped); // an outage: corrected automatically later

        world.Authority.EvidenceRepointed = true;
        var first = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, first.EvidenceReconciliationsStopped);
        Assert.Equal(0, first.EvidenceReconciliationFailures);
        var incident = Assert.Single(world.Incidents.Observations);
        Assert.Equal(ImportSweeperService.DetectionSource, incident.DetectionSourceName);
        Assert.Equal(ImportErrorCodes.AuthorizationRepointed, incident.VerificationErrorCode);
        Assert.NotNull(Job(world, jobId).EvidenceReconciliationStoppedOn);
        Assert.Equal(1, Job(world, jobId).EvidenceReconciliationAttemptCount);
        Assert.True((await world.Jobs.GetAsync(Importer, jobId, Ct)).OutcomesCorrectionStopped);

        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).EvidenceReconciliationsStopped);
        Assert.Single(world.Incidents.Observations);
    }

    [Fact]
    public async Task Minor6EvidenceWithAnotherCountThanTheApprovedCountIsNotComplete()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(2), "import-key-0001", duplicates: false);

        // The Authority reports one approved item more than its pages hold: the job's outcomes are not marked evidence-derived.
        world.Authority.EvidenceApprovedCountSkew = 1;
        var done = await world.RunToEndAsync(jobId);
        Assert.True(ImportJobStates.IsTerminal(done.ImportJobState));
        Assert.True(done.OutcomesProvisional);
        Assert.Null(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).EvidenceReconciliationFailures);

        world.Authority.EvidenceApprovedCountSkew = 0;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);
        Assert.False((await world.Jobs.GetAsync(Importer, jobId, Ct)).OutcomesProvisional);
        Assert.Contains(ImportReportWriter.AuthorityEvidenceSource, Encoding.UTF8.GetString((await world.Jobs.DownloadReportAsync(Importer, jobId, ImportReportKinds.Execution, Ct)).Content), StringComparison.Ordinal);
    }
}
