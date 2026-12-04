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
    public async Task AnAuthorizedDispositionRunsAtOrganizationScopeAndReportsOnlyWhenComplete()
    {
        var authority = new FakeAuthority { Pending = [new(Case, Org, DateTimeOffset.UtcNow)] };
        var engine = new FakeEngine { CompleteAfter = 2 };
        var runner = new OffboardingDispositionRunner(authority, engine);

        var first = await runner.RunOnceAsync(Ct);
        Assert.Equal((1, 0, 1), (first.Pending, first.Reported, first.Resumable));
        Assert.Empty(authority.Reports); // a partial run reports nothing

        var second = await runner.RunOnceAsync(Ct);
        Assert.Equal(1, second.Reported);
        var request = Assert.Single(engine.Requests.Distinct());
        Assert.Equal(new RetentionDispositionRequest(Org, Case, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, null), request);
        var report = Assert.Single(authority.Reports);
        Assert.Equal(Case, report.CaseId);
        Assert.True(report.Command.IsComplete);
        Assert.Equal(3, report.Command.Categories.Single(c => c.CategoryName == RetentionCategories.DeletedRecords).RetainedByLegalHoldCount);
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
