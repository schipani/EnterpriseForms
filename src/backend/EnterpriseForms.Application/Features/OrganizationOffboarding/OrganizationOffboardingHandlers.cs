using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.OrganizationOffboarding;

/// <summary>
/// C17 organization offboarding (ADR-PB-013, PB-13, OD-AI-17): the owner's request, withdrawal, status and receipt. The Authority decides
/// everything (enabled owner, step-up, one case at a time, withdrawal only before the freeze, receipt readers) and records every change and
/// every receipt read in its own journal; this handler forwards the command with the delegated assertion and maps the answer. Display names
/// come from the local directory (labels only). Nothing here can approve, freeze, revoke or complete a case.
/// </summary>
public sealed class OrganizationOffboardingHandlers(IOrganizationOffboardingAuthority authority, IBusinessStore store)
{
    public const string SyntheticStepUpMarker = "synthetic-development-step-up";

    public async Task<OrganizationOffboardingStatusResponse> GetStatusAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        AuthorityOffboardingStatus status;
        try
        {
            status = await authority.GetOffboardingStatusAsync(context.ToDelegatedUser(), new OffboardingStatusLookup(context.OrganizationId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode is 403 or 404)
        {
            // Not an owner (now or on the case): nothing is disclosed.
            return new OrganizationOffboardingStatusResponse(null, false, false);
        }

        return await ToResponseAsync(context, status, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="idempotencyKey">The caller's Idempotency-Key; the Authority deduplicates the request under it.</param>
    public async Task<OrganizationOffboardingStatusResponse> RequestAsync(RequestContext context, RequestOrganizationOffboardingRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var reason = RequireReason(request.Reason);
        var status = await authority.RequestOffboardingAsync(context.ToDelegatedUser(), new OffboardingRequestCommand(context.OrganizationId, reason, request.UseDevelopmentStepUp ? SyntheticStepUpMarker : null),
            "organization-offboarding:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        return await ToResponseAsync(context, status, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationOffboardingStatusResponse> WithdrawAsync(RequestContext context, Guid caseId, WithdrawOrganizationOffboardingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var reason = RequireReason(request.Reason);
        try
        {
            var status = await authority.WithdrawOffboardingAsync(context.ToDelegatedUser(), new OffboardingWithdrawCommand(context.OrganizationId, caseId, reason, request.UseDevelopmentStepUp ? SyntheticStepUpMarker : null), cancellationToken).ConfigureAwait(false);
            return await ToResponseAsync(context, status, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
        {
            throw new BusinessException("NOT_FOUND", 404, "no such offboarding case");
        }
    }

    public async Task<OrganizationOffboardingReceiptResponse> GetReceiptAsync(RequestContext context, Guid caseId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        AuthorityOffboardingReceipt receipt;
        try
        {
            receipt = await authority.GetOffboardingReceiptAsync(context.ToDelegatedUser(), new OffboardingReceiptLookup(context.OrganizationId, caseId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
        {
            // PB13-26: the Authority already recorded the refused read; the caller learns only "not found".
            throw new BusinessException("NOT_FOUND", 404, "no receipt is available");
        }

        return new OrganizationOffboardingReceiptResponse(receipt.CaseId, receipt.ReceiptJson, receipt.ReceiptSha256,
            receipt.Classes.Select(c => new OrganizationOffboardingReceiptClassResponse(c.ClassName, c.Status, c.ScheduledDeletionOn, c.EvidenceSource, c.DeletedCount, c.RetainedCount, c.NoteCode)).ToList(),
            receipt.Attestations.Select(a => new OrganizationOffboardingAttestationResponse(a.PlatformOperatorId, a.EvidenceSha256, a.RecordedOn)).ToList(), receipt.CompletedOn);
    }

    private static string RequireReason(string? reason)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length is < 10 or > 500)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "an explanation of 10 to 500 characters is required") { Reason = ErrorReason.Of("EXPLANATION_LENGTH_INVALID").Number("minLength", 10).Number("maxLength", 500) };
        }

        return trimmed;
    }

    private async Task<OrganizationOffboardingStatusResponse> ToResponseAsync(RequestContext context, AuthorityOffboardingStatus status, CancellationToken cancellationToken)
    {
        if (status.Case is not { } c)
        {
            return new OrganizationOffboardingStatusResponse(null, status.CanRequest, status.StepUpOperational);
        }

        string? name;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            name = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(u => u.UserId == c.RequestedByAuthorityUserId)?.DisplayName;
        }

        return new OrganizationOffboardingStatusResponse(new OrganizationOffboardingCaseResponse(c.CaseId, c.State, c.InterruptedState, c.NextStage, c.CanWithdraw, c.RequestedByAuthorityUserId, name ?? string.Empty, c.Reason,
            c.RequestedOn, c.VerifiedOn, c.ApprovedOn, c.FrozenOn, c.ExportedOn, c.ExportJobId, c.HoldsEvaluatedOn, c.LegalHoldDetermination, c.RevokedOn, c.DispositionAuthorizedOn, c.DispositionReportedOn,
            c.CompletedOn, c.ClosedOn, c.ClosureReason, c.ReceiptAvailable, c.CaseRevision), status.CanRequest, status.StepUpOperational);
    }
}
