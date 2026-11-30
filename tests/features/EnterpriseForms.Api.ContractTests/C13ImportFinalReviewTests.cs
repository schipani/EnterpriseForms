using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, final AI review pass of the Import Center (corrections of 65915d3c; WP-0 §3.14; one Claude Code subagent, not an independent
/// human review): a job whose own completion revoked it ends Completed only from its complete evidence, never after an evidence outage (F1);
/// incomplete evidence is escalated (F3); a job the expiry ends Quarantined keeps its quarantine reason and is erased at once (F4); the
/// cancellation refusal filter is narrow (F5); a refused stop revocation never completes (F6); business-held times never end the integrity
/// stop's wait (F7) and a default Authority expiry is unknown (F8).
/// </summary>
public sealed class C13ImportFinalReviewTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static ImportJob Job(C13ImportWorld world, Guid jobId) => world.Store.Jobs.Single(j => j.ImportJobId == jobId);

    private static Task<ImportJobResponse> AdvanceAsync(C13ImportWorld world, Guid jobId) => world.Execution.AdvanceAsync(Importer, jobId, new AdvanceImportRequest(), Ct);

    private static C13ImportWorld.FakeAuthority.Authorization AuthorizationOf(C13ImportWorld world, Guid jobId) => world.Authority.Authorizations.Single(a => a.JobId == jobId);

    private static async Task<Guid> ApprovedAsync(C13ImportWorld world)
    {
        var job = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,open,K1"), C13ImportWorld.StandardCsvMapping(duplicates: true));
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        await world.ApproveAsync(job.ImportJobId);
        return job.ImportJobId;
    }

    private static async Task<Guid> LostCompletionAnswerAsync(C13ImportWorld world)
    {
        var jobId = await ApprovedAsync(world);
        await AdvanceAsync(world, jobId);
        world.Authority.LoseNextRevokeAnswer = 1;
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportRevocations.Completed, AuthorizationOf(world, jobId).RevocationReason);
        return jobId;
    }

    /// <summary>A job that stopped on an integrity failure whose revocation is never answered (it waits in the sweeper's queue).</summary>
    private static async Task<Guid> IntegrityStopUnansweredAsync(C13ImportWorld world)
    {
        var jobId = await ApprovedAsync(world);
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            world.Authority.FailNextRevoke = 1000;
            world.Authority.EvidenceRepointed = true;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);
        return jobId;
    }

    // ------------------------------------------------------------------ F1: Completed only from complete evidence

    [Fact]
    public async Task F1AStopAtTheOutageLimitAfterTheJobsOwnCompletionPausesUntilTheEvidenceCanBeRead()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);

        // Every evidence read fails: the outage limit is reached, the stop's revocation answers "already revoked, COMPLETED", but the job's
        // outcomes cannot be derived from the Authority's evidence, so it is not ended (its BusinessDb rows decide nothing).
        world.Authority.FailNextEvidence = 1000;
        for (var i = 0; i < world.Options.MaximumConsecutiveFailures + 3; i++)
        {
            var paused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
            Assert.Equal(ImportErrorCodes.AuthorityUnavailable, paused.ErrorCode);
            Assert.False(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
        }

        Assert.Equal(ImportJobStates.Paused, Job(world, jobId).ImportJobState);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction is AuditActions.ImportCompleted or AuditActions.ImportFailed);

        // Once the evidence is readable, the job completes from it.
        world.Authority.FailNextEvidence = 0;
        var done = await AdvanceAsync(world, jobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.NotNull(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.Equal(1, done.CommittedItemCount);
    }

    [Fact]
    public async Task F1AnExpiryAfterTheJobsOwnCompletionIsDeferredUntilTheEvidenceCanBeRead()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);
        world.Clock.Advance(TimeSpan.FromHours(25));

        world.Authority.FailNextEvidence = 1000;
        var deferred = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(0, deferred.ExpiredJobs);
        Assert.Equal(1, deferred.ExpiryFailures);
        Assert.False(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.ImportCompleted);

        world.Authority.FailNextEvidence = 0;
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Completed, job.ImportJobState);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.NotNull(job.ArtifactsErasedOn);
    }

    // ------------------------------------------------------------------ F3: incomplete evidence is escalated

    [Fact]
    public async Task F3EvidenceThatStaysIncompleteAfterTheRevocationIsEscalatedAsSuch()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        world.Authority.OmitApprovedDocumentEntryCount = true;
        await world.RunToEndAsync(jobId);
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(Job(world, jobId)));

        var escalations = new List<ImportSweepRevocationEscalation>();
        for (var sweep = 1; sweep <= ImportSweeperService.RevocationEscalationAttempts; sweep++)
        {
            escalations.AddRange((await world.Sweeper.SweepAsync(Ct)).RevocationEscalations ?? []);
        }

        var escalation = Assert.Single(escalations);
        Assert.Equal((jobId, ImportSweepPhases.EvidenceReconciliation, ImportSweepPhases.EvidenceIncomplete, ImportSweeperService.RevocationEscalationAttempts),
            (escalation.ImportJobId, escalation.SweepPhaseName, escalation.FailureKindName, escalation.AttemptCount));
    }

    // ------------------------------------------------------------------ F4 (b): quarantine reason and immediate erasure at expiry

    [Fact]
    public async Task F4AJobTheExpiryEndsQuarantinedKeepsTheQuarantineReasonAndIsErasedAtOnce()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);
        AuthorizationOf(world, jobId).Items.Single().HeadQuarantined = true;
        world.Clock.Advance(TimeSpan.FromHours(25));

        await world.Sweeper.SweepAsync(Ct);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Quarantined, job.ImportJobState);
        Assert.Equal(ImportEvidenceReconciler.ContentHeadQuarantined, job.StateReasonCode);
        Assert.Equal(ImportErrorCodes.Expired, job.LastErrorCode);
        Assert.NotNull(job.ArtifactsErasedOn);
    }

    // ------------------------------------------------------------------ F5: the cancellation refusal filter is narrow

    [Theory]
    [InlineData(AuthorityImportErrorCodes.AuthorizationConflict, 409)]
    [InlineData("UNAUTHORIZED", 401)]
    [InlineData("NOT_FOUND", 404)]
    public async Task F5OtherCancellationRefusalsPassThroughUnchanged(string code, int status)
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        world.Authority.NextRevokeRefusals.Enqueue(new AuthorityClientException(code, status, false, code));
        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Execution.CancelAsync(Importer, jobId, Ct));
        Assert.Equal(code, refused.ErrorCode);
        Assert.False(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
    }

    // ------------------------------------------------------------------ F6: a refused stop revocation never completes the job

    [Fact]
    public async Task F6AnImporterUnboundAfterTheCompletionRevocationEndsTheJobFailedAndTheSweeperReconcilesIt()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);

        // The step meets the revocation; the importer's identity binding is disabled, so the evidence read and the stop's revocation are refused.
        world.Authority.UnboundActors.Add(C13ImportWorld.Importer);
        world.Authority.FailNextCheck = new AuthorityClientException(AuthorityImportErrorCodes.AuthorizationRevoked, 409, false, "revoked");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));

        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Failed, job.ImportJobState); // the revocation answer that would recognise the completion was refused
        Assert.Empty(world.Incidents.Observations);
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(job));

        await world.Sweeper.SweepAsync(Ct); // the workload needs no identity binding
        Assert.NotNull(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.Equal(1, Job(world, jobId).CommittedItemCount);
    }

    // ------------------------------------------------------------------ F7, F8: the integrity stop's wait

    [Fact]
    public async Task F7BackdatedBusinessTimesDoNotEndTheIntegrityStopsWaitBeforeTheAuthorityHeldExpiry()
    {
        var world = new C13ImportWorld();
        var jobId = await IntegrityStopUnansweredAsync(world);
        var job = Job(world, jobId);
        job.ApprovedOn = DateTimeOffset.UnixEpoch; // a hostile BusinessDb write
        job.TerminalOn = DateTimeOffset.UnixEpoch.AddDays(1);

        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).EvidenceReconciliationsStopped);
        Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);

        world.Clock.Advance(AuthorizationOf(world, jobId).ExpiresOn + ImportSweeperService.AuthorityExpirySkew + TimeSpan.FromMinutes(1) - world.Clock.GetUtcNow());
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).EvidenceReconciliationsStopped);
    }

    [Fact]
    public async Task F8ADefaultAuthorityExpiryIsUnknownAndNeverEndsTheWait()
    {
        var world = new C13ImportWorld();
        var jobId = await IntegrityStopUnansweredAsync(world);
        AuthorizationOf(world, jobId).ExpiresOn = default;

        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).EvidenceReconciliationsStopped);
        Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);
    }
}
