using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Application.Features.Organizations.Retention;

/// <summary>Business problem codes of the retention feature (stable identifiers; localized by the web client).</summary>
public static class RetentionProblemCodes
{
    public const string CategoryUnknown = "RETENTION_CATEGORY_UNKNOWN";
    public const string PeriodInvalid = "RETENTION_PERIOD_INVALID";
    public const string ReasonInvalid = "RETENTION_REASON_INVALID";
    public const string HoldScopeInvalid = "LEGAL_HOLD_SCOPE_INVALID";
    public const string RevisionConflict = "RETENTION_REVISION_CONFLICT";
    public const string PolicyRequired = "RETENTION_POLICY_REQUIRED";
    public const string SelfApprovalRefused = "RETENTION_PURGE_SELF_APPROVAL_REFUSED";
    public const string ProposalConflict = "RETENTION_PURGE_PROPOSAL_CONFLICT";
    public const string RecordPurged = "RECORD_PURGED";
    public const string ScopeMismatch = "RETENTION_SCOPE_MISMATCH";
}

/// <summary>
/// Phase C16 (OD-AI-9, PG-067): the retention page's use cases. Reads and hold/proposal/decision commands need an Organization Owner or a
/// Security Administrator (decided by the Authority on every call); retention periods are changed by the Organization Owner only. A purge is
/// a two-person workflow: one administrator proposes (the eligibility cut-offs are frozen from the enabled policies at that moment and bound to
/// the Authority authorization by digest), a different administrator approves with step-up; only then is a run queued for the worker. The
/// Authority enforces the two-person rule again; the business check only answers early. No policy means nothing is eligible.
/// </summary>
public sealed class RetentionHandlers(IRetentionStore store, IAuthorizationAuthorityClient authority, IRetentionAuthority retentionAuthority, RetentionDispositionService engine, TimeProvider clock, RetentionOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int EligibilityCap = 10000;

    public async Task<RetentionOverviewResponse> GetOverviewAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var decision = await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var tenant = context.OrganizationId;
        var policies = await store.GetPoliciesAsync(tenant, cancellationToken).ConfigureAwait(false);
        var holds = await store.GetHoldsAsync(tenant, activeOnly: false, cancellationToken).ConfigureAwait(false);
        var authorityHolds = await retentionAuthority.GetRetentionLegalHoldsAsync(context.ToDelegatedUser(), tenant, cancellationToken).ConfigureAwait(false);
        var proposals = await store.GetProposalsAsync(tenant, 50, cancellationToken).ConfigureAwait(false);
        var runs = await store.GetRunsAsync(tenant, 50, cancellationToken).ConfigureAwait(false);
        var approvals = await store.GetApprovalsAsync(tenant, proposals.Select(p => p.RetentionPurgeProposalId).ToList(), cancellationToken).ConfigureAwait(false);
        var userIds = holds.Select(h => h.PlacedByUserId).Concat(proposals.Select(p => p.ProposedByUserId)).Concat(approvals.Select(a => a.ApproverUserId)).Distinct().ToList();
        var users = await store.GetUserDisplayNamesAsync(tenant, userIds, cancellationToken).ConfigureAwait(false);
        var formIds = authorityHolds.Select(h => h.FormDefinitionId).Concat(proposals.Select(p => p.FormDefinitionId)).OfType<Guid>().Distinct().ToList();
        var forms = await store.GetFormNamesAsync(tenant, formIds, cancellationToken).ConfigureAwait(false);

        var policyRows = RetentionCategories.Configurable.Select(category => policies.FirstOrDefault(p => p.RetentionCategoryName == category) is { } p
            ? new RetentionPolicyResponse(category, p.RetentionPeriodDays, p.IsPolicyEnabled, p.PolicyRevision, p.ModifiedOn)
            : new RetentionPolicyResponse(category, null, false, 0, null)).ToList();
        // C16-AIR-R07: the holds that block purges are the Authority's; the business row (reason, placer) is only a display copy and may be missing.
        var copies = holds.ToDictionary(h => h.LegalHoldId);
        var holdRows = authorityHolds.OrderByDescending(h => h.HoldStatusName == LegalHoldStates.Active).ThenByDescending(h => h.HoldPlacedOn)
            .Select(h => copies.TryGetValue(h.RetentionLegalHoldId, out var copy)
                ? new LegalHoldResponse(h.RetentionLegalHoldId, h.HoldScopeName, h.FormDefinitionId, h.FormDefinitionId is { } f ? forms.GetValueOrDefault(f) : null, h.FormRecordId, copy.HoldReasonText,
                    h.HoldStatusName, copy.PlacedByUserId, users.GetValueOrDefault(copy.PlacedByUserId), h.HoldPlacedOn, h.HoldReleasedOn, copy.HoldRevision)
                : new LegalHoldResponse(h.RetentionLegalHoldId, h.HoldScopeName, h.FormDefinitionId, h.FormDefinitionId is { } g ? forms.GetValueOrDefault(g) : null, h.FormRecordId, string.Empty,
                    h.HoldStatusName, Guid.Empty, null, h.HoldPlacedOn, h.HoldReleasedOn, 0, BusinessDetailsMissing: true)).ToList();
        var now = clock.GetUtcNow();
        var proposalRows = proposals.Select(p => ToProposal(p, approvals.FirstOrDefault(a => a.RetentionPurgeProposalId == p.RetentionPurgeProposalId),
            runs.FirstOrDefault(r => r.RetentionPurgeProposalId == p.RetentionPurgeProposalId), users, forms, context, now)).ToList();
        var runRows = new List<RetentionPurgeRunResponse>(runs.Count);
        foreach (var run in runs)
        {
            runRows.Add(await ToRunAsync(run, cancellationToken).ConfigureAwait(false));
        }

        return new RetentionOverviewResponse(decision.CanManageConfiguration, true, policyRows, holdRows, proposalRows, runRows);
    }

    public async Task<RetentionPolicyResponse> UpdatePolicyAsync(RequestContext context, string categoryName, UpdateRetentionPolicyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!RetentionCategories.Configurable.Contains(categoryName))
        {
            throw new BusinessException(RetentionProblemCodes.CategoryUnknown, 404, "unknown or non-configurable retention category");
        }

        if (request.RetentionPeriodDays is { } days ? days is < RetentionRules.MinimumPeriodDays or > RetentionRules.MaximumPeriodDays : request.IsPolicyEnabled)
        {
            throw new BusinessException(RetentionProblemCodes.PeriodInvalid, 422, $"an enabled policy needs a period of {RetentionRules.MinimumPeriodDays}..{RetentionRules.MaximumPeriodDays} days");
        }

        await AdministrationAccess.RequireOwnerAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var existing = (await store.GetPoliciesAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(p => p.RetentionCategoryName == categoryName);
        if (request.ExpectedPolicyRevision is { } expected && expected != (existing?.PolicyRevision ?? 0))
        {
            throw new BusinessException(RetentionProblemCodes.RevisionConflict, 409, "the policy changed since it was read");
        }

        var change = new RetentionChangeSet();
        var period = request.RetentionPeriodDays ?? existing?.RetentionPeriodDays ?? RetentionRules.MaximumPeriodDays;
        if (existing is null)
        {
            existing = new RetentionPolicy
            {
                RetentionPolicyId = Guid.CreateVersion7(), TenantId = context.OrganizationId, RetentionCategoryName = categoryName, RetentionPeriodDays = period, IsPolicyEnabled = request.IsPolicyEnabled,
                PolicyRevision = 1, CreatedOn = now, CreatedByUserId = context.LocalUserId, ModifiedOn = now, ModifiedByUserId = context.LocalUserId,
            };
            change.Added.Add(existing);
        }
        else
        {
            existing.RetentionPeriodDays = period;
            existing.IsPolicyEnabled = request.IsPolicyEnabled;
            existing.PolicyRevision++;
            existing.ModifiedOn = now;
            existing.ModifiedByUserId = context.LocalUserId;
            change.Updated.Add(existing);
        }

        change.Added.Add(Audit(context, AuditActions.RetentionPolicyUpdated, "Retention policy changed", "RetentionPolicy", existing.RetentionPolicyId,
            new { retentionCategoryName = categoryName, retentionPeriodDays = existing.RetentionPeriodDays, isPolicyEnabled = existing.IsPolicyEnabled, policyRevision = existing.PolicyRevision }));
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return new RetentionPolicyResponse(categoryName, existing.RetentionPeriodDays, existing.IsPolicyEnabled, existing.PolicyRevision, existing.ModifiedOn);
    }

    public async Task<LegalHoldResponse> PlaceHoldAsync(RequestContext context, PlaceLegalHoldRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!RetentionRules.IsValidReason(request.HoldReasonText))
        {
            throw new BusinessException(RetentionProblemCodes.ReasonInvalid, 422, "the hold reason must be 10..500 characters");
        }

        var valid = request.HoldScopeName switch
        {
            LegalHoldScopes.Organization => request.FormDefinitionId is null && request.FormRecordId is null,
            LegalHoldScopes.Form => request.FormDefinitionId is not null && request.FormRecordId is null,
            LegalHoldScopes.Record => request.FormRecordId is not null,
            _ => false,
        };
        if (!valid)
        {
            throw new BusinessException(RetentionProblemCodes.HoldScopeInvalid, 422, "scope must be Organization, Form (with a form) or Record (with a record)");
        }

        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        if (request.FormDefinitionId is { } form && (await store.GetFormNamesAsync(context.OrganizationId, [form], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            throw new BusinessException(RetentionProblemCodes.HoldScopeInvalid, 422, "the form does not exist in this organization");
        }

        if (request.FormRecordId is { } record && !await store.RecordExistsAsync(context.OrganizationId, record, cancellationToken).ConfigureAwait(false))
        {
            throw new BusinessException(RetentionProblemCodes.HoldScopeInvalid, 422, "the record does not exist in this organization");
        }

        // C16-AIR-01: the hold is Authority-held (step-up; journaled there); this row is its display projection under the same id.
        var holdId = Guid.CreateVersion7();
        await retentionAuthority.PlaceRetentionLegalHoldAsync(context.ToDelegatedUser(), context.OrganizationId, holdId, request.HoldScopeName,
            request.HoldScopeName == LegalHoldScopes.Form ? request.FormDefinitionId : null, request.HoldScopeName == LegalHoldScopes.Record ? request.FormRecordId : null,
            request.UseDevelopmentStepUp == true ? HumanCommandPayload.SyntheticStepUpMarker : null, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var hold = new LegalHold
        {
            LegalHoldId = holdId, TenantId = context.OrganizationId, HoldScopeName = request.HoldScopeName, FormDefinitionId = request.FormDefinitionId, FormRecordId = request.FormRecordId,
            HoldReasonText = request.HoldReasonText.Trim(), HoldStatusName = LegalHoldStates.Active, PlacedByUserId = context.LocalUserId, PlacedOn = now, HoldRevision = 1,
        };
        var change = new RetentionChangeSet();
        change.Added.Add(hold);
        change.Added.Add(Audit(context, AuditActions.LegalHoldPlaced, "Legal hold placed", "LegalHold", hold.LegalHoldId, new { holdScopeName = hold.HoldScopeName, legalHoldId = hold.LegalHoldId },
            formDefinitionId: hold.FormDefinitionId, formRecordId: hold.FormRecordId));
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return new LegalHoldResponse(hold.LegalHoldId, hold.HoldScopeName, hold.FormDefinitionId, null, hold.FormRecordId, hold.HoldReasonText, hold.HoldStatusName, hold.PlacedByUserId, context.DisplayName, hold.PlacedOn, null, hold.HoldRevision);
    }

    public async Task<LegalHoldResponse> ReleaseHoldAsync(RequestContext context, Guid legalHoldId, ReleaseLegalHoldRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!RetentionRules.IsValidReason(request.ReleaseReasonText))
        {
            throw new BusinessException(RetentionProblemCodes.ReasonInvalid, 422, "the release reason must be 10..500 characters");
        }

        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        // C16-AIR-R07: the Authority's hold decides (the business row is a display copy and may be missing; such a hold can still be released).
        var authorityHold = (await retentionAuthority.GetRetentionLegalHoldsAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false))
                            .FirstOrDefault(h => h.RetentionLegalHoldId == legalHoldId) ?? throw new BusinessException("NOT_FOUND", 404, "legal hold not found");
        var hold = (await store.GetHoldsAsync(context.OrganizationId, activeOnly: false, cancellationToken).ConfigureAwait(false)).FirstOrDefault(h => h.LegalHoldId == legalHoldId);
        if (authorityHold.HoldStatusName != LegalHoldStates.Active || (hold is not null && hold.HoldRevision != request.ExpectedHoldRevision))
        {
            throw new BusinessException(RetentionProblemCodes.RevisionConflict, 409, "the hold changed since it was read");
        }

        var released = await retentionAuthority.ReleaseRetentionLegalHoldAsync(context.ToDelegatedUser(), context.OrganizationId, legalHoldId,
            request.UseDevelopmentStepUp == true ? HumanCommandPayload.SyntheticStepUpMarker : null, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (hold is null)
        {
            var audit = new RetentionChangeSet();
            audit.Added.Add(Audit(context, AuditActions.LegalHoldReleased, "Legal hold released", "LegalHold", legalHoldId, new { holdScopeName = authorityHold.HoldScopeName, legalHoldId },
                formDefinitionId: authorityHold.FormDefinitionId, formRecordId: authorityHold.FormRecordId));
            await store.SaveAsync(audit, cancellationToken).ConfigureAwait(false);
            return new LegalHoldResponse(legalHoldId, released.HoldScopeName, released.FormDefinitionId, null, released.FormRecordId, string.Empty, released.HoldStatusName, Guid.Empty, null,
                released.HoldPlacedOn, released.HoldReleasedOn, 0, BusinessDetailsMissing: true);
        }

        hold.HoldStatusName = LegalHoldStates.Released;
        hold.ReleasedByUserId = context.LocalUserId;
        hold.ReleasedOn = now;
        hold.ReleaseReasonText = request.ReleaseReasonText.Trim();
        hold.HoldRevision++;
        var change = new RetentionChangeSet();
        change.Updated.Add(hold);
        change.Added.Add(Audit(context, AuditActions.LegalHoldReleased, "Legal hold released", "LegalHold", hold.LegalHoldId, new { holdScopeName = hold.HoldScopeName, legalHoldId = hold.LegalHoldId },
            formDefinitionId: hold.FormDefinitionId, formRecordId: hold.FormRecordId));
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return new LegalHoldResponse(hold.LegalHoldId, hold.HoldScopeName, hold.FormDefinitionId, null, hold.FormRecordId, hold.HoldReasonText, hold.HoldStatusName, hold.PlacedByUserId, null, hold.PlacedOn, hold.ReleasedOn, hold.HoldRevision);
    }

    /// <summary>Eligible and held counts per requested category at this moment (capped); categories without an enabled policy have none.</summary>
    public async Task<RetentionEligibilityResponse> PreviewAsync(RequestContext context, RetentionEligibilityRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var (_, form, categories) = ValidateScope(request.ProposalScopeName, request.FormDefinitionId, request.CategoryNames);
        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var cutoffs = RetentionRules.Cutoffs(await store.GetPoliciesAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false), categories, clock.GetUtcNow());
        var holds = await ActiveAuthorityHoldsAsync(context, cancellationToken).ConfigureAwait(false);
        var rows = new List<RetentionEligibilityCategoryResponse>();
        foreach (var category in categories)
        {
            if (!cutoffs.TryGetValue(category, out var cutoff))
            {
                rows.Add(new RetentionEligibilityCategoryResponse(category, false, 0, 0, false, null));
                continue;
            }

            var (eligible, held, capped) = await CountAsync(context.OrganizationId, form, category, cutoff, holds, cancellationToken).ConfigureAwait(false);
            rows.Add(new RetentionEligibilityCategoryResponse(category, true, eligible, held, capped, cutoff));
        }

        return new RetentionEligibilityResponse(rows, await store.CountAuditEventsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false));
    }

    public async Task<RetentionPurgeProposalResponse> ProposeAsync(RequestContext context, ProposeRetentionPurgeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var (scope, form, categories) = ValidateScope(request.ProposalScopeName, request.FormDefinitionId, request.CategoryNames);
        if (!RetentionRules.IsValidReason(request.ProposalReasonText))
        {
            throw new BusinessException(RetentionProblemCodes.ReasonInvalid, 422, "the purge reason must be 10..500 characters");
        }

        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var cutoffs = RetentionRules.Cutoffs(await store.GetPoliciesAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false), categories, now);
        if (cutoffs.Count == 0)
        {
            // No policy (or only disabled ones) for every requested category: nothing is eligible, nothing can be proposed.
            throw new BusinessException(RetentionProblemCodes.PolicyRequired, 422, "no enabled retention policy covers the requested categories");
        }

        var holds = await ActiveAuthorityHoldsAsync(context, cancellationToken).ConfigureAwait(false);
        var estimate = 0;
        foreach (var (category, cutoff) in cutoffs)
        {
            estimate += (await CountAsync(context.OrganizationId, form, category, cutoff, holds, cancellationToken).ConfigureAwait(false)).Eligible;
        }

        var proposalId = Guid.CreateVersion7();
        var cutoffsJson = RetentionRules.SerializeCutoffs(cutoffs);
        var digest = RetentionRules.ScopeDigestHex(context.OrganizationId, proposalId, RetentionDispositionBases.RetentionPolicy, scope, form, cutoffsJson);

        // The Authority authorization first: a business row without it would never be executable.
        await retentionAuthority.ProposeRetentionPurgeAsync(context.ToDelegatedUser(), context.OrganizationId, proposalId, RetentionDispositionBases.RetentionPolicy, digest,
            new AuthorityRetentionScope(scope, form, cutoffs.Keys.Order(StringComparer.Ordinal).ToList(), cutoffs.Select(c => new AuthorityRetentionCutoff(c.Key, c.Value)).ToList()), cancellationToken).ConfigureAwait(false);
        var proposal = new RetentionPurgeProposal
        {
            RetentionPurgeProposalId = proposalId, TenantId = context.OrganizationId, DispositionBasisName = RetentionDispositionBases.RetentionPolicy, ProposalScopeName = scope, FormDefinitionId = form,
            ProposalCutoffsJson = cutoffsJson, ProposalScopeDigestHex = digest, ProposalStatusName = RetentionPurgeProposalStates.Proposed, ProposalReasonText = request.ProposalReasonText.Trim(),
            EstimatedItemCount = estimate, ProposedByUserId = context.LocalUserId, ProposedOn = now, ProposalExpiresOn = now.AddDays(options.ProposalLifetimeDays), ProposalRevision = 1, ProposalModifiedOn = now,
        };
        var change = new RetentionChangeSet();
        change.Added.Add(proposal);
        change.Added.Add(Audit(context, AuditActions.RetentionPurgeProposed, "Purge proposed", "RetentionPurgeProposal", proposalId,
            new { retentionPurgeProposalId = proposalId, proposalScopeName = scope, categoryCount = cutoffs.Count, estimatedItemCount = estimate }, formDefinitionId: form));
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return ToProposal(proposal, null, null, new Dictionary<Guid, string> { [context.LocalUserId] = context.DisplayName }, new Dictionary<Guid, string>(), context, now);
    }

    public async Task<RetentionPurgeProposalResponse> DecideAsync(RequestContext context, Guid proposalId, DecideRetentionPurgeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (request.DecisionReasonText is { } text && text.Trim().Length > RetentionRules.MaximumReasonLength)
        {
            throw new BusinessException(RetentionProblemCodes.ReasonInvalid, 422, "the decision reason must be at most 500 characters");
        }

        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var proposal = await FindProposalAsync(context, proposalId, cancellationToken).ConfigureAwait(false);
        if (proposal.ProposedByUserId == context.LocalUserId)
        {
            throw new BusinessException(RetentionProblemCodes.SelfApprovalRefused, 403, "a different administrator must decide this purge");
        }

        var now = clock.GetUtcNow();
        if (proposal.ProposalStatusName != RetentionPurgeProposalStates.Proposed || proposal.ProposalExpiresOn <= now)
        {
            throw new BusinessException(RetentionProblemCodes.ProposalConflict, 409, "the proposal is not awaiting a decision");
        }

        // C16-AIR-R04: an approval is of the proposal as recorded here, which the approver was shown; the Authority must hold exactly that scope.
        var shown = ProposalScope(proposal);
        if (request.Approve)
        {
            var held = await retentionAuthority.GetRetentionPurgeApprovedScopeAsync(context.ToDelegatedUser(), context.OrganizationId, proposalId, cancellationToken).ConfigureAwait(false);
            if (!ScopeMatches(held, shown))
            {
                throw new BusinessException(RetentionProblemCodes.ScopeMismatch, 409, "the scope the Authority holds is not the proposal's scope; nothing was approved");
            }
        }

        try
        {
            await retentionAuthority.DecideRetentionPurgeAsync(context.ToDelegatedUser(), context.OrganizationId, proposalId, request.Approve,
                request.Approve && request.UseDevelopmentStepUp == true ? HumanCommandPayload.SyntheticStepUpMarker : null, request.Approve ? shown : null, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityRetentionErrorCodes.ScopeMismatch)
        {
            throw new BusinessException(RetentionProblemCodes.ScopeMismatch, 409, "the scope the Authority holds is not the proposal's scope; nothing was approved");
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityRetentionErrorCodes.SelfApprovalRefused)
        {
            throw new BusinessException(RetentionProblemCodes.SelfApprovalRefused, 403, "a different administrator must decide this purge");
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == AuthorityRetentionErrorCodes.AuthorizationConflict)
        {
            throw new BusinessException(RetentionProblemCodes.ProposalConflict, 409, "the proposal is not awaiting a decision");
        }

        var approval = new RetentionPurgeApproval
        {
            RetentionPurgeApprovalId = Guid.CreateVersion7(), TenantId = context.OrganizationId, RetentionPurgeProposalId = proposalId, ApproverUserId = context.LocalUserId,
            ApprovalDecisionName = request.Approve ? RetentionPurgeProposalStates.Approved : RetentionPurgeProposalStates.Rejected, ApprovalReasonText = request.DecisionReasonText?.Trim(), ApprovalRecordedOn = now,
        };
        proposal.ProposalStatusName = approval.ApprovalDecisionName;
        proposal.ProposalRevision++;
        proposal.ProposalModifiedOn = now;
        var change = new RetentionChangeSet();
        change.Added.Add(approval);
        change.Updated.Add(proposal);
        RetentionPurgeRun? run = null;
        if (request.Approve)
        {
            run = new RetentionPurgeRun
            {
                RetentionPurgeRunId = Guid.CreateVersion7(), TenantId = context.OrganizationId, DispositionOperationId = proposalId, RetentionPurgeProposalId = proposalId,
                DispositionBasisName = RetentionDispositionBases.RetentionPolicy, RunScopeName = proposal.ProposalScopeName, FormDefinitionId = proposal.FormDefinitionId,
                RunCategoryNamesJson = JsonSerializer.Serialize(RetentionRules.ParseCutoffs(proposal.ProposalCutoffsJson).Keys.Order(StringComparer.Ordinal).ToList(), Json),
                RunStatusName = RetentionPurgeRunStates.Queued, RunQueuedOn = now, RequestedByUserId = context.LocalUserId,
            };
            change.Added.Add(run);
        }

        change.Added.Add(Audit(context, request.Approve ? AuditActions.RetentionPurgeApproved : AuditActions.RetentionPurgeRejected, request.Approve ? "Purge approved" : "Purge rejected",
            "RetentionPurgeProposal", proposalId, new { retentionPurgeProposalId = proposalId, retentionPurgeRunId = run?.RetentionPurgeRunId }, formDefinitionId: proposal.FormDefinitionId));
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return ToProposal(proposal, approval, run, new Dictionary<Guid, string> { [context.LocalUserId] = context.DisplayName }, new Dictionary<Guid, string>(), context, now);
    }

    /// <summary>C16-AIR-R04: the scope the Authority holds for the proposal, for the approval screen (and whether it matches the proposal).</summary>
    public async Task<RetentionAuthorityScopeResponse> GetAuthorityScopeAsync(RequestContext context, Guid proposalId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var proposal = await FindProposalAsync(context, proposalId, cancellationToken).ConfigureAwait(false);
        var held = await retentionAuthority.GetRetentionPurgeApprovedScopeAsync(context.ToDelegatedUser(), context.OrganizationId, proposalId, cancellationToken).ConfigureAwait(false);
        var forms = held.FormDefinitionId is { } form ? await store.GetFormNamesAsync(context.OrganizationId, [form], cancellationToken).ConfigureAwait(false) : new Dictionary<Guid, string>();
        return new RetentionAuthorityScopeResponse(proposalId, held.ScopeKind, held.FormDefinitionId, held.FormDefinitionId is { } f ? forms.GetValueOrDefault(f) : null,
            held.Cutoffs.OrderBy(c => c.CategoryName, StringComparer.Ordinal).Select(c => new RetentionScopeCutoffResponse(c.CategoryName, c.CutoffOn)).ToList(), held.AuthorizationStatus,
            ScopeMatches(held, ProposalScope(proposal)));
    }

    private static AuthorityRetentionScope ProposalScope(RetentionPurgeProposal proposal)
    {
        var cutoffs = RetentionRules.ParseCutoffs(proposal.ProposalCutoffsJson);
        return new AuthorityRetentionScope(proposal.ProposalScopeName, proposal.FormDefinitionId, cutoffs.Keys.Order(StringComparer.Ordinal).ToList(),
            cutoffs.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new AuthorityRetentionCutoff(c.Key, c.Value)).ToList());
    }

    /// <summary>Exact scope equality (cut-offs to the millisecond), mirrored by the Authority's own check at decision.</summary>
    private static bool ScopeMatches(AuthorityRetentionPurgeAuthorization held, AuthorityRetentionScope shown) =>
        string.Equals(held.ScopeKind, shown.ScopeKind, StringComparison.Ordinal) && held.FormDefinitionId == shown.FormDefinitionId
        && held.CategoryNames.Order(StringComparer.Ordinal).SequenceEqual(shown.CategoryNames.Order(StringComparer.Ordinal), StringComparer.Ordinal)
        && held.Cutoffs.Count == shown.Cutoffs.Count
        && shown.Cutoffs.All(c => held.Cutoffs.Any(h => h.CategoryName == c.CategoryName && h.CutoffOn.ToUnixTimeMilliseconds() == c.CutoffOn.ToUnixTimeMilliseconds()));

    /// <summary>C16-AIR-R07: the Authority's Active holds, as hold rows for the eligibility estimates (display only; dispositions ask the Authority).</summary>
    private async Task<List<LegalHold>> ActiveAuthorityHoldsAsync(RequestContext context, CancellationToken cancellationToken) =>
        (await retentionAuthority.GetRetentionLegalHoldsAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false))
        .Where(h => h.HoldStatusName == LegalHoldStates.Active)
        .Select(h => new LegalHold { LegalHoldId = h.RetentionLegalHoldId, TenantId = context.OrganizationId, HoldScopeName = h.HoldScopeName, FormDefinitionId = h.FormDefinitionId, FormRecordId = h.FormRecordId, HoldStatusName = h.HoldStatusName })
        .ToList();

    public async Task<RetentionPurgeProposalResponse> WithdrawAsync(RequestContext context, Guid proposalId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var proposal = await FindProposalAsync(context, proposalId, cancellationToken).ConfigureAwait(false);
        if (proposal.ProposedByUserId != context.LocalUserId)
        {
            throw new BusinessException("NOT_FOUND", 404, "proposal not found");
        }

        if (proposal.ProposalStatusName != RetentionPurgeProposalStates.Proposed)
        {
            throw new BusinessException(RetentionProblemCodes.ProposalConflict, 409, "only a proposed purge can be withdrawn");
        }

        await retentionAuthority.WithdrawRetentionPurgeAsync(context.ToDelegatedUser(), context.OrganizationId, proposalId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        proposal.ProposalStatusName = RetentionPurgeProposalStates.Withdrawn;
        proposal.ProposalRevision++;
        proposal.ProposalModifiedOn = now;
        var change = new RetentionChangeSet();
        change.Updated.Add(proposal);
        change.Added.Add(Audit(context, AuditActions.RetentionPurgeWithdrawn, "Purge withdrawn", "RetentionPurgeProposal", proposalId, new { retentionPurgeProposalId = proposalId }, formDefinitionId: proposal.FormDefinitionId));
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return ToProposal(proposal, null, null, new Dictionary<Guid, string> { [context.LocalUserId] = context.DisplayName }, new Dictionary<Guid, string>(), context, now);
    }

    public async Task<RetentionRunReportResponse> GetRunReportAsync(RequestContext context, Guid runId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await AdministrationAccess.RequireAdministratorAsync(authority, context, cancellationToken).ConfigureAwait(false);
        var run = (await store.GetRunsAsync(context.OrganizationId, 1000, cancellationToken).ConfigureAwait(false)).FirstOrDefault(r => r.RetentionPurgeRunId == runId)
                  ?? throw new BusinessException("NOT_FOUND", 404, "purge run not found");
        const int Limit = 1000;
        var items = await store.GetItemsAsync(context.OrganizationId, runId, Limit + 1, cancellationToken).ConfigureAwait(false);
        var rows = items.Take(Limit).Select(i => new RetentionDispositionItemResponse(i.RetentionCategoryName, i.DisposedEntityTypeName, i.DisposedEntityId, i.DispositionOutcomeName, i.DispositionReasonCode, i.DispositionRecordedOn)).ToList();
        return new RetentionRunReportResponse(await ToRunAsync(run, cancellationToken).ConfigureAwait(false), rows, items.Count > Limit);
    }

    private async Task<RetentionPurgeProposal> FindProposalAsync(RequestContext context, Guid proposalId, CancellationToken cancellationToken) =>
        (await store.GetProposalsAsync(context.OrganizationId, 1000, cancellationToken).ConfigureAwait(false)).FirstOrDefault(p => p.RetentionPurgeProposalId == proposalId)
        ?? throw new BusinessException("NOT_FOUND", 404, "proposal not found");

    private async Task<(int Eligible, int Held, bool Capped)> CountAsync(Guid tenant, Guid? form, string category, DateTimeOffset cutoff, List<LegalHold> holds, CancellationToken cancellationToken)
    {
        var filter = new RetentionCandidateFilter(tenant, form, null, cutoff);
        const int Fetch = EligibilityCap + 1;
        List<(Guid? Form, Guid? Record)> keys = category switch
        {
            RetentionCategories.ArchivedRecords => (await store.GetRecordCandidatesAsync(filter, true, Guid.Empty, category, Fetch, cancellationToken).ConfigureAwait(false)).Select(c => ((Guid?)c.FormDefinitionId, (Guid?)c.FormRecordId)).ToList(),
            RetentionCategories.SoftDeletedAttachmentVersions => (await store.GetAttachmentVersionCandidatesAsync(filter, Guid.Empty, Fetch, cancellationToken).ConfigureAwait(false)).Select(c => ((Guid?)c.FormDefinitionId, (Guid?)c.FormRecordId)).ToList(),
            RetentionCategories.ImportJobMetadata => (await store.GetImportJobCandidatesAsync(filter, Guid.Empty, Fetch, cancellationToken).ConfigureAwait(false)).Select(c => (c.FormDefinitionId, (Guid?)null)).ToList(),
            RetentionCategories.ExportJobMetadata => (await store.GetExportJobCandidatesAsync(filter, Guid.Empty, Fetch, cancellationToken).ConfigureAwait(false)).Select(c => (c.FormDefinitionId, (Guid?)null)).ToList(),
            RetentionCategories.ResolvedAccessRequests => (await store.GetAccessRequestCandidatesAsync(filter, Guid.Empty, Fetch, cancellationToken).ConfigureAwait(false)).Select(c => ((Guid?)c.FormDefinitionId, (Guid?)c.FormRecordId)).ToList(),
            RetentionCategories.PreEncryptionPlaintextHistory => (await store.GetPlaintextHistoryCandidatesAsync(filter, Guid.Empty, Fetch, cancellationToken).ConfigureAwait(false)).Select(c => ((Guid?)c.FormDefinitionId, (Guid?)c.FormRecordId)).ToList(),
            _ => [], // DeletedRecords: V1 has no user record deletion (offboarding only)
        };
        var capped = keys.Count > EligibilityCap;
        var counted = keys.Take(EligibilityCap).ToList();
        var held = counted.Count(k => RetentionRules.IsHeld(holds, k.Form, k.Record));
        return (counted.Count - held, held, capped);
    }

    private static (string Scope, Guid? Form, List<string> Categories) ValidateScope(string scope, Guid? form, IReadOnlyList<string>? categoryNames)
    {
        if (scope is not (LegalHoldScopes.Organization or LegalHoldScopes.Form) || (scope == LegalHoldScopes.Form) != form.HasValue)
        {
            throw new BusinessException(RetentionProblemCodes.HoldScopeInvalid, 422, "scope must be Organization, or Form with a form");
        }

        var categories = (categoryNames ?? []).Distinct(StringComparer.Ordinal).ToList();
        if (categories.Count == 0 || categories.Any(c => !RetentionCategories.Configurable.Contains(c)))
        {
            throw new BusinessException(RetentionProblemCodes.CategoryUnknown, 422, "one or more configurable retention categories are required");
        }

        return (scope, scope == LegalHoldScopes.Form ? form : null, categories);
    }

    private async Task<RetentionPurgeRunResponse> ToRunAsync(RetentionPurgeRun run, CancellationToken cancellationToken)
    {
        var report = await engine.ReportAsync(run, cancellationToken).ConfigureAwait(false);
        return new RetentionPurgeRunResponse(run.RetentionPurgeRunId, run.RetentionPurgeProposalId, run.DispositionBasisName, run.RunStatusName, run.RunQueuedOn, run.RunStartedOn, run.RunCompletedOn, run.LastErrorCode,
            report.Select(c => new RetentionCategoryCountsResponse(c.CategoryName, c.DeletedCount, c.RetainedByLegalHoldCount, c.RetainedByImmutableAuditPolicyCount, c.ExceptionRequiresManualReviewCount)).ToList());
    }

    private static RetentionPurgeProposalResponse ToProposal(RetentionPurgeProposal p, RetentionPurgeApproval? approval, RetentionPurgeRun? run, IReadOnlyDictionary<Guid, string> users,
        IReadOnlyDictionary<Guid, string> forms, RequestContext context, DateTimeOffset now)
    {
        var status = p.ProposalStatusName == RetentionPurgeProposalStates.Proposed && p.ProposalExpiresOn <= now ? RetentionPurgeProposalStates.Expired : p.ProposalStatusName;
        var categories = RetentionRules.ParseCutoffs(p.ProposalCutoffsJson).Keys.Order(StringComparer.Ordinal).ToList();
        return new RetentionPurgeProposalResponse(p.RetentionPurgeProposalId, p.ProposalScopeName, p.FormDefinitionId, p.FormDefinitionId is { } f ? forms.GetValueOrDefault(f) : null,
            categories, status, p.ProposalReasonText, p.EstimatedItemCount, p.ProposedByUserId, users.GetValueOrDefault(p.ProposedByUserId), p.ProposedOn, p.ProposalExpiresOn,
            approval?.ApproverUserId, approval is null ? null : users.GetValueOrDefault(approval.ApproverUserId), approval?.ApprovalRecordedOn, p.ProposedByUserId == context.LocalUserId, run?.RetentionPurgeRunId);
    }

    private AuditEvent Audit(RequestContext context, string action, string description, string targetType, Guid targetId, object metadata, Guid? formDefinitionId = null, Guid? formRecordId = null) => new()
    {
        AuditEventId = Guid.CreateVersion7(),
        TenantId = context.OrganizationId,
        EventOccurredOn = clock.GetUtcNow(),
        EventCategory = AuditCategories.Security,
        EventAction = action,
        EventOutcome = "Success",
        ActorUserId = context.LocalUserId,
        ActorType = "User",
        FormDefinitionId = formDefinitionId,
        FormRecordId = formRecordId,
        TargetEntityType = targetType,
        TargetEntityId = targetId,
        CorrelationIdentifier = context.CorrelationId,
        EventDescription = description,
        EventMetadataJson = JsonSerializer.Serialize(metadata, Json),
        EventSchemaVersion = 1,
    };
}
