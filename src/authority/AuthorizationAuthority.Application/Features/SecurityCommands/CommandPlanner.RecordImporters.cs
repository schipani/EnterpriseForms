using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.SecurityCommands;

/// <summary>Phase C13 WP1 (OD-C13-2 A, OD-C13-4 B, C-215; WP-0 §3.4, §3.6): the per-form <c>record_importer</c> relation and batched registration.</summary>
public static partial class CommandPlanner
{
    /// <summary>The relation name of the import permission on <c>form_definition</c> (schema: <c>permission import_records = record_importer</c>).</summary>
    public const string RecordImporterRelation = "record_importer";

    /// <summary>
    /// Grants or revokes <c>record_importer</c> on one form, exactly as <see cref="UpdateRecordExportersAsync"/> does for export:
    /// <list type="bullet">
    /// <item><c>administer_security</c> only (Security Administrators; an Organization Owner, Designer or record owner cannot);</item>
    /// <item>step-up through <see cref="HumanCommandStepUpGate"/> (synthetic in Development/Testing only; refused elsewhere);</item>
    /// <item>users only: the payload has no team lists (a team member list can be changed by an Organization Owner, so a team grant would be
    /// an indirect self-grant path), and every granted id must be an enabled user binding of the organization;</item>
    /// <item>no self-grant: a grant naming the actor is refused with <c>403 IMPORT_SELF_GRANT_REFUSED</c> (revoking oneself is allowed).</item>
    /// </list>
    /// An ordinary journalled command: it advances the authorization revision (it is rare). The step-up marker is stripped from the
    /// journalled payload.
    /// </summary>
    private static async Task<CommandPlan> UpdateRecordImportersAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, HumanCommandStepUpGate humanGate, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<UpdateRecordImportersPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormDefinition, payload.FormDefinitionId);
        if (!graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.SystemAdministrator))
        {
            throw AuthorityException.Forbidden("granting import permission requires administer_security");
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
            // G25 precedent: an administrator who can also create records cannot enable their own bulk import alone.
            throw new AuthorityException(ImportErrorCodes.SelfGrantRefused, 403, false, "a Security Administrator cannot grant import permission to themselves");
        }

        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload with { StepUpEvidence = null }) };
        var existing = graph.EdgesOf(ResourceTypeNames.FormDefinition, payload.FormDefinitionId, RecordImporterRelation).ToList();
        foreach (var user in payload.GrantUserIds)
        {
            await RequireUserBindingAsync(scope, organizationId, user, cancellationToken).ConfigureAwait(false);
            if (!existing.Any(e => e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == user))
            {
                plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, RecordImporterRelation, ResourceTypeNames.User, user, string.Empty));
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

    /// <summary>
    /// <c>RegisterImportedRecords</c> (OD-C13-4 B): one security command for a bounded batch (1..25) of approved items of one import
    /// authorization. For the batch: the authorization belongs to the actor, is presented from its bound live session, is unrevoked and
    /// unexpired; <c>import_records</c> and <c>create_record</c> still hold on every form of the batch; each form's latest registered version
    /// and layout digest are the approved ones; the owner team membership holds. For each item: it is in the approved set; the presented
    /// candidate digest, record id, form, form version and relationship are the approved ones; a root names the bound owner team (or none
    /// for a user-owned import), a child names none and names the approved parent item's record, which must already be registered under
    /// the same authorization. An item already registered under this authorization is idempotent success; every other item is planned with
    /// the unchanged RegisterRecord rules (<see cref="PlanRecordRegistrationAsync"/>). The batch is atomic and advances the authorization
    /// revision once. The session digest is never journalled.
    /// </summary>
    private static async Task<CommandPlan> RegisterImportedRecordsAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<RegisterImportedRecordsPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.Organization, organizationId);
        if (payload.ImportAuthorizationId == Guid.Empty || payload.AttemptNumber is < 1 or > 1000 || payload.Items is not { Count: > 0 } items || items.Count > ImportRules.MaximumBatchItems
            || items.Any(i => i is null || !EnterpriseForms.Integrity.Imports.ImportApprovedItemSetV1.IsItemPath(i.ItemPath))
            || items.Select(i => i.ItemPath).Distinct(StringComparer.Ordinal).Count() != items.Count || items.Select(i => i.FormRecordId).Distinct().Count() != items.Count)
        {
            throw new AuthorityException(ImportErrorCodes.BatchInvalid, 422, false, $"a batch names one authorization, an attempt number 1..1000 and 1..{ImportRules.MaximumBatchItems} distinct items");
        }

        // Phase C14b (OD-C14b-4 A): the catalogue heads the import execution validated against are still in force (organization lock held).
        var catalogFence = OrganizationCatalogs.OrganizationCatalogFence.Normalize(payload.CatalogPolicyFence);
        await OrganizationCatalogs.OrganizationCatalogFence.RequireAsync(scope, organizationId, catalogFence, cancellationToken).ConfigureAwait(false);

        var sessionDigest = ImportRules.SessionDigest(payload.SessionDigestBase64);
        var authorization = await scope.ImportAuthorizations.FindAsync(payload.ImportAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != organizationId || authorization.RequestedByAuthorityUserId != actor.AuthorityUserId)
        {
            throw new AuthorityException(ImportErrorCodes.AuthorizationNotAvailable, 404, false, "the import authorization is not available");
        }

        var session = await ImportRules.RequireSessionAsync(scope, organizationId, sessionDigest, actor, now, cancellationToken).ConfigureAwait(false);
        ImportRules.RequireLive(authorization, now);
        if (authorization.BoundAuthenticatedSessionId != session.AuthenticatedSessionId)
        {
            throw new AuthorityException(ImportErrorCodes.ResumeRequired, 409, false, "the import is bound to another session; rebind it here");
        }

        var approved = (await scope.ImportAuthorizations.FindItemsByPathAsync(authorization.ImportAuthorizationId, items.Select(i => i.ItemPath).ToList(), cancellationToken).ConfigureAwait(false))
            .ToDictionary(i => i.ItemPath, StringComparer.Ordinal);
        if (items.Any(i => !approved.ContainsKey(i.ItemPath)))
        {
            throw ItemNotApproved();
        }

        // Forms, permissions and owner for the batch, against the desired state read under the organization lock.
        var batchForms = approved.Values.Select(i => i.FormDefinitionId).ToHashSet();
        var boundForms = ImportAuthorizationService.BoundForms(authorization).Where(f => batchForms.Contains(f.FormDefinitionId)).ToList();
        if (boundForms.Count != batchForms.Count)
        {
            throw ItemNotApproved();
        }

        await ImportRules.RequireFormsAsync(scope, organizationId, graph, actor.AuthorityUserId, boundForms, approving: false, cancellationToken).ConfigureAwait(false);
        await ImportRules.RequireOwnerAsync(scope, organizationId, graph, actor.AuthorityUserId, authorization.OwnerSubjectKindName, authorization.OwnerTeamId, cancellationToken).ConfigureAwait(false);

        var parentPaths = approved.Values.Where(i => i.ParentItemPath is not null).Select(i => i.ParentItemPath!).Distinct(StringComparer.Ordinal).ToList();
        var parents = parentPaths.Count == 0
            ? new Dictionary<string, ImportAuthorizationItem>(StringComparer.Ordinal)
            : (await scope.ImportAuthorizations.FindItemsByPathAsync(authorization.ImportAuthorizationId, parentPaths, cancellationToken).ConfigureAwait(false)).ToDictionary(i => i.ItemPath, StringComparer.Ordinal);
        var rootTeam = authorization.OwnerSubjectKindName == ImportOwnerKinds.Team ? authorization.OwnerTeamId : null;

        var plan = new CommandPlan
        {
            NormalizedPayloadJson = CanonicalJson.Serialize(new RegisterImportedRecordsJournalPayload(authorization.ImportAuthorizationId, authorization.ImportJobId, payload.AttemptNumber,
                items.Select(i => new RegisterImportedRecordsJournalItem(i.FormRecordId, i.FormDefinitionId, i.FormVersionId, i.ParentFormRecordId, i.FormRelationshipDefinitionId, i.OwnerTeamId)).ToList(), catalogFence)),
        };
        foreach (var item in items)
        {
            var expected = approved[item.ItemPath];
            if (!ImportRules.DigestMatches(expected.ItemCandidateDigest, item.ItemCandidateDigestHex) || item.FormRecordId != expected.DerivedFormRecordId
                || item.FormDefinitionId != expected.FormDefinitionId || item.FormVersionId != expected.FormVersionId || item.FormRelationshipDefinitionId != expected.FormRelationshipDefinitionId
                || item.ParentFormRecordId != expected.ParentFormRecordId || item.OwnerTeamId != (expected.ParentItemPath is null ? rootTeam : null))
            {
                throw ItemNotApproved();
            }

            if (expected.ParentItemPath is { } parentPath && (!parents.TryGetValue(parentPath, out var parent) || parent.RegisteredBySecurityCommandId is null || parent.DerivedFormRecordId != expected.ParentFormRecordId))
            {
                // Just in time, one tree level per batch: the parent is registered (and committed) in an earlier batch of this authorization.
                throw new AuthorityException(ImportErrorCodes.ParentNotRegistered, 409, false, "a child's parent item is not registered under this import authorization yet");
            }

            if (expected.RegisteredBySecurityCommandId is not null)
            {
                // Already registered under this authorization (a replay after a crash or a lost response): idempotent success.
                var registered = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormRecord, expected.DerivedFormRecordId, cancellationToken).ConfigureAwait(false);
                if (registered is null || registered.ParentResourceEntityId != expected.FormDefinitionId)
                {
                    throw AuthorityException.NotRegistered("the registered import record is not in the registry");
                }

                if (registered.ResourceLifecycleState == ResourceLifecycleStates.Abandoned)
                {
                    // Phase C16 (OD-AI-10): an abandoned import registration is never resumed.
                    throw new AuthorityException(AuthorityErrorCodes.RecordRegistrationAbandoned, 409, false, "this imported record registration was abandoned");
                }

                continue;
            }

            await PlanRecordRegistrationAsync(scope, organizationId, actor, new RegisterRecordPayload(expected.DerivedFormRecordId, expected.FormDefinitionId, item.OwnerTeamId, expected.ParentFormRecordId,
                expected.FormRelationshipDefinitionId), graph, plan, cancellationToken).ConfigureAwait(false);
            plan.RegisteredImportItems.Add(expected);
        }

        return plan;
    }

    private static AuthorityException ItemNotApproved() => new(ImportErrorCodes.ItemNotApproved, 409, false, "a batch item is not an approved item of this import authorization");

    /// <summary>The journalled payload: identifiers only (never the session digest, item paths or candidate digests).</summary>
    private sealed record RegisterImportedRecordsJournalPayload(Guid ImportAuthorizationId, Guid ImportJobId, int AttemptNumber, IReadOnlyList<RegisterImportedRecordsJournalItem> Items,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CatalogPolicyFenceEntry>? CatalogPolicyFence = null);

    private sealed record RegisterImportedRecordsJournalItem(Guid FormRecordId, Guid FormDefinitionId, Guid FormVersionId, Guid? ParentFormRecordId, Guid? FormRelationshipDefinitionId, Guid? OwnerTeamId);
}
