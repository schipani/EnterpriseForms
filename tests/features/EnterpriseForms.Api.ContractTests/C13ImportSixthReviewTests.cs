using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Notifications;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, sixth AI review of the Import Center (WP-0 §3.14; one Claude Code subagent, not an independent human review):
/// <list type="bullet">
/// <item>M1: every revocation names the job, never the business-held authorization id, and the Authority's answer must be of the job and of
/// its bound authorization. A BusinessDb rewrite of the binding (a nonexistent authorization, another organization's, or another live
/// import's of the same organization) is an integrity incident that stops the job's reconciliation, revokes the job's own authorization and
/// never revokes the other import.</item>
/// <item>m1: a completion whose revocation committed at the Authority but whose answer was lost completes the job (from the Authority-held
/// COMPLETED reason) instead of failing it.</item>
/// <item>m2: a job whose reconciliation stops on an integrity failure leaves the queue only once its own authorization is revoked.</item>
/// <item>m3: the sweeper revokes with the job's own (sanitized) reason. m4: an authorization the evidence already shows revoked is not revoked
/// again. m5: a refused create path that committed is corrected before its children are planned. m6: an unconfirmable revocation is
/// escalated per job.</item>
/// </list>
/// </summary>
public sealed class C13ImportSixthReviewTests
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

    private static C13ImportWorld.FakeAuthority.Authorization AuthorizationOf(C13ImportWorld world, Guid jobId) => world.Authority.Authorizations.Single(a => a.JobId == jobId);

    /// <summary>A job that stopped Stale with a failed revocation: terminal, unreconciled, in the sweeper's queue, its authorization live.</summary>
    private static async Task<Guid> StoppedUnrevokedAsync(C13ImportWorld world, string key = "import-key-0001", string sourceKey = "K1")
    {
        var jobId = await ApprovedAsync(world, Rows(("a-" + sourceKey, sourceKey)), key);
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            world.Authority.FailNextRevoke = 1;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportJobStates.Stale, Job(world, jobId).ImportJobState);
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);
        return jobId;
    }

    public const string Nonexistent = "Nonexistent";
    public const string OtherOrganization = "OtherOrganization";
    public const string OtherLiveImport = "OtherLiveImport";

    /// <summary>Re-points the job's business-held binding (a hostile BusinessDb write) at <paramref name="target"/>; returns the other live import's authorization when there is one.</summary>
    private static async Task<C13ImportWorld.FakeAuthority.Authorization?> RepointAsync(C13ImportWorld world, Guid jobId, string target)
    {
        C13ImportWorld.FakeAuthority.Authorization? other = null;
        Guid pointed;
        switch (target)
        {
            case Nonexistent:
                pointed = Guid.CreateVersion7();
                break;
            case OtherOrganization:
                var foreign = new C13ImportWorld.FakeAuthority.Authorization
                {
                    Id = Guid.CreateVersion7(), JobId = Guid.CreateVersion7(), OrganizationId = Guid.CreateVersion7(), UserId = C13ImportWorld.Importer,
                    Request = AuthorizationOf(world, jobId).Request, ExpiresOn = world.Clock.GetUtcNow().AddHours(24),
                };
                world.Authority.Authorizations.Add(foreign);
                pointed = foreign.Id;
                other = foreign;
                break;
            default:
                world.Clock.Advance(TimeSpan.FromSeconds(1));
                var second = await ApprovedAsync(world, Rows(("z-other", "K9")), "import-key-0099");
                other = AuthorizationOf(world, second);
                pointed = other.Id;
                break;
        }

        Job(world, jobId).AuthorityImportAuthorizationId = pointed;
        return other;
    }

    private static void AssertRepointHandled(C13ImportWorld world, Guid jobId, C13ImportWorld.FakeAuthority.Authorization? other)
    {
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.AuthorizationRepointed);
        Assert.NotNull(Job(world, jobId).EvidenceReconciliationStoppedOn);
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn); // the job's own authorization, found by job
        if (other is not null)
        {
            Assert.Null(other.RevokedOn); // never the other import's (or the other organization's)
        }

        Assert.All(world.Authority.RevokeRequests, r => Assert.Null(r.ImportAuthorizationId));
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(Job(world, jobId)));
    }

    // ------------------------------------------------------------------ M1: revoke by job and verify the returned ids

    [Theory]
    [InlineData(Nonexistent)]
    [InlineData(OtherOrganization)]
    [InlineData(OtherLiveImport)]
    public async Task M1ARepointedBindingInTheReconciliationQueueIsAnIncidentStopsTheJobAndNeverRevokesTheOtherAuthorization(string target)
    {
        var world = new C13ImportWorld();
        var first = await StoppedUnrevokedAsync(world);
        var other = await RepointAsync(world, first, target);

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.EvidenceReconciliationsStopped);
        AssertRepointHandled(world, first, other);

        // It left the queue: the next sweep neither retries nor revokes anything for it.
        var revokes = world.Authority.RevokeRequests.Count;
        var again = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(0, again.EvidenceReconciliationFailures);
        Assert.Equal(0, again.EvidenceReconciliationsStopped);
        Assert.Equal(revokes, world.Authority.RevokeRequests.Count);
        if (other is not null)
        {
            Assert.Null(other.RevokedOn);
        }
    }

    [Theory]
    [InlineData(Nonexistent)]
    [InlineData(OtherOrganization)]
    [InlineData(OtherLiveImport)]
    public async Task M1ARepointedBindingAtExpiryIsAnIncidentStopsTheJobAndNeverRevokesTheOtherAuthorization(string target)
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");
        world.Records.CrashNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, first));
        world.Clock.Advance(TimeSpan.FromHours(25));
        AuthorizationOf(world, first).ExpiresOn = world.Clock.GetUtcNow().AddHours(1); // the Authority's own expiry is later (clock skew)
        var other = await RepointAsync(world, first, target);

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        Assert.Equal(0, swept.ExpiryFailures);
        Assert.Equal(ImportJobStates.Failed, Job(world, first).ImportJobState);
        Assert.Equal(ImportErrorCodes.Expired, Job(world, first).StateReasonCode);
        AssertRepointHandled(world, first, other);
        Assert.DoesNotContain(world.Store.Jobs, j => j.ImportJobId != first && j.EvidenceReconciliationStoppedOn is not null);
    }

    [Fact]
    public async Task M1ACancelWithARepointedBindingIsAnIntegrityFailureAndNeverRevokesTheOtherImport()
    {
        var world = new C13ImportWorld();
        var first = await ApprovedAsync(world, Rows(("a-shared", "K1")), "import-key-0001");
        var other = await RepointAsync(world, first, OtherLiveImport);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.CancelAsync(Importer, first, Ct));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", refused.ErrorCode);
        Assert.Null(other!.RevokedOn);
        Assert.NotNull(AuthorizationOf(world, first).RevokedOn);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == ImportErrorCodes.AuthorizationRepointed);
        Assert.True(ImportJobStates.IsTerminal(Job(world, first).ImportJobState));
        Assert.NotNull(Job(world, first).EvidenceReconciliationStoppedOn);
        Assert.All(world.Authority.RevokeRequests, r => Assert.Null(r.ImportAuthorizationId));
    }

    [Fact]
    public void M1TheRevocationRulesNameTheJobAndRequireTheBoundAuthorization()
    {
        var job = new ImportJob { ImportJobId = Guid.CreateVersion7(), AuthorityImportAuthorizationId = Guid.CreateVersion7() };
        var request = ImportRevocations.ForJob(C13ImportWorld.Organization, job, "IMPORT_EXPIRED");
        Assert.Null(request.ImportAuthorizationId);
        Assert.Equal(job.ImportJobId, request.ImportJobId);

        ImportRevocations.RequireOwn(job, new AuthorityImportRevocation(job.AuthorityImportAuthorizationId.Value, job.ImportJobId, DateTimeOffset.UtcNow, "X", false, Guid.Empty), job.AuthorityImportAuthorizationId);
        Assert.Throws<ImportIntegrityException>(() => ImportRevocations.RequireOwn(job, new AuthorityImportRevocation(Guid.CreateVersion7(), job.ImportJobId, DateTimeOffset.UtcNow, "X", false, Guid.Empty), job.AuthorityImportAuthorizationId));
        Assert.Throws<ImportIntegrityException>(() => ImportRevocations.RequireOwn(job, new AuthorityImportRevocation(job.AuthorityImportAuthorizationId.Value, Guid.CreateVersion7(), DateTimeOffset.UtcNow, "X", false, Guid.Empty), job.AuthorityImportAuthorizationId));
        Assert.Throws<ImportIntegrityException>(() => ImportRevocations.RequireOwn(job, new AuthorityImportRevocation(job.AuthorityImportAuthorizationId.Value, job.ImportJobId, DateTimeOffset.UtcNow, "X", false, Guid.Empty), null));
        Assert.True(ImportRevocations.IsNoAuthorizationRefusal(new AuthorityClientException(AuthorityImportErrorCodes.AuthorizationNotAvailable, 404, false, "x")));
        // Seventh AI review F1: only the Authority's own no-authorization answer; never 403 ACTOR_NOT_BOUND or the client's unbodied 403/404.
        Assert.False(ImportRevocations.IsNoAuthorizationRefusal(new AuthorityClientException("FORBIDDEN", 403, false, "x")));
        Assert.False(ImportRevocations.IsNoAuthorizationRefusal(new AuthorityClientException("NOT_FOUND", 404, false, "x")));
        Assert.False(ImportRevocations.IsNoAuthorizationRefusal(new AuthorityClientException("ACTOR_NOT_BOUND", 403, false, "x")));
        Assert.False(ImportRevocations.IsNoAuthorizationRefusal(new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "x")));
    }

    // ------------------------------------------------------------------ m1: a completion whose revocation answer was lost

    [Fact]
    public async Task M1BCompletionRevocationCommittedButItsAnswerLostCompletesTheJobOnTheNextStep()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1")), "import-key-0001");
        await AdvanceAsync(world, jobId); // registers and commits the item
        Assert.Equal(ImportRowOutcomes.Committed, Row(world, jobId, 1).RowOutcomeCode);

        // The completing step's revocation commits at the Authority, then its answer is lost (a timeout): the job pauses, outcome unknown.
        world.Authority.LoseNextRevokeAnswer = 1;
        var paused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(ImportErrorCodes.AuthorityUnavailable, paused.ErrorCode);
        var authorization = AuthorizationOf(world, jobId);
        Assert.NotNull(authorization.RevokedOn);
        Assert.Equal(ImportRevocations.Completed, authorization.RevocationReason);
        Assert.False(ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState));

        // The next step meets the revocation and completes the job from the Authority-held reason: not "approval withdrawn".
        var done = await world.RunToEndAsync(jobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(1, done.CommittedItemCount);
        var job = Job(world, jobId);
        Assert.NotNull(job.LedgerReconciledOn);
        Assert.NotNull(job.OutcomeEvidenceReadOn);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportCompleted);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.ImportFailed);
        Assert.Contains(world.Store.Notifications, n => n.TargetImportJobId == jobId && n.NotificationKindName == NotificationKinds.ImportCompleted);
        Assert.DoesNotContain(world.Store.Notifications, n => n.TargetImportJobId == jobId && n.NotificationKindName == NotificationKinds.ImportFailed);
        Assert.Empty(world.Incidents.Observations);
        Assert.All(world.Authority.RevokeRequests, r => Assert.Null(r.ImportAuthorizationId));
    }

    [Fact]
    public async Task M1BAnotherRevocationReasonStillFailsTheJob()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1"), ("b", "K2")), "import-key-0001");
        await world.Authority.RevokeAsWorkloadAsync(new AuthorityRevokeImportRequest(C13ImportWorld.Organization, null, jobId, "WITHDRAWN"), Ct);
        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Equal(AuthorityImportErrorCodes.AuthorizationRevoked, failed.ErrorCode);
        Assert.Equal(ImportJobStates.Failed, Job(world, jobId).ImportJobState);
    }

    // ------------------------------------------------------------------ m2: an integrity stop leaves the queue only once revoked

    [Fact]
    public async Task M2AStopWhoseRevocationFailedAndWhoseEvidenceFailedIntegrityIsRevokedByJobBeforeItLeavesTheQueue()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1")), "import-key-0001");

        // The stop's revocation fails and its evidence names another authorization (an integrity failure): before this review the job left
        // the queue at once with its authorization live until the Authority's expiry.
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            world.Authority.FailNextRevoke = 1;
            world.Authority.EvidenceRepointed = true;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);
        Assert.NotEmpty(world.Incidents.Observations);

        // The sweeper revokes it by job (the answer is of the bound authorization), then marks the reconciliation stopped.
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.EvidenceReconciliationsStopped);
        Assert.NotNull(AuthorizationOf(world, jobId).RevokedOn);
        Assert.NotNull(Job(world, jobId).EvidenceReconciliationStoppedOn);
    }

    [Fact]
    public async Task M2AnIntegrityStopWhoseRevocationIsNeverAnsweredIsRetriedUntilItsAuthorizationMustHaveExpired()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1")), "import-key-0001");
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            world.Authority.FailNextRevoke = 1000;
            world.Authority.EvidenceRepointed = true;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, jobId));

        // Seventh AI review F7 (a), eighth AI review 3: the bound is the Authority-held expiry of the job's authorization (plus a skew margin),
        // never a number of attempts nor a business-held time.
        var expiresOn = AuthorizationOf(world, jobId).ExpiresOn;
        for (var sweep = 1; sweep <= 25; sweep++)
        {
            var swept = await world.Sweeper.SweepAsync(Ct);
            Assert.Equal(0, swept.EvidenceReconciliationsStopped);
            Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);
        }

        world.Clock.Advance(expiresOn + ImportSweeperService.AuthorityExpirySkew - TimeSpan.FromMinutes(1) - world.Clock.GetUtcNow());
        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).EvidenceReconciliationsStopped);
        world.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).EvidenceReconciliationsStopped);
        Assert.NotNull(Job(world, jobId).EvidenceReconciliationStoppedOn);
    }

    // ------------------------------------------------------------------ m3: the job's own reason; m4: no revocation when already revoked

    [Fact]
    public async Task M3TheSweeperRevokesWithTheJobsOwnSanitizedReason()
    {
        var world = new C13ImportWorld();
        var jobId = await StoppedUnrevokedAsync(world);
        await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(AuthorityImportErrorCodes.FormVersionChanged, AuthorizationOf(world, jobId).RevocationReason);

        Assert.Equal("STOPPED", ImportRevocations.Reason(null));
        Assert.Equal("STOPPED", ImportRevocations.Reason("not a code"));
        Assert.Equal("STOPPED", ImportRevocations.Reason(ImportRevocations.Completed));
        Assert.Equal(ImportErrorCodes.Expired, ImportRevocations.Reason(ImportErrorCodes.Expired));
    }

    [Fact]
    public async Task M4AnAuthorizationTheEvidenceShowsRevokedIsNotRevokedAgain()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, Rows(("a", "K1")), "import-key-0001");
        await AdvanceAsync(world, jobId);
        // A stop (permission refusal) whose revocation succeeds and whose evidence read then fails: the job ends unreconciled. (C-221: the
        // completion path that this test used before now defers its end on such an outage instead of ending the job.)
        world.Authority.FailNextCheck = new AuthorityClientException(AuthorityImportErrorCodes.PermissionRequired, 403, false, "permission");
        world.Authority.AfterNextRevoke = () => world.Authority.FailNextEvidence = 1;
        await Assert.ThrowsAnyAsync<Exception>(() => AdvanceAsync(world, jobId));
        Assert.True(ImportEvidenceReconciler.OutcomesProvisional(Job(world, jobId)));

        var revokes = world.Authority.RevokeRequests.Count;
        await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(revokes, world.Authority.RevokeRequests.Count);
        Assert.NotNull(Job(world, jobId).OutcomeEvidenceReadOn);
        Assert.NotNull(Job(world, jobId).LedgerReconciledOn);
    }

    // ------------------------------------------------------------------ m5: a refused create path that committed, before its children

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M5AnUnkeyedParentRefusedAfterItsCommitIsCorrectedBeforeItsChildrenArePlanned(bool duplicates)
    {
        var world = new C13ImportWorld();
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[" +
            "{\"values\":{\"name\":\"parent\"},\"children\":{\"parties\":[{\"values\":{\"partyName\":\"c1\"}}]}}]}");
        var job = await world.DryRunAsync(json, C13ImportWorld.KeyMapping(duplicates: duplicates));
        Assert.Equal(2, job.ValidItemCount);
        await world.ApproveAsync(job.ImportJobId);

        // The parent's create path refuses after the Authority committed it (a read-back refusal): the row is a data error for now.
        world.Records.CrashAfterNext = new BusinessException("RECORD_NOT_EDITABLE", 409, "refused after the commit");
        var done = await world.RunToEndAsync(job.ImportJobId, maximumSteps: 20);

        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(2, done.CommittedItemCount);
        Assert.DoesNotContain(done.RowIssues, r => r.Codes.Contains(ImportIssueCodes.ParentNotImported));
        Assert.Contains(world.Records.Created, c => c.ParentFormRecordId is not null);
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ m6: an unconfirmable revocation is escalated per job

    [Fact]
    public async Task M6ARevocationThatCannotBeConfirmedIsEscalatedEveryFiveAttempts()
    {
        var world = new C13ImportWorld();
        var jobId = await StoppedUnrevokedAsync(world);
        world.Authority.FailNextRevoke = 1000;
        var escalations = new List<(int Sweep, ImportSweepRevocationEscalation Escalation)>();
        for (var sweep = 1; sweep <= 2 * ImportSweeperService.RevocationEscalationAttempts; sweep++)
        {
            foreach (var escalation in (await world.Sweeper.SweepAsync(Ct)).RevocationEscalations ?? [])
            {
                escalations.Add((sweep, escalation));
            }
        }

        Assert.Equal([ImportSweeperService.RevocationEscalationAttempts, 2 * ImportSweeperService.RevocationEscalationAttempts], escalations.Select(e => e.Sweep));
        Assert.All(escalations, e =>
        {
            Assert.Equal(jobId, e.Escalation.ImportJobId);
            Assert.Equal(ImportSweepPhases.RevocationConfirmation, e.Escalation.SweepPhaseName);
            Assert.Equal(ImportSweepPhases.RevocationNotConfirmed, e.Escalation.FailureKindName);
        });
        Assert.Equal(2 * ImportSweeperService.RevocationEscalationAttempts, escalations[^1].Escalation.AttemptCount);
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);
        Assert.Null(Job(world, jobId).EvidenceReconciliationStoppedOn);
    }
}
