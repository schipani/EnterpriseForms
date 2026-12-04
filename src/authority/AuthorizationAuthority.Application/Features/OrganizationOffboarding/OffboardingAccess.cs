using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Retention;
using AuthorizationAuthority.Domain.Features.Sessions;

namespace AuthorizationAuthority.Application.Features.OrganizationOffboarding;

/// <summary>What one application of the offboarding revocation changed.</summary>
public sealed record OffboardingRevocationCounts(int Sessions, int Unlocks, int ExportAuthorizations, int GovernanceGrants, int ImportAuthorizations, int PurgeProposals);

/// <summary>
/// C17 review (C17-B1, M1, M9): the offboarding revocation as one idempotent derivation from the case. The Revoke stage applies it, and the
/// platform-journal replay applies it again for every case at Revoked or later, so a restored AuthorityDb never brings back a session, an
/// unlock, an export authorization, a data-governance grant, an import authorization or a purge proposal that the revocation ended. The bound
/// offboarding export (and its executed grant) stays: owners named on the case may still retrieve it until it expires.
/// </summary>
public static class OffboardingRevocation
{
    public const string ReasonCode = "ORGANIZATION_OFFBOARDED";
    public const string RevokerName = "organization-offboarding";

    public static async Task<OffboardingRevocationCounts> ApplyAsync(IAuthorityScope scope, Guid organizationId, OrganizationOffboardingCase offboardingCase, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(offboardingCase);
        var sessions = 0;
        foreach (var binding in await scope.GetIdentityBindingsAsync(organizationId, cancellationToken).ConfigureAwait(false))
        {
            foreach (var session in await scope.GetUnrevokedSessionsAsync(binding.IdentityBindingId, cancellationToken).ConfigureAwait(false))
            {
                if (session.SessionCreatedOn > (offboardingCase.AccessRevokedOn ?? now) && IsRecipientBinding(offboardingCase, binding.AuthorityUserId))
                {
                    continue; // a receipt reader's later session (SessionService admits only owners named on the case)
                }

                session.SessionRevokedOn = now;
                session.SessionRevocationReason = SessionRevocationReasons.OrganizationOffboarded;
                sessions++;
            }
        }

        var store = scope.OrganizationOffboarding;
        var unlocks = await store.GetUnrevokedUnlocksOfOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false);
        foreach (var unlock in unlocks)
        {
            unlock.UnlockRevokedOn = now;
            unlock.UnlockRevocationReason = ReasonCode;
        }

        var exports = (await store.GetUnrevokedExportAuthorizationsAsync(organizationId, cancellationToken).ConfigureAwait(false))
            .Where(e => e.ExportAuthorizationId != offboardingCase.ExportAuthorizationId).ToList();
        foreach (var export in exports)
        {
            export.AuthorizationRevokedOn = now;
            export.AuthorizationRevocationReasonCode = ReasonCode;
            export.AuthorizationRevokedByName = RevokerName;
        }

        var grants = (await store.GetOpenDataGovernanceGrantsAsync(organizationId, cancellationToken).ConfigureAwait(false))
            .Where(g => g.ExecutedExportAuthorizationId is null || g.ExecutedExportAuthorizationId != offboardingCase.ExportAuthorizationId).ToList();
        foreach (var grant in grants)
        {
            if (grant.GrantStatusName == DataGovernanceGrantStatuses.Requested)
            {
                grant.GrantStatusName = DataGovernanceGrantStatuses.Withdrawn; // never decided: it ends without a decision
            }
            else
            {
                grant.GrantStatusName = DataGovernanceGrantStatuses.Revoked;
                grant.GrantRevokedOn = now;
                grant.GrantRevocationReasonCode = ReasonCode;
            }

            grant.GrantRevision++;
        }

        var imports = await store.GetUnrevokedImportAuthorizationsAsync(organizationId, cancellationToken).ConfigureAwait(false);
        foreach (var import in imports)
        {
            import.AuthorizationRevokedOn = now;
            import.AuthorizationRevocationReasonCode = ReasonCode;
            import.AuthorizationRevokedByName = RevokerName;
        }

        var purges = await store.GetProposedPurgeAuthorizationsAsync(organizationId, cancellationToken).ConfigureAwait(false);
        foreach (var purge in purges)
        {
            purge.AuthorizationStatusName = RetentionPurgeAuthorizationStates.Withdrawn;
            purge.AuthorizationDecidedOn = now;
            purge.AuthorizationModifiedOn = now;
        }

        return new OffboardingRevocationCounts(sessions, unlocks.Count, exports.Count, grants.Count, imports.Count, purges.Count);
    }

    /// <summary>The owners named on the case (set at the request, recomputed at Revoke from the enabled owners just before revocation).</summary>
    public static IReadOnlyList<Guid> Recipients(OrganizationOffboardingCase offboardingCase)
    {
        ArgumentNullException.ThrowIfNull(offboardingCase);
        return JsonSerializer.Deserialize<List<Guid>>(offboardingCase.ReceiptRecipientUserIdsJson) ?? [];
    }

    private static bool IsRecipientBinding(OrganizationOffboardingCase offboardingCase, Guid userId) => Recipients(offboardingCase).Contains(userId);

    /// <summary>The organization's offboarding case when it holds the fence or has revoked access (null otherwise).</summary>
    public static async Task<OrganizationOffboardingCase?> CaseOfAsync(IAuthorityScope scope, OrganizationAuthorizationState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        return state.OrganizationOffboardingCaseId is { } caseId ? await scope.OrganizationOffboarding.FindCaseAsync(caseId, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <summary>
    /// C17-B1/M9: a new session of an organization whose access was revoked is refused, except for an enabled owner named on the case (the
    /// only thing such a session reaches is the case status, the receipt and the bound offboarding export). Call on the locked organization row.
    /// </summary>
    public static async Task RequireSessionAllowedAsync(IAuthorityScope scope, OrganizationAuthorizationState locked, Guid authorityUserId, CancellationToken cancellationToken)
    {
        if (await CaseOfAsync(scope, locked, cancellationToken).ConfigureAwait(false) is { AccessRevokedOn: not null } revoked && !Recipients(revoked).Contains(authorityUserId))
        {
            throw new AuthorityException(AuthorityErrorCodes.OrganizationOffboarded, 403, false, "the organization was offboarded; access has been revoked");
        }
    }

    /// <summary>
    /// C17-B1/m14: the export authorizations an offboarding organization may still create, checked on the read and again on the locked row.
    /// Revoked or later: none. Frozen: only the Organization-scope FullTenantAuthorized export of the case's Export stage (the case awaits
    /// Export). Otherwise the write fence decides (governance intents pass it).
    /// </summary>
    public static async Task RequireExportAllowedAsync(IAuthorityScope scope, OrganizationAuthorizationState state, string intent, string scopeKind, CancellationToken cancellationToken)
    {
        var offboardingCase = await CaseOfAsync(scope, state, cancellationToken).ConfigureAwait(false);
        if (offboardingCase is { AccessRevokedOn: not null })
        {
            throw new AuthorityException(AuthorityErrorCodes.OrganizationOffboarded, 403, false, "the organization was offboarded; no export can be authorized");
        }

        if (!state.OrganizationWriteFenceEnabled)
        {
            return;
        }

        var exportStage = offboardingCase is not null && OffboardingStages.Next(offboardingCase.OffboardingStateName, offboardingCase.DispositionAuthorizedOn is not null) == OffboardingStages.Export;
        if (!(exportStage && intent == ExportIntents.FullTenantAuthorized && scopeKind == ExportScopeKinds.Organization))
        {
            throw new AuthorityException(AuthorityErrorCodes.OrganizationWriteFrozen, 423, false, "the organization is being offboarded; only its full Organization export can be authorized");
        }
    }

    /// <summary>
    /// C17-B1: a governance export holds only while its requester is still an Organization Owner and its approver still an Organization Owner
    /// or Security Administrator (Authority desired state), checked at execution and on every check. The one exception is the export bound to
    /// the organization's offboarding case after revocation (no role is left then), and only for an owner named on the case.
    /// </summary>
    public static async Task<bool> GovernanceHoldersCurrentAsync(IAuthorityScope scope, OrganizationAuthorizationState state, DataGovernanceGrant grant, Guid? exportAuthorizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(grant);
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(grant.OrganizationId, cancellationToken).ConfigureAwait(false));
        var requester = graph.HasOrganizationRole(grant.OrganizationId, grant.RequestedByUserId, OrganizationRoleNames.OrganizationOwner);
        var approver = grant.ApprovedByUserId is { } approvedBy
                       && (graph.HasOrganizationRole(grant.OrganizationId, approvedBy, OrganizationRoleNames.OrganizationOwner) || graph.HasOrganizationRole(grant.OrganizationId, approvedBy, OrganizationRoleNames.SystemAdministrator));
        if (requester && approver)
        {
            return true;
        }

        return exportAuthorizationId is { } bound && await CaseOfAsync(scope, state, cancellationToken).ConfigureAwait(false) is { AccessRevokedOn: not null } revoked
               && revoked.ExportAuthorizationId == bound && Recipients(revoked).Contains(grant.RequestedByUserId);
    }
}
