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
/// Phase C15 outstanding (OD-AI-5, CLAUDE.md §4C.5 dual-control break-glass): lost-passphrase recovery of a record challenge.
/// <list type="bullet">
/// <item><b>Request</b>: a holder of <c>transfer_ownership</c> on the record (its owner or an active owning-team member) gives a reason
/// (10..500 characters) while the record has an enabled challenge of its own; one open request per record. It expires 24 hours after it
/// was made unless decided.</item>
/// <item><b>Approve / Reject</b>: a DIFFERENT user who is an organization owner (<c>manage_configuration</c>) or a security administrator
/// (<c>administer_security</c>) of the organization, with step-up. Approvers see the record id, the requester, the reason and the times —
/// never content — and gain no record permission whatsoever (nothing here changes an authorization relation).</item>
/// <item><b>Complete</b>: within 30 minutes of approval the requester Rotates once with the request id and without the old passphrase
/// (<see cref="RecordChallengeService"/>); completion revokes every unlock and resets every attempt counter.</item>
/// <item><b>Withdraw</b>: the requester, while the request is open or approved and unused.</item>
/// </list>
/// Expiry is computed lazily (<see cref="EffectiveStatus"/>) and stored when a later transition meets it. Every transition is journalled
/// (identifiers, statuses and times; never the reason text).
/// </summary>
public sealed class RecordChallengeRecoveryService(IAuthorityStore store, PermissionCheckService permissions, HumanCommandStepUpGate stepUp, TimeProvider clock)
{
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan CompletionWindow = TimeSpan.FromMinutes(30);
    public const int MinimumReasonLength = 10;
    public const int MaximumReasonLength = 500;
    public const int MaximumListed = 200;

    /// <summary>The status as of <paramref name="now"/>: an undecided request past its expiry, or an unused approval past its window, is Expired.</summary>
    public static string EffectiveStatus(RecordChallengeRecoveryRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.RecoveryStatusName switch
        {
            RecordChallengeRecoveryStatuses.Requested when now >= request.RecoveryRequestExpiresOn => RecordChallengeRecoveryStatuses.Expired,
            RecordChallengeRecoveryStatuses.Approved when request.RecoveryCompletionDeadline is { } deadline && now > deadline => RecordChallengeRecoveryStatuses.Expired,
            _ => request.RecoveryStatusName,
        };
    }

    public async Task<RecordChallengeRecoveryRequestState> RequestAsync(VerifiedActor actor, Guid formRecordId, CreateRecordChallengeRecoveryRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var reason = request.RecoveryRequestReason?.Trim();
        if (reason is null || reason.Length is < MinimumReasonLength or > MaximumReasonLength)
        {
            throw AuthorityException.Invalid($"recovery_request_reason must be {MinimumReasonLength}..{MaximumReasonLength} characters");
        }

        var record = new ResourceRef(ResourceKind.FormRecord, formRecordId);
        var decisions = await permissions.CheckBatchWithoutChallengeGateAsync(actor,
        [
            new PermissionCheckRequest(request.OrganizationId, record, RequestedAction.Discover),
            new PermissionCheckRequest(request.OrganizationId, record, RequestedAction.TransferOwnership),
        ], correlationId, cancellationToken).ConfigureAwait(false);
        if (!decisions[0].Allowed)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (!decisions[1].Allowed)
        {
            throw new AuthorityException(RecordChallengeErrorCodes.RecoveryNotAllowed, 403, false, "only the record owner may request a passphrase recovery");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var now = clock.GetUtcNow();
        if (await scope.RecordChallenges.FindChallengeAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false) is not { IsChallengeEnabled: true })
        {
            throw Conflict("the record has no passphrase of its own to recover");
        }

        foreach (var existing in await scope.RecordChallenges.GetRecoveryRequestsOfRecordAsync(state.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false))
        {
            var status = EffectiveStatus(existing, now);
            if (status is RecordChallengeRecoveryStatuses.Requested or RecordChallengeRecoveryStatuses.Approved)
            {
                throw Conflict("the record already has an open recovery request");
            }

            StoreExpiry(existing, status);
        }

        var created = new RecordChallengeRecoveryRequest
        {
            RecordChallengeRecoveryRequestId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            FormRecordId = formRecordId,
            RequestedByUserId = bound.AuthorityUserId,
            RecoveryRequestReason = reason,
            RecoveryRequestedOn = now,
            RecoveryRequestExpiresOn = now + RequestLifetime,
            RecoveryStatusName = RecordChallengeRecoveryStatuses.Requested,
        };
        scope.RecordChallenges.AddRecoveryRequest(created);
        AuditJournal.Append(scope, state, RecordChallengeJournalKinds.RecoveryRequested, new RecoveryTransitionBody(created.RecordChallengeRecoveryRequestId, formRecordId, bound.AuthorityUserId,
            RecordChallengeRecoveryStatuses.Requested, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(created, bound.AuthorityUserId, now);
    }

    /// <summary>The organization's recovery requests for approvers, newest first, optionally in one (effective) status.</summary>
    public async Task<RecordChallengeRecoveryRequestList> ListAsync(VerifiedActor actor, Guid organizationId, string? status, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (status is not null && !RecordChallengeRecoveryStatuses.IsValid(status))
        {
            throw AuthorityException.Invalid("status must be Requested, Approved, Rejected, Withdrawn, Expired or Completed");
        }

        await RequireApproverAsync(actor, organizationId, correlationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var bound = await ActorResolver.BindAsync(scope, organizationId, actor, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        // Requested and Approved rows may be effectively Expired: read them along when Expired is asked for.
        IReadOnlyCollection<string>? stored = status switch
        {
            null => null,
            RecordChallengeRecoveryStatuses.Expired => [RecordChallengeRecoveryStatuses.Expired, RecordChallengeRecoveryStatuses.Requested, RecordChallengeRecoveryStatuses.Approved],
            _ => [status],
        };
        var rows = await scope.RecordChallenges.GetRecoveryRequestsAsync(organizationId, stored, MaximumListed, cancellationToken).ConfigureAwait(false);
        return new RecordChallengeRecoveryRequestList(rows.Select(r => ToState(r, bound.AuthorityUserId, now)).Where(r => status is null || r.RecoveryStatusName == status).ToList());
    }

    public Task<RecordChallengeRecoveryRequestState> ApproveAsync(VerifiedActor actor, Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, Guid correlationId, CancellationToken cancellationToken) =>
        DecideAsync(actor, recoveryRequestId, request, approve: true, correlationId, cancellationToken);

    public Task<RecordChallengeRecoveryRequestState> RejectAsync(VerifiedActor actor, Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, Guid correlationId, CancellationToken cancellationToken) =>
        DecideAsync(actor, recoveryRequestId, request, approve: false, correlationId, cancellationToken);

    public async Task<RecordChallengeRecoveryRequestState> WithdrawAsync(VerifiedActor actor, Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var now = clock.GetUtcNow();
        var recovery = await scope.RecordChallenges.FindRecoveryRequestAsync(state.OrganizationId, recoveryRequestId, cancellationToken).ConfigureAwait(false);
        if (recovery is null || recovery.RequestedByUserId != bound.AuthorityUserId)
        {
            // Another user's request is not the caller's to withdraw, and its existence is not revealed.
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        var status = EffectiveStatus(recovery, now);
        if (status is not (RecordChallengeRecoveryStatuses.Requested or RecordChallengeRecoveryStatuses.Approved))
        {
            StoreExpiry(recovery, status);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw Conflict("the recovery request is no longer open");
        }

        recovery.RecoveryStatusName = RecordChallengeRecoveryStatuses.Withdrawn;
        AuditJournal.Append(scope, state, RecordChallengeJournalKinds.RecoveryWithdrawn, new RecoveryTransitionBody(recovery.RecordChallengeRecoveryRequestId, recovery.FormRecordId, bound.AuthorityUserId,
            RecordChallengeRecoveryStatuses.Withdrawn, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(recovery, bound.AuthorityUserId, now);
    }

    private async Task<RecordChallengeRecoveryRequestState> DecideAsync(VerifiedActor actor, Guid recoveryRequestId, DecideRecordChallengeRecoveryRequest request, bool approve, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        await RequireApproverAsync(actor, request.OrganizationId, correlationId, cancellationToken).ConfigureAwait(false);
        stepUp.RequireStepUp(request.StepUpEvidence);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var now = clock.GetUtcNow();
        var recovery = await scope.RecordChallenges.FindRecoveryRequestAsync(state.OrganizationId, recoveryRequestId, cancellationToken).ConfigureAwait(false)
                       ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        if (recovery.RequestedByUserId == bound.AuthorityUserId)
        {
            // Dual control: the requester can never decide their own request, whatever roles they hold.
            throw new AuthorityException(RecordChallengeErrorCodes.RecoveryNotAllowed, 403, false, "a recovery request must be decided by someone other than its requester");
        }

        var status = EffectiveStatus(recovery, now);
        if (status != RecordChallengeRecoveryStatuses.Requested)
        {
            StoreExpiry(recovery, status);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw Conflict("the recovery request is not awaiting a decision");
        }

        recovery.RecoveryStatusName = approve ? RecordChallengeRecoveryStatuses.Approved : RecordChallengeRecoveryStatuses.Rejected;
        recovery.DecidedByUserId = bound.AuthorityUserId;
        recovery.RecoveryDecidedOn = now;
        recovery.RecoveryCompletionDeadline = approve ? now + CompletionWindow : null;
        AuditJournal.Append(scope, state, approve ? RecordChallengeJournalKinds.RecoveryApproved : RecordChallengeJournalKinds.RecoveryRejected,
            new RecoveryTransitionBody(recovery.RecordChallengeRecoveryRequestId, recovery.FormRecordId, bound.AuthorityUserId, recovery.RecoveryStatusName, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(recovery, bound.AuthorityUserId, now);
    }

    /// <summary>An organization owner or a security administrator of the organization (the organization security administration role set).</summary>
    private async Task RequireApproverAsync(VerifiedActor actor, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        var organization = new ResourceRef(ResourceKind.Organization, organizationId);
        var decisions = await permissions.CheckBatchAsync(actor,
        [
            new PermissionCheckRequest(organizationId, organization, RequestedAction.ManageOrganization),
            new PermissionCheckRequest(organizationId, organization, RequestedAction.AdministerSecurity),
        ], correlationId, cancellationToken).ConfigureAwait(false);
        if (!decisions.Any(d => d.Allowed))
        {
            throw new AuthorityException(RecordChallengeErrorCodes.RecoveryNotAllowed, 403, false, "only an organization owner or a security administrator may decide passphrase recovery requests");
        }
    }

    /// <summary>Stores a lazily computed expiry (a later transition met it); never changes a decided or completed request.</summary>
    private static void StoreExpiry(RecordChallengeRecoveryRequest request, string effectiveStatus)
    {
        if (effectiveStatus == RecordChallengeRecoveryStatuses.Expired && request.RecoveryStatusName is RecordChallengeRecoveryStatuses.Requested or RecordChallengeRecoveryStatuses.Approved)
        {
            request.RecoveryStatusName = RecordChallengeRecoveryStatuses.Expired;
        }
    }

    private static AuthorityException Conflict(string message) => new(RecordChallengeErrorCodes.RecoveryConflict, 409, false, message);

    internal static RecordChallengeRecoveryRequestState ToState(RecordChallengeRecoveryRequest request, Guid callerUserId, DateTimeOffset now) =>
        new(request.RecordChallengeRecoveryRequestId, request.OrganizationId, request.FormRecordId, request.RequestedByUserId, request.RecoveryRequestReason, request.RecoveryRequestedOn,
            request.RecoveryRequestExpiresOn, EffectiveStatus(request, now), request.DecidedByUserId, request.RecoveryDecidedOn, request.RecoveryCompletionDeadline, request.RecoveryCompletedOn,
            request.RequestedByUserId == callerUserId);

    /// <summary>The journal body of a recovery transition: identifiers and the new status only (never the reason text).</summary>
    internal sealed record RecoveryTransitionBody(Guid RecordChallengeRecoveryRequestId, Guid FormRecordId, Guid AuthorityUserId, string RecoveryStatusName, Guid CorrelationId);
}
