using EnterpriseForms.Application.Features.FormRecords.Ports;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Application.Features.Sharing.CreateShare;
using EnterpriseForms.Application.Features.Sharing.UpdateShare;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Sharing;

namespace EnterpriseForms.Application.Features.Sharing.AccessRequests;

/// <summary>
/// C11 WP1 (WP-0 Sections 3.1, 3.1.2, 5; C-204): access requests for records the requester can already discover (OD-C11-1 option A).
/// <list type="bullet">
/// <item>Submit performs the Authority discover decision before any record-dependent work; every refusal is the record endpoints' exact
/// <c>RECORD_NOT_FOUND</c> 404, and no field of the refused decision is used (R-9). Nothing is stored for a refusal (R-6).</item>
/// <item>Approval grants nothing itself: it calls the unchanged C10 <see cref="CreateShareHandler"/> or <see cref="UpdateShareHandler"/> with the
/// recipient fixed to the requester (R-1), so C10 decides authority, scope, delegation, step-up, revisions and pending handling.</item>
/// <item>Detail, approve, decline and cancel first check the caller is the requester (cancel, detail) or holds <c>ManageAccess</c> and is not the
/// requester (approve, decline, detail); otherwise one <c>ACCESS_REQUEST_NOT_FOUND</c> 404 (R-2, R-3).</item>
/// <item>A requester sees a row in full only while the target is in their current Authority access; otherwise it is collapsed (Section 5 item 6).
/// No approver identity is ever shown to the requester (R-7).</item>
/// </list>
/// The rows are untrusted business state and confer nothing.
/// </summary>
public sealed class AccessRequestHandlers(
    IBusinessStore store,
    IAuthorizationAuthorityClient authority,
    IShareDetailsAuthority shares,
    CreateShareHandler createShare,
    UpdateShareHandler updateShare,
    TimeProvider clock)
{
    public const string RequestNotFound = "ACCESS_REQUEST_NOT_FOUND";
    public const int MaximumSubmissionsPerWindow = 20;
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromDays(30);
    public static readonly TimeSpan HistoryWindow = TimeSpan.FromDays(365);
    public const int PageSize = 25;
    private const int ApprovableScanLimit = 500;


    public async Task<AccessRequestResponse> SubmitAsync(RequestContext context, Guid formRecordId, SubmitAccessRequestRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        // Record-independent validation only (WP-0 Section 5 item 2).
        if (request.RequestedAccessRole is not (RecipientRoleNames.Reader or RecipientRoleNames.Contributor or RecipientRoleNames.Manager))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "requested_access_role must be Reader, Contributor or Manager") { Reason = ErrorReason.Of("REQUESTED_ROLE_INVALID") };
        }

        if (request.RequestReasonCode is { } reason && !AccessRequestReasonCodes.All.Contains(reason, StringComparer.Ordinal))
        {
            throw new BusinessException("REQUEST_REASON_CODE_INVALID", 422, "request_reason_code must be one of the listed reason codes");
        }

        var now = clock.GetUtcNow();
        if (request.RequestedShareExpiresOn is { } expiry && (expiry <= now.AddHours(1) || expiry > now.AddYears(5)))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "requested_share_expires_on must be between one hour and five years from now") { Reason = ErrorReason.Of("EXPIRY_OUT_OF_RANGE") };
        }

        var requestId = CreateFormDefinitionHandler.DeterministicId(context.OrganizationId.ToString("D") + ":" + context.LocalUserId.ToString("D") + ":" + idempotencyKey, "access-request");
        var digest = SubmissionDigest(formRecordId, request);

        // A reused key is decided from the caller's own earlier, successful request only (R-6): nothing about the new target is consulted.
        await using (var replayScope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await replayScope.FindAccessRequestAsync(context.OrganizationId, requestId, lockForUpdate: false, cancellationToken).ConfigureAwait(false) is { } earlier)
            {
                if (earlier.RequesterUserId != context.LocalUserId || !string.Equals(earlier.SubmissionDigestHex, digest, StringComparison.Ordinal))
                {
                    throw new BusinessException("IDEMPOTENCY_KEY_REUSED", 409, "this Idempotency-Key was already used for a different access request");
                }

                // The replay still answers only while the record is discoverable, so it never outlives the requester's access.
                await RequireDiscoverAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);
                return (await ProjectForRequesterAsync(context, [earlier], cancellationToken).ConfigureAwait(false)).Items[0];
            }
        }

        // The Authority discover decision; every refusal is the record endpoints' concealing 404 (Section 5 item 1).
        await RequireDiscoverAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);

        // Record-dependent checks run only after a successful discover check (Section 5 item 2).
        var access = await shares.GetMyAccessAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (access.Entries.Any(e => e.FormRecordId == formRecordId && e.AccessSource is "Owner" or "OwningTeam"))
        {
            throw new BusinessException("ACCESS_REQUEST_NOT_NEEDED", 422, "you own this record");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.EnsureTenantAndUserProjectionAsync(context.OrganizationId, context.LocalUserId, context.IssuerUri, context.SubjectIdentifier, context.DisplayName, cancellationToken).ConfigureAwait(false);
        var open = await scope.FindOpenAccessRequestAsync(context.OrganizationId, context.LocalUserId, formRecordId, cancellationToken).ConfigureAwait(false);
        if (open is not null && !IsExpired(open, now))
        {
            throw new BusinessException("ACCESS_REQUEST_ALREADY_OPEN", 409, "you already have an open request for this record");
        }

        // Rolling cap over every submission, whatever its outcome (R-4): another person's action never frees a slot.
        if (await scope.CountAccessRequestsSubmittedSinceAsync(context.OrganizationId, context.LocalUserId, now - RequestLifetime, cancellationToken).ConfigureAwait(false) >= MaximumSubmissionsPerWindow)
        {
            throw new BusinessException("ACCESS_REQUEST_LIMIT_REACHED", 429, "you have submitted the maximum number of access requests for the last 30 days");
        }

        if (open is not null)
        {
            // An expired open request is closed when it is superseded, so the one-open-request index holds.
            var expired = await scope.FindAccessRequestAsync(context.OrganizationId, open.RecordAccessRequestId, lockForUpdate: true, cancellationToken).ConfigureAwait(false);
            if (expired is not null && expired.RequestStatusName == AccessRequestStatuses.Submitted && !IsExpired(expired, now))
            {
                // Linked (or otherwise changed) since the unlocked read (review C11-R5 #2): it is open, not expired.
                throw new BusinessException("ACCESS_REQUEST_ALREADY_OPEN", 409, "you already have an open request for this record");
            }

            if (expired is not null && expired.RequestStatusName == AccessRequestStatuses.Submitted)
            {
                expired.RequestStatusName = AccessRequestStatuses.Closed;
                expired.RequestResolvedOn = now;
                expired.RequestRevision++;
            }
        }

        var row = new RecordAccessRequest
        {
            RecordAccessRequestId = requestId,
            TenantId = context.OrganizationId,
            FormRecordId = formRecordId,
            RequesterUserId = context.LocalUserId,
            RequestedAccessRole = request.RequestedAccessRole,
            RequestedShareExpiresOn = request.RequestedShareExpiresOn?.ToUniversalTime(),
            RequestReasonCode = request.RequestReasonCode,
            RequestStatusName = AccessRequestStatuses.Submitted,
            RequestRevision = 1,
            RequestSubmittedOn = now,
            SubmissionDigestHex = digest,
        };
        scope.AddAccessRequest(row);
        Audit.AuditRecorder.Record(scope, context, clock, Audit.AuditCategories.Access, Domain.Features.Audit.AuditActions.AccessRequestSubmitted, "access request submitted", formRecordId,
            targetEntityType: TargetType, targetEntityId: requestId, metadata: new { requestedRole = request.RequestedAccessRole, reasonCode = request.RequestReasonCode });
        try
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A concurrent submission won the one-open-request index or the request id (review C11-R2 #6): replay our own key, else "already open".
            await using var check = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            if (await check.FindAccessRequestAsync(context.OrganizationId, requestId, lockForUpdate: false, cancellationToken).ConfigureAwait(false) is { } sameKey)
            {
                return sameKey.RequesterUserId == context.LocalUserId && string.Equals(sameKey.SubmissionDigestHex, digest, StringComparison.Ordinal)
                    ? (await ProjectForRequesterAsync(context, [sameKey], cancellationToken).ConfigureAwait(false)).Items[0]
                    : throw new BusinessException("IDEMPOTENCY_KEY_REUSED", 409, "this Idempotency-Key was already used for a different access request");
            }

            var winner = await check.FindOpenAccessRequestAsync(context.OrganizationId, context.LocalUserId, formRecordId, cancellationToken).ConfigureAwait(false);
            if (winner is null || IsExpired(winner, now))
            {
                throw;
            }

            throw new BusinessException("ACCESS_REQUEST_ALREADY_OPEN", 409, "you already have an open request for this record");
        }

        return (await ProjectForRequesterAsync(context, [row], cancellationToken).ConfigureAwait(false)).Items[0];
    }

    public const string TargetType = "record_access_request";

    /// <summary>The caller's own requests (365-day window), newest first; rows whose target the caller can no longer reach are collapsed.</summary>
    public async Task<AccessRequestPageResponse> ListMineAsync(RequestContext context, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var offset = ParseCursor(cursor);
        List<RecordAccessRequest> rows;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            rows = await scope.GetAccessRequestsOfRequesterAsync(context.OrganizationId, context.LocalUserId, clock.GetUtcNow() - HistoryWindow, offset, PageSize + 1, cancellationToken).ConfigureAwait(false);
        }

        var page = await ProjectForRequesterAsync(context, rows.Take(PageSize).ToList(), cancellationToken).ConfigureAwait(false);
        return page with { NextCursor = rows.Count > PageSize ? FormatCursor(offset + PageSize) : null };
    }

    /// <summary>
    /// Open requests the caller may decide: targets in the caller's manageable set (owned, team-owned or a Manager share, from the Authority's
    /// enumeration), never the caller's own requests (R-2), each re-checked for <c>ManageAccess</c> at the Authority; failures are omitted, never counted.
    /// </summary>
    public async Task<AccessRequestPageResponse> ListApprovableAsync(RequestContext context, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var offset = ParseCursor(cursor);
        var user = context.ToDelegatedUser();
        var access = await shares.GetMyAccessAsync(user, context.OrganizationId, cancellationToken).ConfigureAwait(false);
        // Phase C15 outstanding (OD-AI-3): requests about a Concealed record locked for the caller are not listed.
        var manageable = access.Entries.Where(e => !e.IsConcealed && (e.AccessSource is "Owner" or "OwningTeam" || e.RecipientRole == RecipientRoleNames.Manager)).Select(e => e.FormRecordId).Distinct().ToList();
        if (manageable.Count == 0)
        {
            return new AccessRequestPageResponse([], null, access.Truncated);
        }

        var now = clock.GetUtcNow();
        List<RecordAccessRequest> open;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            open = (await scope.GetOpenAccessRequestsOfRecordsAsync(context.OrganizationId, manageable, now - RequestLifetime, ApprovableScanLimit, cancellationToken).ConfigureAwait(false))
                .Where(r => r.RequesterUserId != context.LocalUserId && !IsExpired(r, now)).ToList();
        }

        var allowed = await ManageableRecordsAsync(context, open.Select(r => r.FormRecordId).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
        var visible = open.Where(r => allowed.Contains(r.FormRecordId)).ToList();
        var page = visible.Skip(offset).Take(PageSize).ToList();
        var items = await ProjectForApproverAsync(context, page, cancellationToken).ConfigureAwait(false);
        return new AccessRequestPageResponse(items, offset + PageSize < visible.Count ? FormatCursor(offset + PageSize) : null, access.Truncated || open.Count >= ApprovableScanLimit);
    }

    public async Task<AccessRequestResponse> GetAsync(RequestContext context, Guid recordAccessRequestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (row, asApprover) = await RequireVisibleAsync(context, recordAccessRequestId, requesterAllowed: true, approverAllowed: true, cancellationToken).ConfigureAwait(false);
        if (!asApprover)
        {
            return (await ProjectForRequesterAsync(context, [row], cancellationToken).ConfigureAwait(false)).Items[0];
        }

        // A read resolves a pending approval only when no approval, decline or cancel of this request is in progress (never blocks a read).
        await using (var guard = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await guard.AcquireAccessRequestLockAsync(recordAccessRequestId, wait: false, cancellationToken).ConfigureAwait(false))
            {
                row = await ReloadAsync(context, row, cancellationToken).ConfigureAwait(false);
                row = await ResolvePendingAsync(context, row, cancellationToken).ConfigureAwait(false);
            }
        }

        return (await ProjectForApproverAsync(context, [row], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// Approves through the C10 share commands. Requires <c>Submitted</c>, an unexpired request and no other pending approval (R-5). A create is
    /// linked to its predicted share before the command (so a crash or timeout never lets a second approval create a second share); an update is
    /// linked only once the Authority returns its command id, and is resolved only by that command (review C11-R2 #1). A pending command is
    /// linked and surfaces as C10's 202; an Effective one fulfils the request and writes <c>ACCESS_REQUEST_FULFILLED</c> once. A retry with the
    /// same key after fulfilment replays the success (PB-06, review #7).
    /// </summary>
    public async Task<ApproveAccessRequestResponse> ApproveAsync(RequestContext context, Guid recordAccessRequestId, ApproveAccessRequestRequest request, long? expectedShareRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var (row, _) = await RequireVisibleAsync(context, recordAccessRequestId, requesterAllowed: false, approverAllowed: true, cancellationToken).ConfigureAwait(false);

        // Review C11-R5: one approval, decline or cancel of this request at a time, held across the C10 command; the row is re-read once held.
        await using var guard = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await guard.AcquireAccessRequestLockAsync(recordAccessRequestId, wait: true, cancellationToken).ConfigureAwait(false);
        (row, _) = await RequireVisibleAsync(context, recordAccessRequestId, requesterAllowed: false, approverAllowed: true, cancellationToken).ConfigureAwait(false);
        var isUpdate = request.ExistingRecordShareId is not null;
        // The C10 key is scoped to this request (review C11-R4 #4): the same client key on another request never replays this approval's command.
        var approvalDigest = ApprovalDigest(recordAccessRequestId, context.LocalUserId, idempotencyKey, request, expectedShareRevision);
        var shareKey = ShareCommandKey(recordAccessRequestId, approvalDigest);
        var predictedShareId = request.ExistingRecordShareId ?? CreateFormDefinitionHandler.DeterministicId(shareKey, "share");
        row = await ResolvePendingAsync(context, row, cancellationToken).ConfigureAwait(false);
        // Only the same approval (same key, body and target) may replay or retry a linked one (review C11-R3 #4).
        var sameApproval = row.FulfillingRecordShareId == predictedShareId && row.ApprovalUpdatesExistingShare == isUpdate && string.Equals(row.ApprovalDigestHex, approvalDigest, StringComparison.Ordinal);
        if (row.RequestStatusName == AccessRequestStatuses.Fulfilled && sameApproval)
        {
            return new ApproveAccessRequestResponse((await ProjectForApproverAsync(context, [row], cancellationToken).ConfigureAwait(false))[0], predictedShareId,
                new CommandOutcome(row.FulfillingSecurityCommandId ?? Guid.Empty, nameof(SecurityCommandStatus.Effective), 0, true));
        }

        RequireOpen(row);
        if (row.FulfillingRecordShareId is not null && !sameApproval)
        {
            throw new BusinessException("ACCESS_REQUEST_APPROVAL_PENDING", 409, "an approval of this request is still pending");
        }

        if (request.ExistingRecordShareId is { } existing)
        {
            if (expectedShareRevision is null)
            {
                throw new BusinessException("PRECONDITION_REQUIRED", 428, "If-Match with the current share revision ETag is required to update an existing share");
            }

            await RequireRequesterShareAsync(context, row, existing, cancellationToken).ConfigureAwait(false);
        }

        // Link before the command, for a create and an update alike (review C11-R3 #1): a crash, timeout or concurrent approver can then neither
        // create a second share nor record a false decline; only the same approval can continue. A retry over an existing link must never clear
        // it, because the earlier attempt's command may have committed unacknowledged (review C11-R4 #2).
        (row, var linkCreatedHere) = await LinkAsync(context, row, predictedShareId, isUpdate, approvalDigest, null, cancellationToken).ConfigureAwait(false);

        CommandOutcome outcome;
        Guid? submittedCommandId = null;
        using var observation = AuthorityCommandAwaiter.ObserveSubmissions(id => submittedCommandId = id);
        try
        {
            if (request.ExistingRecordShareId is { } shareId)
            {
                var updated = await updateShare.HandleAsync(context, row.FormRecordId, shareId, expectedShareRevision!.Value,
                    new UpdateShareRequest(request.RecipientRole, request.FieldKeys ?? [], request.ShareExpiresOn, request.NoExpiry, request.ParentRecordShareId, request.UseDevelopmentStepUp, request.Documents),
                    shareKey, cancellationToken).ConfigureAwait(false);
                outcome = updated.Command;
            }
            else
            {
                var created = await createShare.HandleAsync(context, row.FormRecordId,
                    new CreateShareRequest(row.RequesterUserId, null, request.RecipientRole, request.FieldKeys ?? [], request.UseDevelopmentStepUp, request.ParentRecordShareId, request.ShareExpiresOn, request.Documents),
                    shareKey, cancellationToken).ConfigureAwait(false);
                outcome = created.Command;
            }
        }
        catch (PendingCommandException pending)
        {
            try
            {
                _ = await LinkAsync(context, row, predictedShareId, isUpdate, approvalDigest, pending.Outcome.CommandId, cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessException)
            {
                // The link already exists without the command id; the 202 and its command id still reach the caller (review C11-R3 #6).
            }

            throw;
        }
        catch (AuthorityClientException ex) when (IsCommandRejected(ex))
        {
            // The Authority rejected this key's command: nothing was or will be granted under it (review C11-R4 #4). Clear only this approval's link.
            await UnlinkAsync(context, row.RecordAccessRequestId, predictedShareId, approvalDigest, null, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (submittedCommandId is null && linkCreatedHere && ex is not AuthorityClientException { ErrorCode: "IDEMPOTENCY_CONFLICT" }
            && ex is BusinessException { HttpStatusCode: >= 400 and < 500 } or AuthorityClientException { Retryable: false, HttpStatusCode: >= 400 and < 500 })
        {
            // A definite 4xx refusal before any command existed under the link this call created (no command id was returned to this call; the
            // link was created under the row lock, review C11-R5 #1 / R6 #1): nothing was granted, so the link is cleared. Never after
            // IDEMPOTENCY_CONFLICT, never on a retry over an existing link, never after the Authority returned a command id, and never on an
            // outage or timeout (R-5).
            await UnlinkAsync(context, row.RecordAccessRequestId, predictedShareId, approvalDigest, null, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (Exception) when (submittedCommandId is { } committed)
        {
            // The command exists (for example a status poll failed after it was committed): keep the link and record the command, so its outcome
            // is resolved by poll and no second grant or false decline can follow (review C11-R6 #1).
            try
            {
                _ = await LinkAsync(context, row, predictedShareId, isUpdate, approvalDigest, committed, CancellationToken.None).ConfigureAwait(false);
            }
            catch (BusinessException)
            {
                // Already linked to this approval; nothing to add.
            }

            throw;
        }

        var fulfilled = await FulfilAsync(context, row.RecordAccessRequestId, predictedShareId, isUpdate, outcome.CommandId, cancellationToken).ConfigureAwait(false);
        return new ApproveAccessRequestResponse((await ProjectForApproverAsync(context, [fulfilled], cancellationToken).ConfigureAwait(false))[0], predictedShareId, outcome);
    }

    public Task<AccessRequestResponse> DeclineAsync(RequestContext context, Guid recordAccessRequestId, long expectedRevision, CancellationToken cancellationToken) =>
        ResolveAsync(context, recordAccessRequestId, expectedRevision, AccessRequestStatuses.Declined, cancellationToken);

    public Task<AccessRequestResponse> CancelAsync(RequestContext context, Guid recordAccessRequestId, long expectedRevision, CancellationToken cancellationToken) =>
        ResolveAsync(context, recordAccessRequestId, expectedRevision, AccessRequestStatuses.Cancelled, cancellationToken);

    private async Task<AccessRequestResponse> ResolveAsync(RequestContext context, Guid recordAccessRequestId, long expectedRevision, string status, CancellationToken cancellationToken)
    {
        var cancel = status == AccessRequestStatuses.Cancelled;
        var (row, _) = await RequireVisibleAsync(context, recordAccessRequestId, requesterAllowed: cancel, approverAllowed: !cancel, cancellationToken).ConfigureAwait(false);
        await using var guard = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await guard.AcquireAccessRequestLockAsync(recordAccessRequestId, wait: true, cancellationToken).ConfigureAwait(false);
        (row, _) = await RequireVisibleAsync(context, recordAccessRequestId, requesterAllowed: cancel, approverAllowed: !cancel, cancellationToken).ConfigureAwait(false);
        if (cancel)
        {
            // Review C11-R2 #3: a request whose record the requester can no longer reach is collapsed; its cancel gets one answer before any
            // revision or state comparison, so decline, fulfilment, revocation and a pending approval stay indistinguishable (Section 5 item 6).
            // The Authority's discover decision (not the bounded /me/access enumeration, review C11-R3 #7).
            try
            {
                await RequireDiscoverAsync(context, row.FormRecordId, cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessException)
            {
                throw new BusinessException("ACCESS_REQUEST_NOT_OPEN", 409, "this access request is no longer open");
            }
        }
        else
        {
            row = await ResolvePendingAsync(context, row, cancellationToken).ConfigureAwait(false);
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindAccessRequestAsync(context.OrganizationId, recordAccessRequestId, lockForUpdate: true, cancellationToken).ConfigureAwait(false)
                      ?? throw new BusinessException(RequestNotFound, 404, "access request not found");
        if (tracked.RequestRevision != expectedRevision)
        {
            throw new BusinessException("PRECONDITION_FAILED", 412, "the access request changed; reload it");
        }

        RequireOpen(tracked);
        if (tracked.FulfillingRecordShareId is not null)
        {
            throw new BusinessException("ACCESS_REQUEST_APPROVAL_PENDING", 409, "an approval of this request is pending; it cannot be declined or cancelled now");
        }

        var now = clock.GetUtcNow();
        tracked.RequestStatusName = status;
        tracked.RequestResolvedOn = now;
        tracked.ResolvedByUserId = context.LocalUserId;
        tracked.RequestRevision++;
        Audit.AuditRecorder.Record(scope, context, clock, Audit.AuditCategories.Access,
            cancel ? Domain.Features.Audit.AuditActions.AccessRequestCancelled : Domain.Features.Audit.AuditActions.AccessRequestDeclined,
            cancel ? "access request cancelled by the requester" : "access request declined", tracked.FormRecordId, targetEntityType: TargetType, targetEntityId: tracked.RecordAccessRequestId);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return cancel
            ? (await ProjectForRequesterAsync(context, [tracked], cancellationToken).ConfigureAwait(false)).Items[0]
            : (await ProjectForApproverAsync(context, [tracked], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// R-3: the requester (when allowed) or a caller with <c>ManageAccess</c> on the target who is not the requester (when allowed). Every other
    /// case, including an unknown id or another organization's id, is one 404 before any revision or row-dependent check.
    /// </summary>
    private async Task<(RecordAccessRequest Row, bool AsApprover)> RequireVisibleAsync(RequestContext context, Guid recordAccessRequestId, bool requesterAllowed, bool approverAllowed, CancellationToken cancellationToken)
    {
        RecordAccessRequest? row;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            row = await scope.FindAccessRequestAsync(context.OrganizationId, recordAccessRequestId, lockForUpdate: false, cancellationToken).ConfigureAwait(false);
        }

        if (row is null || row.TenantId != context.OrganizationId)
        {
            throw new BusinessException(RequestNotFound, 404, "access request not found");
        }

        if (row.RequesterUserId == context.LocalUserId)
        {
            return requesterAllowed ? (row, false) : throw new BusinessException(RequestNotFound, 404, "access request not found");
        }

        if (approverAllowed && (await ManageableRecordsAsync(context, [row.FormRecordId], cancellationToken).ConfigureAwait(false)).Contains(row.FormRecordId))
        {
            return (row, true);
        }

        throw new BusinessException(RequestNotFound, 404, "access request not found");
    }

    private async Task RequireDiscoverAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken)
    {
        PermissionDecision decision;
        try
        {
            decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(),
                new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), ProtectedAction.Discover), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode is 403 or 404 or 423)
        {
            // R-9: a record-specific refusal; nothing from it is used.
            throw new BusinessException("RECORD_NOT_FOUND", 404, "record not found");
        }

        if (!decision.Allowed)
        {
            throw new BusinessException("RECORD_NOT_FOUND", 404, "record not found");
        }
    }

    /// <summary>The records among <paramref name="formRecordIds"/> on which the caller holds <c>ManageAccess</c> now (one Authority batch).</summary>
    private async Task<HashSet<Guid>> ManageableRecordsAsync(RequestContext context, List<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        if (formRecordIds.Count == 0)
        {
            return [];
        }

        IReadOnlyList<PermissionDecision> decisions;
        try
        {
            decisions = await authority.CheckPermissionsBatchAsync(context.ToDelegatedUser(),
                formRecordIds.Select(id => new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, id), ProtectedAction.ManageAccess)).ToList(), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode is 403 or 404 or 423)
        {
            return [];
        }

        var allowed = new HashSet<Guid>();
        for (var i = 0; i < formRecordIds.Count && i < decisions.Count; i++)
        {
            if (decisions[i].Allowed)
            {
                allowed.Add(formRecordIds[i]);
            }
        }

        return allowed;
    }

    /// <summary>R-1: an existing share may be updated only when the Authority shows it is the requester's own user share on the same record.</summary>
    private async Task RequireRequesterShareAsync(RequestContext context, RecordAccessRequest row, Guid recordShareId, CancellationToken cancellationToken)
    {
        AuthorityShareDetails details;
        try
        {
            details = await shares.GetShareDetailsAsync(context.ToDelegatedUser(), context.OrganizationId, row.FormRecordId, recordShareId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
        {
            throw new BusinessException("ACCESS_REQUEST_SHARE_MISMATCH", 422, "the share to update is not the requester's share on this record");
        }

        if (details.FormRecordId != row.FormRecordId || details.RecordShareId != recordShareId || details.RecipientKind != "User" || details.RecipientId != row.RequesterUserId)
        {
            throw new BusinessException("ACCESS_REQUEST_SHARE_MISMATCH", 422, "the share to update is not the requester's share on this record");
        }
    }

    /// <summary>
    /// R-5 and review C11-R2 #1/#2: resolves a linked approval. The originating approver's command poll decides Effective (fulfil) or Rejected /
    /// FailedReconciliation (link kept). For a create, any approver may also see the created share in the Authority's details; an update is never
    /// fulfilled that way, because the requester's existing share is Active whatever the update's outcome. There is no time-based clearing
    /// (review C11-R4 #1): a link whose outcome is unknown stays pending, and a linked request does not expire (C11-R4 #3).
    /// </summary>
    private async Task<RecordAccessRequest> ResolvePendingAsync(RequestContext context, RecordAccessRequest row, CancellationToken cancellationToken)
    {
        if (row.RequestStatusName != AccessRequestStatuses.Submitted || row.FulfillingRecordShareId is not { } shareId)
        {
            return row;
        }

        var user = context.ToDelegatedUser();
        if (row.FulfillingSecurityCommandId is { } commandId && row.ResolvedByUserId == context.LocalUserId)
        {
            try
            {
                var status = await authority.GetSecurityCommandStatusAsync(user, commandId, cancellationToken).ConfigureAwait(false);
                if (status.CommandStatus == SecurityCommandStatus.Effective)
                {
                    return await FulfilAsync(context, row.RecordAccessRequestId, shareId, row.ApprovalUpdatesExistingShare, commandId, cancellationToken).ConfigureAwait(false);
                }

                // FailedReconciliation means the desired state is committed and the organization quarantined: the share becomes effective after
                // reconciliation, so the link stays (review C11-R3 #2). Only Rejected means nothing was granted.
                if (status.CommandStatus is SecurityCommandStatus.Rejected)
                {
                    return await UnlinkAsync(context, row.RecordAccessRequestId, shareId, row.ApprovalDigestHex, commandId, cancellationToken).ConfigureAwait(false) ?? row;
                }

                return row;
            }
            catch (AuthorityClientException)
            {
                // Not pollable by this caller now (not found, not bound, unavailable): the link stays; fall through to the details rule.
            }
        }

        if (!row.ApprovalUpdatesExistingShare)
        {
            try
            {
                var details = await shares.GetShareDetailsAsync(user, context.OrganizationId, row.FormRecordId, shareId, cancellationToken).ConfigureAwait(false);
                if (details.RecordShareId == shareId && details.FormRecordId == row.FormRecordId && details.RecipientKind == "User" && details.RecipientId == row.RequesterUserId)
                {
                    // The share the approval created exists: its command was Effective.
                    return await FulfilAsync(context, row.RecordAccessRequestId, shareId, false, row.FulfillingSecurityCommandId, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
            {
                // Not (yet) granted, or not visible to this caller: the link stays (review C11-R4 #1, no stale clearing).
            }
        }


        return row;
    }

    /// <returns>The row and whether this call set the link (decided under the row lock).</returns>
    private async Task<(RecordAccessRequest Row, bool Created)> LinkAsync(RequestContext context, RecordAccessRequest row, Guid recordShareId, bool isUpdate, string approvalDigest, Guid? commandId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindAccessRequestAsync(context.OrganizationId, row.RecordAccessRequestId, lockForUpdate: true, cancellationToken).ConfigureAwait(false)
                      ?? throw new BusinessException(RequestNotFound, 404, "access request not found");
        RequireOpen(tracked);
        if (tracked.FulfillingRecordShareId is { } existing && (existing != recordShareId || tracked.ApprovalUpdatesExistingShare != isUpdate || !string.Equals(tracked.ApprovalDigestHex, approvalDigest, StringComparison.Ordinal)))
        {
            throw new BusinessException("ACCESS_REQUEST_APPROVAL_PENDING", 409, "an approval of this request is still pending");
        }

        if (tracked.FulfillingRecordShareId == recordShareId && (commandId is null || tracked.FulfillingSecurityCommandId == commandId))
        {
            return (tracked, false);
        }

        var created = tracked.FulfillingRecordShareId is null;
        tracked.FulfillingRecordShareId = recordShareId;
        tracked.FulfillingSecurityCommandId = commandId ?? tracked.FulfillingSecurityCommandId;
        tracked.ApprovalUpdatesExistingShare = isUpdate;
        tracked.ApprovalLinkedOn ??= clock.GetUtcNow();
        tracked.ApprovalDigestHex = approvalDigest;
        tracked.ResolvedByUserId = context.LocalUserId;
        tracked.RequestRevision++;
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (tracked, created);
    }

    /// <summary>Clears the link only when it is still exactly this approval's (share, digest and, when known, command; review C11-R5 #3).</summary>
    private async Task<RecordAccessRequest?> UnlinkAsync(RequestContext context, Guid recordAccessRequestId, Guid recordShareId, string? approvalDigest, Guid? commandId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindAccessRequestAsync(context.OrganizationId, recordAccessRequestId, lockForUpdate: true, cancellationToken).ConfigureAwait(false);
        if (tracked is null || tracked.RequestStatusName != AccessRequestStatuses.Submitted || tracked.FulfillingRecordShareId != recordShareId
            || !string.Equals(tracked.ApprovalDigestHex, approvalDigest, StringComparison.Ordinal) || (commandId is not null && tracked.FulfillingSecurityCommandId != commandId))
        {
            return tracked;
        }

        tracked.FulfillingRecordShareId = null;
        tracked.FulfillingSecurityCommandId = null;
        tracked.ApprovalUpdatesExistingShare = false;
        tracked.ApprovalLinkedOn = null;
        tracked.ApprovalDigestHex = null;
        tracked.ResolvedByUserId = null;
        tracked.RequestRevision++;
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return tracked;
    }

    private async Task<RecordAccessRequest> FulfilAsync(RequestContext context, Guid recordAccessRequestId, Guid recordShareId, bool isUpdate, Guid? commandId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await scope.FindAccessRequestAsync(context.OrganizationId, recordAccessRequestId, lockForUpdate: true, cancellationToken).ConfigureAwait(false)
                      ?? throw new BusinessException(RequestNotFound, 404, "access request not found");
        // Only the linked approval may fulfil the request (review C11-R3 #1): another approver's concurrent command never overwrites it.
        if (tracked.RequestStatusName != AccessRequestStatuses.Submitted
            || (tracked.FulfillingRecordShareId is not null && (tracked.FulfillingRecordShareId != recordShareId || tracked.ApprovalUpdatesExistingShare != isUpdate)))
        {
            return tracked;
        }

        tracked.RequestStatusName = AccessRequestStatuses.Fulfilled;
        tracked.RequestResolvedOn = clock.GetUtcNow();
        tracked.ResolvedByUserId ??= context.LocalUserId;
        tracked.FulfillingRecordShareId = recordShareId;
        tracked.FulfillingSecurityCommandId = commandId ?? tracked.FulfillingSecurityCommandId;
        tracked.ApprovalUpdatesExistingShare = isUpdate;
        tracked.ApprovalLinkedOn ??= tracked.RequestResolvedOn;
        tracked.RequestRevision++;
        // The grant evidence stays the C10 RECORD_ACCESS_GRANTED and the Authority journal; this links the request to that command only. The
        // approver is the person who submitted the approval (resolved_by), which may differ from the caller whose read resolved it.
        Audit.AuditRecorder.Record(scope, context, clock, Audit.AuditCategories.Access, Domain.Features.Audit.AuditActions.AccessRequestFulfilled, "access request fulfilled by a share", tracked.FormRecordId,
            targetEntityType: TargetType, targetEntityId: tracked.RecordAccessRequestId, metadata: new { commandId = tracked.FulfillingSecurityCommandId, recordShareId, approverUserId = tracked.ResolvedByUserId });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return tracked;
    }

    private async Task<RecordAccessRequest> ReloadAsync(RequestContext context, RecordAccessRequest row, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await scope.FindAccessRequestAsync(context.OrganizationId, row.RecordAccessRequestId, lockForUpdate: false, cancellationToken).ConfigureAwait(false)
               ?? throw new BusinessException(RequestNotFound, 404, "access request not found");
    }

    private void RequireOpen(RecordAccessRequest row)
    {
        if (row.RequestStatusName != AccessRequestStatuses.Submitted || IsExpired(row, clock.GetUtcNow()))
        {
            throw new BusinessException("ACCESS_REQUEST_NOT_OPEN", 409, "this access request is no longer open");
        }
    }

    /// <summary>An open request expires after <see cref="RequestLifetime"/>, unless an approval is linked: its outcome may still become Effective, so it
    /// is never closed or superseded by expiry (review C11-R4 #3).</summary>
    internal static bool IsExpired(RecordAccessRequest row, DateTimeOffset now) =>
        row.RequestStatusName == AccessRequestStatuses.Submitted && row.FulfillingRecordShareId is null && row.RequestSubmittedOn + RequestLifetime <= now;

    /// <summary>
    /// Requester view (Section 5 item 6, R-7): a target outside the caller's current Authority access collapses the row; no approver identity, and the
    /// resolution time only while the target is available.
    /// </summary>
    private async Task<AccessRequestPageResponse> ProjectForRequesterAsync(RequestContext context, List<RecordAccessRequest> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return new AccessRequestPageResponse([], null, false);
        }

        var access = await shares.GetMyAccessAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var reachable = access.Entries.Select(e => e.FormRecordId).ToHashSet();
        var concealed = access.Entries.Where(e => e.IsConcealed).Select(e => e.FormRecordId).ToHashSet(); // OD-AI-3: never named
        var names = await FormNamesAsync(context, rows.Where(r => reachable.Contains(r.FormRecordId) && !concealed.Contains(r.FormRecordId)).Select(r => r.FormRecordId), cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var items = rows.Select(r =>
        {
            if (!reachable.Contains(r.FormRecordId))
            {
                return new AccessRequestResponse(r.RecordAccessRequestId, false, null, null, r.RequestedAccessRole, r.RequestedShareExpiresOn, r.RequestReasonCode,
                    AccessRequestStatuses.Closed, false, 0, r.RequestSubmittedOn, null, null, null, null);
            }

            var status = IsExpired(r, now) ? AccessRequestStatuses.Closed : r.RequestStatusName;
            var formName = names.GetValueOrDefault(r.FormRecordId);
            return new AccessRequestResponse(r.RecordAccessRequestId, true, r.FormRecordId, formName?.Name, r.RequestedAccessRole, r.RequestedShareExpiresOn, r.RequestReasonCode,
                status, status == AccessRequestStatuses.Submitted && r.FulfillingRecordShareId is not null, r.RequestRevision, r.RequestSubmittedOn, r.RequestResolvedOn, null, null,
                status == AccessRequestStatuses.Fulfilled ? r.FulfillingRecordShareId : null, formName?.SourceLanguage, formName?.Translations);
        }).ToList();
        return new AccessRequestPageResponse(items, null, access.Truncated);
    }

    private async Task<List<AccessRequestResponse>> ProjectForApproverAsync(RequestContext context, List<RecordAccessRequest> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var names = await FormNamesAsync(context, rows.Select(r => r.FormRecordId), cancellationToken).ConfigureAwait(false);
        Dictionary<Guid, string> people;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            people = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
        }

        var now = clock.GetUtcNow();
        return rows.Select(r =>
        {
            var status = IsExpired(r, now) ? AccessRequestStatuses.Closed : r.RequestStatusName;
            var formName = names.GetValueOrDefault(r.FormRecordId);
            return new AccessRequestResponse(r.RecordAccessRequestId, true, r.FormRecordId, formName?.Name, r.RequestedAccessRole, r.RequestedShareExpiresOn, r.RequestReasonCode,
                status, status == AccessRequestStatuses.Submitted && r.FulfillingRecordShareId is not null, r.RequestRevision, r.RequestSubmittedOn, r.RequestResolvedOn,
                r.RequesterUserId, people.GetValueOrDefault(r.RequesterUserId), r.FulfillingRecordShareId, formName?.SourceLanguage, formName?.Translations);
        }).ToList();
    }

    /// <summary>Form names (with language and translations, C14) of the given records only (the caller's visible requests).</summary>
    private async Task<Dictionary<Guid, RecordFormName?>> FormNamesAsync(RequestContext context, IEnumerable<Guid> formRecordIds, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await FormNameLocalization.ForRecordsAsync(scope, context.OrganizationId, formRecordIds, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The awaiter's Rejected outcome (AuthorityCommandAwaiter): the command under this key was rejected, so nothing was granted under it.
    /// C14 (AC-C14-04/-06): recognized by its typed flag, never by the exception's message text.
    /// </summary>
    private static bool IsCommandRejected(AuthorityClientException ex) =>
        ex is { CommandRejected: true, HttpStatusCode: 422, Retryable: false };

    /// <summary>The approval's identity: request, approver, client key, If-Match revision and body (expiry normalized to UTC; review C11-R4 #4, #6).</summary>
    internal static string ApprovalDigest(Guid recordAccessRequestId, Guid approverUserId, string idempotencyKey, ApproveAccessRequestRequest request, long? expectedShareRevision) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", recordAccessRequestId.ToString("D"), approverUserId.ToString("D"), idempotencyKey,
            expectedShareRevision?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, System.Text.Json.JsonSerializer.Serialize(request with { ShareExpiresOn = request.ShareExpiresOn?.ToUniversalTime() })))));

    /// <summary>
    /// The C10 Idempotency-Key for an approval: bound to the request and to the whole approval (its digest: approver, client key, revision and body;
    /// review C11-R6 #2), bounded in length (the C10 handlers add their own prefix).
    /// </summary>
    internal static string ShareCommandKey(Guid recordAccessRequestId, string approvalDigest) =>
        "ar-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(recordAccessRequestId.ToString("N") + ":" + approvalDigest)))[..40];

    internal static string SubmissionDigest(Guid formRecordId, SubmitAccessRequestRequest request)
    {
        var canonical = string.Join('\n', formRecordId.ToString("D"), request.RequestedAccessRole, request.RequestedShareExpiresOn?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty, request.RequestReasonCode ?? string.Empty);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static int ParseCursor(string? cursor) =>
        string.IsNullOrEmpty(cursor) ? 0
        : int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset is >= 0 and <= 100_000 ? offset
        : throw new BusinessException("INVALID_CURSOR", 422, "cursor is not valid");

    private static string FormatCursor(int offset) => offset.ToString(CultureInfo.InvariantCulture);
}
