using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, late outcome reconciliation (WP-0 §3.6 "Evidence-derived results", §3.12, §3.14; AC-C13-11, AC-C13-18; owner requirements
/// "accurate partial completion", "authoritative per-row reports", "final job states come from authoritative evidence"). A job that ends while
/// the Authority's evidence cannot be read (the Authority went down after a record committed, and the failure cap stopped the job) keeps its
/// terminal state, but its outcomes are provisional: the job API says so and the report labels them. When the Authority returns, the sweeper
/// reads the workload's evidence and corrects the row outcomes (only toward a registered or committed record, never away from Committed), the
/// counts and the execution report (or, once the artifacts are erased, serves no report while the corrected rows and counts stay readable), and
/// records <c>IMPORT_OUTCOMES_RECONCILED</c> (ids and counts only). It is idempotent, creates nothing, and the guard still refuses a rewrite.
/// </summary>
public sealed class C13ImportLateReconcileTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static ImportJob Job(C13ImportWorld world, Guid jobId) => world.Store.Jobs.Single(j => j.ImportJobId == jobId);

    private static List<ImportJobRow> Rows(C13ImportWorld world, Guid jobId) => [.. world.Store.Rows.Where(r => r.ImportJobId == jobId).OrderBy(r => r.ItemOrdinal)];

    private static List<AuditEvent> Reconciled(C13ImportWorld world, Guid jobId) =>
        [.. world.Store.Audit.Where(e => e.EventAction == AuditActions.ImportOutcomesReconciled && e.TargetEntityId == jobId)];

    /// <summary>
    /// Three approved rows; the first record commits at the Authority and the process loses the answer (so its row was never marked); then the
    /// Authority goes down, every step pauses until the failure cap stops the job, and the stop cannot read the evidence.
    /// </summary>
    private static async Task<(C13ImportWorld World, Guid JobId, string CommittedPath, Guid CommittedRecordId)> StoppedWithTheAuthorityDownAfterOneCommitAsync(bool duplicates = false)
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping(duplicates));
        await world.ApproveAsync(job.ImportJobId);
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Single(world.Records.Created);
        var committed = world.Authority.Authorizations.Single().Items.Single(i => i.FirstHeadUnderImport).Approved;

        world.Authority.Unavailable = true;
        for (var i = 0; i < 10 && !ImportJobStates.IsTerminal(Job(world, job.ImportJobId).ImportJobState); i++)
        {
            await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        }

        var stopped = Job(world, job.ImportJobId);
        Assert.Equal(ImportJobStates.Failed, stopped.ImportJobState);
        Assert.Null(stopped.OutcomeEvidenceReadOn);
        Assert.Single(world.Records.Created);
        return (world, job.ImportJobId, committed.ItemPath, committed.FormRecordId);
    }

    private static async Task<string> ExecutionReportAsync(C13ImportWorld world, Guid jobId) =>
        Encoding.UTF8.GetString((await world.Jobs.DownloadReportAsync(Importer, jobId, ImportReportKinds.Execution, Ct)).Content);

    [Fact]
    public async Task AJobStoppedWithTheAuthorityDownHasProvisionalOutcomesUntilTheSweeperCorrectsThemFromTheEvidence()
    {
        var (world, jobId, committedPath, committedRecord) = await StoppedWithTheAuthorityDownAfterOneCommitAsync();

        // Provisional: the committed record shows as not committed, and the response and the report say the outcomes are provisional.
        Assert.NotEqual(ImportRowOutcomes.Committed, Rows(world, jobId).Single(r => r.ItemPath == committedPath).RowOutcomeCode);
        world.Authority.Unavailable = false;
        var provisional = await world.Jobs.GetAsync(Importer, jobId, Ct);
        Assert.True(provisional.OutcomesProvisional);
        Assert.Equal(0, provisional.CommittedItemCount);
        Assert.Contains(ImportReportKinds.Execution, provisional.AvailableReports);
        var before = await ExecutionReportAsync(world, jobId);
        Assert.Contains(ImportReportWriter.ProvisionalSource, before, StringComparison.Ordinal);
        Assert.DoesNotContain(committedRecord.ToString("D"), before, StringComparison.Ordinal);

        // The Authority is back: the sweeper derives the outcomes, the counts and the report from its evidence.
        var created = world.Records.Created.Count;
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.OutcomesReconciledJobs);
        Assert.Equal(0, swept.EvidenceReconciliationFailures);

        var rows = Rows(world, jobId);
        var row = rows.Single(r => r.ItemPath == committedPath);
        Assert.Equal(ImportRowOutcomes.Committed, row.RowOutcomeCode);
        Assert.Equal(committedRecord, row.CreatedFormRecordId);
        var corrected = await world.Jobs.GetAsync(Importer, jobId, Ct);
        Assert.False(corrected.OutcomesProvisional);
        Assert.Equal(ImportJobStates.Failed, corrected.ImportJobState); // the terminal state is kept; it never claimed success
        Assert.Equal(1, corrected.CommittedItemCount);
        Assert.Equal(rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.RegisteredNotCommitted), corrected.RegisteredOnlyItemCount);
        Assert.Equal(rows.Count(r => r.RowOutcomeCode == ImportRowOutcomes.NotStarted), corrected.NotStartedItemCount);
        Assert.Equal(2, corrected.RegisteredOnlyItemCount + corrected.NotStartedItemCount);
        foreach (var item in world.Authority.Authorizations.Single().Items)
        {
            // Every row's outcome is the evidence's.
            var evidence = new AuthorityImportItemEvidence(item.Ordinal, item.Approved.RowNumber, item.Approved.ItemPath, item.Approved.FormRecordId, item.RegisteredBy is not null, item.RegisteredBy,
                item.ContentRevision, null, item.FirstHeadUnderImport, null, item.HeadQuarantined, [], item.Approved.DocumentEntries.Count);
            Assert.Equal(ImportEvidenceReconciler.OutcomeOf(evidence, ImportRowOutcomes.NotStarted), rows.Single(r => r.ItemPath == item.Approved.ItemPath).RowOutcomeCode);
        }

        var after = await ExecutionReportAsync(world, jobId);
        Assert.DoesNotContain(ImportReportWriter.ProvisionalSource, after, StringComparison.Ordinal);
        Assert.Contains(committedRecord.ToString("D"), after, StringComparison.Ordinal);
        Assert.Contains(ImportReportWriter.AuthorityEvidenceSource, after, StringComparison.Ordinal);
        Assert.DoesNotContain("row-1", after, StringComparison.Ordinal);

        // One catalogued service event, ids and counts only.
        var audit = Assert.Single(Reconciled(world, jobId));
        Assert.Equal("Service", audit.ActorType);
        using (var metadata = JsonDocument.Parse(audit.EventMetadataJson!))
        {
            Assert.True(metadata.RootElement.GetProperty("correctedRowCount").GetInt32() >= 1);
            Assert.Equal(1, metadata.RootElement.GetProperty("committedItemCount").GetInt32());
            Assert.True(metadata.RootElement.GetProperty("reportRegenerated").GetBoolean());
        }

        Assert.DoesNotContain("row-", audit.EventMetadataJson!, StringComparison.Ordinal);
        Assert.Equal(created, world.Records.Created.Count); // the reconciliation created nothing

        // Idempotent: a second sweep changes nothing and records nothing.
        var revision = Job(world, jobId).ImportJobRevision;
        var reports = world.Store.Parts.Count(p => p.ImportJobId == jobId && p.PartContentKindName == ImportPartKinds.Report);
        var again = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(0, again.OutcomesReconciledJobs);
        Assert.Equal(revision, Job(world, jobId).ImportJobRevision);
        Assert.Equal(reports, world.Store.Parts.Count(p => p.ImportJobId == jobId && p.PartContentKindName == ImportPartKinds.Report));
        Assert.Single(Reconciled(world, jobId));
        Assert.Equal(ImportRowOutcomes.Committed, Rows(world, jobId).Single(r => r.ItemPath == committedPath).RowOutcomeCode);
    }

    [Fact]
    public async Task WithDuplicateDetectionOnePassCorrectsTheOutcomesAndWritesTheLedger()
    {
        var (world, jobId, committedPath, committedRecord) = await StoppedWithTheAuthorityDownAfterOneCommitAsync(duplicates: true);
        Assert.Null(Job(world, jobId).LedgerReconciledOn);

        world.Authority.Unavailable = false;
        var swept = await world.Sweeper.SweepAsync(Ct);

        Assert.Equal(1, swept.OutcomesReconciledJobs);
        Assert.Equal(1, swept.LedgerReconciledJobs);
        var job = Job(world, jobId);
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.Equal(1, job.CommittedItemCount);
        Assert.Equal(ImportRowOutcomes.Committed, Rows(world, jobId).Single(r => r.ItemPath == committedPath).RowOutcomeCode);
        Assert.Equal(committedRecord, Assert.Single(world.Store.DuplicateKeys, k => k.ImportJobId == jobId && k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey).FormRecordId);
        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);
    }

    [Fact]
    public async Task AfterErasureTheCorrectedRowsAndCountsStayReadableAndNoStaleReportIsServed()
    {
        var (world, jobId, committedPath, _) = await StoppedWithTheAuthorityDownAfterOneCommitAsync();

        // The Authority stays down past the 7-day retention: the artifacts (including the provisional report) are erased, the outcomes are not.
        world.Clock.Advance(TimeSpan.FromDays(8));
        var erased = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, erased.ErasedJobs);
        Assert.Equal(0, erased.OutcomesReconciledJobs);
        Assert.Null(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.NotNull(Job(world, jobId).ArtifactsErasedOn);

        world.Authority.Unavailable = false;
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.OutcomesReconciledJobs);
        Assert.Equal(ImportRowOutcomes.Committed, Rows(world, jobId).Single(r => r.ItemPath == committedPath).RowOutcomeCode);
        var corrected = await world.Jobs.GetAsync(Importer, jobId, Ct);
        Assert.False(corrected.OutcomesProvisional);
        Assert.Equal(1, corrected.CommittedItemCount);
        Assert.Empty(corrected.AvailableReports);
        Assert.Equal(ImportErrorCodes.ReportNotReady, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.DownloadReportAsync(Importer, jobId, ImportReportKinds.Execution, Ct))).ErrorCode);
        Assert.All(world.Store.Parts.Where(p => p.ImportJobId == jobId), p => Assert.NotNull(p.PartPurgedOn)); // nothing was written after erasure
        using var metadata = JsonDocument.Parse(Assert.Single(Reconciled(world, jobId)).EventMetadataJson!);
        Assert.False(metadata.RootElement.GetProperty("reportRegenerated").GetBoolean());
    }

    [Fact]
    public async Task AReportThatCannotBeWrittenLeavesTheOutcomesProvisionalAndIsRetried()
    {
        var (world, jobId, committedPath, _) = await StoppedWithTheAuthorityDownAfterOneCommitAsync();
        world.Authority.Unavailable = false;
        world.Storage.Unavailable = true;

        var failed = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(0, failed.OutcomesReconciledJobs);
        Assert.Equal(1, failed.EvidenceReconciliationFailures);
        Assert.Null(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.Equal(1, Job(world, jobId).EvidenceReconciliationAttemptCount);
        Assert.NotEqual(ImportRowOutcomes.Committed, Rows(world, jobId).Single(r => r.ItemPath == committedPath).RowOutcomeCode);
        Assert.True((await world.Jobs.GetAsync(Importer, jobId, Ct)).OutcomesProvisional);

        world.Storage.Unavailable = false;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);
        Assert.Equal(ImportRowOutcomes.Committed, Rows(world, jobId).Single(r => r.ItemPath == committedPath).RowOutcomeCode);
        Assert.DoesNotContain(ImportReportWriter.ProvisionalSource, await ExecutionReportAsync(world, jobId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheGuardStillRefusesARewriteOfTheCorrectedOutcomesAndCounts()
    {
        var (world, jobId, committedPath, _) = await StoppedWithTheAuthorityDownAfterOneCommitAsync();
        var job = Job(world, jobId);

        // Before the correction, a forged "correction" outside the evidence direction is refused (counts stay frozen on a terminal job).
        await AssertRefusedAsync(world, jobId, j => { j.OutcomeEvidenceReadOn = world.Clock.GetUtcNow(); j.NotStartedItemCount++; }, "IMPORT_JOB_TERMINAL");
        await AssertRefusedAsync(world, jobId, j => { j.OutcomeEvidenceReadOn = world.Clock.GetUtcNow(); j.CommittedItemCount += 5; }, "IMPORT_JOB_TERMINAL");
        await AssertRefusedAsync(world, jobId, j => j.CommittedItemCount++, "IMPORT_JOB_TERMINAL"); // without the marker
        await AssertRefusedAsync(world, jobId, j => { j.OutcomeEvidenceReadOn = world.Clock.GetUtcNow(); j.LastErrorCode = "FORGED"; }, "IMPORT_JOB_TERMINAL");

        world.Authority.Unavailable = false;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);

        // After it: the Committed row is final, the counts are frozen and the marker is set once.
        await using (var scope = await world.Store.BeginScopeAsync(Ct))
        {
            var rows = await scope.GetImportJobRowsAsync(jobId, Ct);
            rows.Single(r => r.ItemPath == committedPath).RowOutcomeCode = ImportRowOutcomes.NotStarted;
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CommitAsync(Ct));
        }

        await AssertRefusedAsync(world, jobId, j => j.CommittedItemCount = 0, "IMPORT_JOB_TERMINAL");
        await AssertRefusedAsync(world, jobId, j => j.NotStartedItemCount++, "IMPORT_JOB_TERMINAL");
        await AssertRefusedAsync(world, jobId, j => j.OutcomeEvidenceReadOn = null, "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        await AssertRefusedAsync(world, jobId, j => { j.OutcomeEvidenceReadOn = world.Clock.GetUtcNow().AddMinutes(1); j.CommittedItemCount++; j.NotStartedItemCount--; }, "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Assert.Equal(ImportRowOutcomes.Committed, Rows(world, jobId).Single(r => r.ItemPath == committedPath).RowOutcomeCode);
        Assert.Equal(1, Job(world, jobId).CommittedItemCount);
        Assert.Equal(job.TenantId, Job(world, jobId).TenantId);
    }

    [Fact]
    public async Task AJobThatEndedWithItsEvidenceIsNotProvisionalAndTheSweeperLeavesItAlone()
    {
        var world = new C13ImportWorld();
        var done = await world.ImportCsvAsync(2);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.False(done.OutcomesProvisional);
        Assert.NotNull(Job(world, done.ImportJobId).OutcomeEvidenceReadOn);
        Assert.Contains(ImportReportWriter.AuthorityEvidenceSource, await ExecutionReportAsync(world, done.ImportJobId), StringComparison.Ordinal);
        var revision = Job(world, done.ImportJobId).ImportJobRevision;

        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).OutcomesReconciledJobs);
        Assert.Equal(revision, Job(world, done.ImportJobId).ImportJobRevision);
        Assert.Empty(Reconciled(world, done.ImportJobId));

        // A job that was never approved has no evidence to wait for: it is never provisional.
        var unapproved = await world.Jobs.CreateAsync(Importer, new CreateImportRequest(world.Catalog.Case), "import-key-0009", Ct);
        var cancelled = await world.Execution.CancelAsync(Importer, unapproved.ImportJobId, Ct);
        Assert.Equal(ImportJobStates.Cancelled, cancelled.ImportJobState);
        Assert.False(cancelled.OutcomesProvisional);
    }

    [Fact]
    public void TheLateCorrectionOnlyMovesTowardTheEvidencesRecordedRecordsAndNeverAwayFromCommitted()
    {
        var now = DateTimeOffset.UnixEpoch;
        ImportJobRow Row(int ordinal, string outcome) => new() { ImportJobRowId = Guid.CreateVersion7(), ItemOrdinal = ordinal, RowNumber = ordinal, ItemPath = "r" + ordinal, RowOutcomeCode = outcome };
        AuthorityImportItemEvidence Evidence(int ordinal, bool registered, long revision = 0, bool underImport = false) =>
            new(ordinal, ordinal, "r" + ordinal, Guid.CreateVersion7(), registered, null, revision, null, underImport, null, false, [], 0);
        List<ImportJobRow> rows =
        [
            Row(1, ImportRowOutcomes.Committed), Row(2, ImportRowOutcomes.DataError), Row(3, ImportRowOutcomes.NotStarted), Row(4, ImportRowOutcomes.RegisteredNotCommitted),
            Row(5, ImportRowOutcomes.NotStarted), Row(6, ImportRowOutcomes.RegisteredNotCommitted), Row(7, ImportRowOutcomes.Invalid), Row(8, ImportRowOutcomes.NotStarted),
        ];
        List<AuthorityImportItemEvidence> evidence =
        [
            Evidence(1, registered: false), Evidence(2, registered: true, revision: 1, underImport: true), Evidence(3, registered: true, revision: 1, underImport: true),
            Evidence(4, registered: false), Evidence(5, registered: true, revision: 2), Evidence(6, registered: true, revision: 1, underImport: true), Evidence(8, registered: true),
        ];

        var totals = ImportEvidenceReconciler.ApplyEvidence(rows, evidence, correctionOnly: true, now: now);

        // Third AI review minor 3: a data error that the evidence shows committed under the import becomes Committed, as at the job's end.
        Assert.Equal(
            new[] { ImportRowOutcomes.Committed, ImportRowOutcomes.Committed, ImportRowOutcomes.Committed, ImportRowOutcomes.RegisteredNotCommitted, ImportRowOutcomes.ChangedOutsideImport, ImportRowOutcomes.Committed,
                ImportRowOutcomes.Invalid, ImportRowOutcomes.RegisteredNotCommitted },
            rows.Select(r => r.RowOutcomeCode));
        Assert.Equal(5, totals.CorrectedRowCount);
        Assert.Equal(4, totals.CommittedItemCount);
        Assert.Equal(2, totals.RegisteredOnlyItemCount);
        Assert.Equal(0, totals.NotStartedItemCount);
        Assert.False(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.Committed, ImportRowOutcomes.NotStarted));
        Assert.False(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.RegisteredNotCommitted, ImportRowOutcomes.NotStarted));
        Assert.True(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.DataError, ImportRowOutcomes.Committed));
        Assert.False(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.DataError, ImportRowOutcomes.RegisteredNotCommitted));
        Assert.False(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.DataError, ImportRowOutcomes.ChangedOutsideImport));
        Assert.False(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.DataError, ImportRowOutcomes.NotStarted));
        Assert.False(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.ChangedOutsideImport, ImportRowOutcomes.Committed));
        Assert.True(ImportEvidenceReconciler.IsEvidenceCorrection(ImportRowOutcomes.NotStarted, ImportRowOutcomes.Committed));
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
}
