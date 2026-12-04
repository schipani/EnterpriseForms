using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.OrganizationOffboarding;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C17 (OD-AI-17): the Worker's offboarding disposition runs the retention purge engine at organization scope with the case id as the idempotent
/// operation, reports only a complete result (count-only) and nothing at all without the engine; one failing case never blocks another.
/// </summary>
public sealed class C17OffboardingDispositionTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Case = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnAuthorizedDispositionRunsTheRealEngineAtOrganizationScopeAndReportsOnlyWhenComplete()
    {
        // C17 integration: the real retention purge engine (in-memory business store); the Authority answers for the case id only once two
        // platform operators authorized its disposition (AuthorizationAuthority.Tests covers that acceptance on the Authority side).
        var w = new C16RetentionWorld();
        var org = C16RetentionWorld.Organization;
        var archived = w.AddArchivedRecord(ageDays: 1);
        var second = w.AddArchivedRecord(ageDays: 1);
        var held = w.AddArchivedRecord(ageDays: 1);
        var foreign = w.AddArchivedRecord(ageDays: 1, organization: C16RetentionWorld.OtherOrganization);
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new Contracts.Features.PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Matter retained past offboarding"), Ct);
        var authority = new FakeAuthority { Pending = [new(Case, org, DateTimeOffset.UtcNow)] };
        var runner = new OffboardingDispositionRunner(authority, w.Engine);

        // Not (yet) an Approved authorization at the Authority: nothing is disposed and nothing is reported.
        var refused = await runner.RunOnceAsync(Ct);
        Assert.Contains(nameof(AuthorityClientException), refused.FailureKinds);
        Assert.Empty(authority.Reports);
        Assert.Empty(w.Authority.PurgeCalls);
        Assert.Equal("Archived", archived.RecordStatus);

        // The Authority's answer for a case in the disposition-authorized stage: basis OrganizationOffboarding, proposed by the requesting
        // owner, decided by the platform operator who completed the two-operator stage.
        var now = DateTimeOffset.UtcNow;
        w.Authority.Authorizations[Case] = new AuthorityRetentionPurgeAuthorization(Case, org, RetentionDispositionBases.OrganizationOffboarding, "Approved", new string('b', 64),
            C16RetentionWorld.Owner, now, Guid.CreateVersion7(), now, now.AddDays(30));

        // A partial run (one item per call) resumes by operation id and reports nothing until it is complete.
        w.Options.ItemsPerCall = 1;
        var first = await runner.RunOnceAsync(Ct);
        Assert.Equal((1, 0, 1), (first.Pending, first.Reported, first.Resumable));
        Assert.Empty(authority.Reports);
        w.Options.ItemsPerCall = 200;
        var last = await runner.RunOnceAsync(Ct);
        Assert.Equal(1, last.Reported);

        // Organization scope, no retention period under offboarding, current holds observed, another organization untouched.
        Assert.Equal(("Deleted", "Deleted", "Archived", "Archived"), (archived.RecordStatus, second.RecordStatus, held.RecordStatus, foreign.RecordStatus));
        Assert.DoesNotContain(foreign.FormRecordId, w.Authority.PurgeCalls);
        var report = Assert.Single(authority.Reports);
        Assert.Equal(Case, report.CaseId);
        Assert.True(report.Command.IsComplete);
        var records = report.Command.Categories.Single(c => c.CategoryName == RetentionCategories.ArchivedRecords);
        Assert.Equal((2, 1), (records.DeletedCount, records.RetainedByLegalHoldCount));
        Assert.True(report.Command.Categories.Single(c => c.CategoryName == RetentionCategories.ImmutableSecurityEvidence).RetainedByImmutableAuditPolicyCount > 0);
    }

    [Fact]
    public async Task WithoutTheRetentionEngineNothingIsDisposedOrReported()
    {
        var authority = new FakeAuthority { Pending = [new(Case, Org, DateTimeOffset.UtcNow)] };
        var pass = await new OffboardingDispositionRunner(authority).RunOnceAsync(Ct);
        Assert.Contains("RetentionDispositionServiceUnavailable", pass.FailureKinds);
        Assert.Equal(0, authority.PendingReads);
        Assert.Empty(authority.Reports);
    }

    [Fact]
    public async Task AFailingCaseIsIsolatedAndRetriedOnTheNextPass()
    {
        var other = Guid.CreateVersion7();
        var authority = new FakeAuthority { Pending = [new(Case, Org, DateTimeOffset.UtcNow), new(other, Org, DateTimeOffset.UtcNow)], RefuseCase = Case };
        var pass = await new OffboardingDispositionRunner(authority, new FakeEngine()).RunOnceAsync(Ct);
        Assert.Equal(1, pass.Reported);
        Assert.Contains(nameof(AuthorityClientException), pass.FailureKinds);
        Assert.Equal(other, Assert.Single(authority.Reports).CaseId);
    }

    private sealed class FakeEngine : IRetentionDispositionService
    {
        public int CompleteAfter { get; init; } = 1;

        public List<RetentionDispositionRequest> Requests { get; } = [];

        public Task<RetentionDispositionResult> DisposeAsync(RetentionDispositionRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var complete = Requests.Count(r => r.DispositionOperationId == request.DispositionOperationId) >= CompleteAfter;
            return Task.FromResult(new RetentionDispositionResult(request.DispositionOperationId, complete,
                [new RetentionCategoryDisposition(RetentionCategories.DeletedRecords, 10, 3, 0, 0), new RetentionCategoryDisposition(RetentionCategories.ImmutableSecurityEvidence, 0, 0, 5, 0)]));
        }
    }

    private sealed class FakeAuthority : IOrganizationOffboardingAuthority
    {
        public List<AuthorityOffboardingDispositionItem> Pending { get; init; } = [];

        public Guid? RefuseCase { get; init; }

        public int PendingReads { get; private set; }

        public List<(Guid CaseId, OffboardingDispositionReportCommand Command)> Reports { get; } = [];

        public Task<AuthorityOffboardingDispositionPending> GetPendingOffboardingDispositionsAsync(OffboardingDispositionPendingLookup lookup, CancellationToken cancellationToken)
        {
            PendingReads++;
            return Task.FromResult(new AuthorityOffboardingDispositionPending(Pending.Where(p => !Reports.Any(r => r.CaseId == p.CaseId)).ToList(), Guid.Empty));
        }

        public Task<AuthorityOffboardingDispositionReportResult> ReportOffboardingDispositionAsync(Guid caseId, OffboardingDispositionReportCommand command, CancellationToken cancellationToken)
        {
            if (caseId == RefuseCase)
            {
                throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "test");
            }

            Reports.Add((caseId, command));
            return Task.FromResult(new AuthorityOffboardingDispositionReportResult(caseId, "Retained", true, Guid.Empty));
        }

        public Task<AuthorityOffboardingStatus> RequestOffboardingAsync(DelegatedUserContext user, OffboardingRequestCommand command, string idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityOffboardingStatus> WithdrawOffboardingAsync(DelegatedUserContext user, OffboardingWithdrawCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityOffboardingStatus> GetOffboardingStatusAsync(DelegatedUserContext user, OffboardingStatusLookup lookup, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityOffboardingReceipt> GetOffboardingReceiptAsync(DelegatedUserContext user, OffboardingReceiptLookup lookup, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
