using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;

namespace AuthorizationAuthority.Application.Features.RecordChallenges;

/// <summary>
/// Phase C15 outstanding (OD-AI-1, CLAUDE.md §4C.2 "a form/field security-policy revision independent of presentation version", §4C.5): the
/// Authority-held record security policies — the organization minimum and each form's — that decide whether a record's passphrase is
/// Required and whether its discovery is Concealed. The effective policy is the strictest of both, so a form can tighten but never weaken
/// the organization minimum. A form policy is managed with <c>design</c> on the form, the organization policy by organization owners
/// (<c>manage_configuration</c>); both need step-up. Weakening is allowed to the same authority (journalled). Nothing here is a security
/// command and nothing advances the authorization revision; a change takes effect at the next access decision.
/// </summary>
public sealed class RecordSecurityPolicyService(IAuthorityStore store, PermissionCheckService permissions, HumanCommandStepUpGate stepUp, TimeProvider clock)
{
    public async Task<FormRecordSecurityPolicyState> GetFormPolicyAsync(VerifiedActor actor, Guid organizationId, Guid formDefinitionId, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (design, visible) = await DecideFormAsync(actor, organizationId, formDefinitionId, correlationId, cancellationToken).ConfigureAwait(false);
        if (!visible)
        {
            throw NotFound();
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        _ = await ActorResolver.BindAsync(scope, organizationId, actor, cancellationToken).ConfigureAwait(false);
        await RequireLiveFormAsync(scope, organizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
        return ToFormState(organizationId, formDefinitionId, await RecordSecurityPolicySet.LoadAsync(scope, organizationId, cancellationToken).ConfigureAwait(false), design);
    }

    public async Task<FormRecordSecurityPolicyState> UpdateFormPolicyAsync(VerifiedActor actor, Guid formDefinitionId, UpdateRecordSecurityPolicyRequest request, string idempotencyKey, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        Validate(request, idempotencyKey);
        var (design, visible) = await DecideFormAsync(actor, request.OrganizationId, formDefinitionId, correlationId, cancellationToken).ConfigureAwait(false);
        if (!visible)
        {
            throw NotFound();
        }

        if (!design)
        {
            throw AuthorityException.Forbidden("only a designer of the form may change its record security policy");
        }

        stepUp.RequireStepUp(request.StepUpEvidence);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationOffboarding.OrganizationWriteFence.Require(state); // C17: no change in a frozen organization
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        await RequireLiveFormAsync(scope, state.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
        var policies = await RecordSecurityPolicySet.LoadAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false);
        await ApplyAsync(scope, state, bound, policies.FormPolicy(formDefinitionId), RecordSecurityPolicyScopes.Form, formDefinitionId, request, idempotencyKey, correlationId, cancellationToken).ConfigureAwait(false);
        return ToFormState(state.OrganizationId, formDefinitionId, await RecordSecurityPolicySet.LoadAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false), true);
    }

    public async Task<OrganizationRecordSecurityPolicyState> GetOrganizationPolicyAsync(VerifiedActor actor, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        // Any member reads the minimum (ActorResolver requires the enabled binding in this organization); only owners may change it.
        var manage = await CanManageOrganizationAsync(actor, organizationId, correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        _ = await ActorResolver.BindAsync(scope, organizationId, actor, cancellationToken).ConfigureAwait(false);
        return ToOrganizationState(organizationId, (await RecordSecurityPolicySet.LoadAsync(scope, organizationId, cancellationToken).ConfigureAwait(false)).Organization, manage);
    }

    public async Task<OrganizationRecordSecurityPolicyState> UpdateOrganizationPolicyAsync(VerifiedActor actor, UpdateRecordSecurityPolicyRequest request, string idempotencyKey, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        Validate(request, idempotencyKey);
        if (!await CanManageOrganizationAsync(actor, request.OrganizationId, correlationId, cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.Forbidden("only an organization owner may change the organization's record security policy");
        }

        stepUp.RequireStepUp(request.StepUpEvidence);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationOffboarding.OrganizationWriteFence.Require(state); // C17: no change in a frozen organization
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var policies = await RecordSecurityPolicySet.LoadAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false);
        var policy = await ApplyAsync(scope, state, bound, policies.Organization, RecordSecurityPolicyScopes.Organization, null, request, idempotencyKey, correlationId, cancellationToken).ConfigureAwait(false);
        return ToOrganizationState(state.OrganizationId, policy, true);
    }

    private async Task<RecordSecurityPolicy> ApplyAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, RecordSecurityPolicy? policy, string scopeName, Guid? formDefinitionId,
        UpdateRecordSecurityPolicyRequest request, string idempotencyKey, Guid correlationId, CancellationToken cancellationToken)
    {
        var digest = RequestDigest(state.OrganizationId, scopeName, formDefinitionId, request);
        if (policy is not null && string.Equals(policy.LastPolicyIdempotencyKey, idempotencyKey, StringComparison.Ordinal))
        {
            // Deterministic replay of the last change: its result is the current policy; another request under the same key is refused.
            if (policy.LastPolicyRequestDigest is { } last && CryptographicOperations.FixedTimeEquals(last, digest))
            {
                return policy;
            }

            throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "the Idempotency-Key was used for another policy change");
        }

        if (request.ExpectedPolicyRevision is { } expected && expected != (policy?.PolicyRevision ?? 0))
        {
            throw new AuthorityException(RecordChallengeErrorCodes.PolicyVersionConflict, 409, false, "the record security policy changed; reload it");
        }

        var now = clock.GetUtcNow();
        if (policy is null)
        {
            policy = new RecordSecurityPolicy
            {
                RecordSecurityPolicyId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                PolicyScopeName = scopeName,
                FormDefinitionId = formDefinitionId,
                PolicyCreatedOn = now,
                PolicyCreatedByUserId = bound.AuthorityUserId,
            };
            scope.RecordChallenges.AddSecurityPolicy(policy);
        }

        policy.ChallengeRequirementName = request.ChallengeRequirement;
        policy.DiscoveryModeName = request.DiscoveryMode;
        policy.PolicyRevision++;
        policy.PolicyModifiedOn = now;
        policy.PolicyModifiedByUserId = bound.AuthorityUserId;
        policy.LastPolicyIdempotencyKey = idempotencyKey;
        policy.LastPolicyRequestDigest = digest;
        AuditJournal.Append(scope, state, RecordChallengeJournalKinds.SecurityPolicyChanged, new PolicyChangedBody(scopeName, formDefinitionId, policy.ChallengeRequirementName, policy.DiscoveryModeName,
            policy.PolicyRevision, bound.AuthorityUserId, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return policy;
    }

    /// <summary>(design, visible): design on the form; visible = design, create_record on the form, or organization management.</summary>
    private async Task<(bool Design, bool Visible)> DecideFormAsync(VerifiedActor actor, Guid organizationId, Guid formDefinitionId, Guid correlationId, CancellationToken cancellationToken)
    {
        var form = new ResourceRef(ResourceKind.FormDefinition, formDefinitionId);
        var decisions = await permissions.CheckBatchAsync(actor,
        [
            new PermissionCheckRequest(organizationId, form, RequestedAction.DesignForm),
            new PermissionCheckRequest(organizationId, form, RequestedAction.CreateRecord),
            new PermissionCheckRequest(organizationId, new ResourceRef(ResourceKind.Organization, organizationId), RequestedAction.ManageOrganization),
        ], correlationId, cancellationToken).ConfigureAwait(false);
        return (decisions[0].Allowed, decisions.Any(d => d.Allowed));
    }

    private async Task<bool> CanManageOrganizationAsync(VerifiedActor actor, Guid organizationId, Guid correlationId, CancellationToken cancellationToken) =>
        (await permissions.CheckAsync(actor, new PermissionCheckRequest(organizationId, new ResourceRef(ResourceKind.Organization, organizationId), RequestedAction.ManageOrganization),
            correlationId, cancellationToken).ConfigureAwait(false)).Allowed;

    private static async Task RequireLiveFormAsync(IAuthorityScope scope, Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        // C16-AIR-17 (OD-AI-7): an archived form's existing records stay in use, so its record-security policy stays readable and changeable.
        if (!ResourceLifecycleStates.IsLive(await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormDefinition, formDefinitionId, cancellationToken).ConfigureAwait(false)))
        {
            throw NotFound();
        }
    }

    private static void Validate(UpdateRecordSecurityPolicyRequest request, string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200)
        {
            throw AuthorityException.Invalid("Idempotency-Key must be 1..200 characters");
        }

        if (!RecordChallengeRequirements.IsValid(request.ChallengeRequirement) || !RecordDiscoveryModes.IsValid(request.DiscoveryMode))
        {
            throw AuthorityException.Invalid("challenge_requirement must be Optional or Required; discovery_mode must be AuthorizedListing or Concealed");
        }
    }

    private static FormRecordSecurityPolicyState ToFormState(Guid organizationId, Guid formDefinitionId, RecordSecurityPolicySet policies, bool manage)
    {
        var form = policies.FormPolicy(formDefinitionId);
        var effective = policies.EffectiveFor(formDefinitionId);
        return new FormRecordSecurityPolicyState(organizationId, formDefinitionId,
            form?.ChallengeRequirementName ?? RecordChallengeRequirements.Optional, form?.DiscoveryModeName ?? RecordDiscoveryModes.AuthorizedListing,
            policies.OrganizationRequirement, policies.OrganizationDiscovery, effective.Requirement, effective.Discovery, form?.PolicyRevision ?? 0, manage);
    }

    private static OrganizationRecordSecurityPolicyState ToOrganizationState(Guid organizationId, RecordSecurityPolicy? policy, bool manage) =>
        new(organizationId, policy?.ChallengeRequirementName ?? RecordChallengeRequirements.Optional, policy?.DiscoveryModeName ?? RecordDiscoveryModes.AuthorizedListing, policy?.PolicyRevision ?? 0, manage);

    private static byte[] RequestDigest(Guid organizationId, string scopeName, Guid? formDefinitionId, UpdateRecordSecurityPolicyRequest request) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"RecordSecurityPolicy/v1|{organizationId:D}|{scopeName}|{formDefinitionId?.ToString("D") ?? "-"}|{request.ChallengeRequirement}|{request.DiscoveryMode}|{request.ExpectedPolicyRevision?.ToString(CultureInfo.InvariantCulture) ?? "-"}")));

    private static AuthorityException NotFound() => new(AuthorityErrorCodes.NotFound, 404, false);

    private sealed record PolicyChangedBody(string PolicyScopeName, Guid? FormDefinitionId, string ChallengeRequirementName, string DiscoveryModeName, long PolicyRevision, Guid AuthorityUserId, Guid CorrelationId);
}
