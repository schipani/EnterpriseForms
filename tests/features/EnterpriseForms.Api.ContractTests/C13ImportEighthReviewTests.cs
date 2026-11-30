using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, eighth AI review of the Import Center (corrections of 08b82ab8; WP-0 §3.14; one Claude Code subagent, not an independent human
/// review): a completion's revocation recognised at a stop never completes a job whose evidence failed integrity (1); an Authority that omits
/// the approved document count keeps the evidence incomplete (2); a refusal of the completion-recognising evidence read falls through to the
/// stop (4); accurate cancellation refusals and an integrity check of the cancellation's evidence (5); a job completed through the expiry is
/// still erased at once (6); the missing tests of the seventh review's F5 at expiry and F6 on the stop path (7).
/// </summary>
public sealed class C13ImportEighthReviewTests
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

    /// <summary>The record is committed, then the completing step's revocation commits and its answer is lost: the job pauses.</summary>
    private static async Task<Guid> LostCompletionAnswerAsync(C13ImportWorld world)
    {
        var jobId = await ApprovedAsync(world);
        await AdvanceAsync(world, jobId);
        world.Authority.LoseNextRevokeAnswer = 1;
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportRevocations.Completed, AuthorizationOf(world, jobId).RevocationReason);
        Assert.Equal(ImportJobStates.Paused, Job(world, jobId).ImportJobState);
        return jobId;
    }

    // ------------------------------------------------------------------ 1: no Completed after an integrity failure of the evidence

    [Fact]
    public async Task OneACompletionRevocationRecognisedAtTheOutageLimitNeverCompletesAJobWhoseEvidenceFailsIntegrity()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);

        // Every evidence read fails until the stop at the outage limit revokes (answered "already revoked, COMPLETED"); the evidence it then
        // reads names another authorization.
        world.Authority.FailNextEvidence = 1000;
        world.Authority.AfterNextRevoke = () =>
        {
            world.Authority.FailNextEvidence = 0;
            world.Authority.EvidenceRepointed = true;
        };
        for (var i = 0; i < 20 && !ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState); i++)
        {
            try
            {
                await AdvanceAsync(world, jobId);
            }
            catch (BusinessException)
            {
            }
        }

        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Failed, job.ImportJobState);
        Assert.NotNull(job.EvidenceReconciliationStoppedOn);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.ImportCompleted);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.AuthorizationRepointed);
    }

    // ------------------------------------------------------------------ 2: an omitted approved document count keeps the evidence incomplete

    [Fact]
    public async Task TwoAnAuthorityThatOmitsTheApprovedDocumentCountNeverLetsTheJobEndCompleted()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        world.Authority.OmitApprovedDocumentEntryCount = true;
        var done = await world.RunToEndAsync(jobId);

        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.True(done.OutcomesProvisional);
        Assert.Null(Job(world, jobId).LedgerReconciledOn);

        // Once the Authority sends it, the sweeper completes the reconciliation.
        world.Authority.OmitApprovedDocumentEntryCount = false;
        await world.Sweeper.SweepAsync(Ct);
        Assert.NotNull(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.NotNull(Job(world, jobId).LedgerReconciledOn);
    }

    // ------------------------------------------------------------------ 4: a refused evidence read falls through to the stop

    [Theory]
    [InlineData("ACTOR_NOT_BOUND", 403)]
    [InlineData("IMPORT_AUTHORIZATION_NOT_AVAILABLE", 404)]
    public async Task FourARefusalOfTheCompletionRecognisingEvidenceReadStopsTheJobWhichTheRevocationAnswerCompletes(string code, int status)
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);
        world.Authority.NextEvidenceRefusals.Enqueue(new AuthorityClientException(code, status, false, code));

        var response = await AdvanceAsync(world, jobId); // no raw refusal escapes
        Assert.Equal(ImportJobStates.Completed, response.ImportJobState);
        Assert.Equal(1, response.CommittedItemCount);
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ 5: cancellation refusals and evidence integrity

    [Fact]
    public async Task FiveACancelTheAuthorityRefusesAsNotAvailableIsAnAccurateRefusalNotImportNotFound()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        world.Authority.NextRevokeRefusals.Enqueue(new AuthorityClientException(AuthorityImportErrorCodes.AuthorizationNotAvailable, 404, false, "x"));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.CancelAsync(Importer, jobId, Ct));
        Assert.Equal(ImportErrorCodes.CancelRefusedCode, refused.ErrorCode);
        Assert.Equal(409, refused.HttpStatusCode);
        Assert.False(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task FiveACancelWhoseEvidenceNamesAnotherAuthorizationIsAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        world.Authority.EvidenceRepointed = true;
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.CancelAsync(Importer, jobId, Ct));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", refused.ErrorCode);
        Assert.True(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.AuthorizationRepointed);
    }

    // ------------------------------------------------------------------ 6, 7: F5 at the sweeper's expiry, erased at once

    [Fact]
    public async Task SixAJobWhoseOwnCompletionRevokedItEndsCompletedAtExpiryAndIsErasedAtOnce()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);
        world.Clock.Advance(TimeSpan.FromHours(25)); // abandoned until it expires

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Completed, job.ImportJobState);
        Assert.Equal(1, job.CommittedItemCount);
        Assert.Equal(ImportErrorCodes.Expired, job.StateReasonCode);
        Assert.NotNull(job.ArtifactsErasedOn); // as every job that ends through the expiry
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportCompleted);
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ 7: F6 on the stop path

    [Fact]
    public async Task SevenABindingClearedAfterTheStepWasAdmittedIsStoppedAndRevokedByJob()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);

        // A hostile BusinessDb write clears the binding while the step takes its lease (after the step was admitted).
        world.Store.BeforeCall = (method, _) =>
        {
            if (method == nameof(IBusinessScope.TryAcquireImportJobLeaseAsync))
            {
                Job(world, jobId).AuthorityImportAuthorizationId = null;
            }

            return null;
        };
        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        world.Store.BeforeCall = null;

        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(ImportJobStates.Failed, Job(world, jobId).ImportJobState);
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.AuthorizationRepointed);
    }
}
