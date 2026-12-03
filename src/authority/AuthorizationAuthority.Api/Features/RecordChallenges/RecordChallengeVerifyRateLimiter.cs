using System.Threading.RateLimiting;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.RecordChallenges;

namespace AuthorizationAuthority.Api.Features.RecordChallenges;

/// <summary>
/// Phase C15 review M2: one token bucket per (organization, verified identity) for the verify endpoint, per Authority instance (the
/// <c>AuditAccessRateLimiter</c> pattern). Partitions are keyed by the verified identity, never by caller-chosen request fields.
/// </summary>
public sealed class RecordChallengeVerifyRateLimiter : IRecordChallengeVerifyRateLimiter, IDisposable
{
    private readonly PartitionedRateLimiter<(Guid Organization, VerifiedActor Actor)> limiter;

    public RecordChallengeVerifyRateLimiter(RecordChallengeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        limiter = PartitionedRateLimiter.Create<(Guid Organization, VerifiedActor Actor), string>(key => RateLimitPartition.GetTokenBucketLimiter(
            key.Organization.ToString("D") + "|" + key.Actor.IssuerUri + "|" + key.Actor.SubjectIdentifier,
            _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = options.VerifyRequestsPerMinute,
                TokensPerPeriod = options.VerifyRequestsPerMinute,
                ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
    }

    public bool TryAcquire(Guid organizationId, VerifiedActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        using var lease = limiter.AttemptAcquire((organizationId, actor));
        return lease.IsAcquired;
    }

    public void Dispose() => limiter.Dispose();
}
