using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 final closure (C-221; WP-0 §18): the corrections of the final fresh-context AI delta review of <c>c05f2f56</c> and the owner's
/// observability condition on the duplicate-ledger residual.
/// <list type="bullet">
/// <item>M1: a job is never ended <c>Completed</c> without its complete Authority evidence (FinalizeAsync's central guard); an evidence
/// outage right after the completion's revocation defers the end (the job pauses) and the next step ends it from the complete evidence,
/// <c>Completed</c> or <c>Quarantined</c>.</item>
/// <item>m1: only an evidence <i>outage</i> defers an end; evidence that was read but is incomplete ends the job with provisional outcomes
/// (escalated as <c>EvidenceIncomplete</c>); a deferred expiry cannot starve the other due jobs.</item>
/// <item>m2: a BusinessDb rewrite of <c>import_jobs.tenant_id</c> no longer releases the rows' source keys in either organization, and the
/// sweeper's integrity incident also reaches the rows' organization.</item>
/// <item>Owner condition (a): an unreconciled or stopped reconciliation is recorded as <c>IMPORT_RECONCILIATION_UNRESOLVED</c>.</item>
/// </list>
/// </summary>
public sealed class C13ImportFinalClosureTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static ImportJob Job(C13ImportWorld world, Guid jobId) => world.Store.Jobs.Single(j => j.ImportJobId == jobId);

    private static Task<ImportJobResponse> AdvanceAsync(C13ImportWorld world, Guid jobId) => world.Execution.AdvanceAsync(Importer, jobId, new AdvanceImportRequest(), Ct);

    private static C13ImportWorld.FakeAuthority.Authorization AuthorizationOf(C13ImportWorld world, Guid jobId) => world.Authority.Authorizations.Single(a => a.JobId == jobId);

    private static async Task<Guid> ApprovedAsync(C13ImportWorld world, string key = "K1", string idempotencyKey = "import-key-0001")
    {
        var job = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", $"a,1,2026-01-01,open,{key}"), C13ImportWorld.StandardCsvMapping(duplicates: true), idempotencyKey);
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        await world.ApproveAsync(job.ImportJobId);
        return job.ImportJobId;
    }

    private static List<AuditEvent> Unresolved(C13ImportWorld world, Guid jobId) =>
        world.Store.Audit.Where(e => e.EventAction == AuditActions.ImportReconciliationUnresolved && e.TargetEntityId == jobId).ToList();

    private static string? Condition(AuditEvent e) => System.Text.Json.JsonDocument.Parse(e.EventMetadataJson!).RootElement.GetProperty("conditionCode").GetString();

    /// <summary>The record is committed; the completing step's revocation succeeds and the evidence read right after it fails (an outage).</summary>
    private static async Task<Guid> CompletionEvidenceOutageAsync(C13ImportWorld world)
    {
        var jobId = await ApprovedAsync(world);
        await AdvanceAsync(world, jobId);
        world.Authority.AfterNextRevoke = () => world.Authority.FailNextEvidence = 1;
        var deferred = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal((ImportErrorCodes.AuthorityUnavailable, 503), (deferred.ErrorCode, deferred.HttpStatusCode));
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Paused, job.ImportJobState); // deferred: never Completed from BusinessDb rows
        Assert.Equal(ImportRevocations.Completed, AuthorizationOf(world, jobId).RevocationReason);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction is AuditActions.ImportCompleted or AuditActions.ImportPartiallyCompleted);
        return jobId;
    }

    // ------------------------------------------------------------------ M1: no Completed without complete evidence

    [Fact]
    public async Task M1AnEvidenceOutageAfterTheCompletionRevocationDefersTheEndAndTheNextStepCompletesFromCompleteEvidence()
    {
        var world = new C13ImportWorld();
        var jobId = await CompletionEvidenceOutageAsync(world);

        var done = await AdvanceAsync(world, jobId); // meets the revocation, recognises COMPLETED, reads the complete evidence
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        var job = Job(world, jobId);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.Equal(1, job.CommittedItemCount);
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task M1AQuarantinedHeadSeenOnlyInTheLaterCompleteEvidenceEndsTheJobQuarantinedNotCompleted()
    {
        var world = new C13ImportWorld();
        var jobId = await CompletionEvidenceOutageAsync(world);
        AuthorizationOf(world, jobId).Items.Single().HeadQuarantined = true;

        var done = await AdvanceAsync(world, jobId);
        Assert.Equal(ImportJobStates.Quarantined, done.ImportJobState);
        Assert.Equal(ImportEvidenceReconciler.ContentHeadQuarantined, Job(world, jobId).StateReasonCode);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.ImportCompleted);
    }

    [Fact]
    public async Task M1TheCentralGuardNeverEndsAJobCompletedFromRewrittenRowsWithoutCompleteEvidence()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);

        // A hostile rewrite marks the (never registered) row committed while the job is processing; a caller then asks to complete the job
        // without having read the evidence.
        Job(world, jobId).ImportJobState = ImportJobStates.Processing;
        foreach (var row in world.Store.Rows.Where(r => r.ImportJobId == jobId))
        {
            row.RowOutcomeCode = ImportRowOutcomes.Committed;
        }

        await world.Reconciler.FinalizeAsync(Importer, jobId, C13ImportWorld.Organization, C13ImportWorld.Importer, [], ImportJobStates.Completed, null, Ct, revocationConfirmed: true);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, job.ImportJobState);
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(job));
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.ImportCompleted);
    }

    // ------------------------------------------------------------------ m1: defer only on an outage; no starvation

    [Fact]
    public async Task M1ReadableButIncompleteEvidenceEndsTheJobProvisionallyInsteadOfDeferringItForEver()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        await AdvanceAsync(world, jobId);
        world.Authority.LoseNextRevokeAnswer = 1; // the completing step's revocation commits, its answer is lost
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        world.Authority.OmitApprovedDocumentEntryCount = true; // an older Authority: the evidence is readable but never complete
        world.Clock.Advance(TimeSpan.FromHours(25));

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs); // ended, not deferred
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, job.ImportJobState); // never Completed without complete evidence
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(job));

        for (var sweep = 1; sweep < ImportSweeperService.RevocationEscalationAttempts; sweep++)
        {
            await world.Sweeper.SweepAsync(Ct);
        }

        Assert.Equal(ImportSweepPhases.EvidenceIncomplete, Condition(Assert.Single(Unresolved(world, jobId))));
    }

    [Fact]
    public async Task M1ADeferredExpiryIsTakenLastSoItCannotStarveTheOtherDueJobs()
    {
        var world = new C13ImportWorld();
        world.Options.SweepBatchSize = 1;
        var deferredJob = await ApprovedAsync(world);
        await AdvanceAsync(world, deferredJob);
        world.Authority.LoseNextRevokeAnswer = 1;
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, deferredJob));
        var other = await ApprovedAsync(world, "K2", "import-key-0002");
        world.Clock.Advance(TimeSpan.FromHours(25));

        // Every evidence read fails: the first sweep takes the older job and defers it (its completion needs complete evidence); the next
        // sweep takes the other job, which an outage does not defer (it ends with provisional outcomes).
        world.Authority.FailNextEvidence = 1000;
        var first = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal((0, 1), (first.ExpiredJobs, first.ExpiryFailures));
        Assert.False(ImportJobStates.IsTerminal(Job(world, deferredJob).ImportJobState));
        var second = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, second.ExpiredJobs);
        Assert.True(ImportJobStates.IsTerminal(Job(world, other).ImportJobState));
        Assert.False(ImportJobStates.IsTerminal(Job(world, deferredJob).ImportJobState));
    }

    // ------------------------------------------------------------------ m2: a rewritten job tenant keeps the rows' keys held

    [Fact]
    public async Task M2ARewrittenJobTenantKeepsItsRowsHoldingTheirKeysAndTheIncidentReachesTheRowsOrganization()
    {
        var world = new C13ImportWorld();
        var rewritten = await ApprovedAsync(world);
        Job(world, rewritten).TenantId = C13ImportWorld.OtherOrganization; // a BusinessDb rewrite of import_jobs.tenant_id

        // Another import of the same key in the real organization: it must yield to the rewritten job's row (a possible commit), never import it.
        var second = await ApprovedAsync(world, "K1", "import-key-0002");
        var done = await world.RunToEndAsync(second);
        Assert.Equal(0, done.CommittedItemCount);
        var row = world.Store.Rows.Single(r => r.ImportJobId == second);
        Assert.Contains(ImportErrorCodes.DuplicateHeldByStoppedImport, row.RowIssueCodesJson ?? string.Empty, StringComparison.Ordinal);
        Assert.Empty(world.Records.Created);

        // The sweeper's expiry of the rewritten job: the Authority holds no authorization of it in the rewritten organization (an integrity
        // failure); the incident reaches both the job's (rewritten) tenant and the rows' (real) organization; the reconciliation stops.
        world.Clock.Advance(TimeSpan.FromHours(25));
        await world.Sweeper.SweepAsync(Ct);
        Assert.Contains(world.Incidents.Observations, o => o.TenantId == C13ImportWorld.Organization && o.DetectionSourceName == ImportSweeperService.DetectionSource);
        Assert.Contains(world.Incidents.Observations, o => o.TenantId == C13ImportWorld.OtherOrganization && o.DetectionSourceName == ImportSweeperService.DetectionSource);
        Assert.Null(AuthorizationOf(world, rewritten).RevokedOn); // the residual: bounded by the Authority's own expiry
        Assert.True(ImportJobStates.IsTerminal(Job(world, rewritten).ImportJobState));
        Assert.NotNull(Job(world, rewritten).EvidenceReconciliationStoppedOn);
        Assert.Equal(ImportSweepPhases.IntegrityStopped, Condition(Assert.Single(Unresolved(world, rewritten))));
    }

    // ------------------------------------------------------------------ owner condition (a): observable and auditable

    [Fact]
    public async Task AnUnreconciledJobIsRecordedOnTheEscalationScheduleWithItsCondition()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);

        // A permission refusal stops the job; its revocation succeeds and the evidence read after it fails: the job ends unreconciled.
        world.Authority.FailNextCheck = new AuthorityClientException(AuthorityImportErrorCodes.PermissionRequired, 403, false, "permission");
        world.Authority.AfterNextRevoke = () => world.Authority.FailNextEvidence = 1;
        await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, jobId));
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(Job(world, jobId)));

        world.Authority.FailNextEvidence = 1000; // the Authority stays unreadable
        for (var sweep = 1; sweep <= 2 * ImportSweeperService.RevocationEscalationAttempts; sweep++)
        {
            await world.Sweeper.SweepAsync(Ct);
            Assert.Equal(sweep >= 2 * ImportSweeperService.RevocationEscalationAttempts ? 2 : sweep >= ImportSweeperService.RevocationEscalationAttempts ? 1 : 0, Unresolved(world, jobId).Count);
        }

        var events = Unresolved(world, jobId);
        Assert.All(events, e => Assert.Equal((ImportSweepPhases.EvidenceUnavailable, "Failed", "Service"), (Condition(e), e.EventOutcome, e.ActorType)));
        Assert.Equal(AuditCategories.Record, events[0].EventCategory);
        Assert.NotNull(AuditEventCatalog.Find(AuditActions.ImportReconciliationUnresolved));

        // Once the Authority is readable again, the job is reconciled and no further event is recorded.
        world.Authority.FailNextEvidence = 0;
        await world.Sweeper.SweepAsync(Ct);
        Assert.NotNull(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.Equal(2, Unresolved(world, jobId).Count);
    }

    // ------------------------------------------------------------------ I-12: ignored ownership columns are reported

    [Fact]
    public async Task AnIgnoredCsvOwnershipColumnIsReportedOnEveryRowByColumnIndexAndTheRecordIsOwnedByTheImporter()
    {
        var world = new C13ImportWorld();
        var source = C13ImportWorld.Csv("name,amount,due,status,owner_user_id", $"a,1,2026-01-01,open,{C13ImportWorld.Stranger:D}", $"b,2,2026-01-02,open,{C13ImportWorld.Stranger:D}");
        var mapping = C13ImportWorld.CsvMapping((0, ImportColumnTargets.Field, "name"), (1, ImportColumnTargets.Field, "amount"), (2, ImportColumnTargets.Field, "due"), (3, ImportColumnTargets.Field, "status"),
            (4, ImportColumnTargets.DoNotImport, null));
        var dryRun = await world.DryRunAsync(source, mapping);
        Assert.Equal(ImportJobStates.Validated, dryRun.ImportJobState);
        Assert.Equal(2, dryRun.ValidItemCount); // a warning, not an error
        Assert.All(dryRun.RowIssues, r => Assert.Equal((ImportIssueCodes.OwnerClaimIgnored, 4), (Assert.Single(r.Codes), Assert.Single(r.ColumnIndexes))));

        await world.ApproveAsync(dryRun.ImportJobId);
        var done = await world.RunToEndAsync(dryRun.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.All(done.RowIssues, r => Assert.Contains(ImportIssueCodes.OwnerClaimIgnored, r.Codes));
        Assert.Equal(2, world.Records.Created.Count);
        Assert.All(world.Records.Created, c => Assert.Null(c.OwnerTeamId)); // owned by the importer, never by the column's user
        Assert.All(world.Records.Created, c => Assert.DoesNotContain(C13ImportWorld.Stranger.ToString("D"), c.Values.Values));
    }

    // ------------------------------------------------------------------ AC-C13-17: a converging Authority never fails a job

    [Fact]
    public async Task AnAuthorityThatIsNotReadyPausesTheJobAnyNumberOfTimesButNeverFailsItWhileAnOutageStillDoes()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        for (var attempt = 0; attempt < 2 * world.Options.MaximumConsecutiveFailures; attempt++)
        {
            world.Authority.FailNextCheck = new AuthorityClientException("AUTHORITY_NOT_READY", 503, true, "the organization's projection is catching up");
            await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, jobId));
            Assert.Equal(ImportJobStates.Paused, Job(world, jobId).ImportJobState);
        }

        Assert.Equal(0, Job(world, jobId).ConsecutiveFailureCount); // C-221 re-review M-2: an answering Authority ends a run of outages
        var done = await world.RunToEndAsync(jobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);

        // An outage still fails a job after the cap.
        var outage = await ApprovedAsync(world, "K2", "import-key-0002");
        for (var attempt = 0; attempt < world.Options.MaximumConsecutiveFailures; attempt++)
        {
            world.Authority.FailNextCheck = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "the Authority is unavailable");
            await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, outage));
        }

        Assert.Equal(ImportJobStates.Failed, Job(world, outage).ImportJobState);
    }

    [Fact]
    public async Task NotReadyPausesDoNotCountTowardTheOutageCapSoOneLaterOutageDoesNotFailTheJob()
    {
        // C-221 re-review M-2: six not-ready pauses, then one outage: still paused; the job fails only after five outages in a row.
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        for (var attempt = 0; attempt < world.Options.MaximumConsecutiveFailures + 1; attempt++)
        {
            world.Authority.FailNextCheck = new AuthorityClientException("AUTHORITY_NOT_READY", 503, true, "the organization's projection is catching up");
            await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, jobId));
        }

        for (var outage = 1; outage <= world.Options.MaximumConsecutiveFailures; outage++)
        {
            world.Authority.FailNextCheck = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "the Authority is unavailable");
            await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, jobId));
            Assert.Equal(outage < world.Options.MaximumConsecutiveFailures ? ImportJobStates.Paused : ImportJobStates.Failed, Job(world, jobId).ImportJobState);
        }
    }

    [Fact]
    public async Task ExhaustedRegistrationAttemptsFailTheJobInsteadOfPausingItForEver()
    {
        // C-221 re-review M-1: past the Authority's 1..1000 attempt range the job can never register again; it fails at once.
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        Job(world, jobId).RegistrationAttemptNumber = 1000;
        var refused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportErrorCodes.AuthorityUnavailable, refused.ErrorCode);
        var job = Job(world, jobId);
        Assert.Equal((ImportJobStates.Failed, ImportErrorCodes.AuthorityUnavailable), (job.ImportJobState, job.LastErrorCode));
        Assert.Empty(world.Records.Created);
    }

    [Fact]
    public async Task OwnershipWarningsDoNotCrowdRowErrorsOutOfTheInlineIssueList()
    {
        // C-221 re-review m-4: every row carries the ownership warning; the one invalid row, far past the inline limit, is listed first.
        var world = new C13ImportWorld();
        var lines = Enumerable.Range(1, ImportJobHandlers.ResponseIssueLimit + 20)
            .Select(i => $"r{i},{(i == ImportJobHandlers.ResponseIssueLimit + 15 ? "not-a-number" : i.ToString(System.Globalization.CultureInfo.InvariantCulture))},2026-01-01,open,{C13ImportWorld.Stranger:D}")
            .ToArray();
        var mapping = C13ImportWorld.CsvMapping((0, ImportColumnTargets.Field, "name"), (1, ImportColumnTargets.Field, "amount"), (2, ImportColumnTargets.Field, "due"), (3, ImportColumnTargets.Field, "status"),
            (4, ImportColumnTargets.DoNotImport, null));
        var dryRun = await world.DryRunAsync(C13ImportWorld.Csv(lines.Prepend("name,amount,due,status,owner_user_id").ToArray()), mapping);
        Assert.Equal(ImportJobHandlers.ResponseIssueLimit, dryRun.RowIssues.Count);
        Assert.Equal(ImportRowOutcomes.Invalid, dryRun.RowIssues[0].Outcome);
        Assert.All(dryRun.RowIssues.Skip(1), r => Assert.Equal(ImportIssueCodes.OwnerClaimIgnored, Assert.Single(r.Codes)));
    }

    [Fact]
    public async Task AFailedEvidenceReadAfterAConfirmedRevocationIsRecordedAsEvidenceUnavailable()
    {
        // C-221 re-review m-2: the sweeper revokes, the revocation is confirmed, and the read after it fails: an evidence outage.
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        world.Authority.FailNextCheck = new AuthorityClientException(AuthorityImportErrorCodes.PermissionRequired, 403, false, "permission");
        world.Authority.FailNextRevoke = 1; // the job's own revocation is left unanswered: the sweeper must revoke it
        await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, jobId));
        Assert.True(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);

        // The next counted attempt is an escalation attempt; in it the sweeper's revocation is confirmed and the read after it fails.
        Job(world, jobId).EvidenceReconciliationAttemptCount = ImportSweeperService.RevocationEscalationAttempts - 1;
        world.Authority.AfterNextRevoke = () => world.Authority.FailNextEvidence = 1;
        await world.Sweeper.SweepAsync(Ct);
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Equal(ImportSweepPhases.EvidenceUnavailable, Condition(Assert.Single(Unresolved(world, jobId))));
    }

    // ------------------------------------------------------------------ I-11: the requester binding cannot be relaxed

    [Fact]
    public void TheArchiveRequesterBindingCannotBeDisabledByConfiguration()
    {
        new ImportOptions().Validate();
        var refused = Assert.Throws<InvalidOperationException>(() => new ImportOptions { RequireArchiveRequesterBinding = false }.Validate());
        Assert.Contains("RequireArchiveRequesterBinding", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(10, true)]
    [InlineData(15, false)]
    [InlineData(20, true)]
    [InlineData(40, true)]
    public void TheEscalationScheduleIsFiveThenEachDoubling(int attempts, bool escalated) =>
        Assert.Equal(escalated, ImportSweeperService.IsEscalationAttempt(attempts));
}
