using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.SecurityCommands;

/// <summary>Phase C16 (OD-AI-7, incident C-74 item R3): archiving and unarchiving a form definition.</summary>
public static partial class CommandPlanner
{
    /// <summary>
    /// Moves the form's registry row between <c>Active</c> and <c>Archived</c>. Rules:
    /// <list type="bullet">
    /// <item>the actor holds <c>design</c> on the form and is an organization owner (the G21-F-01 rule of version behaviour);</item>
    /// <item>step-up through <see cref="HumanCommandStepUpGate"/> (synthetic in Development/Testing only; refused elsewhere);</item>
    /// <item>the transition must change something (<c>409 FORM_LIFECYCLE_UNCHANGED</c> otherwise, so a retry can converge the business row).</item>
    /// </list>
    /// No edge changes: design, form users, searchers, exporters, importers, records and shares are untouched; only record registration
    /// (create, child create, import) refuses an Archived form. An ordinary journalled command that advances the authorization revision.
    /// </summary>
    private static async Task<CommandPlan> ChangeFormLifecycleAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, HumanCommandStepUpGate humanGate, bool archive, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<FormDefinitionLifecyclePayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormDefinition, payload.FormDefinitionId);
        var form = await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (!graph.CanDesignForm(actor.AuthorityUserId, payload.FormDefinitionId) || !graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            throw AuthorityException.Forbidden("archiving or unarchiving a form requires the design permission on the form and the organization owner role");
        }

        humanGate.RequireStepUp(payload.StepUpEvidence);
        var target = archive ? ResourceLifecycleStates.Archived : ResourceLifecycleStates.Active;
        if (form.ResourceLifecycleState == target)
        {
            throw new AuthorityException(AuthorityErrorCodes.FormLifecycleUnchanged, 409, false, archive ? "the form is already archived" : "the form is not archived");
        }

        // The tracked registry row changes in the command's transaction (identity and registration columns stay as registered).
        // C16-AIR-16: the journal body carries the transition itself (previous and new registry state of the form), so a journal replay or a
        // registry rebuild derives the archived state from the body and never restores an archived form as Active.
        var previous = form.ResourceLifecycleState;
        form.ResourceLifecycleState = target;
        return new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(new FormDefinitionLifecycleJournalPayload(payload.FormDefinitionId, ResourceTypeNames.FormDefinition, previous, target)) };
    }

    /// <summary>C16-AIR-16: the normalized (journaled) payload of ArchiveFormDefinition/UnarchiveFormDefinition — the registry transition, no step-up evidence.</summary>
    internal sealed record FormDefinitionLifecycleJournalPayload(Guid FormDefinitionId, string ResourceTypeName, string PreviousResourceLifecycleState, string ResourceLifecycleState);

    /// <summary>C16: the refusal of record registration for an Archived form (409, not retryable).</summary>
    internal static AuthorityException FormArchived() =>
        new(AuthorityErrorCodes.FormArchived, 409, false, "the form is archived; it takes no new records until it is unarchived");
}
