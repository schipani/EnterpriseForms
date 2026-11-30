using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, fifth AI review of the Import Center (WP-0 §3.9, §3.14; one Claude Code subagent, not an independent human review):
/// <list type="bullet">
/// <item>F1-4: a completed job's authorization is revoked before the evidence it ends with is read, so a first content commit that arrives
/// late (a step whose lease expired while it was still inside the create path) is refused by the Authority instead of landing after the
/// outcomes and the ledger were reconciled without it; a revocation outage pauses the job instead of ending it. A stop or an expiry whose
/// revocation fails still ends the job, but unreconciled: it stays a holder of its keys until the sweeper has confirmed the revocation through
/// the workload route and read the evidence again.</item>
/// <item>F4-1: the approved (valid) item count is part of the approval binding.</item>
/// <item>F1-1: the refusal's one-item evidence read never scans every page under the organization's import lock.</item>
/// <item>F1-2: the refusal of an item without a source record key takes no lock and asks the Authority nothing.</item>
/// <item>F1-3: a create path's refusal can never be recorded with a duplicate yield code.</item>
/// </list>
/// </summary>
public sealed class C13ImportFifthReviewTests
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

    private static C13ImportWorld.FakeAuthority.Item AuthorityItem(C13ImportWorld world, Guid jobId, int rowNumber) =>
        world.Authority.Authorizations.Single(a => a.JobId == jobId).Items.Single(i => i.Approved.RowNumber == rowNumber);

    private static int EvidenceCalls(C13ImportWorld world) => world.Authority.Calls.Count(c => c == "Evidence");

    // ------------------------------------------------------------------ F1-4: revoke before the final evidence read

    [Fact]
    public async Task F14ALateFirstContentCommitCannotLandAfterTheCompletedJobsFinalEvidenceRead()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");

        // The item is registered and its create path refuses before any commit (for example a conflict with an earlier step of the same job
        // whose lease expired while it was still inside the create path): the row is a data error that holds K1.
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            return new BusinessException("RECORD_NOT_EDITABLE", 409, "refused before the commit");
        };
        await AdvanceAsync(world, first);
        Assert.Equal(ImportRowOutcomes.DataError, Row(world, first, 1).RowOutcomeCode);
        var item = AuthorityItem(world, first, 1);
        Assert.NotNull(item.RegisteredBy);
        Assert.False(item.FirstHeadUnderImport);

        // The next step ends the job. After the evidence it decides that with has been read, the earlier step's commit reaches the Authority.
        var before = EvidenceCalls(world);
        bool? landed = null;
        world.Store.BeforeCall = (_, _) =>
        {
            if (landed is null && EvidenceCalls(world) >= before + 2)
            {
                try
                {
                    world.Authority.CommitFirstHead(Importer.LocalUserId, item.Approved.FormRecordId);
                    landed = true;
                }
                catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityImportErrorCodes.ContentNotAuthorized)
                {
                    landed = false;
                }
            }

            return null;
        };
        var done = await AdvanceAsync(world, first);
        world.Store.BeforeCall = null;

        // The authorization was revoked before the evidence the job ended with was read, so the late commit was refused.
        Assert.False(landed ?? true, "the late commit landed after the job's final evidence was read");
        Assert.False(item.FirstHeadUnderImport);
        Assert.True(ImportJobStates.IsTerminal(done.ImportJobState));
        var calls = world.Authority.Calls;
        Assert.True(calls.LastIndexOf("Revoke") < calls.LastIndexOf("Evidence"));
        var job = Job(world, first);
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.Equal(0, job.CommittedItemCount);

        // Every record committed under the import has its ledger entry; a later import of K1 therefore creates the only record of K1.
        foreach (var committed in world.Authority.Authorizations.Single(a => a.JobId == first).Items.Where(i => i.FirstHeadUnderImport))
        {
            Assert.Contains(world.Store.DuplicateKeys, k => k.ImportJobId == first && k.FormRecordId == committed.Approved.FormRecordId);
        }

        var second = await ApprovedAsync(world, Rows(("b-shared", "K1")), "import-key-0002");
        Assert.Equal(1, (await world.RunToEndAsync(second)).CommittedItemCount);
        Assert.Single(world.Authority.Authorizations.SelectMany(a => a.Items), i => i.FirstHeadUnderImport);
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task F14ARevocationOutageAtCompletionPausesTheJobWhoseNextStepCompletesIt()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1")), "import-key-0001");
        await AdvanceAsync(world, jobId); // registers and commits the item
        Assert.Equal(ImportRowOutcomes.Committed, Row(world, jobId, 1).RowOutcomeCode);

        // The step that would end the job cannot revoke: nothing ends, the authorization stays live, the job pauses.
        world.Authority.FailNextRevoke = 1;
        var paused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportErrorCodes.AuthorityUnavailable, paused.ErrorCode);
        Assert.Equal(ImportJobStates.Paused, Job(world, jobId).ImportJobState);
        Assert.Null(world.Authority.Authorizations.Single(a => a.JobId == jobId).RevokedOn);
        Assert.Null(Job(world, jobId).TerminalOn);

        var done = await world.RunToEndAsync(jobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(1, done.CommittedItemCount);
        Assert.NotNull(world.Authority.Authorizations.Single(a => a.JobId == jobId).RevokedOn);
        Assert.NotNull(Job(world, jobId).LedgerReconciledOn);
    }

    [Fact]
    public async Task F14EvidenceUnreadableAfterTheRevocationDefersTheEndUntilTheEvidenceIsReadable()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1")), "import-key-0001");
        await AdvanceAsync(world, jobId);

        // The revocation succeeds, then the evidence cannot be read. C-221 (delta review M1) replaces the earlier behaviour (the job ended
        // Completed with provisional outcomes from BusinessDb rows, which no later reconciliation corrected in its state): the end is deferred,
        // the job pauses, and nothing is reconciled or claimed.
        var revoked = false;
        world.Authority.AfterNextRevoke = () =>
        {
            world.Authority.FailNextEvidence = 1;
            revoked = true;
        };
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.True(revoked);
        Assert.Equal(0, world.Authority.FailNextEvidence);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Paused, job.ImportJobState);
        Assert.Null(job.LedgerReconciledOn);

        // The next step ends it from the complete evidence, with the ledger reconciled.
        var done = await AdvanceAsync(world, jobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.NotNull(Job(world, jobId).LedgerReconciledOn);
        Assert.Equal(1, Job(world, jobId).CommittedItemCount);
    }

    // ------------------------------------------------------------------ F1-4 follow-up: a stop or expiry whose revocation fails

    [Fact]
    public async Task F14AStopWhoseRevocationFailsStaysAHolderUntilTheSweeperConfirmsTheRevocation()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");

        // The create path answers that the form was published again: the job stops Stale, and the revocation at the stop fails.
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            world.Authority.FailNextRevoke = 1;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, first));
        Assert.Equal(0, world.Authority.FailNextRevoke);
        var authorization = world.Authority.Authorizations.Single(a => a.JobId == first);
        Assert.Null(authorization.RevokedOn);
        await AssertUnreconciledHolderThenReconciledAsync(world, first, ImportJobStates.Stale, authorization);
    }

    [Fact]
    public async Task F14AnExpiryWhoseRevocationFailsStaysAHolderUntilALaterSweepConfirmsTheRevocation()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");

        // The item is registered and the step crashes before its commit; the job is paused, then abandoned until it expires.
        world.Records.CrashNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, first));
        Assert.NotNull(AuthorityItem(world, first, 1).RegisteredBy);
        world.Clock.Advance(TimeSpan.FromHours(25));

        // The Authority's own expiry of the authorization is later (clock skew), and both revocations of this sweep fail (the expiry's and the
        // reconciliation's): the job expires all the same, unreconciled.
        var authorization = world.Authority.Authorizations.Single(a => a.JobId == first);
        authorization.ExpiresOn = world.Clock.GetUtcNow().AddHours(1);
        world.Authority.FailNextRevoke = 2;
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        Assert.Equal(0, swept.ExpiryFailures);
        Assert.Equal(1, swept.EvidenceReconciliationFailures);
        Assert.Equal(0, world.Authority.FailNextRevoke);
        Assert.Null(authorization.RevokedOn);
        Assert.Equal(ImportErrorCodes.Expired, Job(world, first).StateReasonCode);
        await AssertUnreconciledHolderThenReconciledAsync(world, first, ImportJobStates.Failed, authorization);
    }

    /// <summary>
    /// The job ended in <paramref name="state"/> without a confirmed revocation: it is not reconciled and stays a holder; a late first commit
    /// still lands (the authorization is live), another import of K1 yields to the job, and after the sweeper confirmed the revocation the late
    /// commit is in the outcomes and the ledger, so a later import of K1 is flagged at its dry run.
    /// </summary>
    private static async Task AssertUnreconciledHolderThenReconciledAsync(C13ImportWorld world, Guid first, string state, C13ImportWorld.FakeAuthority.Authorization authorization)
    {
        var job = Job(world, first);
        Assert.Equal(state, job.ImportJobState);
        Assert.Null(job.LedgerReconciledOn);
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(job));

        // A step whose lease expired while it was inside the create path commits now: the Authority still accepts it.
        var item = AuthorityItem(world, first, 1);
        world.Authority.CommitFirstHead(Importer.LocalUserId, item.Approved.FormRecordId);
        Assert.True(item.FirstHeadUnderImport);

        // The job is still a holder of K1: another import yields instead of committing a second record.
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await ApprovedAsync(world, Rows(("b-shared", "K1")), "import-key-0002");
        Assert.Equal(0, (await world.RunToEndAsync(second)).CommittedItemCount);
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, Codes(world, second, 1));
        Assert.Single(world.Authority.Authorizations.SelectMany(a => a.Items), i => i.FirstHeadUnderImport);

        // The sweeper revokes through the workload route, then reads the evidence again and reconciles the job.
        await world.Sweeper.SweepAsync(Ct);

        Assert.NotNull(authorization.RevokedOn);
        job = Job(world, first);
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.Equal(1, job.CommittedItemCount);
        Assert.Equal(ImportRowOutcomes.Committed, Row(world, first, 1).RowOutcomeCode);
        Assert.Contains(world.Store.DuplicateKeys, k => k.ImportJobId == first && k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey && k.FormRecordId == item.Approved.FormRecordId);

        var later = await world.DryRunAsync(Rows(("c-shared", "K1")), C13ImportWorld.StandardCsvMapping(duplicates: true), "import-key-0003");
        Assert.Equal(ImportJobStates.ReviewRequired, later.ImportJobState);
        Assert.Contains(later.CollisionGroups, g => g.CollisionKind == ImportCollisionKinds.Ledger && g.RowNumbers.SequenceEqual([1]));
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ F4-1: the approved (valid) item count is bound

    [Fact]
    public async Task F41TheApprovedValidItemCountCannotChangeAfterApproval()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1")), "import-key-0001");
        await AssertRefusedAsync(world, jobId, j => j.ValidItemCount++, "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        await AssertRefusedAsync(world, jobId, j => j.ValidItemCount = 0, "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(jobId)).ImportJobState);
        await AssertRefusedAsync(world, jobId, j => j.ValidItemCount++, "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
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

    // ------------------------------------------------------------------ F1-1: no full scan under the lock

    [Fact]
    public async Task F11AOneItemPageHoldingAnotherItemIsUnreadableAndNeverAnsweredByAScan()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1"), ("b", "K2")), "import-key-0001");
        var job = Job(world, jobId);
        var other = AuthorityItem(world, jobId, 2);
        world.Authority.EvidenceRequests.Clear();

        // The page at the second item's ordinal holds the second item, not the first.
        var evidence = await world.Reconciler.ItemEvidenceAsync(Importer, job, other.Ordinal, Row(world, jobId, 1).ItemPath, Ct);
        Assert.Null(evidence);
        var request = Assert.Single(world.Authority.EvidenceRequests);
        Assert.Equal(1, request.Limit);

        // The matching page is answered.
        var own = await world.Reconciler.ItemEvidenceAsync(Importer, job, AuthorityItem(world, jobId, 1).Ordinal, Row(world, jobId, 1).ItemPath, Ct);
        Assert.Equal(Row(world, jobId, 1).ItemPath, own!.ItemPath);
        Assert.All(world.Authority.EvidenceRequests, r => Assert.Equal(1, r.Limit));
    }

    // ------------------------------------------------------------------ F1-2: an unkeyed refusal takes no lock and calls nothing

    [Fact]
    public async Task F12TheRefusalOfAnItemWithoutASourceKeyTakesNoLockAndAsksTheAuthorityNothing()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "")), "import-key-0001");
        var atRefusal = -1;
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            atRefusal = world.Store.Calls.Count;
            world.Authority.EvidenceRequests.Clear();
            return new BusinessException("RECORD_NOT_EDITABLE", 409, "refused");
        };
        await AdvanceAsync(world, jobId);
        Assert.True(atRefusal >= 0);
        Assert.Equal(ImportRowOutcomes.DataError, Row(world, jobId, 1).RowOutcomeCode);
        Assert.Contains("RECORD_NOT_EDITABLE", Codes(world, jobId, 1));

        // Up to the commit of the row's data error: no organization lock, and no evidence was read for the refusal.
        var refusal = world.Store.Calls.Skip(atRefusal).TakeWhile(c => c != nameof(Application.Common.Persistence.IBusinessScope.CommitAsync)).ToList();
        Assert.DoesNotContain(nameof(Application.Common.Persistence.IBusinessScope.AcquireImportOrganizationLockAsync), refusal);
        Assert.DoesNotContain(world.Authority.EvidenceRequests, r => r.Limit == 1);
    }

    // ------------------------------------------------------------------ F1-3: a create path's refusal never poses as a yield

    [Theory]
    [InlineData(ImportErrorCodes.DuplicateDetectedAtCommit)]
    [InlineData(ImportErrorCodes.DuplicateInActiveImport)]
    [InlineData(ImportErrorCodes.DuplicateHeldByStoppedImport)]
    public void F13TheThreeYieldCodesFromTheCreatePathAreReportedAsARefusedItem(string code)
    {
        Assert.Equal(ImportErrorCodes.ItemRefused, ImportExecutionService.CreatePathIssueCode(code));
        Assert.Equal("RECORD_NOT_EDITABLE", ImportExecutionService.CreatePathIssueCode("RECORD_NOT_EDITABLE"));
        Assert.Equal(ImportErrorCodes.ItemRefused, ImportExecutionService.CreatePathIssueCode("not a code"));
    }

    [Fact]
    public async Task F13ACreatePathRefusalWithAYieldCodeStillHoldsItsKeyForAnotherImport()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await ApprovedAsync(world, Rows(("b-shared", "K1")), "import-key-0002");

        // The first import's create path refuses with a code that only a yield may carry; the row is a refused item, not a yield.
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            return new BusinessException(ImportErrorCodes.DuplicateDetectedAtCommit, 409, "refused");
        };
        await AdvanceAsync(world, first);
        Assert.Equal(ImportRowOutcomes.DataError, Row(world, first, 1).RowOutcomeCode);
        Assert.Equal([ImportErrorCodes.ItemRefused], Codes(world, first, 1));
        Assert.False(ImportErrorCodes.IsDuplicateYield(Row(world, first, 1).RowOutcomeCode, Row(world, first, 1).RowIssueCodesJson));

        // So the second import, while the first is open, yields K1 to it instead of committing.
        var done = await world.RunToEndAsync(second);
        Assert.Equal(0, done.CommittedItemCount);
        Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, Codes(world, second, 1));
        Assert.Equal(ImportJobStates.PartiallyCompleted, (await world.RunToEndAsync(first)).ImportJobState);
        Assert.Empty(world.Records.Created);
    }
}
