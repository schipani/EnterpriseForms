using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;

namespace EnterpriseForms.Application.Features.Sharing.RecordSecurity;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, §4C.8; PG-024): a record's access challenge. The Authorization Authority holds the challenge, decides who
/// may see or manage it (owner or active owning-team member), applies the secret rules, throttles attempts and binds every unlock to the
/// caller, the session, the record and the current policy and authorization revisions. This handler forwards the command with the
/// delegated assertion and session digest and keeps the business audit timeline. The secret is passed through once and never stored,
/// logged, audited or returned; failures carry only the Authority's code. A record the caller cannot discover is the concealing
/// <c>RECORD_NOT_FOUND</c> 404, as for the share endpoints.
/// </summary>
public sealed class RecordSecurityHandlers(IRecordChallengeAuthority authority, IBusinessStore store, TimeProvider clock)
{
    public async Task<RecordSecurityResponse> GetAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var state = await ConcealAsync(() => authority.GetRecordChallengeStateAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, cancellationToken)).ConfigureAwait(false);
        return ToResponse(state, formRecordId);
    }

    /// <param name="idempotencyKey">The caller's Idempotency-Key; the Authority deduplicates the command under it.</param>
    public async Task<RecordSecurityResponse> ConfigureAsync(RequestContext context, Guid formRecordId, ConfigureRecordChallengeRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!RecordChallengeActions.IsKnown(request.ChallengeAction) || (request.ChallengeAction == RecordChallengeActions.Disable && request.ChallengeSecret is not null)
            || (request.RecoveryRequestId is not null && request.ChallengeAction != RecordChallengeActions.Rotate))
        {
            // Shape only; the secret rule itself (length, normalization) is the Authority's (RECORD_CHALLENGE_SECRET_INVALID).
            throw new BusinessException("INVALID_REQUEST", 422, "challenge_action must be Enable, Rotate or Disable; a passphrase is given only to enable or rotate; a recovery request only with Rotate");
        }

        var command = new ConfigureRecordChallengeCommand(context.OrganizationId, request.ChallengeAction, request.ChallengeSecret, request.UnlockLifetimeMinutes, request.ExpectedChallengePolicyVersion,
            request.UseDevelopmentStepUp == true ? HumanCommandPayload.SyntheticStepUpMarker : null, request.RecoveryRequestId);
        var state = await ConcealAsync(() => authority.ConfigureRecordChallengeAsync(context.ToDelegatedUser(), formRecordId, command, "record-challenge:" + idempotencyKey, cancellationToken)).ConfigureAwait(false);
        var action = request.ChallengeAction switch
        {
            RecordChallengeActions.Enable => AuditActions.RecordChallengeEnabled,
            RecordChallengeActions.Rotate => AuditActions.RecordChallengeRotated,
            _ => AuditActions.RecordChallengeDisabled,
        };
        await RecordAsync(context, formRecordId, action, "record access challenge changed at the Authority", new { challengePolicyVersion = state.ChallengePolicyVersion, unlockLifetimeMinutes = state.UnlockLifetimeMinutes }, "Success", cancellationToken).ConfigureAwait(false);
        if (request.RecoveryRequestId is { } recoveryRequestId)
        {
            // OD-AI-5: the approved recovery was used (the Authority completed it in the same change).
            await RecordAsync(context, formRecordId, AuditActions.RecordChallengeRecoveryCompleted, "passphrase recovery completed", new { recoveryRequestId, challengePolicyVersion = state.ChallengePolicyVersion }, "Success", cancellationToken).ConfigureAwait(false);
        }

        return ToResponse(state, formRecordId);
    }

    public async Task<RecordUnlockResponse> VerifyAsync(RequestContext context, Guid formRecordId, VerifyRecordChallengeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.ChallengeSecret))
        {
            // Nothing to evaluate; the same generic answer as a wrong passphrase (no attempt is spent at the Authority).
            throw new BusinessException("RECORD_CHALLENGE_FAILED", 403, "the record could not be unlocked");
        }

        RecordUnlockResult unlock;
        try
        {
            unlock = await ConcealAsync(() => authority.VerifyRecordChallengeAsync(context.ToDelegatedUser(), formRecordId, new VerifyRecordChallengeCommand(context.OrganizationId, request.ChallengeSecret), cancellationToken)).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is RecordChallengeErrorCodes.Failed or RecordChallengeErrorCodes.Locked)
        {
            await RecordDeniedAsync(context, formRecordId, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
            throw;
        }

        await RecordAsync(context, formRecordId, AuditActions.RecordUnlockSucceeded, "record unlocked for this session", new { unlockExpiresOn = unlock.UnlockExpiresOn.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture) }, "Success", cancellationToken).ConfigureAwait(false);
        return new RecordUnlockResponse(unlock.UnlockExpiresOn);
    }

    public async Task<RecordSecurityResponse> RevokeUnlocksAsync(RequestContext context, Guid formRecordId, RevokeRecordUnlocksRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var command = new RevokeRecordUnlocksCommand(context.OrganizationId, request.UseDevelopmentStepUp == true ? HumanCommandPayload.SyntheticStepUpMarker : null);
        var state = await ConcealAsync(() => authority.RevokeRecordUnlocksAsync(context.ToDelegatedUser(), formRecordId, command, cancellationToken)).ConfigureAwait(false);
        await RecordAsync(context, formRecordId, AuditActions.RecordUnlocksRevoked, "every unlock of the record revoked at the Authority", new { challengePolicyVersion = state.ChallengePolicyVersion }, "Success", cancellationToken).ConfigureAwait(false);
        return ToResponse(state, formRecordId);
    }

    private static RecordSecurityResponse ToResponse(RecordChallengeState state, Guid formRecordId)
    {
        if (state.FormRecordId != formRecordId)
        {
            throw new BusinessException("RECORD_NOT_FOUND", 404, "record not found");
        }

        return new RecordSecurityResponse(state.OrganizationId, state.FormRecordId, state.IsChallengeEnabled, state.ChallengeTypeName, state.ChallengePolicyVersion, state.UnlockLifetimeMinutes,
            state.CanManageChallenge, state.CallerUnlockExpiresOn, state.CallerLockedOutUntil, state.IsProtectedByAncestor,
            state.EffectiveChallengeRequirement ?? "Optional", state.EffectiveDiscoveryMode ?? "AuthorizedListing", state.IsSetupRequired,
            state.RecoveryRequest is { } recovery
                ? new RecordChallengeRecoveryRequestSummary(recovery.RecordChallengeRecoveryRequestId, recovery.RecoveryStatusName, recovery.RecoveryRequestExpiresOn, recovery.RecoveryCompletionDeadline, recovery.IsCallerRequester)
                : null,
            state.CallerOwnUnlockExpiresOn);
    }

    /// <summary>The Authority's not-found (no discover, unknown record) is the record endpoints' concealing 404; everything else passes through.</summary>
    private static async Task<T> ConcealAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
        {
            throw new BusinessException("RECORD_NOT_FOUND", 404, "record not found");
        }
    }

    private Task RecordAsync(RequestContext context, Guid formRecordId, string action, string description, object metadata, string outcome, CancellationToken cancellationToken) =>
        AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Security, action, description, formRecordId, outcome, metadata, cancellationToken);

    /// <summary>
    /// The failed attempt on the business timeline (the Authority's own attempt record is the evidence). Best effort: a business store
    /// failure must not replace the Authority's refusal the caller is owed.
    /// </summary>
    private async Task RecordDeniedAsync(RequestContext context, Guid formRecordId, string code, CancellationToken cancellationToken)
    {
        try
        {
            await RecordAsync(context, formRecordId, AuditActions.RecordUnlockFailed, "record unlock refused", new { code }, "Denied", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Deliberately swallowed: see the summary.
        }
    }
}
