using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// Phase C17 (OD-AI-15): the only way a data-governance grant releases record content. A content read (head, verification, history)
/// that names a governance export authorization (<see cref="VerifiedActor.GovernanceExportAuthorizationId"/>) is treated as a complete
/// read of the record <b>only</b> when all of these hold, otherwise it is the concealment-safe 404 (never a fallback to anything wider):
/// <list type="bullet">
/// <item>the authorization is a governance export of the caller's organization, requested by the caller, not revoked, and inside its
/// lifetime (generation deadline until published, then the artifact expiry);</item>
/// <item>its data-governance grant is <c>Executed</c> by exactly this authorization (not revoked);</item>
/// <item>the presented session is a live session of the caller;</item>
/// <item>the record is in the authorization's Authority-resolved record set.</item>
/// </list>
/// The record challenge gate still applies afterwards (challenged records are never released through a grant). A caller without the
/// header keeps exactly their own access.
/// </summary>
public static class GovernanceExportBasis
{
    /// <summary>True when the governance basis confers a complete read of <paramref name="formRecordId"/>; false when no governance authorization is named.</summary>
    public static async Task<bool> GrantsCompleteReadAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, Guid formRecordId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(bound);
        if (bound.Actor.GovernanceExportAuthorizationId is not { } exportAuthorizationId)
        {
            return false;
        }

        var authorization = await scope.Exports.FindAsync(exportAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != state.OrganizationId || !authorization.IsGovernance
            || authorization.RequestedByAuthorityUserId != bound.AuthorityUserId || authorization.AuthorizationRevokedOn is not null
            || now >= (authorization.ArtifactExpiresOn ?? authorization.GenerationDeadlineOn))
        {
            throw NotFound();
        }

        var grant = await scope.Exports.FindGrantAsync(authorization.DataGovernanceGrantId!.Value, cancellationToken).ConfigureAwait(false);
        if (grant is null || grant.GrantStatusName != DataGovernanceGrantStatuses.Executed || grant.ExecutedExportAuthorizationId != authorization.ExportAuthorizationId)
        {
            throw NotFound();
        }

        if (await RecordChallenges.RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, bound.Actor.DelegatedSessionDigestBase64, now, cancellationToken).ConfigureAwait(false) is null)
        {
            throw NotFound();
        }

        var resolved = System.Text.Json.JsonSerializer.Deserialize<List<Contracts.V1.ExportResolvedRecord>>(authorization.ResolvedRecordsJson, CanonicalJson.Options) ?? [];
        if (resolved.All(r => r.FormRecordId != formRecordId))
        {
            throw NotFound();
        }

        return true;
    }

    private static AuthorityException NotFound() => new(AuthorityErrorCodes.NotFound, 404, false);
}
