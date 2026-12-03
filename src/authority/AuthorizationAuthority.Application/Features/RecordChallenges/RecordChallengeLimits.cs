using System.Globalization;
using AuthorizationAuthority.Application.Common;

namespace AuthorizationAuthority.Application.Features.RecordChallenges;

/// <summary>
/// Phase C15 review M2: bounded record-challenge resource settings, section <c>RecordChallenges</c>. Out-of-range values fail start-up.
/// Argon2id costs 64 MiB per evaluation, so the number of concurrent evaluations per Authority process is bounded
/// (<see cref="HashingConcurrencyLimit"/>, default the processor count clamped to 2..8) and a caller waits at most
/// <see cref="HashingWaitMilliseconds"/> for a slot; each user may attempt <see cref="VerifyRequestsPerMinute"/> verifications per minute
/// and organization (per Authority instance).
/// </summary>
public sealed class RecordChallengeOptions
{
    public const string SectionName = "RecordChallenges";

    public int HashingConcurrencyLimit { get; set; } = Math.Clamp(Environment.ProcessorCount, 2, 8);

    public int HashingWaitMilliseconds { get; set; } = 1000;

    public int VerifyRequestsPerMinute { get; set; } = 10;

    public void Validate()
    {
        static void Require(bool condition, string rule)
        {
            if (!condition)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{SectionName}: {rule}"));
            }
        }

        Require(HashingConcurrencyLimit is >= 1 and <= 32, "HashingConcurrencyLimit must be 1..32");
        Require(HashingWaitMilliseconds is >= 0 and <= 10_000, "HashingWaitMilliseconds must be 0..10000");
        Require(VerifyRequestsPerMinute is >= 1 and <= 120, "VerifyRequestsPerMinute must be 1..120");
    }
}

/// <summary>
/// Phase C15 review M2: the process-wide bound on concurrent Argon2id evaluations (register once, as a singleton). A caller that does not
/// obtain a slot within the configured wait is refused with 503 <c>RATE_LIMITED</c> (retryable, Retry-After 1 s), never queued without
/// bound: memory use stays at most limit x 64 MiB.
/// </summary>
public sealed class RecordChallengeHashingLimiter : IDisposable
{
    private readonly SemaphoreSlim slots;
    private readonly TimeSpan wait;

    public RecordChallengeHashingLimiter(RecordChallengeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        slots = new SemaphoreSlim(options.HashingConcurrencyLimit, options.HashingConcurrencyLimit);
        wait = TimeSpan.FromMilliseconds(options.HashingWaitMilliseconds);
    }

    /// <summary>Free slots now (diagnostics and tests).</summary>
    public int AvailableSlots => slots.CurrentCount;

    public async Task<T> RunAsync<T>(Func<T> evaluation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        using var slot = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        return evaluation();
    }

    /// <summary>Reserves one evaluation slot (released by disposing the lease); throws the busy refusal when none frees up in time.</summary>
    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        if (!await slots.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
        {
            throw Busy();
        }

        return new Lease(slots);
    }

    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                slots.Release();
            }
        }
    }

    public void Dispose() => slots.Dispose();

    internal static AuthorityException Busy() =>
        new(AuthorityErrorCodes.RateLimited, 503, true, "the passphrase cannot be evaluated right now; try again shortly") { RetryAfterSeconds = 1 };
}

/// <summary>
/// Phase C15 review M2: the verify endpoint's per-user rate limit — one token bucket per (organization, verified identity), per Authority
/// instance (the <c>IAuditAccessRateLimiter</c> pattern; implemented in the API host, where <c>System.Threading.RateLimiting</c> lives).
/// </summary>
public interface IRecordChallengeVerifyRateLimiter
{
    /// <summary>True when the actor's bucket for the organization had a token.</summary>
    bool TryAcquire(Guid organizationId, VerifiedActor actor);
}

/// <summary>Phase C15 review M2: the refusal of a verify call over the per-user rate (429 <c>RATE_LIMITED</c>, retryable).</summary>
public static class RecordChallengeVerifyRateLimit
{
    public static AuthorityException Limited() =>
        new(AuthorityErrorCodes.RateLimited, 429, true, "too many unlock attempts; wait a moment and try again") { RetryAfterSeconds = 60 };
}
