using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C17 (OD-AI-16): the Authority's identity-mapping decisions for a migration import. Targets are resolved from Authority facts only
/// (enabled identity bindings of the organization for users; Active team resources of the organization for teams), never from the
/// business projection or from anything in the package. <see cref="ApproveAsync"/> (step-up) records the approval on the non-gating audit
/// stream; owner-type targets need the approver to hold <c>organization_owner</c>. Nothing here is a security command, grants a relation or
/// advances the authorization revision: an approved owner mapping is applied later as an ordinary <c>TransferOwnership</c> command under
/// the importer's own authority, and the Authority evaluates that command on its own.
/// </summary>
public sealed partial class ImportIdentityMappingService(IAuthorityStore store, TimeProvider clock, HumanCommandStepUpGate stepUp)
{
    public const int MaximumTargets = 1000;

    public const string TargetUnavailable = "IMPORT_IDENTITY_TARGET_UNAVAILABLE";

    public const string OwnerApprovalRequired = "IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED";

    public const string ApprovedJournalKind = "ImportIdentityMappingApproved";

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestHex();

    public async Task<ImportIdentityMappingResolution> ResolveAsync(VerifiedActor actor, ResolveImportIdentityMappingRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireShape(request.MigrationImportJobId, request.Targets);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        var available = await AvailableAsync(scope, state.OrganizationId, request.Targets, cancellationToken).ConfigureAwait(false);
        return new ImportIdentityMappingResolution(
            request.Targets.Select(t => new ImportIdentityTargetResolution(t.PrincipalKind, t.TargetPrincipalId, available.Contains((t.PrincipalKind, t.TargetPrincipalId)))).ToList(),
            graph.HasOrganizationRole(state.OrganizationId, bound.AuthorityUserId, OrganizationRoleNames.OrganizationOwner),
            state.AuthorizationRevision,
            correlationId);
    }

    public async Task<ImportIdentityMappingApproval> ApproveAsync(VerifiedActor actor, ApproveImportIdentityMappingRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireShape(request.MigrationImportJobId, request.Targets);
        if (request.MappingDigestHex is null || !DigestHex().IsMatch(request.MappingDigestHex))
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "mapping_digest_hex: 64 lower-case hex characters");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        stepUp.RequireStepUp(request.StepUpEvidence);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        var available = await AvailableAsync(scope, state.OrganizationId, request.Targets, cancellationToken).ConfigureAwait(false);
        if (request.Targets.Any(t => !available.Contains((t.PrincipalKind, t.TargetPrincipalId))))
        {
            throw new AuthorityException(TargetUnavailable, 422, false, "a mapped target is not an active user or team of the organization");
        }

        var ownerMappings = request.Targets.Count(t => t.IsOwnerMapping);
        if (ownerMappings > 0 && !graph.HasOrganizationRole(state.OrganizationId, bound.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            throw new AuthorityException(OwnerApprovalRequired, 403, false, "owner mappings must be approved by an Organization Owner");
        }

        var now = clock.GetUtcNow();
        var mapped = request.Targets.Select(t => (t.PrincipalKind, t.TargetPrincipalId)).Distinct().Count();
        AuditJournal.Append(scope, state, ApprovedJournalKind, new ApprovedBody(request.MigrationImportJobId, bound.AuthorityUserId, request.MappingDigestHex, mapped, ownerMappings,
            state.AuthorizationRevision, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ImportIdentityMappingApproval(state.OrganizationId, request.MigrationImportJobId, request.MappingDigestHex, bound.AuthorityUserId, now, mapped, ownerMappings,
            state.AuthorizationRevision, correlationId);
    }

    private static void RequireShape(Guid jobId, IReadOnlyList<ImportIdentityMappingTarget>? targets)
    {
        if (jobId == Guid.Empty || targets is null || targets.Count > MaximumTargets
            || targets.Any(t => t is null || t.TargetPrincipalId == Guid.Empty || t.PrincipalKind is not (ImportIdentityPrincipalKinds.User or ImportIdentityPrincipalKinds.Team)))
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "migration_import_job_id and at most 1000 targets of kind User or Team are required");
        }
    }

    private static async Task<HashSet<(string, Guid)>> AvailableAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyList<ImportIdentityMappingTarget> targets, CancellationToken cancellationToken)
    {
        var result = new HashSet<(string, Guid)>();
        if (targets.Count == 0)
        {
            return result;
        }

        var enabledUsers = (await scope.GetIdentityBindingsAsync(organizationId, cancellationToken).ConfigureAwait(false)).Where(b => b.IdentityBindingEnabled).Select(b => b.AuthorityUserId).ToHashSet();
        foreach (var target in targets.DistinctBy(t => (t.PrincipalKind, t.TargetPrincipalId)))
        {
            var isAvailable = target.PrincipalKind == ImportIdentityPrincipalKinds.User
                ? enabledUsers.Contains(target.TargetPrincipalId)
                : await scope.FindResourceAsync(organizationId, ResourceTypeNames.Team, target.TargetPrincipalId, cancellationToken).ConfigureAwait(false) is { ResourceLifecycleState: ResourceLifecycleStates.Active };
            if (isAvailable)
            {
                result.Add((target.PrincipalKind, target.TargetPrincipalId));
            }
        }

        return result;
    }

    private sealed record ApprovedBody(Guid MigrationImportJobId, Guid AuthorityUserId, string MappingDigest, int MappedTargetCount, int OwnerMappingCount, long AuthorizationRevision, Guid CorrelationId);
}
