namespace EnterpriseForms.Application.Common.Authority;

/// <summary>
/// Waits a bounded time for a submitted command to become Effective (projection applied and archive receipt recorded).
/// Pending/CommittedAwaitingProjection/timeout is never treated as success (invariant A11); the caller surfaces the
/// command id so the client can poll. Rejected/FailedReconciliation surface as errors.
/// </summary>
public sealed class AuthorityCommandAwaiter(IAuthorizationAuthorityClient authority, TimeProvider clock)
{
    public static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(15);

    public IAuthorizationAuthorityClient Authority => authority;

    private static readonly AsyncLocal<Action<Guid>?> SubmissionObserver = new();

    /// <summary>
    /// C11 (review C11-R6): a passive, async-flow-scoped observer of the command id the Authority returned for a submission made below this call.
    /// It changes nothing in submission or waiting; it lets a caller tell a refusal before the command existed from a failure after it was
    /// committed (for example a status poll that fails after the command committed). Dispose to stop observing.
    /// </summary>
    public static IDisposable ObserveSubmissions(Action<Guid> onSubmitted)
    {
        ArgumentNullException.ThrowIfNull(onSubmitted);
        var previous = SubmissionObserver.Value;
        SubmissionObserver.Value = onSubmitted;
        return new ObserverScope(previous);
    }

    public async Task<SecurityCommandResult> SubmitAndAwaitAsync(DelegatedUserContext user, SecurityCommandRequest request, string idempotencyKey, CancellationToken cancellationToken, TimeSpan? budget = null)
    {
        var result = await authority.SubmitSecurityCommandAsync(user, request, idempotencyKey, cancellationToken).ConfigureAwait(false);
        SubmissionObserver.Value?.Invoke(result.CommandId);
        return await AwaitAsync(user, result, cancellationToken, budget).ConfigureAwait(false);
    }

    private sealed class ObserverScope(Action<Guid>? previous) : IDisposable
    {
        public void Dispose() => SubmissionObserver.Value = previous;
    }

    /// <param name="onPoll">C-137 (R-37) diagnostics: called once per status poll; it does not change the wait.</param>
    public async Task<SecurityCommandResult> AwaitAsync(DelegatedUserContext user, SecurityCommandResult result, CancellationToken cancellationToken, TimeSpan? budget = null, Action? onPoll = null)
    {
        var deadline = clock.GetUtcNow().Add(budget ?? DefaultBudget);
        var delay = TimeSpan.FromMilliseconds(60);
        while (true)
        {
            switch (result.CommandStatus)
            {
                case SecurityCommandStatus.Effective:
                    return result;
                case SecurityCommandStatus.Rejected:
                    throw new AuthorityClientException(result.RejectionReasonCode ?? "COMMAND_REJECTED", 422, false, "security command rejected: " + result.RejectionReasonCode) { CommandRejected = true };
                case SecurityCommandStatus.FailedReconciliation:
                    throw new AuthorityClientException("PROJECTION_DIVERGENCE", 503, false, "security command failed reconciliation; operator intervention required");
            }

            if (clock.GetUtcNow() >= deadline)
            {
                return result; // committed but not effective within budget: caller reports pending, never success
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(500, delay.TotalMilliseconds * 1.5));
            onPoll?.Invoke();
            result = await authority.GetSecurityCommandStatusAsync(user, result.CommandId, cancellationToken).ConfigureAwait(false);
        }
    }
}
