using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Sharing.RevokeShare;

/// <summary>Revocation is effective at the authority revision barrier; the local projection is updated afterwards and is irrelevant to enforcement.</summary>
public sealed class RevokeShareHandler(IBusinessStore store, IAuthorizationAuthorityClient authority, AuthorityCommandAwaiter awaiter, TimeProvider clock)
{
    /// <param name="useDevelopmentStepUp">G27: request the synthetic marker, which the Authority accepts only in its synthetic Development/Test configuration.</param>
    public async Task<CommandStatusResponse> HandleAsync(RequestContext context, Guid formRecordId, Guid recordShareId, string idempotencyKey, bool useDevelopmentStepUp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var user = context.ToDelegatedUser();
        var decision = await authority.CheckPermissionAsync(user, new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), ProtectedAction.ManageAccess), cancellationToken).ConfigureAwait(false);
        var payload = HumanCommandPayload.Serialize(new { record_share_id = recordShareId, form_record_id = formRecordId }, useDevelopmentStepUp);
        var command = await awaiter.SubmitAndAwaitAsync(user, new SecurityCommandRequest(context.OrganizationId, SecurityCommandKind.RevokeShare, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), decision.AuthorizationRevision, payload, "revoke share"), "revoke:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        var outcome = new CommandOutcome(command.CommandId, command.CommandStatus.ToString(), command.AuthorizationRevision, command.CommandStatus == SecurityCommandStatus.Effective);
        if (outcome.Effective)
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var share = await scope.FindShareProjectionAsync(context.OrganizationId, recordShareId, cancellationToken).ConfigureAwait(false);
            if (share is not null && share.ShareStatus == "Active")
            {
                share.ShareStatus = "Revoked";
                share.ShareRevokedOn = clock.GetUtcNow();
                share.ShareRevokedByUserId = context.LocalUserId;
                share.ShareRevision++;
                Audit.AuditRecorder.Record(scope, context, clock, Audit.AuditCategories.Access, Domain.Features.Audit.AuditActions.RecordAccessRevoked, "share revoked at the authority barrier", formRecordId, targetEntityType: "record_share", targetEntityId: recordShareId, metadata: new { commandId = command.CommandId });
                if (share.RecipientUserId is { } recipient)
                {
                    await Notifications.NotificationWriter.RecordForCommandAsync(scope, context.OrganizationId, recipient, context.LocalUserId, Domain.Features.Notifications.NotificationKinds.ShareRevoked, formRecordId, command.CommandId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                }

                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return new CommandStatusResponse(outcome);
    }
}
