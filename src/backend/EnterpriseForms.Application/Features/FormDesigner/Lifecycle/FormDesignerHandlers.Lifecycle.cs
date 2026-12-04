using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormDesigner;

/// <summary>
/// Phase C16: form archive (OD-AI-7, incident C-74 item R3) and field lifecycle (OD-AI-8, CLAUDE.md §2.2).
/// <list type="bullet">
/// <item>Archive/Unarchive: the Authority's design permission on the form (404 otherwise) and the organization owner (403 otherwise, the
/// G21-F-01 rule); the Authority's <c>ArchiveFormDefinition</c>/<c>UnarchiveFormDefinition</c> command (step-up) is the decision that
/// stops record registration, and the business row mirrors it for listing. Nothing else changes: records stay readable, editable and
/// shareable; versions, fields and permissions are untouched.</item>
/// <item>Field lifecycle: business metadata of the field definition (no Authority state, as the other catalog columns); design permission;
/// optimistic on <c>field_definition_revision</c>; audited. Stored values, attachments and history are never touched.</item>
/// </list>
/// </summary>
public sealed partial class FormDesignerHandlers
{
    public const int LifecycleReasonMinimumLength = 3;

    public const int LifecycleReasonMaximumLength = 500;

    public Task<FormDefinitionDetailResponse> ArchiveAsync(RequestContext context, Guid formDefinitionId, ChangeFormArchiveStateRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        ChangeArchiveStateAsync(context, formDefinitionId, request, idempotencyKey, archive: true, cancellationToken);

    public Task<FormDefinitionDetailResponse> UnarchiveAsync(RequestContext context, Guid formDefinitionId, ChangeFormArchiveStateRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        ChangeArchiveStateAsync(context, formDefinitionId, request, idempotencyKey, archive: false, cancellationToken);

    private async Task<FormDefinitionDetailResponse> ChangeArchiveStateAsync(RequestContext context, Guid formDefinitionId, ChangeFormArchiveStateRequest request, string idempotencyKey, bool archive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var reason = RequireLifecycleReason(request.ChangeReason, required: true)!;
        await RequireDesignAsync(context, formDefinitionId, cancellationToken).ConfigureAwait(false);
        await RequireOrganizationOwnerAsync(context, archive ? "archive" : "unarchive", cancellationToken).ConfigureAwait(false);
        var target = archive ? FormLifecycleStatuses.Archived : FormLifecycleStatuses.Active;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var definition = await scope.FindFormDefinitionAsync(context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
            if (definition is null || definition.LifecycleStatus == FormLifecycleStatuses.Deleted)
            {
                throw new BusinessException("NOT_FOUND", 404, "form definition not found");
            }

            if (string.Equals(definition.LifecycleStatus, target, StringComparison.Ordinal))
            {
                // Re-sending a change that already took effect returns the current form without a second command or audit event.
                return await GetAsync(context, formDefinitionId, cancellationToken).ConfigureAwait(false);
            }

            if (request.ExpectedFormDefinitionRevision != definition.FormDefinitionRevision)
            {
                throw new BusinessException("FORM_DEFINITION_MODIFIED_CONCURRENTLY", 409, "the form's settings were changed by someone else; reload and retry");
            }
        }

        // The Authority decides first (design, organization owner, step-up); its registry state is what refuses new records.
        var user = context.ToDelegatedUser();
        var revision = await authority.CheckPermissionAsync(user, new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganization), cancellationToken).ConfigureAwait(false);
        var payload = HumanCommandPayload.Serialize(new { form_definition_id = formDefinitionId }, request.UseDevelopmentStepUp);
        Guid? commandId = null;
        try
        {
            var command = await awaiter.SubmitAndAwaitAsync(user, new SecurityCommandRequest(context.OrganizationId, archive ? SecurityCommandKind.ArchiveFormDefinition : SecurityCommandKind.UnarchiveFormDefinition,
                new ResourceReference(ProtectedResourceKind.FormDefinition, formDefinitionId), revision.AuthorizationRevision, payload, reason), (archive ? "form-archive:" : "form-unarchive:") + idempotencyKey, cancellationToken).ConfigureAwait(false);
            if (command.CommandStatus != SecurityCommandStatus.Effective)
            {
                throw new PendingCommandException(new CommandOutcome(command.CommandId, command.CommandStatus.ToString(), command.AuthorizationRevision, false));
            }

            commandId = command.CommandId;
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == FormLifecycleUnchangedCode)
        {
            // The Authority already holds the target state (an earlier change whose business update did not commit): converge the row.
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var definition = await scope.FindFormDefinitionAsync(context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false)
                             ?? throw new BusinessException("NOT_FOUND", 404, "form definition not found");
            if (!string.Equals(definition.LifecycleStatus, target, StringComparison.Ordinal))
            {
                definition.LifecycleStatus = target;
                definition.FormDefinitionRevision++;
                definition.ModifiedOn = clock.GetUtcNow();
                definition.ModifiedByUserId = context.LocalUserId;
                AuditRecorder.Record(scope, context, clock, AuditCategories.Form, archive ? AuditActions.FormArchived : AuditActions.FormUnarchived,
                    archive ? "form archived (no new records; existing records, versions and permissions unchanged)" : "form unarchived (records can be created again)", formDefinitionId: formDefinitionId,
                    targetEntityType: "form_definition", targetEntityId: formDefinitionId,
                    metadata: new { formDefinitionRevision = definition.FormDefinitionRevision, authorityCommandId = commandId, changeReason = reason });
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return await GetAsync(context, formDefinitionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The Authority's refusal of an Archive of an archived form or an Unarchive of an active one.</summary>
    public const string FormLifecycleUnchangedCode = "FORM_LIFECYCLE_UNCHANGED";

    /// <summary>Sets a field's lifecycle (Available, Deprecated, Retired). Re-sending the current status changes nothing.</summary>
    public async Task<FieldDefinitionResponse> ChangeFieldLifecycleAsync(RequestContext context, Guid formDefinitionId, Guid fieldDefinitionId, ChangeFieldLifecycleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!FieldLifecycleStatuses.IsKnown(request.LifecycleStatus))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "lifecycleStatus must be Available, Deprecated or Retired") { Reason = ErrorReason.Of("FIELD_LIFECYCLE_UNKNOWN"), FieldKeys = ["lifecycleStatus"] };
        }

        var reason = RequireLifecycleReason(request.ChangeReason, required: false);
        await RequireDesignAsync(context, formDefinitionId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var field = await scope.FindFieldDefinitionAsync(formDefinitionId, fieldDefinitionId, cancellationToken).ConfigureAwait(false)
                    ?? throw new BusinessException("NOT_FOUND", 404, "field not found");
        var previous = field.LifecycleStatus;
        if (!string.Equals(previous, request.LifecycleStatus, StringComparison.Ordinal))
        {
            if (request.ExpectedFieldRevision != field.FieldDefinitionRevision)
            {
                throw new BusinessException("FIELD_REVISION_CONFLICT", 409, "the field was changed by someone else; reload and retry");
            }

            var now = clock.GetUtcNow();
            field.LifecycleStatus = request.LifecycleStatus;
            field.FieldDefinitionRevision++;
            field.ModifiedOn = now;
            field.ModifiedByUserId = context.LocalUserId;
            var action = request.LifecycleStatus switch
            {
                FieldLifecycleStatuses.Deprecated => AuditActions.FieldDeprecated,
                FieldLifecycleStatuses.Retired => AuditActions.FieldRetired,
                _ => AuditActions.FieldReinstated,
            };
            AuditRecorder.Record(scope, context, clock, AuditCategories.Form, action, "field lifecycle changed (stored values, attachments and history unchanged)", formDefinitionId: formDefinitionId, fieldDefinitionId: fieldDefinitionId,
                metadata: new { fieldKey = field.FieldKey, previousLifecycleStatus = previous, lifecycleStatus = field.LifecycleStatus, fieldDefinitionRevision = field.FieldDefinitionRevision, changeReason = reason });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var options = (await scope.GetFieldOptionsAsync(formDefinitionId, cancellationToken).ConfigureAwait(false)).Where(o => o.FieldDefinitionId == fieldDefinitionId).ToList();
        return ToFieldResponses([field], options)[0];
    }

    /// <summary>
    /// OD-AI-8: a new version cannot place a Retired field. Every retired field the layout places is listed (keys, ordinal order) so the
    /// designer can remove or reinstate each one; nothing is published.
    /// </summary>
    internal static void RefuseRetiredFields(IEnumerable<Guid> placedFieldIds, IReadOnlyCollection<FieldDefinition> fields)
    {
        var placed = placedFieldIds.ToHashSet();
        var retired = fields.Where(f => placed.Contains(f.FieldDefinitionId) && f.LifecycleStatus == FieldLifecycleStatuses.Retired)
            .Select(f => f.FieldKey).Order(StringComparer.Ordinal).ToList();
        if (retired.Count > 0)
        {
            throw new BusinessException("FIELD_RETIRED", 422, $"retired fields cannot be published in a new version; remove or reinstate: {string.Join(", ", retired)}")
            {
                Reason = ErrorReason.Of("FIELD_RETIRED_IN_LAYOUT").Number("count", retired.Count),
                FieldKeys = retired,
            };
        }
    }

    /// <summary>G21-F-01 rule for archive and unarchive: the organization owner (Authority <c>ManageOrganization</c>), after the design check.</summary>
    private async Task RequireOrganizationOwnerAsync(RequestContext context, string operation, CancellationToken cancellationToken)
    {
        var decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganization), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new BusinessException("FORBIDDEN", 403, $"only the organization owner may {operation} a form");
        }
    }

    private static string? RequireLifecycleReason(string? text, bool required)
    {
        var reason = text?.Trim() ?? string.Empty;
        if (reason.Length == 0 && !required)
        {
            return null;
        }

        if (reason.Length is < LifecycleReasonMinimumLength or > LifecycleReasonMaximumLength || reason.Any(char.IsControl))
        {
            throw new BusinessException("INVALID_REQUEST", 422, $"a change reason of {LifecycleReasonMinimumLength}-{LifecycleReasonMaximumLength} characters (no control characters) is required")
            {
                Reason = ErrorReason.Of("CHANGE_REASON_INVALID").Number("minLength", LifecycleReasonMinimumLength).Number("maxLength", LifecycleReasonMaximumLength),
                FieldKeys = ["changeReason"],
            };
        }

        return reason;
    }
}
