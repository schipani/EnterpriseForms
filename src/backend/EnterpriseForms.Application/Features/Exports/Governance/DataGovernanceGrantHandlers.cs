using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Exports;

namespace EnterpriseForms.Application.Features.Exports.Governance;

/// <summary>
/// Phase C17 (OD-AI-15): the Export Centre's data-governance grant workflow for the FullTenantAuthorized and MigrationPackage intents.
/// Every decision (roles, self-approval, expiry, target approval, single use, revocation) is the Authority's; the business validates the
/// request shape, forwards the user's assertion and records its own audit timeline (identifiers and codes only, never the reason text).
/// Approvers gain no record access: the grant only feeds the one export that executes it.
/// </summary>
public sealed class DataGovernanceGrantHandlers(IDataGovernanceAuthority authority, IBusinessStore store, TimeProvider clock)
{
    public async Task<DataGovernanceGrantListResponse> ListAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var list = await authority.ListDataGovernanceGrantsAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var names = await NamesAsync(context, cancellationToken).ConfigureAwait(false);
        return new DataGovernanceGrantListResponse(list.Items.Select(g => ToResponse(g, names, context.OrganizationId)).ToList());
    }

    public async Task<DataGovernanceGrantResponse> RequestAsync(RequestContext context, CreateDataGovernanceGrantRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExportIntent is not (ExportIntents.FullTenantAuthorized or ExportIntents.MigrationPackage))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "export_intent must be FullTenantAuthorized or MigrationPackage") { Reason = ErrorReason.Of("EXPORT_INTENT_INVALID") };
        }

        var reason = (request.GrantRequestReason ?? string.Empty).Trim();
        if (reason.Length is < 10 or > 500)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "grant_request_reason must be 10..500 characters") { Reason = ErrorReason.Of("GRANT_REASON_INVALID").Number("minLength", 10).Number("maxLength", 500) };
        }

        var grant = await authority.RequestDataGovernanceGrantAsync(context.ToDelegatedUser(), new AuthorityRequestDataGovernanceGrant(context.OrganizationId, request.ExportIntent, request.GrantScopeKind,
            request.FormDefinitionId, request.TargetOrganizationId, request.RecordHistoryIncluded, reason, ExportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
        await AuditAsync(context, AuditActions.DataGovernanceGrantRequested, "data-governance grant requested", grant, cancellationToken).ConfigureAwait(false);
        return ToResponse(grant, await NamesAsync(context, cancellationToken).ConfigureAwait(false), context.OrganizationId);
    }

    /// <summary><paramref name="decision"/> is fixed by the route (approve, approve-target, reject, withdraw, revoke), never by a body value.</summary>
    public async Task<DataGovernanceGrantResponse> DecideAsync(RequestContext context, Guid dataGovernanceGrantId, string decision, DecideDataGovernanceGrantRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var action = decision switch
        {
            AuthorityDataGovernanceDecisions.Approve => AuditActions.DataGovernanceGrantApproved,
            AuthorityDataGovernanceDecisions.ApproveTarget => AuditActions.DataGovernanceGrantTargetApproved,
            AuthorityDataGovernanceDecisions.Reject => AuditActions.DataGovernanceGrantRejected,
            AuthorityDataGovernanceDecisions.Withdraw => AuditActions.DataGovernanceGrantWithdrawn,
            AuthorityDataGovernanceDecisions.Revoke => AuditActions.DataGovernanceGrantRevoked,
            _ => throw new ArgumentException("unknown decision", nameof(decision)),
        };
        var grant = await authority.DecideDataGovernanceGrantAsync(context.ToDelegatedUser(), dataGovernanceGrantId, decision,
            new AuthorityDecideDataGovernanceGrant(context.OrganizationId, ExportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
        await AuditAsync(context, action, "data-governance grant " + decision, grant, cancellationToken).ConfigureAwait(false);
        return ToResponse(grant, await NamesAsync(context, cancellationToken).ConfigureAwait(false), context.OrganizationId);
    }

    private async Task AuditAsync(RequestContext context, string action, string description, AuthorityDataGovernanceGrant grant, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.EnsureTenantAndUserProjectionAsync(context.OrganizationId, context.LocalUserId, context.IssuerUri, context.SubjectIdentifier, context.DisplayName, cancellationToken).ConfigureAwait(false);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Security, action, description, formDefinitionId: grant.FormDefinitionId, targetEntityType: "DataGovernanceGrant", targetEntityId: grant.DataGovernanceGrantId,
            metadata: new { dataGovernanceGrantId = grant.DataGovernanceGrantId, exportIntent = grant.ExportIntent, grantScopeKind = grant.GrantScopeKind, formDefinitionId = grant.FormDefinitionId, targetOrganizationId = grant.TargetOrganizationId, grantStatus = grant.GrantStatus });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(RequestContext context, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
    }

    /// <summary>Names only for principals of the caller's own organization (a target organization never learns the source's directory).</summary>
    private static DataGovernanceGrantResponse ToResponse(AuthorityDataGovernanceGrant g, IReadOnlyDictionary<Guid, string> names, Guid organizationId)
    {
        var own = g.OrganizationId == organizationId;
        return new DataGovernanceGrantResponse(g.DataGovernanceGrantId, g.OrganizationId, g.ExportIntent, g.GrantScopeKind, g.FormDefinitionId, g.TargetOrganizationId, g.RecordHistoryIncluded,
            own ? g.GrantRequestReason : string.Empty,
            own ? names.GetValueOrDefault(g.RequestedByUserId) : null, g.GrantRequestedOn, g.GrantExpiresOn, g.GrantStatus,
            own && g.ApprovedByUserId is { } approver ? names.GetValueOrDefault(approver) : null, g.GrantDecidedOn, g.TargetApprovedByUserId is not null,
            own ? g.ExecutedExportJobId : null, g.GrantExecutedOn, g.GrantRevokedOn, g.IsCallerRequester, g.CanDecide, g.CanApproveAsTarget, g.CanRevoke,
            g.IsCallerRequester && g.GrantStatus is "Requested" or "Approved");
    }
}
