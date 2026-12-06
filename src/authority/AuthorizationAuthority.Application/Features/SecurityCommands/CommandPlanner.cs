using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using EnterpriseForms.Integrity.Merkle;

namespace AuthorizationAuthority.Application.Features.SecurityCommands;

/// <summary>The validated effect of one command: exact edge additions/removals and registry changes.</summary>
public sealed class CommandPlan
{
    public List<(string ResourceType, Guid ResourceId, string Relation, string SubjectType, Guid SubjectId, string SubjectRelation)> AddEdges { get; } = [];

    public List<AuthorityRelationshipEdge> RemoveEdges { get; } = [];

    public List<AuthorityResource> RegisterResources { get; } = [];

    public List<AuthorityResource> RevokeResources { get; } = [];

    /// <summary>Previously revoked registry rows that become Active again under this command (the registry key is unique per entity).</summary>
    public List<AuthorityResource> ReactivateResources { get; } = [];

    /// <summary>C16-AIR-R02: the field's first encryption upgrade, set only when none is recorded yet (write-once fact).</summary>
    public (Guid FieldDefinitionId, Guid FormDefinitionId)? FirstProtectionUpgrade { get; set; }

    /// <summary>Organization protection policy written by this command (UpdateMandatoryPolicy), new or tracked.</summary>
    public OrganizationProtectionPolicy? ProtectionPolicy { get; set; }

    public bool ProtectionPolicyIsNew { get; set; }

    /// <summary>Phase C7 M2 (OD-3): a newly registered published form version.</summary>
    public PublishedFormVersion? PublishedVersion { get; set; }

    /// <summary>Phase C7 M2 (AC-6): new approvals and tracked approvals whose state or binding this command changes.</summary>
    public List<FieldSearchApproval> NewApprovals { get; } = [];

    public List<FieldSearchApproval> ChangedApprovals { get; } = [];

    /// <summary>C-188 (D-H7): field-to-form bindings first established by this command (persisted in its transaction).</summary>
    public List<FieldFormBinding> NewFieldFormBindings { get; } = [];

    /// <summary>C-188 BF-1: the publication staged by PrepareFormVersionPublication (persisted in its transaction).</summary>
    public FormVersionPublication? NewPublication { get; set; }

    /// <summary>C-188 BF-1: Pending publications this command resolved (tracked; their resolution is stamped in its transaction).</summary>
    public List<FormVersionPublication> ResolvedPublications { get; } = [];

    /// <summary>IX-1: set by the one caller that applies the search-index coverage changes for these approvals in the same transaction.</summary>
    internal bool SearchIndexChangesAppliedByCaller { get; set; }

    /// <summary>The policy whose search_policy_revision advances because field search policy changed under this command.</summary>
    public OrganizationProtectionPolicy? SearchPolicyToAdvance { get; set; }

    /// <summary>C8 M2 (AC-7): a new two-owner proposal (its id becomes the command id) or a tracked proposal this command consumes.</summary>
    public OrganizationRoleChangeProposal? NewProposal { get; set; }

    public OrganizationRoleChangeProposal? ConsumedProposal { get; set; }

    /// <summary>C8 M2 (AC-7.2): tracked bindings whose membership this command disables or re-enables, and sessions it revokes.</summary>
    public IdentityBinding? BindingToDisable { get; set; }

    public IdentityBinding? BindingToEnable { get; set; }

    public List<Domain.Features.Sessions.AuthenticatedSession> SessionsToRevoke { get; } = [];

    /// <summary>C8 M2 (AC-7.4): a new membership request (its id becomes the command id), stale pending ones recorded as expired, and an operator-approved request with its new binding.</summary>
    public OrganizationMembershipRequest? NewMembershipRequest { get; set; }

    public List<OrganizationMembershipRequest> ExpiredMembershipRequests { get; } = [];

    /// <summary>C8 M2 (AC-7.5): the Pending request this command cancels (alone) or replaces (together with <see cref="NewMembershipRequest"/>), with who and why.</summary>
    public OrganizationMembershipRequest? CancelledMembershipRequest { get; set; }

    public Guid CancelledByAuthorityUserId { get; set; }

    public string CancellationReason { get; set; } = string.Empty;

    public OrganizationMembershipRequest? ApprovedMembershipRequest { get; set; }

    /// <summary>C8 M2 Stage 2: pending Platform Operator approvals of a request this command moves out of Pending, closed (Invalidated) in the same transaction.</summary>
    public List<(PlatformOperatorApproval Approval, string Reason)> InvalidatedPlatformApprovals { get; } = [];

    public IdentityBinding? NewBinding { get; set; }

    public string NormalizedPayloadJson { get; set; } = "{}";

    /// <summary>BL-DOCSEC-01 DS-1: the organization document security policy row this command writes (stamped with the command when applied).</summary>
    public Domain.Features.DocumentSecurity.OrganizationDocumentSecurityPolicy? DocumentSecurityPolicy { get; set; }

    public bool DocumentSecurityPolicyIsNew { get; set; }

    /// <summary>BL-DOCSEC-01 DS-2a: an owner PIN command's registration change and unlock revocations (applied in the command's transaction).</summary>
    public DocumentPinPlanChange? DocumentPinChange { get; set; }

    /// <summary>
    /// C8 M4 (AC-8.1): when set, replaces the request's free-text change reason on the journaled command. Security Auditor
    /// commands record only their structured reason code there, whatever the caller sent as <c>change_reason</c>.
    /// </summary>
    public string? CommandReasonOverride { get; set; }

    /// <summary>C10 M1-WP3: share metadata persisted alongside the resource registration (depth, parent, revision).</summary>
    public Domain.Features.Sharing.ShareResourceMetadata? ShareMetadata { get; set; }

    /// <summary>C10 WP8: document bindings staged with the command (attributed to it when applied).</summary>
    internal List<Domain.Features.Sharing.ShareDocumentBinding> AddDocumentBindings { get; } = [];

    /// <summary>C10 WP8: existing bindings whose flags or version boundary this command replaces (re-attributed when applied).</summary>
    internal List<(Domain.Features.Sharing.ShareDocumentBinding Binding, ShareDocumentEntry Entry, int Version)> UpdatedDocumentBindings { get; } = [];

    /// <summary>C10 WP8: bindings of documents this command removes from the share.</summary>
    internal List<Domain.Features.Sharing.ShareDocumentBinding> RemovedDocumentBindings { get; } = [];

    internal (Domain.Features.Sharing.ShareResourceMetadata Metadata, long Revision, DateTimeOffset? ExpiresOn)? ShareMetadataUpdate { get; set; }
    /// <summary>C10 M1-WP5: descendant shares invalidated by this command (revoke, expiry, narrowing, path loss), with reason.</summary>
    internal List<(AuthorityResource Resource, Domain.Features.Sharing.ShareResourceMetadata Metadata, string Reason)> InvalidatedDescendantShares { get; } = [];

    /// <summary>C10 M1-WP9: the share whose revocation, expiry or narrowing invalidated <see cref="InvalidatedDescendantShares"/>.</summary>
    internal Guid? InvalidationSourceShareId { get; set; }

    /// <summary>C10 M1-WP9: the accepted scope change of an UpdateShareScope command (journal evidence: counts and flags only).</summary>
    internal ShareScopeChangeEvidence? ShareScopeChange { get; set; }

    /// <summary>C10 M1-WP6/WP9: the share an ExpireShare command converged (journal evidence of the <c>ShareExpired</c> event).</summary>
    internal ShareExpiryEvidence? ShareExpiry { get; set; }

    /// <summary>Phase C13 WP1: tracked approved import items this command registers (stamped with the command when applied).</summary>
    internal List<Domain.Features.Imports.ImportAuthorizationItem> RegisteredImportItems { get; } = [];
}

/// <summary>C10 M1-WP6: what an ExpireShare command converged and under whose decision (WP-0 Section 4 "Journal attribution").</summary>
internal sealed record ShareExpiryEvidence(
    Guid RecordShareId,
    Guid FormRecordId,
    DateTimeOffset ShareExpiresOn,
    DateTimeOffset EvaluatedOn,
    long ShareRevision,
    Guid ExpirySourceSecurityCommandId);

/// <summary>
/// C10 M1-WP9: what an accepted UpdateShareScope changed, without the scope itself: no field item ids, no expiry value, no step-up
/// evidence and no reason.
/// </summary>
internal sealed record ShareScopeChangeEvidence(
    Guid RecordShareId,
    Guid FormRecordId,
    long PreviousShareRevision,
    long ShareRevision,
    string RecipientRole,
    bool RoleChanged,
    int FieldItemCount,
    int FieldItemsAdded,
    int FieldItemsRemoved,
    bool ExpiryChanged,
    bool HasExpiry);

/// <summary>
/// Kind-specific validation of security commands against the authoritative desired state. Each kind enforces
/// actor privilege, same-organization binding and structural invariants (one owner, registered resources,
/// bounded delegation). Unknown or unimplemented kinds are rejected; there is no generic relationship writer.
/// </summary>
public static partial class CommandPlanner
{
    public static async Task<CommandPlan> PlanAsync(
        IAuthorityScope scope,
        Guid organizationId,
        BoundActor actor,
        SecurityCommandRequest request,
        DesiredStateGraph graph,
        CancellationToken cancellationToken,
        FieldSearchApprovalGate? approvalGate = null,
        DateTimeOffset? now = null,
        FormPublicationAbandonmentVerifier? abandonmentVerifier = null,
        HumanCommandStepUpGate? humanCommandGate = null,
        DocumentSecurity.DocumentSecurityAvailability? documentSecurityAvailability = null,
        DocumentSecurity.DocumentPinCrypto? documentPinCrypto = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var at = now ?? DateTimeOffset.UtcNow;
        var gate = approvalGate ?? FieldSearchApprovalGate.Unavailable;
        var humanGate = humanCommandGate ?? HumanCommandStepUpGate.Unavailable;
        // BL-DOCSEC-01 DS-2a: the deployment's availability narrowed to the organization (Protected only once its K_pin is proven).
        var availability = await DocumentSecurity.DocumentPinKeys.AvailabilityAsync(scope, organizationId, documentSecurityAvailability ?? DocumentSecurity.DocumentSecurityAvailability.SecuredOnly, cancellationToken).ConfigureAwait(false);
        var plan = request.CommandKind switch
        {
            SecurityCommandKind.RegisterTeam => await RegisterTeamAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.AddTeamMember => await TeamMembershipAsync(scope, organizationId, actor, request, graph, add: true, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RemoveTeamMember => await TeamMembershipAsync(scope, organizationId, actor, request, graph, add: false, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RegisterFormDefinition => await RegisterFormDefinitionAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UpdateFormUsers => await UpdateFormUsersAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RegisterRecord => await RegisterRecordAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.TransferOwnership => await TransferOwnershipAsync(scope, organizationId, actor, request, graph, humanGate, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.CreateShare => await CreateShareAsync(scope, organizationId, actor, request, graph, humanGate, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UpdateShareScope => await UpdateShareScopeAsync(scope, organizationId, actor, request, graph, humanGate, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RevokeShare => await RevokeShareAsync(scope, organizationId, actor, request, graph, humanGate, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UnlinkChildRecord => await UnlinkChildRecordAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.PublishFormSecurityRevision => await PublishFormSecurityRevisionAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UpdateMandatoryPolicy => await UpdateMandatoryPolicyAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.ReclassifyField => await ReclassifyFieldAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RegisterPublishedFormVersion => await RegisterPublishedFormVersionAsync(scope, organizationId, actor, request, graph, approvalGate ?? FieldSearchApprovalGate.Unavailable, availability, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.PrepareFormVersionPublication => await PrepareFormVersionPublicationAsync(scope, organizationId, actor, request, graph, gate, availability, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.ResolveFormVersionPublication => await ResolveFormVersionPublicationAsync(scope, organizationId, actor, request, graph, approvalGate ?? FieldSearchApprovalGate.Unavailable, abandonmentVerifier ?? FormPublicationAbandonmentVerifier.Unconfigured, at, availability, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.ApproveFieldSearch => await ApproveFieldSearchAsync(scope, organizationId, actor, request, graph, approvalGate ?? FieldSearchApprovalGate.Unavailable, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.WithdrawFieldSearch => await WithdrawFieldSearchAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UpdateFieldSearchers => await UpdateFieldSearchersAsync(scope, organizationId, actor, request, graph, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UpdateRecordExporters => await UpdateRecordExportersAsync(scope, organizationId, actor, request, graph, humanGate, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UpdateRecordImporters => await UpdateRecordImportersAsync(scope, organizationId, actor, request, graph, humanGate, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RegisterImportedRecords => await RegisterImportedRecordsAsync(scope, organizationId, actor, request, graph, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.ArchiveFormDefinition => await ChangeFormLifecycleAsync(scope, organizationId, actor, request, graph, humanGate, archive: true, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UnarchiveFormDefinition => await ChangeFormLifecycleAsync(scope, organizationId, actor, request, graph, humanGate, archive: false, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.GrantSystemRole => await SecurityAdministratorAsync(scope, organizationId, actor, request, graph, approvalGate ?? FieldSearchApprovalGate.Unavailable, appoint: true, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RevokeSystemRole => await SecurityAdministratorAsync(scope, organizationId, actor, request, graph, approvalGate ?? FieldSearchApprovalGate.Unavailable, appoint: false, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.GrantOrganizationRole => await OrganizationRoleAsync(scope, organizationId, actor, request, graph, gate, at, grant: true, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RevokeOrganizationRole => await OrganizationRoleAsync(scope, organizationId, actor, request, graph, gate, at, grant: false, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.ProposeOrganizationOwnerChange => await ProposeOwnerChangeAsync(scope, organizationId, actor, request, graph, gate, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.DisableIdentityBinding => await MembershipStateAsync(scope, organizationId, actor, request, graph, gate, at, enable: false, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.EnableIdentityBinding => await MembershipStateAsync(scope, organizationId, actor, request, graph, gate, at, enable: true, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.RequestOrganizationMembership => await RequestMembershipAsync(scope, organizationId, actor, request, graph, gate, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.CancelOrganizationMembershipRequest => await CancelMembershipRequestAsync(scope, organizationId, actor, request, graph, gate, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.UpdateDocumentSecurityPolicy => await UpdateDocumentSecurityPolicyAsync(scope, organizationId, actor, request, graph, humanGate, availability, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.ProtectDocument or SecurityCommandKind.ChangeDocumentPin or SecurityCommandKind.UnprotectDocument or SecurityCommandKind.ReadmitDocumentPinUser
                => await DocumentPinCommandAsync(scope, organizationId, actor, request, graph, humanGate, availability, documentPinCrypto, at, cancellationToken).ConfigureAwait(false),
            SecurityCommandKind.ReplaceOrganizationMembershipRequest => await ReplaceMembershipRequestAsync(scope, organizationId, actor, request, graph, gate, at, cancellationToken).ConfigureAwait(false),
            _ => throw new AuthorityException(AuthorityErrorCodes.CommandKindNotImplemented, 422, false, $"command kind {request.CommandKind} is not implemented in Stage A"),
        };

        // C8 M2 Stage 2: a request leaving Pending (owner cancel or replace, recorded expiry) closes its pending operator approval in the same transaction.
        if (plan.CancelledMembershipRequest is { } cancelled)
        {
            var reason = plan.NewMembershipRequest is null ? PlatformApprovalClosureReasons.RequestCancelled : PlatformApprovalClosureReasons.RequestReplaced;
            plan.InvalidatedPlatformApprovals.AddRange((await PlatformApprovalLedger.PendingForRequestAsync(scope, cancelled.OrganizationMembershipRequestId, cancellationToken).ConfigureAwait(false)).Select(a => (a, reason)));
        }

        foreach (var expired in plan.ExpiredMembershipRequests)
        {
            plan.InvalidatedPlatformApprovals.AddRange((await PlatformApprovalLedger.PendingForRequestAsync(scope, expired.OrganizationMembershipRequestId, cancellationToken).ConfigureAwait(false)).Select(a => (a, PlatformApprovalClosureReasons.RequestExpired)));
        }

        return plan;
    }

    private static bool IsOrganizationAdministrator(DesiredStateGraph graph, Guid organizationId, Guid userId) =>
        graph.HasOrganizationRole(organizationId, userId, OrganizationRoleNames.OrganizationOwner)
        || graph.HasOrganizationRole(organizationId, userId, OrganizationRoleNames.SystemAdministrator);

    private static async Task<CommandPlan> RegisterTeamAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<RegisterTeamPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.Team, payload.TeamId);
        if (!IsOrganizationAdministrator(graph, organizationId, actor.AuthorityUserId))
        {
            throw AuthorityException.Forbidden("team registration requires organization owner or system administrator");
        }

        if (await scope.FindResourceAsync(organizationId, ResourceTypeNames.Team, payload.TeamId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw AuthorityException.Invalid("team already registered");
        }

        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload) };
        plan.RegisterResources.Add(NewResource(organizationId, ResourceTypeNames.Team, payload.TeamId, null));
        return plan;
    }

    private static async Task<CommandPlan> TeamMembershipAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, bool add, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<TeamMemberPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.Team, payload.TeamId);
        if (!IsOrganizationAdministrator(graph, organizationId, actor.AuthorityUserId))
        {
            throw AuthorityException.Forbidden("team membership changes require organization owner or system administrator");
        }

        if (add && payload.MemberUserId == actor.AuthorityUserId)
        {
            // Security administration never becomes record access: a Security Administrator cannot join a team (which may own records) on their own authority.
            // OB-F8 (C-104): neither can an organization owner. Team-owned records grant their members full owner access, and a team's records,
            // shares and form grants can grow after someone joins, so every self-join is refused (not only teams that own records today).
            // Another owner must add the owner (rule below), so joining always takes a second, independent person.
            if (!graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
            {
                throw AuthorityException.Forbidden("a Security Administrator cannot add themselves to a team");
            }

            throw new AuthorityException(AuthorityErrorCodes.TeamJoinRequiresAnotherOwner, 403, false, "an organization owner cannot add themselves to a team; another organization owner must add them");
        }

        if (add && graph.HasOrganizationRole(organizationId, payload.MemberUserId, OrganizationRoleNames.OrganizationOwner)
            && !graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            // OB-F8: adding an organization owner to a team needs a different organization owner (preferred independent authorizer), not a
            // Security Administrator, so an owner's record access through teams always rests on a second owner's decision.
            throw new AuthorityException(AuthorityErrorCodes.TeamJoinRequiresAnotherOwner, 403, false, "only a different organization owner can add an organization owner to a team");
        }

        if (add)
        {
            await RequireNotSameRecoveryAsync(scope, organizationId, actor.AuthorityUserId, payload.MemberUserId, now, cancellationToken).ConfigureAwait(false);
        }

        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.Team, payload.TeamId, cancellationToken).ConfigureAwait(false);
        await RequireUserBindingAsync(scope, organizationId, payload.MemberUserId, cancellationToken).ConfigureAwait(false);

        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload) };
        var existing = graph.EdgesOf(ResourceTypeNames.Team, payload.TeamId, "member").FirstOrDefault(e => e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == payload.MemberUserId);
        if (add)
        {
            if (existing is not null)
            {
                throw AuthorityException.Invalid("user is already a team member");
            }

            plan.AddEdges.Add((ResourceTypeNames.Team, payload.TeamId, "member", ResourceTypeNames.User, payload.MemberUserId, string.Empty));
        }
        else
        {
            if (existing is null)
            {
                throw AuthorityException.Invalid("user is not a team member");
            }

            plan.RemoveEdges.Add(existing);
            await InvalidateLostGrantorPathsAsync(scope, organizationId, graph, payload, plan, cancellationToken).ConfigureAwait(false);
        }

        return plan;
    }

    /// <summary>
    /// C10 M1-WP5 (WP-0 Section 3.4, "removes the delegator's path"): when the removed member held a Manager share only through this
    /// team, every Active share the member delegated under it (and its subtree) is invalidated in the same command
    /// (<see cref="Domain.Features.Sharing.ShareInvalidationReasons.GrantorPathLost"/>). A path that survives (a direct Manager edge or
    /// another team) keeps them.
    /// </summary>
    private static async Task InvalidateLostGrantorPathsAsync(IAuthorityScope scope, Guid organizationId, DesiredStateGraph graph, TeamMemberPayload payload, CommandPlan plan, CancellationToken cancellationToken)
    {
        var member = payload.MemberUserId;
        var binding = await scope.FindIdentityBindingByUserAsync(organizationId, member, cancellationToken).ConfigureAwait(false);
        if (binding is null)
        {
            return;
        }

        var lost = new List<(AuthorityResource Resource, Domain.Features.Sharing.ShareResourceMetadata Metadata)>();
        var seen = new HashSet<Guid>();
        foreach (var held in graph.EdgesWithSubject(ResourceTypeNames.Team, payload.TeamId)
                     .Where(e => e.ResourceTypeName == ResourceTypeNames.RecordShare && e.RelationshipName == "manager" && e.SubjectRelationName == "participant"))
        {
            var parent = held.ResourceEntityId;
            var stillHeld = graph.EdgesOf(ResourceTypeNames.RecordShare, parent, "manager").Any(e =>
                (e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == member && e.SubjectRelationName.Length == 0) ||
                (e.SubjectTypeName == ResourceTypeNames.Team && e.SubjectEntityId != payload.TeamId && e.SubjectRelationName == "participant" && graph.IsTeamMember(member, e.SubjectEntityId)));
            if (stillHeld)
            {
                continue;
            }

            foreach (var child in await scope.FindShareMetadataByParentAsync(organizationId, parent, cancellationToken).ConfigureAwait(false))
            {
                var resource = await scope.FindResourceAsync(organizationId, ResourceTypeNames.RecordShare, child.RecordShareId, cancellationToken).ConfigureAwait(false);
                if (resource is null || resource.ResourceLifecycleState != ResourceLifecycleStates.Active || resource.ParentResourceEntityId is not { } record ||
                    (await scope.FindCommandAsync(resource.RegisteredBySecurityCommandId, cancellationToken).ConfigureAwait(false))?.ActorIdentityBindingId != binding.IdentityBindingId ||
                    !seen.Add(child.RecordShareId))
                {
                    continue; // another grantor's delegation, or not Active: unaffected by this member's removal
                }

                lost.Add((resource, child));
                foreach (var below in await ReadRevokedShareDescendantsAsync(scope, organizationId, record, child.RecordShareId, cancellationToken).ConfigureAwait(false))
                {
                    if (seen.Add(below.Metadata.RecordShareId))
                    {
                        lost.Add(below);
                    }
                }
            }
        }

        if (lost.Count == 0)
        {
            return;
        }

        plan.RemoveEdges.AddRange(lost.SelectMany(d => graph.EdgesWithSubject(ResourceTypeNames.RecordShare, d.Metadata.RecordShareId)
            .Concat(graph.EdgesOf(ResourceTypeNames.RecordShare, d.Metadata.RecordShareId))).Distinct());
        plan.InvalidatedDescendantShares.AddRange(lost.Select(d => (d.Resource, d.Metadata, Domain.Features.Sharing.ShareInvalidationReasons.GrantorPathLost)));
        // The normalized payload stays {team_id, member_user_id}: membership reconciliation reads it strictly. The invalidations are
        // journalled as the removed edges of this command and as one ShareInvalidated audit entry per share.
    }

    /// <summary>
    /// C10 M1-WP5 (WP-0 Section 3.4, "member deactivation"; ownership decision 2026-11-26): a delegated share depends on its grantor
    /// continuing to hold the committed parent Manager share. A disabled member holds no usable authority, so every Active share the
    /// member registered under a Manager share they hold (directly or through a team) — and its subtree — is invalidated in the same
    /// command (<see cref="Domain.Features.Sharing.ShareInvalidationReasons.GrantorPathLost"/>). Owner-granted (depth-1) shares were
    /// authorized once under owner rights and survive; unresolved legacy shares name no parent, so nothing is claimed for them; the
    /// shares the member holds are kept (re-enabling restores the member's own access, never an invalidated share). The
    /// normalized payload is unchanged; the invalidations are journalled as removed edges and ShareInvalidated audit entries.
    /// </summary>
    private static async Task InvalidateDisabledGrantorDelegationsAsync(IAuthorityScope scope, Guid organizationId, DesiredStateGraph graph, IdentityBinding binding, CommandPlan plan, CancellationToken cancellationToken)
    {
        var member = binding.AuthorityUserId;
        var heldParents = graph.Edges.Where(e => e.ResourceTypeName == ResourceTypeNames.RecordShare && e.RelationshipName == "manager" && graph.SubjectIncludesUser(e, member))
            .Select(e => e.ResourceEntityId).Distinct().Order().ToList();
        var lost = new List<(AuthorityResource Resource, Domain.Features.Sharing.ShareResourceMetadata Metadata)>();
        var seen = new HashSet<Guid>();
        foreach (var parent in heldParents)
        {
            foreach (var child in (await scope.FindShareMetadataByParentAsync(organizationId, parent, cancellationToken).ConfigureAwait(false)).OrderBy(c => c.RecordShareId))
            {
                if (child.OrganizationId != organizationId || child.LegacyLineageUnresolved || child.DelegationDepth < 2 || seen.Contains(child.RecordShareId))
                {
                    continue;
                }

                var resource = await scope.FindResourceAsync(organizationId, ResourceTypeNames.RecordShare, child.RecordShareId, cancellationToken).ConfigureAwait(false);
                if (resource is null || resource.ResourceLifecycleState != ResourceLifecycleStates.Active || resource.ParentResourceEntityId is not { } record ||
                    (await scope.FindCommandAsync(resource.RegisteredBySecurityCommandId, cancellationToken).ConfigureAwait(false)) is not { } creator ||
                    creator.OrganizationId != organizationId || creator.ActorIdentityBindingId != binding.IdentityBindingId)
                {
                    continue; // another grantor's delegation under the same parent, or not Active
                }

                seen.Add(child.RecordShareId);
                lost.Add((resource, child));
                foreach (var below in await ReadRevokedShareDescendantsAsync(scope, organizationId, record, child.RecordShareId, cancellationToken).ConfigureAwait(false))
                {
                    if (seen.Add(below.Metadata.RecordShareId))
                    {
                        lost.Add(below);
                    }
                }
            }
        }

        if (lost.Count == 0)
        {
            return;
        }

        plan.RemoveEdges.AddRange(lost.SelectMany(d => graph.EdgesWithSubject(ResourceTypeNames.RecordShare, d.Metadata.RecordShareId)
            .Concat(graph.EdgesOf(ResourceTypeNames.RecordShare, d.Metadata.RecordShareId))).Distinct());
        plan.InvalidatedDescendantShares.AddRange(lost.Select(d => (d.Resource, d.Metadata, Domain.Features.Sharing.ShareInvalidationReasons.GrantorPathLost)));
    }

    private static async Task<CommandPlan> RegisterFormDefinitionAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<RegisterFormDefinitionPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormDefinition, payload.FormDefinitionId);
        if (!graph.CanCreateForm(organizationId, actor.AuthorityUserId))
        {
            throw AuthorityException.Forbidden("form registration requires the designer role");
        }

        if (await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw AuthorityException.Invalid("form definition already registered");
        }

        if (payload.FormUserUserIds.Count + payload.FormUserTeamIds.Count > 200)
        {
            throw new AuthorityException(AuthorityErrorCodes.LimitExceeded, 422, false, "too many form users");
        }

        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload) };
        plan.RegisterResources.Add(NewResource(organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, null));
        plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, "organization", ResourceTypeNames.Organization, organizationId, string.Empty));
        plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, "designer", ResourceTypeNames.User, actor.AuthorityUserId, string.Empty));
        foreach (var userId in payload.FormUserUserIds.Distinct())
        {
            await RequireUserBindingAsync(scope, organizationId, userId, cancellationToken).ConfigureAwait(false);
            plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, "form_user", ResourceTypeNames.User, userId, string.Empty));
        }

        foreach (var teamId in payload.FormUserTeamIds.Distinct())
        {
            await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.Team, teamId, cancellationToken).ConfigureAwait(false);
            plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, "form_user", ResourceTypeNames.Team, teamId, "participant"));
        }

        return plan;
    }

    /// <summary>
    /// Grants/revokes create-record permission (form_user edges) on an existing form. The actor must be a designer of that
    /// form or an organization administrator; the form's version, record ownership, shares and the designer edges are
    /// never touched, so a change grants no read/update/delete on any existing record. Every change is a journaled,
    /// revision-bound command; revocation is effective as soon as the projection barrier opens.
    /// </summary>
    private static async Task<CommandPlan> UpdateFormUsersAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<UpdateFormUsersPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormDefinition, payload.FormDefinitionId);
        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (!graph.CanDesignForm(actor.AuthorityUserId, payload.FormDefinitionId) && !IsOrganizationAdministrator(graph, organizationId, actor.AuthorityUserId))
        {
            throw AuthorityException.Forbidden("changing who may create records requires design permission on the form or an organization administrator");
        }

        var grantUsers = payload.GrantUserIds.Distinct().ToList();
        var grantTeams = payload.GrantTeamIds.Distinct().ToList();
        var revokeUsers = payload.RevokeUserIds.Distinct().ToList();
        var revokeTeams = payload.RevokeTeamIds.Distinct().ToList();
        if (grantUsers.Count + grantTeams.Count + revokeUsers.Count + revokeTeams.Count == 0)
        {
            throw AuthorityException.Invalid("at least one grant or revoke is required");
        }

        if (grantUsers.Count + grantTeams.Count + revokeUsers.Count + revokeTeams.Count > 200)
        {
            throw new AuthorityException(AuthorityErrorCodes.LimitExceeded, 422, false, "too many changes in one command");
        }

        if (grantUsers.Intersect(revokeUsers).Any() || grantTeams.Intersect(revokeTeams).Any())
        {
            throw AuthorityException.Invalid("a principal cannot be granted and revoked in the same command");
        }

        var existing = graph.EdgesOf(ResourceTypeNames.FormDefinition, payload.FormDefinitionId, "form_user").ToList();
        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload with { GrantUserIds = grantUsers, GrantTeamIds = grantTeams, RevokeUserIds = revokeUsers, RevokeTeamIds = revokeTeams }) };
        foreach (var userId in grantUsers)
        {
            await RequireUserBindingAsync(scope, organizationId, userId, cancellationToken).ConfigureAwait(false);
            if (existing.Any(e => e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == userId))
            {
                throw AuthorityException.Invalid("user may already create records for this form");
            }

            plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, "form_user", ResourceTypeNames.User, userId, string.Empty));
        }

        foreach (var teamId in grantTeams)
        {
            await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.Team, teamId, cancellationToken).ConfigureAwait(false);
            if (existing.Any(e => e.SubjectTypeName == ResourceTypeNames.Team && e.SubjectEntityId == teamId))
            {
                throw AuthorityException.Invalid("team may already create records for this form");
            }

            plan.AddEdges.Add((ResourceTypeNames.FormDefinition, payload.FormDefinitionId, "form_user", ResourceTypeNames.Team, teamId, "participant"));
        }

        foreach (var userId in revokeUsers)
        {
            var edge = existing.FirstOrDefault(e => e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == userId)
                       ?? throw AuthorityException.Invalid("user is not currently permitted to create records for this form");
            plan.RemoveEdges.Add(edge);
        }

        foreach (var teamId in revokeTeams)
        {
            var edge = existing.FirstOrDefault(e => e.SubjectTypeName == ResourceTypeNames.Team && e.SubjectEntityId == teamId)
                       ?? throw AuthorityException.Invalid("team is not currently permitted to create records for this form");
            plan.RemoveEdges.Add(edge);
        }

        return plan;
    }

    private static readonly string[] Classifications = ["Public", "Internal", "Confidential", "Restricted"];

    internal static int Rank(string classification)
    {
        var index = Array.IndexOf(Classifications, classification);
        return index >= 0 ? index : throw AuthorityException.Invalid("classification must be Public, Internal, Confidential or Restricted");
    }

    /// <summary>
    /// The organization's data-protection policy, written by its owner or a system administrator and kept by the authority
    /// so that reclassification and downgrade decisions never depend on a business row (Amendment A1 rule 1/3).
    /// </summary>
    private static async Task<CommandPlan> UpdateMandatoryPolicyAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<UpdateMandatoryPolicyPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.Organization, organizationId);
        if (!graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            // Separation of duties (Phase C7): the owner sets the organization's encryption floors; a Security Administrator
            // administers security within them and can never lower them.
            throw AuthorityException.Forbidden("the data-protection policy is set by the organization owner");
        }

        _ = Rank(payload.MinimumFieldClassification);
        var policy = await scope.FindProtectionPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload) };
        if (policy is null)
        {
            plan.ProtectionPolicy = new OrganizationProtectionPolicy { OrganizationProtectionPolicyId = Guid.CreateVersion7(), OrganizationId = organizationId, PolicyRevision = 1 };
            plan.ProtectionPolicyIsNew = true;
        }
        else
        {
            plan.ProtectionPolicy = policy;
            policy.PolicyRevision++;
        }

        plan.ProtectionPolicy.MinimumFieldClassification = payload.MinimumFieldClassification;
        plan.ProtectionPolicy.PlaintextInternalFieldsPermitted = payload.PlaintextInternalFieldsPermitted;
        plan.ProtectionPolicy.PlaintextDowngradePermitted = payload.PlaintextDowngradePermitted;
        var searchChanged = plan.ProtectionPolicy.PlaintextSearchPermitted != payload.PlaintextSearchPermitted;
        plan.ProtectionPolicy.PlaintextSearchPermitted = payload.PlaintextSearchPermitted;

        // AC-6 §4.2: turning search off, raising the minimum or disallowing plaintext Internal invalidates every approval
        // that no longer conforms, in this same revision.
        await InvalidateNonConformingApprovalsAsync(scope, organizationId, plan.ProtectionPolicy, plan, cancellationToken).ConfigureAwait(false);
        if (searchChanged || plan.ChangedApprovals.Count > 0)
        {
            plan.SearchPolicyToAdvance = plan.ProtectionPolicy;
        }

        return plan;
    }

    /// <summary>
    /// Declassification of a field to Public or Internal (Amendment A1 rule 2): organization owner or system administrator,
    /// governance approval reference required, target at or above the authority-held policy minimum. Registers a pending
    /// field_reclassification that only a downgrade command from a *different* principal may consume. Grants nothing.
    /// </summary>
    private static async Task<CommandPlan> ReclassifyFieldAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<ReclassifyFieldPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormDefinition, payload.FormDefinitionId);
        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (!IsOrganizationAdministrator(graph, organizationId, actor.AuthorityUserId))
        {
            throw AuthorityException.Forbidden("declassifying a field requires the organization owner or a system administrator");
        }

        if (payload.TargetClassification is not ("Public" or "Internal"))
        {
            throw AuthorityException.Invalid("target_classification must be Public or Internal");
        }

        if (string.IsNullOrWhiteSpace(payload.ApprovalReference) || payload.ApprovalReference.Length > 200)
        {
            throw AuthorityException.Invalid("approval_reference (1..200 characters) identifying the governance decision is required");
        }

        var policy = await scope.FindProtectionPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false)
                     ?? throw AuthorityException.Forbidden("the organization has not published a data-protection policy to the authority");
        if (!policy.PlaintextDowngradePermitted || Rank(payload.TargetClassification) < Rank(policy.MinimumFieldClassification))
        {
            throw AuthorityException.Forbidden("the organization's data-protection policy does not permit this reclassification");
        }

        var requirement = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FieldProtectionRequirement, payload.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        if (requirement is null || requirement.ResourceLifecycleState != ResourceLifecycleStates.Active)
        {
            throw AuthorityException.Invalid("the field is not application-encrypted according to the authority; reclassification applies to encrypted fields");
        }

        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload with { ApprovalReference = payload.ApprovalReference.Trim() }) };
        var existing = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FieldReclassification, payload.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        // C-188 (D-H13): the requirement, an earlier reclassification and the field binding all belong to this form.
        RequireSameFormResource(requirement, payload.FormDefinitionId);
        RequireSameFormResource(existing, payload.FormDefinitionId);
        await RequireFieldFormBindingAsync(scope, organizationId, payload.FieldDefinitionId, payload.FormDefinitionId, plan, Domain.Features.FieldSearch.FieldFormBindingSources.ProtectionCommand, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            plan.RegisterResources.Add(NewResource(organizationId, ResourceTypeNames.FieldReclassification, payload.FieldDefinitionId, payload.FormDefinitionId));
        }
        else
        {
            plan.ReactivateResources.Add(existing); // a newer declassification supersedes an unconsumed or consumed earlier one
        }

        return plan;
    }

    /// <summary>
    /// Publishes a field's required protection to the authority.
    /// <para><b>ApplicationEncrypted</b> (B-26/B-28): a designer of the form or an organization administrator; registers or
    /// reactivates the field_protection_requirement (re-publication records a raised classification), revokes an active
    /// release. From then on no user operation may carry a plaintext row of the field (barrier) and only reprotection
    /// operations are accepted for it.</para>
    /// <para><b>Standard</b> (Amendment A1 rules 2–5): an organization owner or system administrator — never a designer —
    /// while the authority-held policy permits plaintext downgrades and plaintext storage, and the target classification
    /// (Public/Internal) is at or above the policy minimum. If the field's recorded classification is Confidential or
    /// Restricted (or unknown), an active field_reclassification issued by a <em>different</em> principal with a governance
    /// approval reference within 24 hours is required and consumed. Revokes the requirement, registers the release: from
    /// then on no user operation may carry an encrypted row of the field (barrier) and only deprotection operations are
    /// accepted for it.</para>
    /// Neither direction creates a relationship or grants any access.
    /// </summary>
    private static async Task<CommandPlan> PublishFormSecurityRevisionAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<PublishFormSecurityRevisionPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormDefinition, payload.FormDefinitionId);
        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (payload.FieldDefinitionId == Guid.Empty || payload.ProtectionPolicyRevision < 1)
        {
            throw AuthorityException.Invalid("field_definition_id and a positive protection_policy_revision are required");
        }

        if (payload.FieldClassification is not null)
        {
            _ = Rank(payload.FieldClassification);
        }

        var requirement = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FieldProtectionRequirement, payload.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        var release = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FieldProtectionRelease, payload.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload) };

        if (payload.RequiredProtectionMode == "ApplicationEncrypted")
        {
            if (!graph.CanDesignForm(actor.AuthorityUserId, payload.FormDefinitionId) && !IsOrganizationAdministrator(graph, organizationId, actor.AuthorityUserId))
            {
                throw AuthorityException.Forbidden("publishing a field protection requirement requires design permission on the form or an organization administrator");
            }

            if (payload.FieldClassification is null)
            {
                throw AuthorityException.Invalid("field_classification is required when publishing an encryption requirement");
            }

            // C-188 (D-H13): the requirement, a release and the field binding all belong to this form.
            RequireSameFormResource(requirement, payload.FormDefinitionId);
            RequireSameFormResource(release, payload.FormDefinitionId);
            await RequireFieldFormBindingAsync(scope, organizationId, payload.FieldDefinitionId, payload.FormDefinitionId, plan, Domain.Features.FieldSearch.FieldFormBindingSources.ProtectionCommand, cancellationToken).ConfigureAwait(false);

            if (requirement is null)
            {
                plan.RegisterResources.Add(NewResource(organizationId, ResourceTypeNames.FieldProtectionRequirement, payload.FieldDefinitionId, payload.FormDefinitionId));
            }
            else
            {
                plan.ReactivateResources.Add(requirement); // (re)activation also records the classification of this publication
            }

            if (await scope.Retention.FindFirstProtectionUpgradeAsync(organizationId, payload.FieldDefinitionId, cancellationToken).ConfigureAwait(false) is null)
            {
                plan.FirstProtectionUpgrade = (payload.FieldDefinitionId, payload.FormDefinitionId);
            }

            if (release is not null && release.ResourceLifecycleState == ResourceLifecycleStates.Active)
            {
                release.ResourceLifecycleState = ResourceLifecycleStates.Revoked;
                plan.RevokeResources.Add(release);
            }

            // AC-6 §4.4: strengthening invalidates the field's search approval in the same command and revision.
            await InvalidateFieldApprovalAsync(scope, organizationId, payload.FormDefinitionId, payload.FieldDefinitionId, plan, cancellationToken).ConfigureAwait(false);
            return plan;
        }

        if (payload.RequiredProtectionMode != "Standard")
        {
            throw AuthorityException.Invalid("required_protection_mode must be ApplicationEncrypted or Standard");
        }

        // ---- Standard: controlled removal of encryption (Amendment A1).
        if (!IsOrganizationAdministrator(graph, organizationId, actor.AuthorityUserId))
        {
            throw AuthorityException.Forbidden("removing encryption from a field requires the organization owner or a system administrator; a designer cannot");
        }

        if (payload.FieldClassification is not ("Public" or "Internal"))
        {
            throw AuthorityException.Invalid("a field may only be released from encryption as Public or Internal");
        }

        var policy = await scope.FindProtectionPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false)
                     ?? throw AuthorityException.Forbidden("the organization has not published a data-protection policy to the authority");
        if (!policy.PlaintextDowngradePermitted || !policy.PlaintextInternalFieldsPermitted || Rank(payload.FieldClassification) < Rank(policy.MinimumFieldClassification))
        {
            throw AuthorityException.Forbidden("the organization's data-protection policy does not permit plaintext for this field");
        }

        if (requirement is null || requirement.ResourceLifecycleState != ResourceLifecycleStates.Active)
        {
            throw AuthorityException.Invalid("the field is not application-encrypted according to the authority");
        }

        // C-188 (D-H13): the requirement, an earlier release and the field binding all belong to this form.
        RequireSameFormResource(requirement, payload.FormDefinitionId);
        RequireSameFormResource(release, payload.FormDefinitionId);
        await RequireFieldFormBindingAsync(scope, organizationId, payload.FieldDefinitionId, payload.FormDefinitionId, plan, Domain.Features.FieldSearch.FieldFormBindingSources.ProtectionCommand, cancellationToken).ConfigureAwait(false);

        // The classification the authority recorded when encryption was last published; unknown counts as sensitive (fail closed).
        var publication = await scope.FindCommandAsync(requirement.RegisteredBySecurityCommandId, cancellationToken).ConfigureAwait(false);
        string? recorded = null;
        if (publication is not null && publication.CommandKindName == SecurityCommandKinds.PublishFormSecurityRevision)
        {
            using var document = System.Text.Json.JsonDocument.Parse(publication.CommandPayloadJson);
            recorded = document.RootElement.TryGetProperty("field_classification", out var element) && element.ValueKind == System.Text.Json.JsonValueKind.String ? element.GetString() : null;
        }

        var sensitive = recorded is not ("Public" or "Internal");
        var reclassification = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FieldReclassification, payload.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        if (sensitive)
        {
            if (reclassification is null || reclassification.ResourceLifecycleState != ResourceLifecycleStates.Active)
            {
                throw AuthorityException.Forbidden("a Confidential/Restricted field needs an authorized declassification (ReclassifyField with a governance approval) before encryption can be removed");
            }

            var declassification = await scope.FindCommandAsync(reclassification.RegisteredBySecurityCommandId, cancellationToken).ConfigureAwait(false)
                                   ?? throw AuthorityException.Forbidden("the declassification command is missing");
            // Distinct principal: compare the authority user behind the declassifier's binding, not just the binding row (a user may hold several bindings). Unknown binding fails closed.
            var declassifier = await scope.FindIdentityBindingByIdAsync(declassification.ActorIdentityBindingId, cancellationToken).ConfigureAwait(false)
                               ?? throw AuthorityException.Forbidden("the declassifying principal cannot be resolved");
            if (declassification.ActorIdentityBindingId == actor.Binding.IdentityBindingId || declassifier.AuthorityUserId == actor.AuthorityUserId)
            {
                throw AuthorityException.Forbidden("removing encryption from a declassified field requires a second, distinct authorized principal");
            }

            if (declassification.CommandCreatedOn < DateTimeOffset.UtcNow - DeclassificationFreshness)
            {
                throw AuthorityException.Forbidden("the declassification is older than 24 hours; obtain a fresh one");
            }

            using var document = System.Text.Json.JsonDocument.Parse(declassification.CommandPayloadJson);
            var target = document.RootElement.TryGetProperty("target_classification", out var t) ? t.GetString() : null;
            if (target != payload.FieldClassification)
            {
                throw AuthorityException.Invalid("the release classification must equal the declassification target");
            }
        }

        if (reclassification is not null && reclassification.ResourceLifecycleState == ResourceLifecycleStates.Active)
        {
            reclassification.ResourceLifecycleState = ResourceLifecycleStates.Revoked; // consumed
            plan.RevokeResources.Add(reclassification);
        }

        requirement.ResourceLifecycleState = ResourceLifecycleStates.Revoked;
        plan.RevokeResources.Add(requirement);
        if (release is null)
        {
            plan.RegisterResources.Add(NewResource(organizationId, ResourceTypeNames.FieldProtectionRelease, payload.FieldDefinitionId, payload.FormDefinitionId));
        }
        else
        {
            plan.ReactivateResources.Add(release);
        }

        return plan;
    }

    /// <summary>A declassification must be consumed by the downgrade within this window (Amendment A1 §3).</summary>
    private static readonly TimeSpan DeclassificationFreshness = TimeSpan.FromHours(24);

    private static async Task<CommandPlan> RegisterRecordAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<RegisterRecordPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormRecord, payload.FormRecordId);
        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload) };
        await PlanRecordRegistrationAsync(scope, organizationId, actor, payload, graph, plan, cancellationToken).ConfigureAwait(false);
        return plan;
    }

    /// <summary>
    /// The RegisterRecord rules for one record, appended to <paramref name="plan"/>: an active form, <c>create_record</c>, an unregistered
    /// id, and either a child of a parent the actor effectively owns (parent edge, no owner team) or a root owned by the actor or a team the
    /// actor belongs to. Shared unchanged by RegisterRecord and by every item of RegisterImportedRecords (Phase C13 WP1, OD-C13-4 B).
    /// </summary>
    private static async Task PlanRecordRegistrationAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, RegisterRecordPayload payload, DesiredStateGraph graph, CommandPlan plan, CancellationToken cancellationToken)
    {
        var form = await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormDefinition, payload.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (!graph.CanCreateRecord(actor.AuthorityUserId, payload.FormDefinitionId))
        {
            throw AuthorityException.Forbidden("actor may not create records for this form");
        }

        if (ResourceLifecycleStates.IsArchivedForm(form))
        {
            // C16 (OD-AI-7): an archived form takes no new records (create, child create, import); told only to a caller who may create.
            throw FormArchived();
        }

        if (await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormRecord, payload.FormRecordId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw AuthorityException.Invalid("record already registered");
        }

        plan.RegisterResources.Add(NewResource(organizationId, ResourceTypeNames.FormRecord, payload.FormRecordId, payload.FormDefinitionId));
        plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "organization", ResourceTypeNames.Organization, organizationId, string.Empty));
        if ((payload.ParentFormRecordId is null) != (payload.FormRelationshipDefinitionId is null))
        {
            throw AuthorityException.Invalid("parent_form_record_id and form_relationship_definition_id must be provided together");
        }

        if (payload.ParentFormRecordId is { } parentId)
        {
            // Child record (B-04): the actor must be the parent's effective owner; the child gets a parent edge instead of an owner edge.
            if (payload.OwnerTeamId is not null)
            {
                throw AuthorityException.Invalid("a child record cannot name an owner team; ownership derives from the parent");
            }

            if (parentId == payload.FormRecordId)
            {
                throw AuthorityException.Invalid("a record cannot be its own parent");
            }

            await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormRecord, parentId, cancellationToken).ConfigureAwait(false);
            if (!graph.IsRecordOwner(actor.AuthorityUserId, parentId))
            {
                throw AuthorityException.Forbidden("creating a child record requires effective ownership of the parent");
            }

            plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "parent", ResourceTypeNames.FormRecord, parentId, string.Empty));
            return;
        }

        if (payload.OwnerTeamId is { } teamId)
        {
            await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.Team, teamId, cancellationToken).ConfigureAwait(false);
            if (!graph.IsTeamMember(actor.AuthorityUserId, teamId))
            {
                throw AuthorityException.Forbidden("actor may assign ownership only to a team they belong to");
            }

            plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "owner", ResourceTypeNames.Team, teamId, "participant"));
        }
        else
        {
            plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "owner", ResourceTypeNames.User, actor.AuthorityUserId, string.Empty));
        }
    }

    private static async Task<CommandPlan> UnlinkChildRecordAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<UnlinkChildRecordPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormRecord, payload.FormRecordId);
        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormRecord, payload.FormRecordId, cancellationToken).ConfigureAwait(false);
        var parentEdges = graph.EdgesOf(ResourceTypeNames.FormRecord, payload.FormRecordId, "parent").Where(e => e.SubjectTypeName == ResourceTypeNames.FormRecord && e.SubjectEntityId == payload.ParentFormRecordId).ToList();
        if (parentEdges.Count == 0)
        {
            throw AuthorityException.Invalid("record is not linked to that parent");
        }

        if (!graph.IsRecordOwner(actor.AuthorityUserId, payload.ParentFormRecordId))
        {
            throw AuthorityException.Forbidden("unlinking a child record requires effective ownership of the parent");
        }

        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload) };
        plan.RemoveEdges.AddRange(parentEdges);
        // Data is preserved (no cascade delete); the acting user becomes the owner so the record stays reachable and auditable.
        plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "owner", ResourceTypeNames.User, actor.AuthorityUserId, string.Empty));
        return plan;
    }

    private static async Task<CommandPlan> TransferOwnershipAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, HumanCommandStepUpGate humanGate, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<TransferOwnershipPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormRecord, payload.FormRecordId);

        if ((payload.NewOwnerUserId is null) == (payload.NewOwnerTeamId is null))
        {
            throw AuthorityException.Invalid("exactly one of new_owner_user_id or new_owner_team_id is required");
        }

        if (payload.MigrationImportJobId is { } migrationImportJobId)
        {
            // Phase C17 (review C17-M7, C17-m11): a migration import's transfer is covered only by an owner-type entry of the job's live
            // identity mapping approval, approved with step-up by this actor (who still holds organization_owner). That approval is the
            // step-up assurance; no step-up marker is replayed.
            await Imports.ImportIdentityMappingService.RequireOwnerMappingAsync(scope, organizationId, actor.AuthorityUserId, graph, migrationImportJobId, payload.SourcePrincipalKind, payload.SourcePrincipalId,
                payload.NewOwnerUserId, payload.NewOwnerTeamId, at, cancellationToken, payload.FormRecordId, payload.SourceFormRecordId).ConfigureAwait(false);
        }
        else
        {
            // G27: TransferOwnership is a human command requiring step-up assurance.
            humanGate.RequireStepUp(payload.StepUpEvidence);
        }

        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormRecord, payload.FormRecordId, cancellationToken).ConfigureAwait(false);

        var isOwner = graph.IsRecordOwner(actor.AuthorityUserId, payload.FormRecordId);
        var isAdministrator = graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.SystemAdministrator);
        if (!isOwner && !isAdministrator)
        {
            throw AuthorityException.Forbidden("ownership transfer requires the current owner or an audited system administrator override");
        }

        // C10 (child-record ownership, owner decision 2026-11-27): a child record is owned only through its parent (§4B single owner, §4S
        // inheritance), so it is never transferred on its own, on the owner and the administrator paths alike. A direct owner edge would
        // give it a second effective owner that outlives a transfer of the parent. Transferring the parent moves the child with it.
        if (graph.ParentRecordOf(payload.FormRecordId) is not null)
        {
            throw new AuthorityException(AuthorityErrorCodes.ChildRecordOwnershipFollowsParent, 422, false, "a child record is owned through its parent; transfer the parent record, or unlink the child first");
        }

        if (!isOwner && (payload.NewOwnerUserId == actor.AuthorityUserId
                         || (payload.NewOwnerTeamId is { } teamId && graph.EdgesOf(ResourceTypeNames.Team, teamId, "member").Any(e => e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == actor.AuthorityUserId))))
        {
            // The administrator override moves ownership between others; it never makes the administrator (or their team) the owner.
            throw AuthorityException.Forbidden("an administrator override cannot transfer a record to the administrator or a team they belong to");
        }

        // Strip step-up evidence from the journaled payload.
        var plan = new CommandPlan { NormalizedPayloadJson = CanonicalJson.Serialize(payload with { StepUpEvidence = null }) };
        plan.RemoveEdges.AddRange(graph.EdgesOf(ResourceTypeNames.FormRecord, payload.FormRecordId, "owner"));
        if (payload.NewOwnerUserId is { } userId)
        {
            await RequireUserBindingAsync(scope, organizationId, userId, cancellationToken).ConfigureAwait(false);
            plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "owner", ResourceTypeNames.User, userId, string.Empty));
        }
        else
        {
            await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.Team, payload.NewOwnerTeamId!.Value, cancellationToken).ConfigureAwait(false);
            plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "owner", ResourceTypeNames.Team, payload.NewOwnerTeamId.Value, "participant"));
        }

        return plan;
    }

    private static async Task<CommandPlan> CreateShareAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, HumanCommandStepUpGate humanGate, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<CreateSharePayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormRecord, payload.FormRecordId);

        // G27: CreateShare is a human command requiring step-up assurance.
        humanGate.RequireStepUp(payload.StepUpEvidence);

        await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormRecord, payload.FormRecordId, cancellationToken).ConfigureAwait(false);
        if ((payload.RecipientUserId is null) == (payload.RecipientTeamId is null))
        {
            throw AuthorityException.Invalid("exactly one recipient user or team is required");
        }

        var role = payload.RecipientRole switch
        {
            RecipientRoles.Reader => "reader",
            RecipientRoles.Contributor => "contributor",
            RecipientRoles.Manager => "manager",
            _ => throw AuthorityException.Invalid("unknown recipient role"),
        };

        // C10 WP8: a share names fields, documents or both (document-only shares are allowed); an empty scope is refused.
        var fieldItemIds = payload.FieldItemIds ?? [];
        var documents = payload.Documents ?? [];
        if (fieldItemIds.Count + documents.Count == 0 || fieldItemIds.Count > 500 || fieldItemIds.Distinct().Count() != fieldItemIds.Count)
        {
            throw AuthorityException.Invalid("a share needs a distinct explicit allow-list of field items or documents (no wildcard)");
        }

        if (await scope.FindResourceAsync(organizationId, ResourceTypeNames.RecordShare, payload.RecordShareId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw AuthorityException.Invalid("share already registered");
        }

        // Scope is bounded by the accepted content manifest: only currently committed field items can be shared (no future items).
        var head = await scope.FindContentHeadAsync(organizationId, payload.FormRecordId, lockForUpdate: false, cancellationToken).ConfigureAwait(false);
        if (head is null || head.CurrentRecordManifestCommitId is null)
        {
            throw AuthorityException.Invalid("record has no accepted content to share");
        }

        var leaves = await scope.GetManifestLeavesAsync(head.CurrentRecordManifestCommitId.Value, cancellationToken).ConfigureAwait(false);
        // A field's committed items are its value leaves and — for plaintext dropdowns / multi-selects — its selection leaves (one per selected option).
        var committedFieldItems = leaves.Where(l => l.ManifestItemKindCode is (byte)MerkleItemKind.FieldValue or (byte)MerkleItemKind.FieldSelection).Select(l => l.ManifestItemId).ToHashSet();
        var unknown = fieldItemIds.Where(id => !committedFieldItems.Contains(id)).ToList();
        if (unknown.Count > 0)
        {
            throw AuthorityException.Invalid("field_item_ids must reference items in the accepted manifest");
        }

        var documentVersions = ShareDocuments.Resolve(documents, leaves, ownerGranted: graph.IsRecordOwner(actor.AuthorityUserId, payload.FormRecordId) && payload.ParentRecordShareId is null, role);

        var isOwner = graph.IsRecordOwner(actor.AuthorityUserId, payload.FormRecordId);

        var expiresOn = payload.ShareExpiresOn?.ToUniversalTime();
        if (expiresOn is { } expiry && (expiry - at < TimeSpan.FromHours(1) || expiry - at > TimeSpan.FromDays(365)))
        {
            throw AuthorityException.Invalid("share expiry must be between one hour and 365 days from the Authority clock");
        }

        var delegationDepth = 1;
        if (isOwner)
        {
            if (payload.ParentRecordShareId is not null)
            {
                throw AuthorityException.Invalid("owner-granted shares cannot have a parent share");
            }
        }
        else
        {
            delegationDepth = await RequireShareDelegationAsync(scope, graph, organizationId, actor.AuthorityUserId,
                payload, expiresOn, at, cancellationToken).ConfigureAwait(false);
            await ShareDocuments.RequireWithinParentAsync(scope, organizationId, payload.ParentRecordShareId!.Value, documents, documentVersions, cancellationToken).ConfigureAwait(false);
        }

        if (payload.RecipientUserId is { } userId)
        {
            await RequireUserBindingAsync(scope, organizationId, userId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.Team, payload.RecipientTeamId!.Value, cancellationToken).ConfigureAwait(false);
        }

        // The committed share payload includes the effective grant parameters and no step-up evidence.
        var plan = new CommandPlan
        {
            // C10 WP8: documents (with the Authority-derived version boundary) are journalled only when present, so a field-only
            // share's committed payload is unchanged.
            NormalizedPayloadJson = documents.Count == 0
                ? CanonicalJson.Serialize(new
                {
                    payload.RecordShareId,
                    payload.FormRecordId,
                    payload.RecipientUserId,
                    payload.RecipientTeamId,
                    payload.RecipientRole,
                    FieldItemIds = fieldItemIds,
                    payload.ParentRecordShareId,
                    DelegationDepth = delegationDepth,
                    ShareExpiresOn = expiresOn,
                })
                : CanonicalJson.Serialize(new
                {
                    payload.RecordShareId,
                    payload.FormRecordId,
                    payload.RecipientUserId,
                    payload.RecipientTeamId,
                    payload.RecipientRole,
                    FieldItemIds = fieldItemIds,
                    payload.ParentRecordShareId,
                    DelegationDepth = delegationDepth,
                    ShareExpiresOn = expiresOn,
                    Documents = documents.OrderBy(d => d.FileAttachmentId).Select(d => new
                    {
                        d.FileAttachmentId,
                        d.CanViewDocument,
                        d.CanDownloadDocument,
                        d.CanReplaceDocument,
                        SharedThroughVersionNumber = documentVersions[d.FileAttachmentId],
                    }).ToArray(),
                }),
        };
        plan.RegisterResources.Add(NewResource(organizationId, ResourceTypeNames.RecordShare, payload.RecordShareId, payload.FormRecordId));
        plan.AddEdges.Add((ResourceTypeNames.FormRecord, payload.FormRecordId, "shared_via", ResourceTypeNames.RecordShare, payload.RecordShareId, string.Empty));
        if (payload.RecipientUserId is { } recipientUser)
        {
            plan.AddEdges.Add((ResourceTypeNames.RecordShare, payload.RecordShareId, role, ResourceTypeNames.User, recipientUser, string.Empty));
        }
        else
        {
            plan.AddEdges.Add((ResourceTypeNames.RecordShare, payload.RecordShareId, role, ResourceTypeNames.Team, payload.RecipientTeamId!.Value, "participant"));
        }

        foreach (var fieldItemId in fieldItemIds)
        {
            plan.AddEdges.Add((ResourceTypeNames.FieldItem, fieldItemId, "shared_via", ResourceTypeNames.RecordShare, payload.RecordShareId, string.Empty));
        }

        foreach (var document in documents)
        {
            plan.AddEdges.Add((ResourceTypeNames.DocumentItem, document.FileAttachmentId, "shared_via", ResourceTypeNames.RecordShare, payload.RecordShareId, string.Empty));
            plan.AddDocumentBindings.Add(new Domain.Features.Sharing.ShareDocumentBinding
            {
                ShareDocumentBindingId = Guid.CreateVersion7(),
                OrganizationId = organizationId,
                RecordShareId = payload.RecordShareId,
                FileAttachmentId = document.FileAttachmentId,
                CanViewDocument = document.CanViewDocument,
                CanDownloadDocument = document.CanDownloadDocument,
                CanReplaceDocument = document.CanReplaceDocument,
                SharedThroughVersionNumber = documentVersions[document.FileAttachmentId],
            });
        }

        // C10 M1-WP3: persist share metadata in the same command transaction.
        plan.ShareMetadata = new Domain.Features.Sharing.ShareResourceMetadata
        {
            ShareResourceMetadataId = Guid.CreateVersion7(),
            OrganizationId = organizationId,
            RecordShareId = payload.RecordShareId,
            ResourceTypeName = ResourceTypeNames.RecordShare,
            ParentRecordShareId = payload.ParentRecordShareId,
            DelegationDepth = delegationDepth,
            ShareExpiresOn = expiresOn,
            ShareMetadataCreatedOn = at,
            ShareMetadataModifiedOn = at,
        };

        return plan;
    }

    private static async Task<CommandPlan> RevokeShareAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, HumanCommandStepUpGate humanGate, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<RevokeSharePayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.FormRecord, payload.FormRecordId);

        // G27: RevokeShare is a human command requiring step-up assurance.
        humanGate.RequireStepUp(payload.StepUpEvidence);

        var share = await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.RecordShare, payload.RecordShareId, cancellationToken).ConfigureAwait(false);
        if (share.ParentResourceEntityId != payload.FormRecordId)
        {
            throw AuthorityException.Invalid("share does not belong to the record");
        }

        var isOwner = graph.IsRecordOwner(actor.AuthorityUserId, payload.FormRecordId);
        if (!isOwner && !await GrantorStillHoldsDelegatedAuthorityAsync(scope, graph, organizationId, actor, payload.FormRecordId, share, at, cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.Forbidden("only the owner or the share's grantor may revoke it");
        }

        var descendants = await ReadRevokedShareDescendantsAsync(scope, organizationId, payload.FormRecordId,
            payload.RecordShareId, cancellationToken).ConfigureAwait(false);
        var reason = Domain.Features.Sharing.ShareInvalidationReasons.UpstreamRevoked;
        var plan = new CommandPlan
        {
            NormalizedPayloadJson = CanonicalJson.Serialize(new
            {
                payload.RecordShareId,
                payload.FormRecordId,
                InvalidatedDescendantShareIds = descendants.Select(child => child.Metadata.RecordShareId).Order().ToArray(),
                InvalidationReasonCode = descendants.Count == 0 ? null : reason,
            }),
        };

        var affectedShares = descendants.Select(child => child.Metadata.RecordShareId).Append(payload.RecordShareId);
        plan.RemoveEdges.AddRange(affectedShares.SelectMany(id => graph.EdgesWithSubject(ResourceTypeNames.RecordShare, id)
            .Concat(graph.EdgesOf(ResourceTypeNames.RecordShare, id))).Distinct());
        plan.InvalidatedDescendantShares.AddRange(descendants.Select(child => (child.Resource, child.Metadata, reason)));
        plan.InvalidationSourceShareId = payload.RecordShareId;
        share.ResourceLifecycleState = ResourceLifecycleStates.Revoked;
        plan.RevokeResources.Add(share);
        return plan;
    }

    /// <summary>
    /// C10 ownership decision (2026-11-26): a non-owner may revoke a share only while they still hold the authority under which
    /// they granted it — they registered it, it has committed delegated lineage (a parent; depth 2 or 3), and they still hold an
    /// Active Manager role on that committed parent, whose own lineage is Active now. An owner-granted (depth-1) share was granted
    /// under owner rights, so after an ownership transfer its former-owner grantor holds nothing it can be revoked under; a share
    /// with unresolved legacy lineage names no parent the grantor could be shown to hold, so only the current owner revokes it
    /// (no parent is inferred, WP-0 Section 5.1).
    /// </summary>
    private static async Task<bool> GrantorStillHoldsDelegatedAuthorityAsync(
        IAuthorityScope scope, DesiredStateGraph graph, Guid organizationId, BoundActor actor, Guid formRecordId, AuthorityResource share, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var creator = await scope.FindCommandAsync(share.RegisteredBySecurityCommandId, cancellationToken).ConfigureAwait(false);
        if (creator is null || creator.OrganizationId != organizationId || creator.ActorIdentityBindingId != actor.Binding.IdentityBindingId)
        {
            return false;
        }

        var metadata = await scope.FindShareMetadataAsync(organizationId, share.ResourceEntityId, cancellationToken).ConfigureAwait(false);
        if (metadata is not { LegacyLineageUnresolved: false, DelegationDepth: >= 2, ParentRecordShareId: { } parent } ||
            !await HoldsActiveManagerShareAsync(scope, graph, organizationId, actor.AuthorityUserId, parent, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var sharesOnRecord = graph.ShareIdsOfRecord(formRecordId).ToHashSet();
        var lineage = await ReadShareLineageAsync(scope, organizationId, sharesOnRecord, parent, cancellationToken).ConfigureAwait(false);
        return Authorization.ShareLineageExpiry.Evaluate(lineage, organizationId, formRecordId, parent, at).Status == Authorization.ShareLineageStatus.Active;
    }

    private static void RequireResource(SecurityCommandRequest request, ResourceKind kind, Guid id)
    {
        if (request.Resource.ResourceKind != kind || request.Resource.ResourceId != id)
        {
            throw AuthorityException.Invalid("resource reference does not match the command payload");
        }
    }

    private static async Task<AuthorityResource> RequireActiveResourceAsync(IAuthorityScope scope, Guid organizationId, string type, Guid id, CancellationToken cancellationToken)
    {
        var resource = await scope.FindResourceAsync(organizationId, type, id, cancellationToken).ConfigureAwait(false);
        // C16: an Archived form stays a live resource for every command except record registration (checked there).
        if (!ResourceLifecycleStates.IsLive(resource))
        {
            throw AuthorityException.NotRegistered($"{type} is not an active registered resource of the organization");
        }

        return resource!;
    }

    private static async Task RequireUserBindingAsync(IAuthorityScope scope, Guid organizationId, Guid authorityUserId, CancellationToken cancellationToken)
    {
        var binding = await scope.FindIdentityBindingByUserAsync(organizationId, authorityUserId, cancellationToken).ConfigureAwait(false);
        if (binding is null || !binding.IdentityBindingEnabled)
        {
            throw AuthorityException.Invalid("user is not an enabled principal of the organization");
        }
    }

    private static AuthorityResource NewResource(Guid organizationId, string type, Guid id, Guid? parent) => new()
    {
        AuthorityResourceId = Guid.CreateVersion7(),
        OrganizationId = organizationId,
        ResourceTypeName = type,
        ResourceEntityId = id,
        ParentResourceEntityId = parent,
        ResourceLifecycleState = ResourceLifecycleStates.Active,
    };

    internal static JsonElement EmptyPayload() => JsonDocument.Parse("{}").RootElement.Clone();
}
