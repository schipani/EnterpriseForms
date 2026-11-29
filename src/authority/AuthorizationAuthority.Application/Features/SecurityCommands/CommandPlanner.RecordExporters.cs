using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.SecurityCommands;

/// <summary>Phase C12 WP1 (OD-C12-3 A, C-209; WP-0 §3.4): the per-form <c>record_exporter</c> relation.</summary>
public static partial class CommandPlanner
{
    /// <summary>The relation name of the export permission on <c>form_definition</c> (schema: <c>permission export_records = record_exporter</c>).</summary>
    public const string RecordExporterRelation = "record_exporter";

    /// <summary>
    /// Grants or revokes <c>record_exporter</c> on one form. Stricter than <see cref="UpdateFieldSearchersAsync"/>:
    /// <list type="bullet">
    /// <item><c>administer_security</c> only (Security Administrators; an Organization Owner, Designer or record owner cannot);</item>
    /// <item>step-up through <see cref="HumanCommandStepUpGate"/> (synthetic in Development/Testing only; refused elsewhere);</item>
    /// <item>users only: the payload has no team lists (a team member list can be changed by an Organization Owner, C12-DR2-2), and
    /// every granted id must be an enabled user binding of the organization;</item>
    /// <item>no self-grant: a grant naming the actor is refused with <c>403 EXPORT_SELF_GRANT_REFUSED</c> (revoking oneself is allowed).</item>
    /// </list>
    /// An ordinary journalled command: it advances the authorization revision (it is rare). The step-up marker is stripped from the
    /// journalled payload.
    /// </summary>
    private static async Task<CommandPlan> UpdateRecordExportersAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, HumanCommandStepUpGate humanGate, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<UpdateRecordExportersPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormDefinition, payload.FormDefinitionId);
        if (!graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.SystemAdministrator))
        {
            throw AuthorityException.Forbidden("granting export permission requires administer_security");
        }

        humanGate.RequireStepUp(payload.StepUpEvidence);
        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (payload.GrantUserIds is null || payload.RevokeUserIds is null)
        {
            throw AuthorityException.Invalid("grant_user_ids and revoke_user_ids are required (may be empty)");
        }

        var all = payload.GrantUserIds.Concat(payload.RevokeUserIds).ToList();
        if (all.Count == 0 || all.Count > 100 || all.Distinct().Count() != all.Count || all.Contains(Guid.Empty))
        {
            throw AuthorityException.Invalid("between 1 and 100 distinct grants or revocations are required");
        }

        if (payload.GrantUserIds.Contains(actor.AuthorityUserId))
        {
            // G25 precedent: an administrator who can also read records cannot enable their own bulk export alone.
            throw new AuthorityException(ExportErrorCodes.SelfGrantRefused, 403, false, "a Security Administrator cannot grant export permission to themselves");
        }

        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload with { StepUpEvidence = null }) };
        var existing = graph.EdgesOf(ResourceTypeNames.FormDefinition, payload.FormDefinitionId, RecordExporterRelation).ToList();
        foreach (var user in payload.GrantUserIds)
        {
            await RequireUserBindingAsync(scope, organizationId, user, cancellationToken).ConfigureAwait(false);
            if (!existing.Any(e => e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == user))
            {
                plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, RecordExporterRelation, ResourceTypeNames.User, user, string.Empty));
            }
        }

        foreach (var user in payload.RevokeUserIds)
        {
            plan.RemoveEdges.AddRange(existing.Where(e => e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == user));
        }

        if (plan.AddEdges.Count == 0 && plan.RemoveEdges.Count == 0)
        {
            throw AuthorityException.Invalid("nothing to change");
        }

        return plan;
    }
}
