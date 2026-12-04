using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.Authorization;

/// <summary>
/// Authorization check (CROSS_SYSTEM §2 "Authorization check"): gate → pin the projection marker → SpiceDB check at exactly
/// the pinned snapshot → decisive marker re-read and gate re-read (C8 M4 S1, <see cref="ProjectionIntegrityVerifier"/>).
/// </summary>
public sealed class PermissionCheckService(IAuthorityStore store, ProjectionIntegrityVerifier verifier) : Audit.IOrganizationPermissionCheck
{
    private const int MaxGateRetries = 2;

    public async Task<PermissionDecision> CheckAsync(VerifiedActor actor, PermissionCheckRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var decisions = await CheckBatchAsync(actor, [request], correlationId, cancellationToken).ConfigureAwait(false);
        return decisions[0];
    }

    /// <summary>
    /// The permission decisions of 1..250 checks. Phase C15: a content action (<see cref="RecordChallenges.RecordChallengeGate.IsGatedAction"/>)
    /// that SpiceDB allowed is then denied with <c>RECORD_CHALLENGE_REQUIRED</c> when its record has an enabled access challenge and the
    /// caller holds no valid unlock in the session named by the actor's delegated session digest. A denied permission is never
    /// re-labelled, so challenge state is never revealed to an unauthorized caller.
    /// </summary>
    public Task<IReadOnlyList<PermissionDecision>> CheckBatchAsync(VerifiedActor actor, IReadOnlyList<PermissionCheckRequest> requests, Guid correlationId, CancellationToken cancellationToken) =>
        CheckBatchCoreAsync(actor, requests, applyChallengeGate: true, correlationId, cancellationToken);

    /// <summary>
    /// Phase C15: the plain permission decisions without the record challenge gate, for the challenge service itself (verifying a
    /// passphrase needs the caller's own access to the record first; the gate would otherwise deny exactly that access).
    /// </summary>
    internal Task<IReadOnlyList<PermissionDecision>> CheckBatchWithoutChallengeGateAsync(VerifiedActor actor, IReadOnlyList<PermissionCheckRequest> requests, Guid correlationId, CancellationToken cancellationToken) =>
        CheckBatchCoreAsync(actor, requests, applyChallengeGate: false, correlationId, cancellationToken);

    private async Task<IReadOnlyList<PermissionDecision>> CheckBatchCoreAsync(VerifiedActor actor, IReadOnlyList<PermissionCheckRequest> requests, bool applyChallengeGate, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count is 0 or > 250)
        {
            throw new AuthorityException(AuthorityErrorCodes.LimitExceeded, 422, false, "1..250 checks per call");
        }

        var organizationId = requests[0].OrganizationId;
        if (requests.Any(r => r.OrganizationId != organizationId))
        {
            throw AuthorityException.Invalid("all checks in a batch must target one organization");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var bound = await ActorResolver.BindAsync(scope, organizationId, actor, cancellationToken).ConfigureAwait(false);

        for (var attempt = 0; attempt <= MaxGateRetries; attempt++)
        {
            var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                        ?? throw AuthorityException.NotRegistered("organization is not registered");
            var gate = await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false);
            OrganizationGate.RequireOpen(gate);
            var snapshot = await verifier.PinAsync(scope, state, organizationLocked: false, correlationId, cancellationToken).ConfigureAwait(false);

            var checks = new List<SpiceDbCheck>(requests.Count);
            var checkIndex = new int[requests.Count];
            var registryDenied = new bool[requests.Count];
            var archivedForm = new bool[requests.Count];
            for (var i = 0; i < requests.Count; i++)
            {
                if (IsMembershipDecision(requests[i]))
                {
                    // Phase C14b: organization.settings.view is membership itself — the enabled identity binding ActorResolver just
                    // required in this organization (a disabled or absent binding never reaches this point). No SpiceDB check.
                    checkIndex[i] = -1;
                    continue;
                }

                var (check, requiresRegistry, registryType) = MapCheck(requests[i], bound.AuthorityUserId);
                checkIndex[i] = checks.Count;
                checks.Add(check);
                if (requiresRegistry)
                {
                    var resource = await scope.FindResourceAsync(organizationId, registryType!, requests[i].Resource.ResourceId, cancellationToken).ConfigureAwait(false);
                    // C16: an Archived form stays live for design, search and every read; only CreateRecord is refused (below).
                    registryDenied[i] = !ResourceLifecycleStates.IsLive(resource);
                    archivedForm[i] = ResourceLifecycleStates.IsArchivedForm(resource) && requests[i].RequestedAction == RequestedAction.CreateRecord;
                }
            }

            var outcomes = checks.Count == 0 ? [] : await verifier.CheckBulkAsync(snapshot, checks, cancellationToken).ConfigureAwait(false);

            // Verify: the head marker after the decision and the authoritative state; if the state moved, the outcome may be stale — retry or fail closed.
            if (!await verifier.CompleteAsync(snapshot, "check", cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var decisions = new List<PermissionDecision>(requests.Count);
            for (var i = 0; i < requests.Count; i++)
            {
                long? contentRevision = null;
                if (requests[i].Resource.ResourceKind == ResourceKind.FormRecord)
                {
                    contentRevision = (await scope.FindContentHeadAsync(organizationId, requests[i].Resource.ResourceId, false, cancellationToken).ConfigureAwait(false))?.CommittedContentRevision;
                }

                var outcome = checkIndex[i] < 0 ? SpiceDbCheckOutcome.Allowed : outcomes[checkIndex[i]];
                var permitted = !registryDenied[i] && outcome == SpiceDbCheckOutcome.Allowed;
                var allowed = permitted && !archivedForm[i];
                decisions.Add(new PermissionDecision(
                    allowed,
                    // C16: FORM_ARCHIVED only to a caller who could otherwise create records for the form.
                    allowed ? null : permitted ? AuthorityErrorCodes.FormArchived : registryDenied[i] ? AuthorityErrorCodes.ResourceNotRegistered : outcome == SpiceDbCheckOutcome.Unknown ? "CONDITIONAL_TREATED_AS_DENY" : AuthorityErrorCodes.Forbidden,
                    state.AuthorizationRevision,
                    state.ProjectionAppliedRevision,
                    contentRevision,
                    correlationId));
            }

            if (applyChallengeGate)
            {
                await ApplyChallengeGateAsync(scope, state, bound, requests, decisions, snapshot.DecisionInstant, cancellationToken).ConfigureAwait(false);
            }

            return decisions;
        }

        throw AuthorityException.NotReady("authorization state moved during check");
    }

    /// <summary>
    /// Phase C15: re-decides every allowed content action whose record (the record itself, or the record an item belongs to, from the
    /// Authority's item identity registry) is challenged and not unlocked (or, Phase C15 outstanding, requires a challenge that is not set up).
    /// While the organization has any enabled challenge or Required policy, an item whose
    /// record cannot be resolved (no identity row, e.g. accepted before R-53 and not committed since) is denied (fail closed).
    /// </summary>
    private static async Task ApplyChallengeGateAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyList<PermissionCheckRequest> requests,
        List<PermissionDecision> decisions, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await ApplyConcealedManageAccessGateAsync(scope, state, bound, requests, decisions, now, cancellationToken).ConfigureAwait(false);
        var gated = Enumerable.Range(0, requests.Count)
            .Where(i => decisions[i].Allowed && RecordChallenges.RecordChallengeGate.IsGatedAction(requests[i].Resource.ResourceKind, requests[i].RequestedAction))
            .ToList();
        // Nothing is challenged in the organization: no item-to-record resolution and no denial (the common case).
        if (gated.Count == 0 || !await RecordChallenges.RecordChallengeGate.IsActiveAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var itemIds = gated.Where(i => requests[i].Resource.ResourceKind != ResourceKind.FormRecord).Select(i => requests[i].Resource.ResourceId).Distinct().ToList();
        var itemRecords = itemIds.Count == 0 ? new Dictionary<Guid, Guid>()
            : (await scope.FindItemIdentitiesAsync(itemIds, cancellationToken).ConfigureAwait(false))
                .Where(identity => identity.OrganizationId == state.OrganizationId)
                .ToDictionary(identity => identity.ManifestItemId, identity => identity.FormRecordId);
        var recordOf = new Dictionary<int, Guid?>();
        foreach (var i in gated)
        {
            var resource = requests[i].Resource;
            recordOf[i] = resource.ResourceKind == ResourceKind.FormRecord ? resource.ResourceId : itemRecords.TryGetValue(resource.ResourceId, out var record) ? record : null;
        }

        var locked = await RecordChallenges.RecordChallengeGate.LocksForActorAsync(scope, state, bound, recordOf.Values.OfType<Guid>().Distinct().ToList(), now, cancellationToken).ConfigureAwait(false);
        foreach (var i in gated)
        {
            if (recordOf[i] is not { } record)
            {
                decisions[i] = decisions[i] with { Allowed = false, DenialReasonCode = AuthorityErrorCodes.ResourceNotRegistered };
            }
            else if (locked.TryGetValue(record, out var recordLock))
            {
                // RECORD_CHALLENGE_REQUIRED, or (OD-AI-2) RECORD_CHALLENGE_SETUP_REQUIRED for a required challenge nobody set up yet.
                decisions[i] = decisions[i] with { Allowed = false, DenialReasonCode = recordLock.ReasonCode };
            }
        }
    }

    /// <summary>
    /// Phase C15 outstanding (OD-AI-3, review m-3): by a known id a Concealed record shows only the lock prompt until unlocked, so an allowed
    /// <c>ManageAccess</c> on such a record that is locked for the caller in this session (who has access, who shares it) is denied with the
    /// lock reason too; owners and managers unlock first, like for content. Records listed with AuthorizedListing are unaffected.
    /// </summary>
    private static async Task ApplyConcealedManageAccessGateAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyList<PermissionCheckRequest> requests,
        List<PermissionDecision> decisions, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var manage = Enumerable.Range(0, requests.Count)
            .Where(i => decisions[i].Allowed && requests[i].Resource.ResourceKind == ResourceKind.FormRecord && requests[i].RequestedAction == RequestedAction.ManageAccess)
            .ToList();
        if (manage.Count == 0)
        {
            return;
        }

        var locks = await RecordChallenges.RecordChallengeGate.ConcealedLocksForActorAsync(scope, state, bound, manage.Select(i => requests[i].Resource.ResourceId).Distinct().ToList(), now, cancellationToken).ConfigureAwait(false);
        foreach (var i in manage)
        {
            if (locks.TryGetValue(requests[i].Resource.ResourceId, out var recordLock))
            {
                decisions[i] = decisions[i] with { Allowed = false, DenialReasonCode = recordLock.ReasonCode };
            }
        }
    }

    /// <summary>
    /// Upper bound of discoverable records per user and organization. Above it discovery fails closed with
    /// <c>LIMIT_EXCEEDED</c> instead of returning a truncated set (C-28).
    /// </summary>
    public const int MaximumDiscoverableRecords = 50_000;

    /// <summary>
    /// Discoverable records = registered active records ∩ SpiceDB <c>discover</c> lookup at the authority-held token,
    /// paged by sorted id. The lookup is enumerated completely (never capped and truncated); like a permission check the
    /// gate is re-read afterwards, so a set evaluated while the authorization state moved is never returned (C-28). A
    /// continuation token is bound to the revision it was issued at; a later revision invalidates it with a distinct code.
    /// </summary>
    public async Task<DiscoverResponse> DiscoverAsync(VerifiedActor actor, DiscoverRecordsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PageSize is < 1 or > 250)
        {
            throw AuthorityException.Invalid("page_size must be 1..250");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var bound = await ActorResolver.BindAsync(scope, request.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));

        var skip = 0;
        long? expiryBoundTicks = null;
        if (!string.IsNullOrEmpty(request.ContinuationToken))
        {
            // "{revision}:{skip}" or, when a share the enumeration used expires, "{revision}:{skip}:{expiry UTC ticks}" (C10 D10-10).
            var parts = request.ContinuationToken.Split(':');
            if (parts.Length is not (2 or 3) || !long.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tokenRevision)
                || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out skip))
            {
                throw AuthorityException.Invalid("continuation token malformed");
            }

            if (parts.Length == 3)
            {
                if (!long.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks))
                {
                    throw AuthorityException.Invalid("continuation token malformed");
                }

                expiryBoundTicks = ticks;
            }

            if (tokenRevision != state.AuthorizationRevision)
            {
                throw new AuthorityException(AuthorityErrorCodes.ContinuationInvalidated, 409, true, "continuation token invalidated by an authorization revision change; restart from the first page");
            }
        }

        var registered = (await scope.GetActiveRecordIdsAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)).ToHashSet();
        var snapshot = await verifier.PinAsync(scope, state, organizationLocked: false, Guid.CreateVersion7(), cancellationToken).ConfigureAwait(false);
        if (expiryBoundTicks is { } boundTicks && snapshot.DecisionInstant.UtcTicks >= boundTicks)
        {
            throw new AuthorityException(AuthorityErrorCodes.ContinuationInvalidated, 409, true, "continuation token invalidated: a share the enumeration used has expired; restart from the first page");
        }

        IReadOnlyList<string> lookedUp;
        try
        {
            lookedUp = await verifier.LookupResourcesAsync(snapshot, ResourceTypeNames.FormRecord, "discover", ResourceTypeNames.User, bound.AuthorityUserId.ToString("D"), MaximumDiscoverableRecords, cancellationToken).ConfigureAwait(false);
        }
        catch (SpiceDbLookupLimitExceededException)
        {
            throw new AuthorityException(AuthorityErrorCodes.LimitExceeded, 422, false, $"more than {MaximumDiscoverableRecords} discoverable records; nothing partial is returned");
        }

        // C10 M1-WP2 (D10-10): the earliest future expiry among the caller's live shares bounds the continuation.
        var nextExpiry = (await ProjectionIntegrityVerifier.ShareExpiryAsync(snapshot, cancellationToken).ConfigureAwait(false)).NextExpiryFor(bound.AuthorityUserId);
        var expiryBound = expiryBoundTicks is { } carried
            ? nextExpiry is { } fresh && fresh.UtcTicks < carried ? fresh.UtcTicks : carried
            : nextExpiry?.UtcTicks;

        // Verify: the lookup ran at the pinned snapshot of `state`; if the head marker or the authoritative state moved meanwhile, fail closed (retryable).
        if (!await verifier.CompleteAsync(snapshot, "discover", cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.NotReady("authorization state moved during discovery");
        }

        var ids = new List<Guid>(lookedUp.Count);
        foreach (var value in lookedUp)
        {
            if (Guid.TryParse(value, out var id) && registered.Contains(id))
            {
                ids.Add(id);
            }
        }

        // Phase C15 outstanding (OD-AI-3): a Concealed record locked for the caller in this session is not enumerated at all (exactly as
        // if it were not discoverable); it stays reachable by its known id (the lock prompt), never by listing.
        var concealed = await RecordChallenges.RecordChallengeGate.ConcealedLockedForActorAsync(scope, state, bound, ids, snapshot.DecisionInstant, cancellationToken).ConfigureAwait(false);
        if (concealed.Count > 0)
        {
            ids.RemoveAll(concealed.Contains);
        }

        ids.Sort();
        var page = ids.Skip(skip).Take(request.PageSize).ToList();
        var next = skip + page.Count >= ids.Count ? null
            : expiryBound is { } boundAt ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{state.AuthorizationRevision}:{skip + page.Count}:{boundAt}")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{state.AuthorizationRevision}:{skip + page.Count}");
        return new DiscoverResponse(page, state.AuthorizationRevision, next);
    }

    /// <summary>Phase C14b: <c>organization.settings.view</c> on the caller's organization is any member (the enabled identity binding).</summary>
    internal static bool IsMembershipDecision(PermissionCheckRequest request) =>
        request.RequestedAction == RequestedAction.ViewOrganizationSettings
        && request.Resource.ResourceKind == ResourceKind.Organization
        && request.Resource.ResourceId == request.OrganizationId;

    internal static (SpiceDbCheck Check, bool RequiresRegistry, string? RegistryType) MapCheck(PermissionCheckRequest request, Guid userId)
    {
        var subject = userId.ToString("D");
        var id = request.Resource.ResourceId.ToString("D");
        return (request.Resource.ResourceKind, request.RequestedAction) switch
        {
            (ResourceKind.FormRecord, RequestedAction.Discover) => (new SpiceDbCheck(ResourceTypeNames.FormRecord, id, "discover", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormRecord),
            (ResourceKind.FormRecord, RequestedAction.Read) => (new SpiceDbCheck(ResourceTypeNames.FormRecord, id, "read", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormRecord),
            (ResourceKind.FormRecord, RequestedAction.Edit) => (new SpiceDbCheck(ResourceTypeNames.FormRecord, id, "edit", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormRecord),
            (ResourceKind.FormRecord, RequestedAction.ManageAccess) => (new SpiceDbCheck(ResourceTypeNames.FormRecord, id, "manage_access", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormRecord),
            (ResourceKind.FormRecord, RequestedAction.TransferOwnership) => (new SpiceDbCheck(ResourceTypeNames.FormRecord, id, "transfer_ownership", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormRecord),
            (ResourceKind.FieldItem, RequestedAction.Read) => (new SpiceDbCheck(ResourceTypeNames.FieldItem, id, "read", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.FieldItem, RequestedAction.Edit) => (new SpiceDbCheck(ResourceTypeNames.FieldItem, id, "edit", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.FormDefinition, RequestedAction.DesignForm) => (new SpiceDbCheck(ResourceTypeNames.FormDefinition, id, "design", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormDefinition),
            (ResourceKind.FormDefinition, RequestedAction.CreateRecord) => (new SpiceDbCheck(ResourceTypeNames.FormDefinition, id, "create_record", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormDefinition),
            (ResourceKind.FormDefinition, RequestedAction.QueryFields) => (new SpiceDbCheck(ResourceTypeNames.FormDefinition, id, "query_fields", ResourceTypeNames.User, subject), true, ResourceTypeNames.FormDefinition),
            (ResourceKind.Organization, RequestedAction.ManageOrganization) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "manage_configuration", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.Organization, RequestedAction.AdministerSecurity) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "administer_security", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.Organization, RequestedAction.DesignForm) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "create_form", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.Organization, RequestedAction.ViewAudit) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "view_audit", ResourceTypeNames.User, subject), false, null),
            // Phase C14b (§3.8): organization catalogue and settings permissions, organization owners only (as manage_configuration).
            // ViewOrganizationSettings is membership (IsMembershipDecision), decided without SpiceDB.
            (ResourceKind.Organization, RequestedAction.ManageOrganizationSettings) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "manage_organization_settings", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.Organization, RequestedAction.ManageOrganizationCatalog) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "manage_organization_catalog", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.Organization, RequestedAction.ManageOrganizationLocalization) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "manage_organization_localization", ResourceTypeNames.User, subject), false, null),
            // Phase C16 (SD-2, SD-3): security summary counts and read-only incident access.
            (ResourceKind.Organization, RequestedAction.ViewSecuritySummary) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "view_security_summary", ResourceTypeNames.User, subject), false, null),
            (ResourceKind.Organization, RequestedAction.ViewSecurityIncidents) => (new SpiceDbCheck(ResourceTypeNames.Organization, id, "view_security_incidents", ResourceTypeNames.User, subject), false, null),
            _ => throw AuthorityException.Invalid($"action {request.RequestedAction} is not defined for {request.Resource.ResourceKind}"),
        };
    }
}
