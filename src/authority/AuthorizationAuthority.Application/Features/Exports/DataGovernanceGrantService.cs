using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// Phase C17 (OD-AI-15): the data-governance grant workflow of the governance export intents. Request: an OrganizationOwner
/// (<c>manage_configuration</c>) with step-up. Approve/reject: a <b>different</b> user holding <c>manage_configuration</c> or
/// <c>administer_security</c>, with step-up. Target approval (cross-organization MigrationPackage): an OrganizationOwner of the target
/// organization, with step-up. Withdraw: the requester. Revoke: the requester or an approver-role holder; revoking an executed grant revokes
/// its export authorization (no publication, no retrieval afterwards). Every transition is journaled on the audit stream. Approvers gain no
/// record access: the grant only feeds the one export authorization that executes it.
/// </summary>
public sealed class DataGovernanceGrantService(IAuthorityStore store, PermissionCheckService permissions, HumanCommandStepUpGate stepUp, ExportAuthorizationService exports, TimeProvider clock,
    PlatformOperators.PlatformJournal? platformJournal = null)
{
    /// <summary>OD-AI-15: an undecided or unexecuted grant lapses 24 hours after the request.</summary>
    public static readonly TimeSpan GrantLifetime = TimeSpan.FromHours(24);

    public const int MaximumListedGrants = 100;

    public async Task<DataGovernanceGrantState> RequestAsync(VerifiedActor actor, RequestDataGovernanceGrantRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reason = (request.GrantRequestReason ?? string.Empty).Trim();
        if (request.ExportIntent is not (ExportIntents.FullTenantAuthorized or ExportIntents.MigrationPackage))
        {
            throw AuthorityException.Invalid("export_intent must be FullTenantAuthorized or MigrationPackage");
        }

        if (reason.Length is < 10 or > 500 || reason.Any(c => char.IsControl(c) && c is not '\n'))
        {
            throw AuthorityException.Invalid("grant_request_reason must be 10..500 characters");
        }

        if (request.GrantScopeKind == DataGovernanceGrantScopeKinds.Form ? request.FormDefinitionId is null || request.FormDefinitionId == Guid.Empty : request.GrantScopeKind != DataGovernanceGrantScopeKinds.Organization || request.FormDefinitionId is not null)
        {
            throw AuthorityException.Invalid("grant_scope_kind Organization, or Form with form_definition_id");
        }

        if ((request.TargetOrganizationId is not null || request.RecordHistoryIncluded) && request.ExportIntent != ExportIntents.MigrationPackage)
        {
            throw AuthorityException.Invalid("a target organization and record history are MigrationPackage options");
        }

        if (request.TargetOrganizationId == request.OrganizationId || request.TargetOrganizationId == Guid.Empty)
        {
            throw AuthorityException.Invalid("target_organization_id must be another organization (omit it for the same organization)");
        }

        stepUp.RequireStepUp(request.StepUpEvidence);
        await RequireAsync(actor, request.OrganizationId, [RequestedAction.ManageOrganization], correlationId, cancellationToken).ConfigureAwait(false);

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var locked = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                     ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, locked, cancellationToken).ConfigureAwait(false));
        var bound = await ActorResolver.BindAsync(scope, locked.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        if (request.FormDefinitionId is { } form)
        {
            var resource = await scope.FindResourceAsync(locked.OrganizationId, ResourceTypeNames.FormDefinition, form, cancellationToken).ConfigureAwait(false);
            if (resource is null || resource.ResourceLifecycleState != ResourceLifecycleStates.Active)
            {
                throw new AuthorityException(DataGovernanceErrorCodes.NotAvailable, 404, false, "the form is not available");
            }
        }

        if (request.TargetOrganizationId is { } target && await scope.ReadOrganizationAsync(target, cancellationToken).ConfigureAwait(false) is null)
        {
            // An unknown target and a foreign one give the same answer.
            throw new AuthorityException(DataGovernanceErrorCodes.NotAvailable, 404, false, "the target organization is not available");
        }

        var head = await GovernanceGrantJournal.LockAsync(scope, platformJournal, clock, correlationId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var grant = new DataGovernanceGrant
        {
            DataGovernanceGrantId = Guid.CreateVersion7(),
            OrganizationId = locked.OrganizationId,
            ExportIntentName = request.ExportIntent,
            GrantScopeKindName = request.GrantScopeKind,
            ScopeFormDefinitionId = request.FormDefinitionId,
            TargetOrganizationId = request.TargetOrganizationId,
            RecordHistoryIncluded = request.RecordHistoryIncluded,
            GrantRequestReason = reason,
            RequestedByUserId = bound.AuthorityUserId,
            GrantRequestedOn = now,
            GrantExpiresOn = now.Add(GrantLifetime),
            GrantStatusName = DataGovernanceGrantStatuses.Requested,
        };
        scope.Exports.AddGrant(grant);
        Journal(scope, locked, DataGovernanceJournalKinds.Requested, grant, bound.AuthorityUserId, null, correlationId);
        GovernanceGrantJournal.Append(scope, head, grant, DataGovernanceJournalKinds.Requested, correlationId, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(grant, bound.AuthorityUserId, canDecide: false, canApproveAsTarget: false, canRevoke: true, now);
    }

    public Task<DataGovernanceGrantState> ApproveAsync(VerifiedActor actor, Guid grantId, DecideDataGovernanceGrantRequest request, Guid correlationId, CancellationToken cancellationToken) =>
        DecideAsync(actor, grantId, request, DataGovernanceGrantStatuses.Approved, correlationId, cancellationToken);

    public Task<DataGovernanceGrantState> RejectAsync(VerifiedActor actor, Guid grantId, DecideDataGovernanceGrantRequest request, Guid correlationId, CancellationToken cancellationToken) =>
        DecideAsync(actor, grantId, request, DataGovernanceGrantStatuses.Rejected, correlationId, cancellationToken);

    private async Task<DataGovernanceGrantState> DecideAsync(VerifiedActor actor, Guid grantId, DecideDataGovernanceGrantRequest request, string decision, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        stepUp.RequireStepUp(request.StepUpEvidence);
        await RequireAsync(actor, request.OrganizationId, [RequestedAction.ManageOrganization, RequestedAction.AdministerSecurity], correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (locked, bound, grant) = await LoadAsync(scope, request.OrganizationId, grantId, actor, asTarget: false, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (grant.RequestedByUserId == bound.AuthorityUserId)
        {
            throw new AuthorityException(DataGovernanceErrorCodes.SelfApproval, 403, false, "the requester cannot decide their own data-governance grant");
        }

        if (grant.EffectiveStatus(now) != DataGovernanceGrantStatuses.Requested)
        {
            throw Conflict("the grant is no longer awaiting a decision");
        }

        var head = await GovernanceGrantJournal.LockAsync(scope, platformJournal, clock, correlationId, cancellationToken).ConfigureAwait(false);

        grant.GrantStatusName = decision;
        grant.ApprovedByUserId = decision == DataGovernanceGrantStatuses.Approved ? bound.AuthorityUserId : null;
        grant.GrantDecidedOn = now;
        grant.GrantRevision++;
        Journal(scope, locked, decision == DataGovernanceGrantStatuses.Approved ? DataGovernanceJournalKinds.Approved : DataGovernanceJournalKinds.Rejected, grant, bound.AuthorityUserId, null, correlationId);
        GovernanceGrantJournal.Append(scope, head, grant, decision == DataGovernanceGrantStatuses.Approved ? DataGovernanceJournalKinds.Approved : DataGovernanceJournalKinds.Rejected, correlationId, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(grant, bound.AuthorityUserId, canDecide: false, canApproveAsTarget: false, canRevoke: decision == DataGovernanceGrantStatuses.Approved, now);
    }

    /// <summary>Cross-organization MigrationPackage: an OrganizationOwner of the <b>target</b> organization approves (request.OrganizationId is the target).</summary>
    public async Task<DataGovernanceGrantState> ApproveAsTargetAsync(VerifiedActor actor, Guid grantId, DecideDataGovernanceGrantRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        stepUp.RequireStepUp(request.StepUpEvidence);
        await RequireAsync(actor, request.OrganizationId, [RequestedAction.ManageOrganization], correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (target, bound, grant) = await LoadAsync(scope, request.OrganizationId, grantId, actor, asTarget: true, cancellationToken).ConfigureAwait(false);
        // C17 review m7: a frozen or offboarded target receives nothing.
        OrganizationOffboarding.OrganizationWriteFence.Require(target);
        await OrganizationOffboarding.OffboardingRevocation.RequireSessionAllowedAsync(scope, target, bound.AuthorityUserId, cancellationToken).ConfigureAwait(false);
        // The journal entry belongs to the source organization's stream (the grant's own organization).
        var source = await scope.LockOrganizationAsync(grant.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw NotAvailable();
        var now = clock.GetUtcNow();
        if (grant.TargetApprovedByUserId is not null || grant.EffectiveStatus(now) is not (DataGovernanceGrantStatuses.Requested or DataGovernanceGrantStatuses.Approved))
        {
            throw Conflict("the grant cannot be approved by the target organization in its current state");
        }

        // C17 review m7: "approved by both organizations' owners" means two people: the requester's own identity cannot approve as the target.
        if (await scope.FindIdentityBindingByUserAsync(grant.OrganizationId, grant.RequestedByUserId, cancellationToken).ConfigureAwait(false) is { } requester
            && requester.IdentityIssuerUri == bound.Binding.IdentityIssuerUri && requester.IdentitySubjectIdentifier == bound.Binding.IdentitySubjectIdentifier)
        {
            throw new AuthorityException(DataGovernanceErrorCodes.SelfApproval, 403, false, "the requester cannot approve their own grant for the target organization");
        }

        var head = await GovernanceGrantJournal.LockAsync(scope, platformJournal, clock, correlationId, cancellationToken).ConfigureAwait(false);

        grant.TargetApprovedByUserId = bound.AuthorityUserId;
        grant.TargetApprovedOn = now;
        grant.GrantRevision++;
        Journal(scope, source, DataGovernanceJournalKinds.TargetApproved, grant, bound.AuthorityUserId, null, correlationId);
        GovernanceGrantJournal.Append(scope, head, grant, DataGovernanceJournalKinds.TargetApproved, correlationId, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ForTarget(ToState(grant, bound.AuthorityUserId, canDecide: false, canApproveAsTarget: false, canRevoke: false, now));
    }

    public async Task<DataGovernanceGrantState> WithdrawAsync(VerifiedActor actor, Guid grantId, DecideDataGovernanceGrantRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (locked, bound, grant) = await LoadAsync(scope, request.OrganizationId, grantId, actor, asTarget: false, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (grant.RequestedByUserId != bound.AuthorityUserId)
        {
            throw NotAvailable();
        }

        if (grant.EffectiveStatus(now) is not (DataGovernanceGrantStatuses.Requested or DataGovernanceGrantStatuses.Approved))
        {
            throw Conflict("only an undecided or unexecuted grant can be withdrawn");
        }

        var head = await GovernanceGrantJournal.LockAsync(scope, platformJournal, clock, correlationId, cancellationToken).ConfigureAwait(false);

        grant.GrantStatusName = DataGovernanceGrantStatuses.Withdrawn;
        grant.GrantRevision++;
        Journal(scope, locked, DataGovernanceJournalKinds.Withdrawn, grant, bound.AuthorityUserId, null, correlationId);
        GovernanceGrantJournal.Append(scope, head, grant, DataGovernanceJournalKinds.Withdrawn, correlationId, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(grant, bound.AuthorityUserId, false, false, false, now);
    }

    /// <summary>Revoke an approved or executed grant (requester or approver role). An executed grant's export authorization is revoked with it (PB13-15).</summary>
    public async Task<DataGovernanceGrantState> RevokeAsync(VerifiedActor actor, Guid grantId, DecideDataGovernanceGrantRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var approverRole = await HoldsAnyAsync(actor, request.OrganizationId, [RequestedAction.ManageOrganization, RequestedAction.AdministerSecurity], correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (locked, bound, grant) = await LoadAsync(scope, request.OrganizationId, grantId, actor, asTarget: false, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (!approverRole && grant.RequestedByUserId != bound.AuthorityUserId)
        {
            throw NotAvailable();
        }

        if (grant.GrantStatusName is not (DataGovernanceGrantStatuses.Approved or DataGovernanceGrantStatuses.Executed) || grant.EffectiveStatus(now) == DataGovernanceGrantStatuses.Expired)
        {
            throw Conflict("only an approved or executed grant can be revoked");
        }

        var reasonCode = string.IsNullOrEmpty(request.ReasonCode) ? "GOVERNANCE_GRANT_REVOKED" : request.ReasonCode;
        if (reasonCode.Length > 64 || reasonCode.Any(c => !(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')))
        {
            throw AuthorityException.Invalid("reason_code must be an upper-case code");
        }

        var head = await GovernanceGrantJournal.LockAsync(scope, platformJournal, clock, correlationId, cancellationToken).ConfigureAwait(false);
        grant.GrantStatusName = DataGovernanceGrantStatuses.Revoked;
        grant.GrantRevokedOn = now;
        grant.GrantRevokedByUserId = bound.AuthorityUserId;
        grant.GrantRevocationReasonCode = reasonCode;
        grant.GrantRevision++;
        if (grant.ExecutedExportAuthorizationId is { } executed && await scope.Exports.FindAsync(executed, cancellationToken).ConfigureAwait(false) is { } authorization)
        {
            exports.Revoke(scope, locked, authorization, ExportRevocationReasons.GovernanceGrantRevoked, ExportRevokers.Authority, now, correlationId);
        }

        Journal(scope, locked, DataGovernanceJournalKinds.Revoked, grant, bound.AuthorityUserId, reasonCode, correlationId);
        GovernanceGrantJournal.Append(scope, head, grant, DataGovernanceJournalKinds.Revoked, correlationId, now);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(grant, bound.AuthorityUserId, false, false, false, now);
    }

    /// <summary>The grants of the organization (as source or target), newest first: OrganizationOwners and Security Administrators only.</summary>
    public async Task<DataGovernanceGrantList> ListAsync(VerifiedActor actor, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        var decisions = await DecisionsAsync(actor, organizationId, [RequestedAction.ManageOrganization, RequestedAction.AdministerSecurity], correlationId, cancellationToken).ConfigureAwait(false);
        if (!decisions.Any(d => d.Allowed))
        {
            throw AuthorityException.Forbidden("data-governance grants require manage_configuration or administer_security");
        }

        var owner = decisions[0].Allowed;
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var grants = await scope.Exports.ListGrantsAsync(state.OrganizationId, MaximumListedGrants, cancellationToken).ConfigureAwait(false);
        return new DataGovernanceGrantList(state.OrganizationId, grants.Select(g =>
        {
            var source = g.OrganizationId == state.OrganizationId;
            var status = g.EffectiveStatus(now);
            var listed = ToState(g, bound.AuthorityUserId,
                canDecide: source && status == DataGovernanceGrantStatuses.Requested && g.RequestedByUserId != bound.AuthorityUserId,
                canApproveAsTarget: !source && owner && g.TargetApprovedByUserId is null && status is DataGovernanceGrantStatuses.Requested or DataGovernanceGrantStatuses.Approved,
                canRevoke: source && status is DataGovernanceGrantStatuses.Approved or DataGovernanceGrantStatuses.Executed,
                now);
            return source ? listed : ForTarget(listed);
        }).ToList(), correlationId);
    }

    /// <summary>One grant of the organization: its requester, or a manage_configuration / administer_security holder; otherwise the same 404 as none.</summary>
    public async Task<DataGovernanceGrantState> GetAsync(VerifiedActor actor, Guid organizationId, Guid grantId, Guid correlationId, CancellationToken cancellationToken)
    {
        var decisions = await DecisionsAsync(actor, organizationId, [RequestedAction.ManageOrganization, RequestedAction.AdministerSecurity], correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var grant = await scope.Exports.FindGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant is null || grant.OrganizationId != state.OrganizationId || (!decisions.Any(d => d.Allowed) && grant.RequestedByUserId != bound.AuthorityUserId))
        {
            throw NotAvailable();
        }

        return ToState(grant, bound.AuthorityUserId, false, false, false, clock.GetUtcNow());
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<(OrganizationAuthorizationState Locked, BoundActor Bound, DataGovernanceGrant Grant)> LoadAsync(IAuthorityScope scope, Guid organizationId, Guid grantId, VerifiedActor actor, bool asTarget, CancellationToken cancellationToken)
    {
        var locked = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                     ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, locked, cancellationToken).ConfigureAwait(false));
        var bound = await ActorResolver.BindAsync(scope, locked.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var grant = await scope.Exports.FindGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant is null || (asTarget ? grant.TargetOrganizationId != locked.OrganizationId : grant.OrganizationId != locked.OrganizationId))
        {
            throw NotAvailable();
        }

        return (locked, bound, grant);
    }

    private async Task RequireAsync(VerifiedActor actor, Guid organizationId, RequestedAction[] anyOf, Guid correlationId, CancellationToken cancellationToken)
    {
        if (!await HoldsAnyAsync(actor, organizationId, anyOf, correlationId, cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.Forbidden("data-governance grants require " + string.Join(" or ", anyOf));
        }
    }

    private async Task<bool> HoldsAnyAsync(VerifiedActor actor, Guid organizationId, RequestedAction[] anyOf, Guid correlationId, CancellationToken cancellationToken) =>
        (await DecisionsAsync(actor, organizationId, anyOf, correlationId, cancellationToken).ConfigureAwait(false)).Any(d => d.Allowed);

    private Task<IReadOnlyList<PermissionDecision>> DecisionsAsync(VerifiedActor actor, Guid organizationId, RequestedAction[] actions, Guid correlationId, CancellationToken cancellationToken) =>
        permissions.CheckBatchAsync(actor, actions.Select(a => new PermissionCheckRequest(organizationId, new ResourceRef(ResourceKind.Organization, organizationId), a)).ToList(), correlationId, cancellationToken);

    private void Journal(IAuthorityScope scope, OrganizationAuthorizationState locked, string kind, DataGovernanceGrant grant, Guid actorUserId, string? reasonCode, Guid correlationId) =>
        AuditJournal.Append(scope, locked, kind, new GrantBody(grant.DataGovernanceGrantId, grant.OrganizationId, actorUserId, grant.ExportIntentName, grant.GrantScopeKindName, grant.ScopeFormDefinitionId,
            grant.TargetOrganizationId, grant.RecordHistoryIncluded, grant.GrantStatusName, grant.ExecutedExportJobId, reasonCode, grant.GrantExpiresOn, correlationId), clock);

    internal static DataGovernanceGrantState ToState(DataGovernanceGrant g, Guid callerUserId, bool canDecide, bool canApproveAsTarget, bool canRevoke, DateTimeOffset now) =>
        new(g.DataGovernanceGrantId, g.OrganizationId, g.ExportIntentName, g.GrantScopeKindName, g.ScopeFormDefinitionId, g.TargetOrganizationId, g.RecordHistoryIncluded, g.GrantRequestReason,
            g.RequestedByUserId, g.GrantRequestedOn, g.GrantExpiresOn, g.EffectiveStatus(now), g.ApprovedByUserId, g.GrantDecidedOn, g.TargetApprovedByUserId, g.TargetApprovedOn,
            g.ExecutedExportJobId, g.GrantExecutedOn, g.GrantRevokedOn, g.RequestedByUserId == callerUserId, canDecide, canApproveAsTarget, canRevoke, g.GrantRevision);

    /// <summary>
    /// Review C17-m8: a grant as the target organization sees it. The source organization's free-text request reason and its principals
    /// (requester, approver) and export job are the source's own information; the target (its Organization Owners and Security
    /// Administrators alike) sees the intent, scope, status and times only.
    /// </summary>
    internal static DataGovernanceGrantState ForTarget(DataGovernanceGrantState state) =>
        state with { GrantRequestReason = string.Empty, RequestedByUserId = Guid.Empty, ApprovedByUserId = null, ExecutedExportJobId = null };

    private static AuthorityException NotAvailable() => new(DataGovernanceErrorCodes.NotAvailable, 404, false, "the data-governance grant is not available");

    private static AuthorityException Conflict(string detail) => new(DataGovernanceErrorCodes.Conflict, 409, false, detail);

    // Journal body: identifiers, codes, flags and times only (never the free-text reason).
    private sealed record GrantBody(Guid DataGovernanceGrantId, Guid OrganizationId, Guid AuthorityUserId, string ExportIntent, string GrantScopeKind, Guid? FormDefinitionId, Guid? TargetOrganizationId,
        bool RecordHistoryIncluded, string GrantStatus, Guid? ExportJobId, string? RevocationReason, DateTimeOffset GrantExpiresOn, Guid CorrelationId);
}

public static class DataGovernanceErrorCodes
{
    /// <summary>403: a governance intent without a usable (approved, unexpired, unexecuted, own, matching) grant (PB13-12).</summary>
    public const string Required = "DATA_GOVERNANCE_GRANT_REQUIRED";

    /// <summary>404: no such grant in the caller's organization.</summary>
    public const string NotAvailable = "DATA_GOVERNANCE_GRANT_NOT_AVAILABLE";

    /// <summary>403: the requester tried to approve or reject their own grant.</summary>
    public const string SelfApproval = "DATA_GOVERNANCE_GRANT_SELF_APPROVAL";

    /// <summary>409: wrong state, expired, already executed or decided.</summary>
    public const string Conflict = "DATA_GOVERNANCE_GRANT_CONFLICT";
}

public static class DataGovernanceJournalKinds
{
    public const string Requested = "DataGovernanceGrantRequested";
    public const string Approved = "DataGovernanceGrantApproved";
    public const string TargetApproved = "DataGovernanceGrantTargetApproved";
    public const string Rejected = "DataGovernanceGrantRejected";
    public const string Withdrawn = "DataGovernanceGrantWithdrawn";
    public const string Revoked = "DataGovernanceGrantRevoked";
    public const string Executed = "DataGovernanceGrantExecuted";
}
