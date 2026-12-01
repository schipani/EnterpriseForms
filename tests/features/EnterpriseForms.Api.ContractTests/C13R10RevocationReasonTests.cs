using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C-226 (C13 residual R10): the reason recorded with an import authorization's revocation (the Authority journal's
/// <c>ImportAuthorizationRevoked</c> and the security command timeline) is fixed per trusted business code path and is never derived from a
/// BusinessDb value. A hostile BusinessDb can rewrite the job's state reason, its expiry and its outcome, but cannot choose the authoritative
/// reason: the business sends only the fixed reasons, the Authority accepts only those permitted for the revoker and records EXPIRED and
/// APPROVAL_NOT_BOUND only when its own facts support them (these contract tests use the in-memory Authority that mirrors those rules; the
/// Authority's own rules are tested in <c>ImportAuthorizationServiceTests</c> and on the real stack by the focused Stage B classes).
/// </summary>
public sealed class C13R10RevocationReasonTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static ImportJob Job(C13ImportWorld world, Guid jobId) => world.Store.Jobs.Single(j => j.ImportJobId == jobId);

    private static C13ImportWorld.FakeAuthority.Authorization AuthorizationOf(C13ImportWorld world, Guid jobId) => world.Authority.Authorizations.Single(a => a.JobId == jobId);

    private static async Task<Guid> ApprovedAsync(C13ImportWorld world, int rows = 2)
    {
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(rows), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        return job.ImportJobId;
    }

    /// <summary>A job that stopped (Stale) with a failed revocation: terminal, in the sweeper's queue, its authorization live.</summary>
    private static async Task<Guid> StoppedUnrevokedAsync(C13ImportWorld world)
    {
        var jobId = await ApprovedAsync(world, 1);
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            world.Authority.FailNextRevoke = 1;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, jobId, new AdvanceImportRequest(), Ct));
        Assert.Null(AuthorizationOf(world, jobId).RevokedOn);
        return jobId;
    }

    [Theory]
    [InlineData("CANCELLED")] // claims the importer cancelled
    [InlineData("COMPLETED")] // claims the completion (the only reason a security decision reads)
    [InlineData("APPROVAL_NOT_BOUND")]
    [InlineData("EXPIRED")]
    [InlineData("SECURITY_INCIDENT_CLEARED")]
    public async Task AHostileBusinessDbStateReasonNeverReachesTheAuthority(string forged)
    {
        var world = new C13ImportWorld();
        var jobId = await StoppedUnrevokedAsync(world);
        var job = Job(world, jobId);
        (job.StateReasonCode, job.LastErrorCode) = (forged, forged); // a hostile BusinessDb rewrite

        await world.Sweeper.SweepAsync(Ct);
        var authorization = AuthorizationOf(world, jobId);
        Assert.NotNull(authorization.RevokedOn);
        Assert.Equal(ImportRevocations.Stopped, authorization.RevocationReason);
        Assert.NotEmpty(world.Authority.RevocationRequests);
        Assert.All(world.Authority.RevocationRequests, r => Assert.Equal((ImportRevocations.Stopped, true), r));
    }

    [Fact]
    public async Task AHostileBusinessDbExpiryIsRecordedAsStoppedNotExpired()
    {
        // The job's business-held expiry is moved forward (a hostile BusinessDb rewrite), so the sweeper's expiry path revokes early: it sends
        // EXPIRED, but the Authority-held expiry has not passed, so the authoritative reason is the neutral STOPPED.
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        Job(world, jobId).ExpiresOn = world.Clock.GetUtcNow().AddMinutes(-1);
        await world.Sweeper.SweepAsync(Ct);
        Assert.Contains((ImportRevocations.Expired, true), world.Authority.RevocationRequests);
        Assert.Equal(ImportRevocations.Stopped, AuthorizationOf(world, jobId).RevocationReason);
    }

    [Fact]
    public async Task ARealExpiryIsRecordedAsExpired()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        world.Clock.Advance(TimeSpan.FromHours(25));
        await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(new[] { (ImportRevocations.Expired, true) }, world.Authority.RevocationRequests.ToArray());
        Assert.Equal(ImportRevocations.Expired, AuthorizationOf(world, jobId).RevocationReason);
    }

    [Fact]
    public async Task TheImportersCancelSendsCancelledAsTheUser()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world);
        await world.Execution.CancelAsync(Importer, jobId, Ct);
        Assert.Equal(new[] { (ImportRevocations.Cancelled, false) }, world.Authority.RevocationRequests.ToArray());
        Assert.Equal(ImportRevocations.Cancelled, AuthorizationOf(world, jobId).RevocationReason);
    }

    [Fact]
    public async Task TheCompletionSendsCompletedAsTheUser()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, 1);
        for (var i = 0; i < 5 && !ImportJobStates.IsTerminal(Job(world, jobId).ImportJobState); i++)
        {
            await world.Execution.AdvanceAsync(Importer, jobId, new AdvanceImportRequest(), Ct);
        }

        Assert.Equal(ImportJobStates.Completed, Job(world, jobId).ImportJobState);
        Assert.Equal(new[] { (ImportRevocations.Completed, false) }, world.Authority.RevocationRequests.ToArray());
        Assert.Equal(ImportRevocations.Completed, AuthorizationOf(world, jobId).RevocationReason);
    }

    [Fact]
    public async Task AStepStopSendsStoppedAsTheUserNeverTheStopCode()
    {
        var world = new C13ImportWorld();
        var jobId = await ApprovedAsync(world, 1);
        world.Records.Refuse = _ =>
        {
            world.Records.Refuse = null;
            return new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
        };
        await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, jobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(ImportJobStates.Stale, Job(world, jobId).ImportJobState);
        Assert.Equal(new[] { (ImportRevocations.Stopped, false) }, world.Authority.RevocationRequests.ToArray());
        Assert.Equal(ImportRevocations.Stopped, AuthorizationOf(world, jobId).RevocationReason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("STALE")]
    [InlineData("IMPORT_EXPIRED")]
    [InlineData("IMPORT_FORM_VERSION_CHANGED")]
    [InlineData("cancelled")]
    public void TheRevocationRequestTakesOnlyAFixedReason(string reason)
    {
        var job = new ImportJob { ImportJobId = Guid.CreateVersion7() };
        Assert.Throws<ArgumentOutOfRangeException>(() => ImportRevocations.ForJob(Guid.CreateVersion7(), job, reason));
    }

    [Theory]
    [InlineData(ImportRevocations.Cancelled)]
    [InlineData(ImportRevocations.Completed)]
    [InlineData(ImportRevocations.ApprovalNotBound)]
    [InlineData(ImportRevocations.Stopped)]
    [InlineData(ImportRevocations.Expired)]
    public void EachFixedReasonIsSentAsIs(string reason)
    {
        var job = new ImportJob { ImportJobId = Guid.CreateVersion7() };
        Assert.Equal(reason, ImportRevocations.ForJob(Guid.CreateVersion7(), job, reason).ReasonCode);
    }
}
