using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.FormRecords.TransferOwnership;

/// <summary>
/// Ownership transfer is an authority command; the local owner projection is updated only after it is Effective and never consulted
/// for authorization. C10 M1-WP11 (WP-0 Section 3.7): the Effective command is also projected once as <c>RECORD_OWNERSHIP_TRANSFERRED</c>,
/// keyed by its security command id (target <c>security_command</c>), so an idempotent replay never records it twice and a pending
/// command is never shown as a completed transfer. This is a projection of the Authority's command, not a new event writer.
/// </summary>
public sealed class TransferOwnershipHandler(IBusinessStore store, IAuthorizationAuthorityClient authority, AuthorityCommandAwaiter awaiter, TimeProvider clock)
{
    /// <summary>The audit target type of a projection keyed by its Authority security command.</summary>
    public const string SecurityCommandTarget = "security_command";

    public async Task<CommandStatusResponse> HandleAsync(RequestContext context, Guid formRecordId, TransferOwnershipRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if ((request.NewOwnerUserId is null) == (request.NewOwnerTeamId is null) || string.IsNullOrWhiteSpace(request.TransferReason))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "exactly one new owner and a transfer reason are required") { Reason = ErrorReason.Of("NEW_OWNER_AND_REASON_REQUIRED") };
        }

        return await SubmitAsync(context, formRecordId, request, HumanCommandPayload.Serialize(new
        {
            form_record_id = formRecordId,
            new_owner_user_id = request.NewOwnerUserId,
            new_owner_team_id = request.NewOwnerTeamId,
        }, request.UseDevelopmentStepUp == true), idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Phase C17 (review C17-M7/m11): a migration import's transfer of an approved owner mapping. The payload names the job and the source
    /// claim; the Authority accepts it only for an owner-type entry of the job's live identity mapping approval made (with step-up) by this
    /// caller, so no step-up marker is sent here.
    /// </summary>
    public async Task<CommandStatusResponse> HandleMigratedAsync(RequestContext context, Guid formRecordId, Imports.Ports.MigratedOwnershipTransfer migrated, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(migrated);
        var request = new TransferOwnershipRequest(migrated.NewOwnerUserId, migrated.NewOwnerTeamId, "Owner from an approved migration identity mapping");
        if ((request.NewOwnerUserId is null) == (request.NewOwnerTeamId is null))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "exactly one new owner is required") { Reason = ErrorReason.Of("NEW_OWNER_AND_REASON_REQUIRED") };
        }

        return await SubmitAsync(context, formRecordId, request, System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            form_record_id = formRecordId,
            new_owner_user_id = request.NewOwnerUserId,
            new_owner_team_id = request.NewOwnerTeamId,
            migration_import_job_id = migrated.MigrationImportJobId,
            source_principal_kind = migrated.SourcePrincipalKind,
            source_principal_id = migrated.SourcePrincipalId,
            source_form_record_id = migrated.SourceFormRecordId,
        }), idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CommandStatusResponse> SubmitAsync(RequestContext context, Guid formRecordId, TransferOwnershipRequest request, System.Text.Json.JsonElement payload, string idempotencyKey, CancellationToken cancellationToken)
    {
        var user = context.ToDelegatedUser();
        var decision = await authority.CheckPermissionAsync(user, new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), ProtectedAction.TransferOwnership), cancellationToken).ConfigureAwait(false);
        // A system administrator override is validated by the authority; a denied discover check still returns the revision needed for CAS.
        var command = await awaiter.SubmitAndAwaitAsync(user, new SecurityCommandRequest(context.OrganizationId, SecurityCommandKind.TransferOwnership, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), decision.AuthorizationRevision, payload, request.TransferReason), "transfer:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        var outcome = new CommandOutcome(command.CommandId, command.CommandStatus.ToString(), command.AuthorizationRevision, command.CommandStatus == SecurityCommandStatus.Effective);
        if (outcome.Effective)
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var record = await scope.FindFormRecordAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
            if (record is not null)
            {
                record.OwnerUserId = request.NewOwnerUserId;
                record.OwnerTeamId = request.NewOwnerTeamId;
                record.ModifiedOn = clock.GetUtcNow();
                record.ModifiedByUserId = context.LocalUserId;
                if ((await scope.GetTargetAuditEventsAsync(context.OrganizationId, SecurityCommandTarget, command.CommandId, 1, cancellationToken).ConfigureAwait(false)).Count == 0)
                {
                    Audit.AuditRecorder.Record(scope, context, clock, Audit.AuditCategories.Access, Domain.Features.Audit.AuditActions.RecordOwnershipTransferred,
                        "record ownership transferred by the authority", formRecordId, targetEntityType: SecurityCommandTarget, targetEntityId: command.CommandId,
                        metadata: new { commandId = command.CommandId, reason = request.TransferReason });
                }

                if (request.NewOwnerUserId is { } newOwner)
                {
                    // C11 WP2: the new owner user is told once per Effective command (team owners: WP-0 Section 8).
                    await Notifications.NotificationWriter.RecordForCommandAsync(scope, context.OrganizationId, newOwner, context.LocalUserId, Domain.Features.Notifications.NotificationKinds.OwnershipReceived, formRecordId, command.CommandId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                }

                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return new CommandStatusResponse(outcome);
    }
}
