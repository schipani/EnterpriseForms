using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// C17 organization offboarding: the business-plane routes of the private Authority contract. The owner routes carry the delegated
/// assertion; the disposition routes carry the workload credential alone (the Authority refuses them with a user assertion).
/// </summary>
public sealed partial class AuthorityHttpClient : IOrganizationOffboardingAuthority
{
    private const string OffboardingPath = "internal/v1/organization-offboarding";

    public Task<AuthorityOffboardingStatus> RequestOffboardingAsync(DelegatedUserContext user, OffboardingRequestCommand command, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return SendAsync<AuthorityOffboardingStatus>(HttpMethod.Post, OffboardingPath + "/request", user, command, idempotencyKey, cancellationToken);
    }

    public Task<AuthorityOffboardingStatus> WithdrawOffboardingAsync(DelegatedUserContext user, OffboardingWithdrawCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityOffboardingStatus>(HttpMethod.Post, OffboardingPath + "/withdraw", user, command, null, cancellationToken);
    }

    public Task<AuthorityOffboardingStatus> GetOffboardingStatusAsync(DelegatedUserContext user, OffboardingStatusLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityOffboardingStatus>(HttpMethod.Post, OffboardingPath + "/status", user, lookup, null, cancellationToken);
    }

    public Task<AuthorityOffboardingReceipt> GetOffboardingReceiptAsync(DelegatedUserContext user, OffboardingReceiptLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityOffboardingReceipt>(HttpMethod.Post, OffboardingPath + "/receipt", user, lookup, null, cancellationToken);
    }

    public Task<AuthorityOffboardingDispositionPending> GetPendingOffboardingDispositionsAsync(OffboardingDispositionPendingLookup lookup, CancellationToken cancellationToken) =>
        SendAsync<AuthorityOffboardingDispositionPending>(HttpMethod.Post, OffboardingPath + "/dispositions/pending", null, lookup, null, cancellationToken);

    public Task<AuthorityOffboardingDispositionReportResult> ReportOffboardingDispositionAsync(Guid caseId, OffboardingDispositionReportCommand command, CancellationToken cancellationToken) =>
        SendAsync<AuthorityOffboardingDispositionReportResult>(HttpMethod.Post, $"{OffboardingPath}/dispositions/{caseId:D}/report", null, command, null, cancellationToken);
}
