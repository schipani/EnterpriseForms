using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Common;

/// <summary>
/// The delegated end-user identity after the host validated the user assertion independently of the business API
/// (issuer, audience, signature, lifetime). Mapped to an <see cref="IdentityBinding"/> per organization by the authority;
/// never a client-supplied user id.
/// </summary>
public sealed record VerifiedActor(string IssuerUri, string SubjectIdentifier, string WorkloadName)
{
    /// <summary>
    /// Phase C15: the base64 SHA-256 digest of the caller's browser-session secret, from the trusted business workload's
    /// <c>X-Delegated-Session-Digest</c> header (absent for workers and jobs). It names an Authority session; the Authority accepts it only
    /// when that session is live and belongs to this actor's identity binding (record challenge unlocks are bound to it). Not an identity.
    /// </summary>
    public string? DelegatedSessionDigestBase64 { get; init; }

    /// <summary>
    /// Phase C17: the governance export authorization this content read serves (trusted business workload header). A reference, never a
    /// grant: <c>GovernanceExportBasis</c> decides whether it confers a complete read of one record of that export's resolved set.
    /// </summary>
    public Guid? GovernanceExportAuthorizationId { get; init; }
}

/// <summary>Resolved binding used inside a command/decision scope.</summary>
public sealed record BoundActor(VerifiedActor Actor, IdentityBinding Binding)
{
    public Guid AuthorityUserId => Binding.AuthorityUserId;
}
