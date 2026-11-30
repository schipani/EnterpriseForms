using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;

namespace EnterpriseForms.Application.Features.Imports.RecordImporters;

/// <summary>
/// Phase C13 (OD-C13-2 A, WP-0 §3.4 "Permission"): who may import records into a form. Security administrators only (the Authority checks
/// administer_security, step-up and refuses direct and indirect self-grant; users only). The permission confers no record creation,
/// ownership or field permission. Display names come from the local directory; who holds the permission does not.
/// </summary>
public sealed class RecordImportersHandlers(IBusinessStore store, IAuthorizationAuthorityClient authority, AuthorityCommandAwaiter awaiter, IImportAuthorizationAuthority imports, TimeProvider clock)
{
    private static readonly JsonSerializerOptions PayloadOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<RecordImportersResponse> GetAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        AuthorityRecordImporters answer;
        try
        {
            answer = await imports.GetRecordImportersAsync(context.ToDelegatedUser(), new RecordImportersQuery(context.OrganizationId, formDefinitionId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 403)
        {
            throw new BusinessException("FORBIDDEN", 403, "record importers are administered by security administrators");
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
        {
            throw new BusinessException("NOT_FOUND", 404, "form definition not found");
        }

        if (answer.FormDefinitionId != formDefinitionId)
        {
            throw new BusinessException("AUTHORITY_RESPONSE_INVALID", 502, "the Authority's record importer list did not match the request");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var users = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
        return new RecordImportersResponse(formDefinitionId, answer.UserIds.Select(id => new FormAccessSubjectResponse("User", id, users.GetValueOrDefault(id) ?? id.ToString("D"))).ToList());
    }

    public async Task UpdateAsync(RequestContext context, Guid formDefinitionId, UpdateRecordImportersRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var grant = request.GrantUserIds ?? [];
        var revoke = request.RevokeUserIds ?? [];
        var decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.AdministerSecurity), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new BusinessException("FORBIDDEN", 403, "record importers are administered by security administrators");
        }

        var payload = JsonSerializer.SerializeToElement(new AuthorityUpdateRecordImportersPayload(formDefinitionId, grant, revoke, ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), PayloadOptions);
        var command = await awaiter.SubmitAndAwaitAsync(context.ToDelegatedUser(), new SecurityCommandRequest(context.OrganizationId, SecurityCommandKind.UpdateRecordImporters,
            new ResourceReference(ProtectedResourceKind.FormDefinition, formDefinitionId), decision.AuthorizationRevision, payload, "update record import permission"),
            $"record-importers:{formDefinitionId:N}:{Guid.CreateVersion7():N}", cancellationToken).ConfigureAwait(false);
        if (command.CommandStatus != SecurityCommandStatus.Effective)
        {
            throw new PendingCommandException(new CommandOutcome(command.CommandId, command.CommandStatus.ToString(), command.AuthorizationRevision, false));
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Security, AuditActions.RecordImportersChanged, "record import permission of a form changed", formDefinitionId: formDefinitionId,
            metadata: new { grantUsers = grant.Count, revokeUsers = revoke.Count, commandId = command.CommandId });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
