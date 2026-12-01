using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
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
/// Phase C13, seventh AI review of the Import Center (corrections of the sixth review's commit 1300d151; WP-0 §3.14; one Claude Code
/// subagent, not an independent human review):
/// <list type="bullet">
/// <item>F1: only the Authority's own <c>IMPORT_AUTHORIZATION_NOT_AVAILABLE</c>, and only on the sweeper's workload calls, is taken as a
/// rewritten binding; 403 <c>ACTOR_NOT_BOUND</c> (the importer's identity binding disabled) and the client's unbodied 403/404 leave the
/// revocation unconfirmed, without an incident, and the sweeper revokes as the workload.</item>
/// <item>F2: the evidence states a revocation only from its first page. F3: the expected document versions are the Authority's. F4: an
/// evidence outage while telling a completion's revocation apart pauses the step. F5: a job whose own completion revoked it ends completed
/// when it would otherwise fail. F6: a cleared business-held authorization id no longer skips the revocation.</item>
/// </list>
/// </summary>
public sealed class C13ImportSeventhReviewTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static ImportJob Job(C13ImportWorld world, Guid jobId) => world.Store.Jobs.Single(j => j.ImportJobId == jobId);

    private static Task<ImportJobResponse> AdvanceAsync(C13ImportWorld world, Guid jobId) => world.Execution.AdvanceAsync(Importer, jobId, new AdvanceImportRequest(), Ct);

    private static async Task<Guid> ApprovedAsync(C13ImportWorld world, byte[] source, string key = "import-key-0001")
    {
        var job = await world.DryRunAsync(source, C13ImportWorld.StandardCsvMapping(duplicates: true), key);
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        await world.ApproveAsync(job.ImportJobId);
        return job.ImportJobId;
    }

    private static byte[] OneRow(string key = "K1") => C13ImportWorld.Csv("name,amount,due,status,key", $"a,1,2026-01-01,open,{key}");

    private static ImportJobRow Row(C13ImportWorld world, Guid jobId, int rowNumber) => world.Store.Rows.Single(r => r.ImportJobId == jobId && r.RowNumber == rowNumber);

    private static C13ImportWorld.FakeAuthority.Authorization AuthorizationOf(C13ImportWorld world, Guid jobId) => world.Authority.Authorizations.Single(a => a.JobId == jobId);

    private static async Task StopStaleWithFailedRevocationAsync(C13ImportWorld world, Guid jobId)
    {
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            world.Authority.FailNextRevoke = 1;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportJobStates.Stale, Job(world, jobId).ImportJobState);
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);
    }

    // ------------------------------------------------------------------ F1: a refusal is never a rewritten binding from a user's call

    [Fact]
    public async Task F1AnImporterDisabledMidImportEndsTheJobWithoutAnIncidentAndTheSweeperRevokesAsTheWorkload()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, OneRow());
        await AdvanceAsync(world, jobId); // the record is committed
        Assert.Equal(ImportRowOutcomes.Committed, Row(world, jobId, 1).RowOutcomeCode);

        // The importer's Authority identity binding is disabled: every call made with the importer's assertion answers 403 ACTOR_NOT_BOUND.
        world.Authority.UnboundActors.Add(C13ImportWorld.Importer);
        await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, jobId));

        // The job ended, but nothing was revoked (the user's revocation was refused): no incident, not stopped, still a holder of its keys.
        var job = Job(world, jobId);
        Assert.Equal(ImportJobStates.Failed, job.ImportJobState);
        Assert.Empty(world.Incidents.Observations);
        Assert.Null(job.EvidenceReconciliationStoppedOn);
        Assert.Null(job.LedgerReconciledOn);
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(job));
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);

        // The sweeper's workload needs no identity binding: it revokes by job, reads the evidence again and reconciles the job.
        await world.Sweeper.SweepAsync(Ct);
        job = Job(world, jobId);
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Equal(ImportRevocations.Stopped, AuthorizationOf(world, jobId).RevocationReason); // C-226: the fixed reason, never the stop code
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.Equal(1, job.CommittedItemCount);
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task F1ACancelRefusedForADisabledImporterIsTheirAnswerNeverAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, OneRow());
        world.Authority.UnboundActors.Add(C13ImportWorld.Importer);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.CancelAsync(Importer, jobId, Ct));
        Assert.Equal(ImportErrorCodes.CancelRefusedCode, refused.ErrorCode); // eighth AI review 5: an accurate code, nothing was cancelled
        Assert.Equal(403, refused.HttpStatusCode);
        Assert.Empty(world.Incidents.Observations);
        Assert.False(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);
    }

    [Theory]
    [InlineData("FORBIDDEN", 403)]
    [InlineData("NOT_FOUND", 404)]
    public async Task F1AnUnbodiedRefusalOfTheWorkloadRevocationIsNotAConfirmationAndIsRetried(string code, int status)
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, OneRow());
        await StopStaleWithFailedRevocationAsync(world, jobId);

        world.Authority.NextRevokeRefusals.Enqueue(new AuthorityClientException(code, status, false, null));
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.EvidenceReconciliationFailures);
        Assert.Equal(0, swept.EvidenceReconciliationsStopped);
        Assert.Empty(world.Incidents.Observations);
        Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);

        await world.Sweeper.SweepAsync(Ct);
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.NotNull(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ F2: a revocation is read from the first evidence page only

    [Fact]
    public async Task F2ARevocationFirstSeenOnALaterEvidencePageIsNotFinalSoALateCommitBeforeItIsReconciled()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, C13ImportWorld.StandardCsv(251));
        await StopStaleWithFailedRevocationAsync(world, jobId);
        var authorization = AuthorizationOf(world, jobId);
        var first = authorization.Items.Single(i => i.Ordinal == 0);
        Assert.NotNull(first.RegisteredBy);

        // While the sweeper reads the evidence, after its first page: a late first commit of item 0 lands, then the authorization is revoked.
        var interleaved = false;
        world.Authority.BeforeEvidencePage = request =>
        {
            if (!interleaved && request.Offset == 250)
            {
                interleaved = true;
                world.Authority.CommitFirstHead(C13ImportWorld.Importer, first.Approved.FormRecordId);
                authorization.RevokedOn = world.Clock.GetUtcNow();
                authorization.RevocationReason = "WITHDRAWN";
            }
        };
        await world.Sweeper.SweepAsync(Ct);
        world.Authority.BeforeEvidencePage = null;

        Assert.True(interleaved);
        var job = Job(world, jobId);
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.Equal(ImportRowOutcomes.Committed, Row(world, jobId, 1).RowOutcomeCode);
        Assert.Contains(world.Store.DuplicateKeys, k => k.ImportJobId == jobId && k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey && k.FormRecordId == first.Approved.FormRecordId);
    }

    // ------------------------------------------------------------------ F3: the Authority's approved document count

    [Fact]
    public void F3TheExpectedDocumentVersionsAreTheAuthoritysApprovedCountNeverTheRows()
    {
        // A BusinessDb rewrite lowered the row's document count to 0; the Authority approved 2 versions and the head holds 1.
        var row = new ImportJobRow { ImportJobRowId = Guid.CreateVersion7(), ItemOrdinal = 0, RowNumber = 1, ItemPath = "r/1", RowOutcomeCode = ImportRowOutcomes.Committed, DocumentEntryCount = 0 };
        var evidence = new AuthorityImportItemEvidence(0, 1, "r/1", Guid.CreateVersion7(), true, Guid.CreateVersion7(), 2, null, true, null, false,
            [new AuthorityImportAttachmentVersion(Guid.CreateVersion7(), 1)], ApprovedDocumentEntryCount: 2);
        var totals = ImportEvidenceReconciler.ApplyEvidence([row], [evidence], correctionOnly: false, now: null);
        Assert.Equal(1, totals.DocumentVersionsMissing);
        Assert.Equal(1, totals.CommittedDocumentVersionCount);
        Assert.Contains(ImportEvidenceReconciler.DocumentVersionsNotImported, ImportRowIssues.Parse(row.RowIssueCodesJson).Codes);
    }

    // ------------------------------------------------------------------ F4, F5: a lost completion answer and outages

    private static async Task<Guid> LostCompletionAnswerAsync(C13ImportWorld world)
    {
        var jobId = await ApprovedAsync(world, OneRow());
        await AdvanceAsync(world, jobId);
        world.Authority.LoseNextRevokeAnswer = 1;
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportRevocations.Completed, AuthorizationOf(world, jobId).RevocationReason);
        return jobId;
    }

    [Fact]
    public async Task F4AnEvidenceOutageWhileTellingACompletionsRevocationApartPausesTheStep()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);
        var failures = Job(world, jobId).ConsecutiveFailureCount;

        world.Authority.FailNextEvidence = 1;
        var paused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportErrorCodes.AuthorityUnavailable, paused.ErrorCode);
        Assert.Equal(ImportJobStates.Paused, Job(world, jobId).ImportJobState);
        Assert.Equal(failures + 1, Job(world, jobId).ConsecutiveFailureCount);

        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(jobId)).ImportJobState);
    }

    [Fact]
    public async Task F5AJobThatReachesTheOutageLimitAfterItsOwnCompletionRevokedItEndsCompleted()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);

        // Every evidence read fails until the stop at the outage limit revokes (answered "already revoked, COMPLETED"); the stop then reads the
        // complete evidence (final AI review F1: Completed only from complete evidence; an outage there defers the stop instead).
        world.Authority.FailNextEvidence = 1000;
        world.Authority.AfterNextRevoke = () => world.Authority.FailNextEvidence = 0;
        for (var i = 0; i < 20 && !ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState); i++)
        {
            try
            {
                await AdvanceAsync(world, jobId);
            }
            catch (BusinessException ex)
            {
                Assert.Equal(ImportErrorCodes.AuthorityUnavailable, ex.ErrorCode);
            }
        }

        Assert.Equal(ImportJobStates.Completed, Job(world, jobId).ImportJobState);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.ImportFailed);
        Assert.NotNull(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.Equal(1, Job(world, jobId).CommittedItemCount);
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task F5ACancelAfterTheJobsOwnCompletionRevokedItEndsCompletedNotCancelled()
    {
        var world = new C13ImportWorld();
        var jobId = await LostCompletionAnswerAsync(world);
        var done = await world.Execution.CancelAsync(Importer, jobId, Ct);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(1, done.CommittedItemCount);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.ImportCancelled);
    }

    // ------------------------------------------------------------------ F6: a cleared authorization id no longer skips the revocation

    [Fact]
    public async Task F6AnExpiredJobWhoseAuthorizationIdWasClearedIsStillRevokedByJobWithAnIncident()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, OneRow());
        world.Records.CrashNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        world.Clock.Advance(TimeSpan.FromHours(25));
        AuthorizationOf(world, jobId).ExpiresOn = world.Clock.GetUtcNow().AddHours(1);
        Job(world, jobId).AuthorityImportAuthorizationId = null; // a hostile BusinessDb write

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        Assert.True(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.AuthorizationRepointed);
    }

    [Fact]
    public async Task F6ACancelOfAnApprovedJobWhoseAuthorizationIdWasClearedRevokesByJobAndIsAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, OneRow());
        Job(world, jobId).AuthorityImportAuthorizationId = null; // a hostile BusinessDb write

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.CancelAsync(Importer, jobId, Ct));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", refused.ErrorCode);
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.AuthorizationRepointed);
    }
}
