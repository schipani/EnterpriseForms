using System.Reflection;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Application.Features.Sharing.AccessRequests;
using EnterpriseForms.Application.Features.Sharing.CreateShare;
using EnterpriseForms.Application.Features.Sharing.UpdateShare;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.Sharing;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C11 WP1/WP2 (WP-0 Sections 3.1, 3.1.2, 3.2, 4.3, 5; AC-C11-01..09): access requests and notifications against in-memory stand-ins for the
/// business store and the Authority. The C10 share handlers run unchanged; only the Authority and the store are faked.
/// </summary>
public sealed class C11AccessRequestContractTests
{
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Record = Guid.CreateVersion7();
    private static readonly Guid Form = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Requester = Guid.CreateVersion7();
    private static readonly Guid Stranger = Guid.CreateVersion7();
    private static readonly Guid Field = Guid.CreateVersion7();
    private static readonly Guid Item = Guid.CreateVersion7();
    private static readonly Guid Operation = Guid.CreateVersion7();
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly string[] DiscoverOnly = ["CheckPermissionAsync:Discover"];
    private static readonly string[] AuditMetadataKeys = ["reasonCode", "requestedRole"];

    private static RequestContext As(Guid user) => new(Organization, user, "https://issuer.invalid", "subject-" + user.ToString("N"), "Person " + user.ToString("N")[..4], "assertion", Guid.CreateVersion7());

    private static readonly SubmitAccessRequestRequest Valid = new("Contributor", null, AccessRequestReasonCodes.EditingRequired);

    // ---- submit: non-disclosure (Section 5 items 1-3; AC-C11-02, AC-C11-03) ----

    [Theory]
    [InlineData("denied")]
    [InlineData("missing")]
    [InlineData("forbidden")]
    [InlineData("quarantined")]
    public async Task EveryUndiscoverableTargetIsTheSameNotFoundAndLeavesNoTrace(string refusal)
    {
        var world = new World { DiscoverRefusal = refusal };
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct));

        Assert.Equal(("RECORD_NOT_FOUND", 404, "record not found"), (error.ErrorCode, error.HttpStatusCode, error.Message));
        Assert.Empty(error.FieldKeys);
        Assert.Empty(world.Requests);
        Assert.Empty(world.Audit);
        Assert.Empty(world.Notifications);
        // R-9: nothing after the refused decision reached the business store or another Authority call.
        Assert.Equal(DiscoverOnly, world.AuthorityCalls);
    }

    [Fact]
    public async Task RecordIndependentValidationRunsBeforeAnyAuthorityCall()
    {
        var world = new World();
        var reason = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid with { RequestReasonCode = "Because I said so" }, "key-00000001", Ct));
        var role = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid with { RequestedAccessRole = "Owner" }, "key-00000002", Ct));

        Assert.Equal("REQUEST_REASON_CODE_INVALID", reason.ErrorCode);
        Assert.Equal("INVALID_REQUEST", role.ErrorCode);
        Assert.Empty(world.AuthorityCalls);
    }

    [Fact]
    public async Task ADuplicateOpenRequestIsReportedOnlyWhileTheRecordIsDiscoverable()
    {
        var world = new World();
        await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);

        var duplicate = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid with { RequestedAccessRole = "Reader" }, "key-00000002", Ct));
        Assert.Equal("ACCESS_REQUEST_ALREADY_OPEN", duplicate.ErrorCode);

        // The requester loses discover: the same submission is now the concealing 404, not the duplicate error.
        world.DiscoverRefusal = "denied";
        var hidden = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid with { RequestedAccessRole = "Reader" }, "key-00000003", Ct));
        Assert.Equal("RECORD_NOT_FOUND", hidden.ErrorCode);
    }

    [Fact]
    public async Task AnOwnerIsToldTheRequestIsNotNeededOnlyAfterTheDiscoverCheck()
    {
        var world = new World();
        world.Access[Requester] = [new(Record, "Owner", null, null, null, null, false)];
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct));
        Assert.Equal("ACCESS_REQUEST_NOT_NEEDED", error.ErrorCode);
        Assert.Equal("CheckPermissionAsync:Discover", world.AuthorityCalls[0]);
    }

    [Fact]
    public async Task TheRollingCapCountsEverySubmissionWhateverItsOutcome()
    {
        var world = new World();
        for (var i = 0; i < AccessRequestHandlers.MaximumSubmissionsPerWindow; i++)
        {
            world.Requests.Add(new RecordAccessRequest
            {
                RecordAccessRequestId = Guid.CreateVersion7(), TenantId = Organization, FormRecordId = Guid.CreateVersion7(), RequesterUserId = Requester,
                RequestStatusName = AccessRequestStatuses.Declined, RequestSubmittedOn = DateTimeOffset.UtcNow.AddDays(-1), RequestResolvedOn = DateTimeOffset.UtcNow, SubmissionDigestHex = new string('0', 64),
            });
        }

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct));
        Assert.Equal(("ACCESS_REQUEST_LIMIT_REACHED", 429), (error.ErrorCode, error.HttpStatusCode));
    }

    [Fact]
    public async Task ASubmissionStoresOneRowAndAnAuditEventWithCodesOnlyAndReplaysByKey()
    {
        var world = new World();
        var first = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        var replay = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        var reused = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid with { RequestedAccessRole = "Manager" }, "key-00000001", Ct));

        Assert.Equal(first.RecordAccessRequestId, replay.RecordAccessRequestId);
        Assert.Equal("IDEMPOTENCY_KEY_REUSED", reused.ErrorCode);
        var row = Assert.Single(world.Requests);
        Assert.Equal((Requester, AccessRequestStatuses.Submitted, AccessRequestReasonCodes.EditingRequired), (row.RequesterUserId, row.RequestStatusName, row.RequestReasonCode));
        var audit = Assert.Single(world.Audit);
        Assert.Equal(AuditActions.AccessRequestSubmitted, audit.EventAction);
        using var metadata = JsonDocument.Parse(audit.EventMetadataJson);
        Assert.Equal(AuditMetadataKeys, metadata.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.True(first.TargetAvailable);
        Assert.Null(first.RequesterUserId); // the requester's view never carries approver or requester identities (R-7)
    }

    // ---- visibility of request ids (R-2, R-3; AC-C11-09) ----

    [Fact]
    public async Task ARequestIdTheCallerMayNotSeeIsOneNotFound()
    {
        var world = new World();
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);

        var unknown = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.GetAsync(As(Stranger), Guid.CreateVersion7(), Ct));
        var stranger = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct));
        var selfDecline = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.DeclineAsync(As(Requester), submitted.RecordAccessRequestId, 1, Ct));
        var strangerCancel = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.CancelAsync(As(Owner), submitted.RecordAccessRequestId, 1, Ct));

        Assert.All(new[] { unknown, stranger, selfDecline, strangerCancel }, e => Assert.Equal((AccessRequestHandlers.RequestNotFound, 404, "access request not found"), (e.ErrorCode, e.HttpStatusCode, e.Message)));
    }

    [Fact]
    public async Task TheApprovableListShowsOnlyManageableRequestsOfOtherPeople()
    {
        var world = new World();
        await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.Access[Owner] = [new(Record, "Owner", null, null, null, null, false)];
        world.Access[Stranger] = [new(Record, "DirectShare", Guid.CreateVersion7(), null, "Manager", null, false)];
        world.ManageableBy.Add(Owner);

        var owner = await world.Handlers.ListApprovableAsync(As(Owner), null, Ct);
        var strangerWithoutManage = await world.Handlers.ListApprovableAsync(As(Stranger), null, Ct);
        world.Access[Requester] = [new(Record, "DirectShare", Guid.CreateVersion7(), null, "Manager", null, false)];
        world.ManageableBy.Add(Requester);
        var self = await world.Handlers.ListApprovableAsync(As(Requester), null, Ct);

        var item = Assert.Single(owner.Items);
        Assert.Equal(Requester, item.RequesterUserId);
        Assert.Empty(strangerWithoutManage.Items); // a projected Manager share the Authority does not confirm is omitted, not counted
        Assert.Empty(self.Items); // never one's own request (R-2)
    }

    // ---- approval through the C10 commands (R-1, R-5; AC-C11-01, 06, 07) ----

    [Fact]
    public async Task ApprovalCreatesAShareForTheRequesterOnlyThroughTheC10Command()
    {
        var world = new World();
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);

        var approved = await world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct);

        var command = Assert.Single(world.Commands);
        Assert.Equal(SecurityCommandKind.CreateShare, command.CommandKind);
        var payload = command.CommandPayload;
        Assert.Equal(Requester, RecipientOf(payload));
        Assert.Equal(AccessRequestStatuses.Fulfilled, approved.Request.RequestStatusName);
        Assert.Equal(CreateFormDefinitionHandler.DeterministicId(AccessRequestHandlers.ShareCommandKey(submitted.RecordAccessRequestId, AccessRequestHandlers.ApprovalDigest(submitted.RecordAccessRequestId, Owner, "approve-0001", new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null)), "share"), approved.RecordShareId);
        Assert.Contains(world.Audit, a => a.EventAction == AuditActions.AccessRequestFulfilled);
        Assert.Contains(world.Audit, a => a.EventAction == AuditActions.RecordAccessGranted);
        var notice = Assert.Single(world.Notifications);
        Assert.Equal((Requester, NotificationKinds.ShareGranted, (Guid?)Record), (notice.RecipientUserId, notice.NotificationKindName, notice.TargetFormRecordId));

        // A repeated approval after fulfilment is refused; nothing more is granted.
        var again = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0002", Ct));
        Assert.Equal("ACCESS_REQUEST_NOT_OPEN", again.ErrorCode);
        Assert.Single(world.Commands);
    }

    [Fact]
    public async Task APendingApprovalBlocksDeclineCancelAndAnotherApproval()
    {
        var world = new World { CommandStatus = SecurityCommandStatus.CommittedAwaitingProjection };
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        world.ManageableBy.Add(Stranger);

        await Assert.ThrowsAsync<PendingCommandException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct));
        var row = Assert.Single(world.Requests);
        Assert.Equal(AccessRequestStatuses.Submitted, row.RequestStatusName);
        Assert.NotNull(row.FulfillingSecurityCommandId);

        var decline = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.DeclineAsync(As(Stranger), row.RecordAccessRequestId, row.RequestRevision, Ct));
        var cancel = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.CancelAsync(As(Requester), row.RecordAccessRequestId, row.RequestRevision, Ct));
        var second = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.ApproveAsync(As(Stranger), row.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0002", Ct));
        Assert.All(new[] { decline, cancel, second }, e => Assert.Equal("ACCESS_REQUEST_APPROVAL_PENDING", e.ErrorCode));
        Assert.Single(world.Commands);

        // The command becomes Effective; the originating approver's read resolves the request once.
        world.CommandStatus = SecurityCommandStatus.Effective;
        var resolved = await world.Handlers.GetAsync(As(Owner), row.RecordAccessRequestId, Ct);
        Assert.Equal(AccessRequestStatuses.Fulfilled, resolved.RequestStatusName);
        Assert.Single(world.Audit, a => a.EventAction == AuditActions.AccessRequestFulfilled);
    }

    [Fact]
    public async Task ARefusedApprovalGrantsNothingAndLeavesTheRequestOpenAndUnlinked()
    {
        var world = new World { CommandRefusal = new AuthorityClientException("STEP_UP_REQUIRED", 403, false) };
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);

        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"]), null, "approve-0001", Ct));

        Assert.Equal("STEP_UP_REQUIRED", refused.ErrorCode);
        var row = Assert.Single(world.Requests);
        Assert.Equal((AccessRequestStatuses.Submitted, (Guid?)null, (Guid?)null), (row.RequestStatusName, row.FulfillingRecordShareId, row.FulfillingSecurityCommandId));
        Assert.DoesNotContain(world.Audit, a => a.EventAction is AuditActions.AccessRequestFulfilled or AuditActions.RecordAccessGranted);
        Assert.Empty(world.Notifications);
    }

    [Fact]
    public async Task AnExistingShareMayBeUpdatedOnlyWhenItIsTheRequestersOwn()
    {
        var world = new World();
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        var othersShare = Guid.CreateVersion7();
        world.ShareRecipients[othersShare] = Stranger;

        var mismatch = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId,
            new ApproveAccessRequestRequest("Reader", ["first"], NoExpiry: true, ExistingRecordShareId: othersShare, UseDevelopmentStepUp: true), 1, "approve-0001", Ct));

        Assert.Equal("ACCESS_REQUEST_SHARE_MISMATCH", mismatch.ErrorCode);
        Assert.Empty(world.Commands);
    }

    [Fact]
    public async Task DeclineNeedsTheCurrentRevisionAndThenIsFinal()
    {
        var world = new World();
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);

        var stale = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.DeclineAsync(As(Owner), submitted.RecordAccessRequestId, 7, Ct));
        var declined = await world.Handlers.DeclineAsync(As(Owner), submitted.RecordAccessRequestId, 1, Ct);
        var again = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.CancelAsync(As(Requester), submitted.RecordAccessRequestId, declined.RequestRevision, Ct));

        Assert.Equal(412, stale.HttpStatusCode);
        Assert.Equal(AccessRequestStatuses.Declined, declined.RequestStatusName);
        Assert.Equal("ACCESS_REQUEST_NOT_OPEN", again.ErrorCode);
        Assert.Contains(world.Audit, a => a.EventAction == AuditActions.AccessRequestDeclined);
        Assert.Empty(world.Notifications); // R-10: no request-outcome notification
    }

    // ---- review C11-R2 corrections ----

    [Fact]
    public async Task AnUpdateApprovalIsNeverFulfilledFromTheShareDetailsAndAStaleUnresolvedLinkIsCleared()
    {
        // #1: the requester's existing share is Active whatever the update's outcome, so another approver's read must not fulfil the request.
        var world = new World { CommandStatus = SecurityCommandStatus.CommittedAwaitingProjection, Clock = new StepClock() };
        var existing = Guid.CreateVersion7();
        world.ShareRecipients[existing] = Requester;
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        world.ManageableBy.Add(Stranger);

        await Assert.ThrowsAnyAsync<Exception>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId,
            new ApproveAccessRequestRequest("Reader", ["first"], NoExpiry: true, ExistingRecordShareId: existing, UseDevelopmentStepUp: true), 1, "approve-0001", Ct));
        var viewed = await world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct);
        Assert.Equal((AccessRequestStatuses.Submitted, true), (viewed.RequestStatusName, viewed.ApprovalPending));
        Assert.DoesNotContain(world.Audit, a => a.EventAction == AuditActions.AccessRequestFulfilled);

        // C11-R3 #3 / R4 #1: an update link is never cleared by time (the update may still become Effective); decline stays refused.
        world.Clock.Advance(TimeSpan.FromDays(31));
        var still = await world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct);
        Assert.True(still.ApprovalPending);
        var decline = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.DeclineAsync(As(Stranger), submitted.RecordAccessRequestId, still.RequestRevision, Ct));
        Assert.Equal("ACCESS_REQUEST_APPROVAL_PENDING", decline.ErrorCode);

        // A Rejected command, seen by the originating approver, clears the link.
        world.CommandStatus = SecurityCommandStatus.Rejected;
        var cleared = await world.Handlers.GetAsync(As(Owner), submitted.RecordAccessRequestId, Ct);
        Assert.False(cleared.ApprovalPending);
    }

    [Fact]
    public async Task ALinkedCreateIsNeverClearedByTimeOrExpiryAndARetryRefusalKeepsIt()
    {
        var world = new World { CommandStatus = SecurityCommandStatus.CommittedAwaitingProjection, Clock = new StepClock() };
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        world.ManageableBy.Add(Stranger);
        await Assert.ThrowsAsync<PendingCommandException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct));

        Assert.True((await world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct)).ApprovalPending);
        world.Clock.Advance(TimeSpan.FromDays(31)); // past the stale window and the 30-day expiry
        var still = await world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct);
        Assert.Equal((AccessRequestStatuses.Submitted, true), (still.RequestStatusName, still.ApprovalPending));
        var decline = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.DeclineAsync(As(Stranger), submitted.RecordAccessRequestId, still.RequestRevision, Ct));
        Assert.Equal("ACCESS_REQUEST_APPROVAL_PENDING", decline.ErrorCode);

        // The requester cannot supersede a linked request by submitting again (no second request whose approval could add a second grant).
        var again = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000002", Ct));
        Assert.Equal("ACCESS_REQUEST_ALREADY_OPEN", again.ErrorCode);

        // The originating approver retries with the same key and the Authority now refuses it: the link is kept (its first command may have committed).
        world.CommandRefusal = new AuthorityClientException("IDEMPOTENCY_CONFLICT", 409, false);
        await Assert.ThrowsAsync<AuthorityClientException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct));
        Assert.True((await world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct)).ApprovalPending);
    }

    [Fact]
    public async Task AnIdempotencyConflictOnTheFirstSubmissionKeepsTheLinkAndARejectionClearsIt()
    {
        // C11-R5 #1: IDEMPOTENCY_CONFLICT proves a command under the key exists, so even the call that created the link keeps it.
        var world = new World { CommandRefusal = new AuthorityClientException("IDEMPOTENCY_CONFLICT", 409, false) };
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        world.ManageableBy.Add(Stranger);
        await Assert.ThrowsAsync<AuthorityClientException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct));
        Assert.True((await world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct)).ApprovalPending);

        // The awaiter's Rejected outcome for this key's command clears the link, also on a retry.
        world.CommandRefusal = new AuthorityClientException("STEP_UP_REQUIRED", 422, false, "security command rejected: STEP_UP_REQUIRED") { CommandRejected = true };
        await Assert.ThrowsAsync<AuthorityClientException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct));
        Assert.False((await world.Handlers.GetAsync(As(Stranger), submitted.RecordAccessRequestId, Ct)).ApprovalPending);
    }

    [Fact]
    public async Task AFailureAfterTheCommandWasSubmittedKeepsTheLinkWithItsCommand()
    {
        // C11-R6 #1: the submission succeeded and the status poll then failed with a 4xx; the command may still become Effective.
        var world = new World { CommandStatus = SecurityCommandStatus.CommittedAwaitingProjection, PollRefusal = new AuthorityClientException("ACTOR_NOT_BOUND", 403, false) };
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        world.ManageableBy.Add(Stranger);
        await Assert.ThrowsAsync<AuthorityClientException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct));

        var row = Assert.Single(world.Requests);
        Assert.Equal((AccessRequestStatuses.Submitted, true), (row.RequestStatusName, row.FulfillingRecordShareId is not null));
        Assert.NotNull(row.FulfillingSecurityCommandId);
        var decline = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.DeclineAsync(As(Stranger), row.RecordAccessRequestId, row.RequestRevision, Ct));
        Assert.Equal("ACCESS_REQUEST_APPROVAL_PENDING", decline.ErrorCode);
    }

    [Fact]
    public async Task AFailureAfterAnUpdateCommandWasSubmittedKeepsTheLinkWithItsCommand()
    {
        // C11-R6 review #2: the same guarantee on the UpdateShare path (the observer must fire there too).
        var world = new World { CommandStatus = SecurityCommandStatus.CommittedAwaitingProjection, PollRefusal = new AuthorityClientException("ACTOR_NOT_BOUND", 403, false) };
        var existing = Guid.CreateVersion7();
        world.ShareRecipients[existing] = Requester;
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        await Assert.ThrowsAsync<AuthorityClientException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId,
            new ApproveAccessRequestRequest("Reader", ["first"], NoExpiry: true, ExistingRecordShareId: existing, UseDevelopmentStepUp: true), 1, "approve-0001", Ct));

        var row = Assert.Single(world.Requests);
        Assert.Equal((AccessRequestStatuses.Submitted, (Guid?)existing, true), (row.RequestStatusName, row.FulfillingRecordShareId, row.ApprovalUpdatesExistingShare));
        Assert.NotNull(row.FulfillingSecurityCommandId);
    }

    [Fact]
    public async Task TheSameClientKeyOnAnotherRequestIsANewApproval()
    {
        var world = new World();
        world.ManageableBy.Add(Owner);
        var first = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        var approvedFirst = await world.Handlers.ApproveAsync(As(Owner), first.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct);
        var second = await world.Handlers.SubmitAsync(As(Requester), Record, Valid with { RequestedAccessRole = "Manager" }, "key-00000002", Ct);
        var approvedSecond = await world.Handlers.ApproveAsync(As(Owner), second.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct);

        Assert.NotEqual(approvedFirst.RecordShareId, approvedSecond.RecordShareId);
        Assert.Equal(2, world.Commands.Count);
        Assert.Equal(2, world.CommandKeys.Distinct(StringComparer.Ordinal).Count()); // the C10 key is scoped to the request
    }

    [Fact]
    public async Task AFailedReconciliationKeepsTheApprovalLinked()
    {
        var world = new World { CommandStatus = SecurityCommandStatus.CommittedAwaitingProjection };
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        await Assert.ThrowsAsync<PendingCommandException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true), null, "approve-0001", Ct));
        world.CommandStatus = SecurityCommandStatus.FailedReconciliation;

        Assert.True((await world.Handlers.GetAsync(As(Owner), submitted.RecordAccessRequestId, Ct)).ApprovalPending);
    }

    [Fact]
    public async Task ARetriedApprovalWithTheSameKeyReplaysTheSuccess()
    {
        var world = new World();
        var submitted = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        var body = new ApproveAccessRequestRequest("Reader", ["first"], UseDevelopmentStepUp: true);
        var first = await world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, body, null, "approve-0001", Ct);
        var replay = await world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, body, null, "approve-0001", Ct);

        Assert.Equal(first.RecordShareId, replay.RecordShareId);
        Assert.Equal(AccessRequestStatuses.Fulfilled, replay.Request.RequestStatusName);
        Assert.Single(world.Commands);
        Assert.Single(world.Audit, a => a.EventAction == AuditActions.AccessRequestFulfilled);

        // C11-R3 #4: the same key with another body, or another key, is not a replay.
        var otherBody = await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.ApproveAsync(As(Owner), submitted.RecordAccessRequestId, body with { RecipientRole = "Manager" }, null, "approve-0001", Ct));
        Assert.Equal("ACCESS_REQUEST_NOT_OPEN", otherBody.ErrorCode);
        Assert.Single(world.Commands);
    }

    [Fact]
    public async Task CancellingACollapsedRequestGetsOneAnswerWhateverItsState()
    {
        var world = new World();
        var declined = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        await world.Handlers.DeclineAsync(As(Owner), declined.RecordAccessRequestId, 1, Ct);
        var open = new RecordAccessRequest
        {
            RecordAccessRequestId = Guid.CreateVersion7(), TenantId = Organization, FormRecordId = Guid.CreateVersion7(), RequesterUserId = Requester, RequestedAccessRole = "Reader",
            RequestStatusName = AccessRequestStatuses.Submitted, RequestSubmittedOn = DateTimeOffset.UtcNow, SubmissionDigestHex = new string('0', 64),
        };
        world.Requests.Add(open);
        world.DiscoverRefusal = "denied"; // the requester can no longer discover either record

        var answers = new List<BusinessException>();
        foreach (var (id, revision) in new[] { (declined.RecordAccessRequestId, 1L), (declined.RecordAccessRequestId, 2L), (open.RecordAccessRequestId, 1L), (open.RecordAccessRequestId, 9L) })
        {
            answers.Add(await Assert.ThrowsAsync<BusinessException>(() => world.Handlers.CancelAsync(As(Requester), id, revision, Ct)));
        }

        Assert.All(answers, e => Assert.Equal(("ACCESS_REQUEST_NOT_OPEN", 409, "this access request is no longer open"), (e.ErrorCode, e.HttpStatusCode, e.Message)));
    }

    [Fact]
    public async Task ExpiredRequestsDoNotCrowdOutTheApprovableList()
    {
        var world = new World();
        world.ManageableBy.Add(Owner);
        world.Access[Owner] = [new(Record, "Owner", null, null, null, null, false)];
        for (var i = 0; i < 3; i++)
        {
            world.Requests.Add(new RecordAccessRequest
            {
                RecordAccessRequestId = Guid.CreateVersion7(), TenantId = Organization, FormRecordId = Record, RequesterUserId = Guid.CreateVersion7(), RequestedAccessRole = "Reader",
                RequestStatusName = AccessRequestStatuses.Submitted, RequestSubmittedOn = DateTimeOffset.UtcNow.AddDays(-40), SubmissionDigestHex = new string('0', 64),
            });
        }

        await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        var page = await world.Handlers.ListApprovableAsync(As(Owner), null, Ct);
        Assert.Equal(Requester, Assert.Single(page.Items).RequesterUserId);
    }

    // ---- requester history collapse (Section 5 item 6; AC-C11-04) ----

    [Fact]
    public async Task ARequestWhoseRecordTheRequesterCanNoLongerReachIsCollapsedTheSameWayForEveryOutcome()
    {
        var world = new World();
        var declined = await world.Handlers.SubmitAsync(As(Requester), Record, Valid, "key-00000001", Ct);
        world.ManageableBy.Add(Owner);
        await world.Handlers.DeclineAsync(As(Owner), declined.RecordAccessRequestId, 1, Ct);
        var other = Guid.CreateVersion7();
        world.Requests.Add(new RecordAccessRequest
        {
            RecordAccessRequestId = Guid.CreateVersion7(), TenantId = Organization, FormRecordId = other, RequesterUserId = Requester, RequestedAccessRole = "Contributor",
            RequestReasonCode = AccessRequestReasonCodes.EditingRequired, RequestStatusName = AccessRequestStatuses.Submitted, RequestSubmittedOn = DateTimeOffset.UtcNow, SubmissionDigestHex = new string('0', 64),
        });

        world.Access[Requester] = []; // the requester lost access to both records
        var page = await world.Handlers.ListMineAsync(As(Requester), null, Ct);

        Assert.Equal(2, page.Items.Count);
        Assert.All(page.Items, item =>
        {
            Assert.False(item.TargetAvailable);
            Assert.Equal((AccessRequestStatuses.Closed, (Guid?)null, (string?)null, (DateTimeOffset?)null, 0L, false), (item.RequestStatusName, item.FormRecordId, item.FormDefinitionName, item.RequestResolvedOn, item.RequestRevision, item.ApprovalPending));
            Assert.Null(item.RequesterUserId);
        });
    }

    // ---- notifications (Section 4.3, R-7; AC-C11-08, 09) ----

    [Fact]
    public async Task ANotificationForARecordTheRecipientCannotReachReadsAsUnavailableWithNoDetail()
    {
        var world = new World();
        var reachable = Guid.CreateVersion7();
        world.Access[Requester] = [new(reachable, "DirectShare", Guid.CreateVersion7(), null, "Reader", null, false)];
        world.Records[reachable] = Form;
        world.Notifications.Add(new UserNotification { UserNotificationId = Guid.CreateVersion7(), TenantId = Organization, RecipientUserId = Requester, NotificationKindName = NotificationKinds.ShareGranted, NotificationCreatedOn = DateTimeOffset.UtcNow, TargetFormRecordId = reachable, SourceSecurityCommandId = Guid.CreateVersion7() });
        world.Notifications.Add(new UserNotification { UserNotificationId = Guid.CreateVersion7(), TenantId = Organization, RecipientUserId = Requester, NotificationKindName = NotificationKinds.ShareRevoked, NotificationCreatedOn = DateTimeOffset.UtcNow.AddMinutes(-1), TargetFormRecordId = Record, SourceSecurityCommandId = Guid.CreateVersion7() });
        var foreign = new UserNotification { UserNotificationId = Guid.CreateVersion7(), TenantId = Organization, RecipientUserId = Stranger, NotificationKindName = NotificationKinds.UploadReady, NotificationCreatedOn = DateTimeOffset.UtcNow, TargetUploadSessionId = Guid.CreateVersion7() };
        world.Notifications.Add(foreign);

        var page = await world.Notices.ListAsync(As(Requester), null, Ct);

        Assert.Equal(2, page.Items.Count);
        Assert.Equal((NotificationKinds.ShareGranted, true, (Guid?)reachable, "Inspection"), (page.Items[0].NotificationKindName, page.Items[0].TargetAvailable, page.Items[0].FormRecordId, page.Items[0].FormDefinitionName));
        Assert.Equal((NotificationHandlers.UnavailableKind, false, (Guid?)null, (string?)null), (page.Items[1].NotificationKindName, page.Items[1].TargetAvailable, page.Items[1].FormRecordId, page.Items[1].FormDefinitionName));
        var notFound = await Assert.ThrowsAsync<BusinessException>(() => world.Notices.MarkReadAsync(As(Requester), foreign.UserNotificationId, Ct));
        Assert.Equal(("NOTIFICATION_NOT_FOUND", 404), (notFound.ErrorCode, notFound.HttpStatusCode));
        Assert.Null(foreign.NotificationReadOn);
    }

    [Fact]
    public async Task TheWriterSkipsTheActorAndAddsNothingOnAReplayedCommand()
    {
        var world = new World();
        var scope = await world.Store.BeginScopeAsync(Ct);
        var command = Guid.CreateVersion7();
        await NotificationWriter.RecordForCommandAsync(scope, Organization, Owner, Owner, NotificationKinds.ShareGranted, Record, command, DateTimeOffset.UtcNow, Ct);
        await NotificationWriter.RecordForCommandAsync(scope, Organization, Requester, Owner, NotificationKinds.ShareGranted, Record, command, DateTimeOffset.UtcNow, Ct);
        await scope.CommitAsync(Ct);
        var replay = await world.Store.BeginScopeAsync(Ct);
        await NotificationWriter.RecordForCommandAsync(replay, Organization, Requester, Owner, NotificationKinds.ShareGranted, Record, command, DateTimeOffset.UtcNow, Ct);
        await replay.CommitAsync(Ct);

        var notice = Assert.Single(world.Notifications);
        Assert.Equal(Requester, notice.RecipientUserId);
    }

    private static Guid RecipientOf(JsonElement payload)
    {
        foreach (var property in payload.EnumerateObject())
        {
            if (property.Name == "recipient_user_id")
            {
                return property.Value.GetGuid();
            }

            if (property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("recipient_user_id", out var nested))
            {
                return nested.GetGuid();
            }
        }

        throw new InvalidOperationException("no recipient in the command payload");
    }

    /// <summary>In-memory business store and Authority: the Authority decides discover and manage; commands are recorded.</summary>
    private sealed class World
    {
        public World()
        {
            Store = Create<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(NewScope()) : throw new NotSupportedException(method.Name));
            Authority = Create<IAuthorizationAuthorityClient>(Authorize);
            Details = Create<IShareDetailsAuthority>(Share);
            var awaiter = new AuthorityCommandAwaiter(Authority, new AwaiterClock(this));
            Handlers = new AccessRequestHandlers(Store, Authority, Details, new CreateShareHandler(Store, Authority, awaiter, TimeProvider.System), new UpdateShareHandler(Store, Authority, awaiter, TimeProvider.System), new ClockProxy(this));
            Notices = new NotificationHandlers(Store, Details, TimeProvider.System);
            Records[Record] = Form;
            Access[Requester] = [new(Record, "DirectShare", Guid.CreateVersion7(), null, "Reader", null, false)];
        }

        public IBusinessStore Store { get; }

        public IAuthorizationAuthorityClient Authority { get; }

        public IShareDetailsAuthority Details { get; }

        public AccessRequestHandlers Handlers { get; }

        public NotificationHandlers Notices { get; }

        public string? DiscoverRefusal { get; set; }

        public SecurityCommandStatus CommandStatus { get; set; } = SecurityCommandStatus.Effective;

        public StepClock Clock { get; init; } = new();

        public AuthorityClientException? CommandRefusal { get; set; }

        /// <summary>A refusal of every status poll (after a successful submission).</summary>
        public AuthorityClientException? PollRefusal { get; set; }

        public HashSet<Guid> ManageableBy { get; } = [];

        public Dictionary<Guid, List<AuthorityMyAccessEntry>> Access { get; } = [];

        public Dictionary<Guid, Guid> Records { get; } = [];

        public Dictionary<Guid, Guid> ShareRecipients { get; } = [];

        public List<RecordAccessRequest> Requests { get; } = [];

        public List<AuditEvent> Audit { get; } = [];

        public List<UserNotification> Notifications { get; } = [];

        public List<RecordShare> Shares { get; } = [];

        public List<SecurityCommandRequest> Commands { get; } = [];

        public List<string> CommandKeys { get; } = [];

        public List<string> AuthorityCalls { get; } = [];

        private readonly Dictionary<Guid, Guid> commandActors = [];

        private static Guid ActorOf(DelegatedUserContext user) => Guid.ParseExact(user.SubjectIdentifier["subject-".Length..], "N");

        private object? Authorize(MethodInfo method, object?[] args)
        {
            var user = (DelegatedUserContext)args[0]!;
            switch (method.Name)
            {
                case nameof(IAuthorizationAuthorityClient.CheckPermissionAsync):
                {
                    var request = (PermissionCheckRequest)args[1]!;
                    AuthorityCalls.Add("CheckPermissionAsync:" + request.RequestedAction);
                    if (request.RequestedAction == ProtectedAction.Discover)
                    {
                        return DiscoverRefusal switch
                        {
                            "missing" => Task.FromException<PermissionDecision>(new AuthorityClientException("NOT_FOUND", 404, false)),
                            "forbidden" => Task.FromException<PermissionDecision>(new AuthorityClientException("FORBIDDEN", 403, false)),
                            "quarantined" => Task.FromException<PermissionDecision>(new AuthorityClientException("RESOURCE_QUARANTINED", 423, false)),
                            "denied" => Task.FromResult(new PermissionDecision(false, "ResourceNotRegistered", 7, 7, 3, Guid.CreateVersion7())),
                            _ => Task.FromResult(new PermissionDecision(true, null, 7, 7, 3, Guid.CreateVersion7())),
                        };
                    }

                    var allowed = ManageableBy.Contains(ActorOf(user));
                    return Task.FromResult(new PermissionDecision(allowed, allowed ? null : "DENIED", 7, 7, null, Guid.CreateVersion7()));
                }

                case nameof(IAuthorizationAuthorityClient.CheckPermissionsBatchAsync):
                {
                    AuthorityCalls.Add("CheckPermissionsBatchAsync");
                    var allowed = ManageableBy.Contains(ActorOf(user));
                    return Task.FromResult<IReadOnlyList<PermissionDecision>>(((IReadOnlyList<PermissionCheckRequest>)args[1]!).Select(_ => new PermissionDecision(allowed, null, 7, 7, null, Guid.CreateVersion7())).ToList());
                }

                case nameof(IAuthorizationAuthorityClient.GetCommittedContentRevisionAsync):
                    return Task.FromResult(new AcceptedContentRevision(Record, 1, Operation, string.Empty, 7, 1, 1, "Anchored", Guid.CreateVersion7()));
                case nameof(IAuthorizationAuthorityClient.SubmitSecurityCommandAsync):
                {
                    if (CommandRefusal is { } refusal)
                    {
                        return Task.FromException<SecurityCommandResult>(refusal);
                    }

                    var request = (SecurityCommandRequest)args[1]!;
                    Commands.Add(request);
                    CommandKeys.Add((string)args[2]!);
                    var id = Guid.CreateVersion7();
                    commandActors[id] = ActorOf(user);
                    return Task.FromResult(new SecurityCommandResult(id, CommandStatus, 8, 8, "Open", null, Guid.CreateVersion7()));
                }

                case nameof(IAuthorizationAuthorityClient.GetSecurityCommandStatusAsync):
                {
                    var id = (Guid)args[1]!;
                    if (PollRefusal is { } pollRefusal)
                    {
                        return Task.FromException<SecurityCommandResult>(pollRefusal);
                    }

                    return commandActors.GetValueOrDefault(id) == ActorOf(user)
                        ? Task.FromResult(new SecurityCommandResult(id, CommandStatus, 8, 8, "Open", null, Guid.CreateVersion7()))
                        : Task.FromException<SecurityCommandResult>(new AuthorityClientException("NOT_FOUND", 404, false));
                }

                default:
                    throw new NotSupportedException(method.Name);
            }
        }

        private object? Share(MethodInfo method, object?[] args)
        {
            var user = (DelegatedUserContext)args[0]!;
            switch (method.Name)
            {
                case nameof(IShareDetailsAuthority.GetMyAccessAsync):
                    return Task.FromResult(new AuthorityMyAccess(Access.GetValueOrDefault(ActorOf(user)) ?? [], false, 7, 7));
                case nameof(IShareDetailsAuthority.GetShareDetailsAsync):
                {
                    var shareId = (Guid)args[3]!;
                    if (ShareRecipients.TryGetValue(shareId, out var recipient))
                    {
                        return Task.FromResult(new AuthorityShareDetails(shareId, (Guid)args[2]!, "Active", "User", recipient, "Reader", [], null, null, 1, null, 1, false, null, Owner, 7));
                    }

                    return Task.FromException<AuthorityShareDetails>(new AuthorityClientException("NOT_FOUND", 404, false));
                }

                default:
                    throw new NotSupportedException(method.Name);
            }
        }

        private IBusinessScope NewScope()
        {
            var pendingRequests = new List<RecordAccessRequest>();
            var pendingAudit = new List<AuditEvent>();
            var pendingNotices = new List<UserNotification>();
            RecordAccessRequest Copy(RecordAccessRequest r) => (RecordAccessRequest)typeof(RecordAccessRequest).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r, null)!;
            var now = DateTimeOffset.UtcNow;
            return Create<IBusinessScope>((method, args) => method.Name switch
            {
                nameof(IBusinessScope.FindAccessRequestAsync) => Task.FromResult(Requests.FirstOrDefault(r => r.TenantId == (Guid)args[0]! && r.RecordAccessRequestId == (Guid)args[1]!) is { } found ? ((bool)args[2]! ? found : Copy(found)) : null),
                nameof(IBusinessScope.FindOpenAccessRequestAsync) => Task.FromResult(Requests.FirstOrDefault(r => r.RequesterUserId == (Guid)args[1]! && r.FormRecordId == (Guid)args[2]! && r.RequestStatusName == AccessRequestStatuses.Submitted) is { } open ? Copy(open) : null),
                nameof(IBusinessScope.CountAccessRequestsSubmittedSinceAsync) => Task.FromResult(Requests.Count(r => r.RequesterUserId == (Guid)args[1]! && r.RequestSubmittedOn >= (DateTimeOffset)args[2]!)),
                nameof(IBusinessScope.GetAccessRequestsOfRequesterAsync) => Task.FromResult(Requests.Where(r => r.RequesterUserId == (Guid)args[1]!).OrderByDescending(r => r.RequestSubmittedOn).Skip((int)args[3]!).Take((int)args[4]!).Select(Copy).ToList()),
                nameof(IBusinessScope.GetOpenAccessRequestsOfRecordsAsync) => Task.FromResult(Requests.Where(r => r.RequestStatusName == AccessRequestStatuses.Submitted && r.RequestSubmittedOn >= (DateTimeOffset)args[2]! && ((IReadOnlyCollection<Guid>)args[1]!).Contains(r.FormRecordId)).Select(Copy).ToList()),
                nameof(IBusinessScope.AddAccessRequest) => Stage(pendingRequests, (RecordAccessRequest)args[0]!),
                nameof(IBusinessScope.EnsureTenantAndUserProjectionAsync) => Task.CompletedTask,
                nameof(IBusinessScope.AcquireAccessRequestLockAsync) => Task.FromResult(true),
                nameof(IBusinessScope.GetUsersAsync) => Task.FromResult(new List<User> { new() { UserId = Requester, TenantId = Organization, DisplayName = "Riley Requester" } }),
                nameof(IBusinessScope.FindFormRecordAsync) => Task.FromResult(Records.TryGetValue((Guid)args[1]!, out var form) ? new FormRecord { FormRecordId = (Guid)args[1]!, TenantId = Organization, FormDefinitionId = form } : null),
                nameof(IBusinessScope.FindFormDefinitionAsync) => Task.FromResult<FormDefinition?>(new FormDefinition { FormDefinitionId = Form, TenantId = Organization, FormDefinitionName = "Inspection" }),
                nameof(IBusinessScope.GetFormDefinitionTranslationsAsync) => Task.FromResult(new List<FormDefinitionTranslation>()), // C14: form-name translations (none here)
                nameof(IBusinessScope.FindStagedHeaderAsync) => Task.FromResult<FormRecordRevision?>(new FormRecordRevision { FormRecordId = Record, FormDefinitionId = Form }),
                nameof(IBusinessScope.GetStagedRowsAsync) => Task.FromResult(new List<ISignedContentRow> { new FieldStringValue { FormRecordId = Record, FieldDefinitionId = Field, FieldValueItemId = Item, StringValue = "a" } }),
                nameof(IBusinessScope.GetFieldDefinitionsAsync) => Task.FromResult(new List<FieldDefinition> { new() { FieldDefinitionId = Field, FormDefinitionId = Form, FieldKey = "first" } }),
                nameof(IBusinessScope.FindShareProjectionAsync) => Task.FromResult(Shares.FirstOrDefault(s => s.RecordShareId == (Guid)args[1]!)),
                nameof(IBusinessScope.AddShareProjection) => Stage(Shares, (RecordShare)args[0]!),
                nameof(IBusinessScope.AddAuditEvent) => Stage(pendingAudit, (AuditEvent)args[0]!),
                nameof(IBusinessScope.NotificationExistsForCommandAsync) => Task.FromResult(Notifications.Concat(pendingNotices).Any(n => n.RecipientUserId == (Guid)args[1]! && n.NotificationKindName == (string)args[2]! && n.SourceSecurityCommandId == (Guid)args[3]!)),
                nameof(IBusinessScope.InsertNotificationIfAbsentAsync) => StageAsync(pendingNotices, (UserNotification)args[0]!),
                nameof(IBusinessScope.GetNotificationsAsync) => Task.FromResult(Notifications.Where(n => n.RecipientUserId == (Guid)args[1]! && n.NotificationDismissedOn == null).OrderByDescending(n => n.NotificationCreatedOn).Skip((int)args[3]!).Take((int)args[4]!).ToList()),
                nameof(IBusinessScope.FindNotificationAsync) => Task.FromResult(Notifications.FirstOrDefault(n => n.RecipientUserId == (Guid)args[1]! && n.UserNotificationId == (Guid)args[2]!)),
                nameof(IBusinessScope.CommitAsync) => Commit(pendingRequests, pendingAudit, pendingNotices),
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ => throw new NotSupportedException(method.Name),
            });
        }

        private static object? Stage<T>(List<T> sink, T item)
        {
            sink.Add(item);
            return null;
        }

        private Task StageAsync(List<UserNotification> sink, UserNotification item)
        {
            // ON CONFLICT DO NOTHING: an equal row (same recipient, kind and command or upload) is skipped.
            if (!Notifications.Concat(sink).Any(n => n.RecipientUserId == item.RecipientUserId && n.NotificationKindName == item.NotificationKindName
                    && ((item.SourceSecurityCommandId is not null && n.SourceSecurityCommandId == item.SourceSecurityCommandId) || (item.TargetUploadSessionId is not null && n.TargetUploadSessionId == item.TargetUploadSessionId))))
            {
                sink.Add(item);
            }

            return Task.CompletedTask;
        }

        private Task Commit(List<RecordAccessRequest> requests, List<AuditEvent> audit, List<UserNotification> notices)
        {
            Requests.AddRange(requests);
            Audit.AddRange(audit);
            Notifications.AddRange(notices);
            requests.Clear();
            audit.Clear();
            notices.Clear();
            return Task.CompletedTask;
        }
    }

    /// <summary>A clock the test moves explicitly.</summary>
    private sealed class StepClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => now += by;

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ClockProxy(World world) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => world.Clock.GetUtcNow();
    }

    /// <summary>Jumps 30 s per read (no real waiting), except when every poll is refused: then real time, so the awaiter polls once.</summary>
    private sealed class AwaiterClock(World world) : TimeProvider
    {
        private readonly JumpingClock jumping = new();

        public override DateTimeOffset GetUtcNow() => world.PollRefusal is null ? jumping.GetUtcNow() : DateTimeOffset.UtcNow;
    }

    private sealed class JumpingClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => now = now.AddSeconds(30);
    }

    private static T Create<T>(Func<MethodInfo, object?[], object?> handler)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, Forwarder<T>>();
        ((Forwarder<T>)(object)proxy).Handler = handler;
        return proxy;
    }
}
