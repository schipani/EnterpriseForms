using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;

namespace EnterpriseForms.Application.Features.Sharing.RecordSecurity;

/// <summary>
/// Phase C15 outstanding (OD-AI-1, OD-AI-5; CLAUDE.md §4C.2, §4C.5): the Authority-held record security policies (a form's and the
/// organization's minimum: passphrase Optional/Required, discovery AuthorizedListing/Concealed) and the dual-control lost-passphrase
/// recovery requests. The Authorization Authority decides who may read or change each policy (form designers; organization owners), who may
/// request (the record owner) and who may decide (an organization owner or security administrator other than the requester), and holds the
/// state; this handler forwards the delegated assertion and keeps the business audit timeline. Approvers never receive record content: the
/// approver list carries the record id, the requester's display name, the reason and the times only.
/// </summary>
public sealed class RecordSecurityPolicyHandlers(IRecordChallengeAuthority authority, IBusinessStore store, TimeProvider clock)
{
    public async Task<FormSecurityPolicyResponse> GetFormPolicyAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var state = await ConcealAsync(() => authority.GetFormRecordSecurityPolicyAsync(context.ToDelegatedUser(), context.OrganizationId, formDefinitionId, cancellationToken), FormNotFound).ConfigureAwait(false);
        return ToResponse(state, formDefinitionId);
    }

    public async Task<FormSecurityPolicyResponse> UpdateFormPolicyAsync(RequestContext context, Guid formDefinitionId, UpdateRecordSecurityPolicyRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var command = new UpdateRecordSecurityPolicyCommand(context.OrganizationId, request.ChallengeRequirement, request.DiscoveryMode, request.ExpectedPolicyRevision, StepUp(request.UseDevelopmentStepUp));
        var state = await ConcealAsync(() => authority.UpdateFormRecordSecurityPolicyAsync(context.ToDelegatedUser(), formDefinitionId, command, "record-security-policy:" + idempotencyKey, cancellationToken), FormNotFound).ConfigureAwait(false);
        await AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Security, AuditActions.RecordSecurityPolicyUpdated, "form record security policy changed at the Authority", null, "Success",
            new { formDefinitionId, challengeRequirement = state.FormChallengeRequirement, discoveryMode = state.FormDiscoveryMode, policyRevision = state.FormPolicyRevision }, cancellationToken).ConfigureAwait(false);
        return ToResponse(state, formDefinitionId);
    }

    public async Task<OrganizationRecordSecurityPolicyResponse> GetOrganizationPolicyAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var state = await authority.GetOrganizationRecordSecurityPolicyAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false);
        return new OrganizationRecordSecurityPolicyResponse(state.OrganizationId, state.ChallengeRequirement, state.DiscoveryMode, state.PolicyRevision, state.CanManagePolicy);
    }

    public async Task<OrganizationRecordSecurityPolicyResponse> UpdateOrganizationPolicyAsync(RequestContext context, UpdateRecordSecurityPolicyRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var command = new UpdateRecordSecurityPolicyCommand(context.OrganizationId, request.ChallengeRequirement, request.DiscoveryMode, request.ExpectedPolicyRevision, StepUp(request.UseDevelopmentStepUp));
        var state = await authority.UpdateOrganizationRecordSecurityPolicyAsync(context.ToDelegatedUser(), command, "organization-record-security-policy:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        await AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Security, AuditActions.OrganizationRecordSecurityPolicyUpdated, "organization record security minimum changed at the Authority", null, "Success",
            new { challengeRequirement = state.ChallengeRequirement, discoveryMode = state.DiscoveryMode, policyRevision = state.PolicyRevision }, cancellationToken).ConfigureAwait(false);
        return new OrganizationRecordSecurityPolicyResponse(state.OrganizationId, state.ChallengeRequirement, state.DiscoveryMode, state.PolicyRevision, state.CanManagePolicy);
    }

    public async Task<RecordChallengeRecoveryRequestSummary> RequestRecoveryAsync(RequestContext context, Guid formRecordId, CreateRecordChallengeRecoveryRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var state = await ConcealAsync(() => authority.RequestRecordChallengeRecoveryAsync(context.ToDelegatedUser(), formRecordId, new CreateRecordChallengeRecoveryCommand(context.OrganizationId, request.RecoveryRequestReason ?? string.Empty), "record-challenge-recovery:" + idempotencyKey, cancellationToken),
            () => new BusinessException("RECORD_NOT_FOUND", 404, "record not found")).ConfigureAwait(false);
        if (state.FormRecordId != formRecordId)
        {
            throw new BusinessException("RECORD_NOT_FOUND", 404, "record not found");
        }

        // The reason text stays with the Authority request (approvers read it there); the timeline keeps identifiers and times only.
        await RecordAsync(context, state, AuditActions.RecordChallengeRecoveryRequested, "passphrase recovery requested", cancellationToken).ConfigureAwait(false);
        return Summary(state);
    }

    public async Task<RecordChallengeRecoveryRequestListResponse> ListRecoveryRequestsAsync(RequestContext context, string? status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var list = await authority.ListRecordChallengeRecoveryRequestsAsync(context.ToDelegatedUser(), context.OrganizationId, status, cancellationToken).ConfigureAwait(false);
        Dictionary<Guid, string> names;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            names = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
        }

        return new RecordChallengeRecoveryRequestListResponse(list.Items.Select(i => new RecordChallengeRecoveryRequestItemResponse(i.RecordChallengeRecoveryRequestId, i.FormRecordId,
            names.GetValueOrDefault(i.RequestedByUserId), i.RecoveryRequestReason, i.RecoveryRequestedOn, i.RecoveryRequestExpiresOn, i.RecoveryStatusName, i.RecoveryCompletionDeadline, i.IsCallerRequester)).ToList());
    }

    /// <param name="decision">approve, reject or withdraw.</param>
    public async Task<RecordChallengeRecoveryRequestSummary> DecideRecoveryAsync(RequestContext context, Guid recoveryRequestId, string decision, DecideRecordChallengeRecoveryRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var command = new DecideRecordChallengeRecoveryCommand(context.OrganizationId, decision == "withdraw" ? null : StepUp(request.UseDevelopmentStepUp));
        var state = await ConcealAsync(() => authority.DecideRecordChallengeRecoveryAsync(context.ToDelegatedUser(), recoveryRequestId, decision, command, "record-challenge-recovery-" + decision + ":" + idempotencyKey, cancellationToken),
            () => new BusinessException("NOT_FOUND", 404, "recovery request not found")).ConfigureAwait(false);
        var (action, description) = decision switch
        {
            "approve" => (AuditActions.RecordChallengeRecoveryApproved, "passphrase recovery approved"),
            "reject" => (AuditActions.RecordChallengeRecoveryRejected, "passphrase recovery rejected"),
            _ => (AuditActions.RecordChallengeRecoveryWithdrawn, "passphrase recovery withdrawn"),
        };
        await RecordAsync(context, state, action, description, cancellationToken).ConfigureAwait(false);
        return Summary(state);
    }

    private static string? StepUp(bool? useDevelopmentStepUp) => useDevelopmentStepUp == true ? HumanCommandPayload.SyntheticStepUpMarker : null;

    private static RecordChallengeRecoveryRequestSummary Summary(RecordChallengeRecoveryRequestState state) =>
        new(state.RecordChallengeRecoveryRequestId, state.RecoveryStatusName, state.RecoveryRequestExpiresOn, state.RecoveryCompletionDeadline, state.IsCallerRequester);

    private static FormSecurityPolicyResponse ToResponse(FormRecordSecurityPolicyState state, Guid formDefinitionId)
    {
        if (state.FormDefinitionId != formDefinitionId)
        {
            throw new BusinessException("NOT_FOUND", 404, "form definition not found");
        }

        return new FormSecurityPolicyResponse(state.OrganizationId, state.FormDefinitionId, state.FormChallengeRequirement, state.FormDiscoveryMode, state.OrganizationChallengeRequirement,
            state.OrganizationDiscoveryMode, state.EffectiveChallengeRequirement, state.EffectiveDiscoveryMode, state.FormPolicyRevision, state.CanManagePolicy);
    }

    private Task RecordAsync(RequestContext context, RecordChallengeRecoveryRequestState state, string action, string description, CancellationToken cancellationToken) =>
        AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Security, action, description, state.FormRecordId, "Success",
            new { recoveryRequestId = state.RecordChallengeRecoveryRequestId, recoveryStatus = state.RecoveryStatusName }, cancellationToken);

    /// <summary>The Authority's not-found is the concealing 404 of the addressed resource; everything else passes through.</summary>
    private static async Task<T> ConcealAsync<T>(Func<Task<T>> call, Func<BusinessException> notFound)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
        {
            throw notFound();
        }
    }

    private static BusinessException FormNotFound() => new("NOT_FOUND", 404, "form definition not found");
}
