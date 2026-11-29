using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Imports;

namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4 "Authority-side enforcement during execution"; review 2, m1): content <c>Prepare</c> and <c>Commit</c> of a
/// record registered under an import authorization, while the record has no first content head, require that authorization to be live
/// (unrevoked, unexpired) and the actor to be the importer. So a revoked or expired import cannot commit content registered before the
/// revocation, and nobody else (owner-team members, workloads, the protection migration) can write the first head. Records registered any
/// other way, and records with a first head, are unaffected. The first commit records on the item the operation it was committed under.
/// </summary>
public static class ImportContentGuard
{
    /// <summary>Operation abort reason when the commit-time guard refuses.</summary>
    public const string AbortReason = "IMPORT_AUTHORIZATION_NOT_LIVE_BEFORE_COMMIT";

    /// <summary>
    /// Returns the tracked approved item when the guard applies and passes (the caller stamps it at commit), null when it does not apply;
    /// throws <see cref="ImportErrorCodes.ContentNotAuthorized"/> when it applies and refuses. <paramref name="actorAuthorityUserId"/> is
    /// null for a workload (protection migration) operation.
    /// </summary>
    public static async Task<ImportAuthorizationItem?> RequireAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, RecordContentHead head, Guid? actorAuthorityUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(head);
        if (head.CommittedContentRevision != 0 || head.CommittedOperationId is not null)
        {
            return null;
        }

        var item = (await scope.ImportAuthorizations.FindItemsByRecordAsync(organizationId, [formRecordId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        if (item is null || item.RegisteredBySecurityCommandId is null)
        {
            // Not registered under an import authorization (an approved id registered by other means is not an import registration).
            return null;
        }

        var authorization = await scope.ImportAuthorizations.FindAsync(item.ImportAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != organizationId || !ImportRules.IsLiveFor(authorization, actorAuthorityUserId, now))
        {
            throw new AuthorityException(ImportErrorCodes.ContentNotAuthorized, 409, false, "the record was registered by an import whose authorization is not live for this actor");
        }

        return item;
    }

    /// <summary>Records on the item the operation that committed its first content head under the authorization (write-once).</summary>
    public static void RecordFirstContent(ImportAuthorizationItem item, Guid operationId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.FirstContentOperationId is null)
        {
            item.FirstContentOperationId = operationId;
            item.FirstContentCommittedOn = now;
        }
    }
}
