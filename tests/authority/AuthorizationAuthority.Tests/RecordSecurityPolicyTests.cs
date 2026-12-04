using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Application.Features.Sharing;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C15 outstanding (OD-AI-1..5; CLAUDE.md Â§4C.2, Â§4C.5, Â§4C.6): Authority-held record security policies (Required passphrase,
/// Concealed discovery), the setup-required lock, the unlock needed to change or remove a passphrase, and dual-control lost-passphrase
/// recovery.
/// </summary>
public sealed class RecordSecurityPolicyTests
{
    private const string Secret = "correct horse battery staple";
    private const string OtherSecret = "another long passphrase";
    private const string StepUp = Application.Features.SecurityCommands.HumanCommandStepUpGate.SyntheticStepUpEvidence;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- OD-AI-1: policy management ----

    [Fact]
    public async Task FormPolicyNeedsDesignAndStepUpAndTheOrganizationMinimumBeatsAWeakerFormPolicy()
    {
        using var w = new World();
        var none = await Assert.ThrowsAsync<AuthorityException>(() => w.Policies.GetFormPolicyAsync(Actor(w.W.Other), w.W.Org, w.W.FormA, Guid.CreateVersion7(), Ct));
        Assert.Equal((AuthorityErrorCodes.NotFound, 404), (none.ErrorCode, none.HttpStatusCode));
        w.W.Allow(ResourceTypeNames.FormDefinition, w.W.FormA, "create_record", w.W.Reader);
        var user = await w.Policies.GetFormPolicyAsync(Actor(w.W.Reader), w.W.Org, w.W.FormA, Guid.CreateVersion7(), Ct);
        Assert.False(user.CanManagePolicy);
        var forbidden = await Assert.ThrowsAsync<AuthorityException>(() => w.SetFormAsync(w.W.Reader, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing));
        Assert.Equal(AuthorityErrorCodes.Forbidden, forbidden.ErrorCode);
        var noStepUp = await Assert.ThrowsAsync<AuthorityException>(() => w.SetFormAsync(w.Designer, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing, stepUp: null));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, noStepUp.ErrorCode);

        var form = await w.SetFormAsync(w.Designer, RecordChallengeRequirements.Optional, RecordDiscoveryModes.Concealed);
        Assert.Equal((RecordChallengeRequirements.Optional, RecordDiscoveryModes.Concealed, 1L, true), (form.EffectiveChallengeRequirement, form.EffectiveDiscoveryMode, form.FormPolicyRevision, form.CanManagePolicy));

        // Organization minimum (owner + step-up) beats the weaker form policy; a designer cannot set it.
        Assert.Equal(AuthorityErrorCodes.Forbidden, (await Assert.ThrowsAsync<AuthorityException>(() => w.SetOrganizationAsync(w.Designer, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing))).ErrorCode);
        var organization = await w.SetOrganizationAsync(w.W.Owner, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing);
        Assert.Equal((RecordChallengeRequirements.Required, 1L, true), (organization.ChallengeRequirement, organization.PolicyRevision, organization.CanManagePolicy));
        var effective = await w.Policies.GetFormPolicyAsync(Actor(w.Designer), w.W.Org, w.W.FormA, Guid.CreateVersion7(), Ct);
        Assert.Equal((RecordChallengeRequirements.Optional, RecordChallengeRequirements.Required, RecordDiscoveryModes.Concealed), (effective.FormChallengeRequirement, effective.EffectiveChallengeRequirement, effective.EffectiveDiscoveryMode));

        // Optimistic concurrency, deterministic replay, journal without secrets, revision untouched.
        var stale = await Assert.ThrowsAsync<AuthorityException>(() => w.SetFormAsync(w.Designer, RecordChallengeRequirements.Required, RecordDiscoveryModes.Concealed, expected: 0));
        Assert.Equal((RecordChallengeErrorCodes.PolicyVersionConflict, 409), (stale.ErrorCode, stale.HttpStatusCode));
        var once = await w.SetFormAsync(w.Designer, RecordChallengeRequirements.Required, RecordDiscoveryModes.Concealed, expected: 1, key: "policy-key");
        var replay = await w.SetFormAsync(w.Designer, RecordChallengeRequirements.Required, RecordDiscoveryModes.Concealed, expected: 1, key: "policy-key");
        Assert.Equal((2L, 2L), (once.FormPolicyRevision, replay.FormPolicyRevision));
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.SetFormAsync(w.Designer, RecordChallengeRequirements.Optional, RecordDiscoveryModes.Concealed, key: "policy-key"))).ErrorCode);
        Assert.Equal(3, w.W.Store.Journal.Count(j => j.JournalEventKind == RecordChallengeJournalKinds.SecurityPolicyChanged));
        Assert.Equal(7, w.W.State.AuthorizationRevision);
    }

    [Fact]
    public async Task PoliciesAreTenantScoped()
    {
        using var w = new World();
        await w.SetOrganizationAsync(w.W.Owner, RecordChallengeRequirements.Required, RecordDiscoveryModes.Concealed);
        await using var scope = await w.W.Store.BeginScopeAsync(Ct);
        Assert.True((await RecordSecurityPolicySet.LoadAsync(scope, w.W.Org, Ct)).AnyRequired);
        var other = await RecordSecurityPolicySet.LoadAsync(scope, w.W.OtherOrg, Ct);
        Assert.False(other.AnyRequired || other.AnyConcealed);

        // A caller of this organization cannot address another organization's policy.
        await Assert.ThrowsAsync<AuthorityException>(() => w.Policies.GetOrganizationPolicyAsync(Actor(w.W.Owner), w.W.OtherOrg, Guid.CreateVersion7(), Ct));
        await Assert.ThrowsAsync<AuthorityException>(() => w.Policies.UpdateOrganizationPolicyAsync(Actor(w.W.Owner),
            new UpdateRecordSecurityPolicyRequest(w.W.OtherOrg, RecordChallengeRequirements.Optional, RecordDiscoveryModes.AuthorizedListing, null, StepUp), "x-org", Guid.CreateVersion7(), Ct));
    }

    // ---- OD-AI-2: Required ----

    [Fact]
    public async Task ARequiredChallengeCannotBeDisabled()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.SetFormAsync(w.Designer, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing);
        await w.VerifyAsync(w.W.Owner, Secret);

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null));
        Assert.Equal((RecordChallengeErrorCodes.Mandatory, 409), (refused.ErrorCode, refused.HttpStatusCode));
        var state = await w.StateAsync(w.W.Owner);
        Assert.Equal((RecordChallengeRequirements.Required, false), (state.EffectiveChallengeRequirement, state.IsSetupRequired));
    }

    [Fact]
    public async Task ARequiredRecordWithoutAChallengeIsSetupRequiredForEveryoneButItsOwnerAndForEveryBulkPath()
    {
        using var w = new World();
        var item = w.Facts.Items[0].ItemId;
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "read", w.W.Reader); // a reader the gate applies to
        w.W.Allow(ResourceTypeNames.FieldItem, item, "read", w.W.Reader);
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "discover", w.W.Reader);
        await w.SetOrganizationAsync(w.W.Owner, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing);

        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).Allowed); // the owner keeps access to set it up
        Assert.Equal(RecordChallengeGate.SetupRequired, (await w.CheckAsync(w.W.Reader, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).DenialReasonCode);
        Assert.Equal(RecordChallengeGate.SetupRequired, (await w.CheckAsync(w.W.Reader, ResourceKind.FieldItem, item, RequestedAction.Read)).DenialReasonCode);
        Assert.Equal(RecordChallengeGate.SetupRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read, session: string.Empty)).DenialReasonCode); // no session
        Assert.True((await w.CheckAsync(w.W.Reader, ResourceKind.FormRecord, w.Record, RequestedAction.Discover)).Allowed); // discover is never gated
        await using (var scope = await w.W.Store.BeginScopeAsync(Ct))
        {
            Assert.True(await RecordChallengeGate.AnyChallengedAsync(scope, w.W.Org, [w.Record], Ct)); // exports refuse it
        }

        var state = await w.StateAsync(w.W.Reader);
        Assert.Equal((true, false, RecordChallengeRequirements.Required), (state.IsSetupRequired, state.CanManageChallenge, state.EffectiveChallengeRequirement));

        // Once the owner sets it up, the reader needs an unlock like any challenged record.
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Reader, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).DenialReasonCode);
        Assert.False((await w.StateAsync(w.W.Reader)).IsSetupRequired);
        await w.VerifyAsync(w.W.Reader, Secret);
        Assert.True((await w.CheckAsync(w.W.Reader, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).Allowed);
    }

    // ---- OD-AI-3: Concealed ----

    [Fact]
    public async Task ConcealedLockedRecordsAreNeverEnumeratedButStayReachableByIdForCallersWithAccess()
    {
        using var w = new World();
        var open = w.W.AddRecord(w.W.FormB).FormRecordId; // another form, not challenged
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.SetFormAsync(w.Designer, RecordChallengeRequirements.Optional, RecordDiscoveryModes.Concealed);
        w.W.Store.Edges.Add(Edge(w.W.Org, ResourceTypeNames.FormRecord, open, "owner", ResourceTypeNames.User, w.W.Owner));

        var listed = await w.DiscoverAsync(w.W.Owner);
        Assert.Contains(open, listed);
        Assert.DoesNotContain(w.Record, listed); // concealed and locked: not even its id is enumerated
        var access = await new MyAccessService(w.W.Store, w.Clock).GetAsync(w.Actor(w.W.Owner), w.W.Org, Ct);
        Assert.True(access.Entries.Single(e => e.FormRecordId == w.Record).IsConcealed);
        Assert.False(access.Entries.Single(e => e.FormRecordId == open).IsConcealed);

        // By its known id: the lock prompt (state) for a caller with access; the concealing 404 for anyone else.
        var state = await w.StateAsync(w.W.Owner);
        Assert.Equal((true, RecordDiscoveryModes.Concealed), (state.IsChallengeEnabled, state.EffectiveDiscoveryMode));
        Assert.Equal(404, (await Assert.ThrowsAsync<AuthorityException>(() => w.StateAsync(w.W.Other))).HttpStatusCode);
        Assert.Equal(404, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Other, Secret))).HttpStatusCode);

        // Unlocked in this session it is listed again; in another session it is not.
        await w.VerifyAsync(w.W.Owner, Secret);
        Assert.Contains(w.Record, await w.DiscoverAsync(w.W.Owner));
        Assert.DoesNotContain(w.Record, await w.DiscoverAsync(w.W.Owner, w.W.NewSession(w.W.Owner)));
    }

    [Fact]
    public async Task AuthorizedListingKeepsLockedRecordsListedAndTheEnumerationFastPathQueriesNothing()
    {
        using var w = new World();
        Assert.Contains(w.Record, await w.DiscoverAsync(w.W.Owner));
        Assert.Equal(0, w.W.Store.RecordChallengeParentEdgeQueries);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        Assert.Contains(w.Record, await w.DiscoverAsync(w.W.Owner)); // listing mode: locked but listed
    }

    // ---- OD-AI-4: knowledge of the passphrase ----

    [Fact]
    public async Task RotateAndDisableNeedTheCallersOwnUnlock()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);

        var rotate = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret));
        Assert.Equal((RecordChallengeErrorCodes.UnlockRequired, 403), (rotate.ErrorCode, rotate.HttpStatusCode));
        Assert.Equal(RecordChallengeErrorCodes.UnlockRequired, (await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null))).ErrorCode);
        Assert.Equal(1, Assert.Single(w.W.Store.RecordChallenges).ChallengePolicyVersion); // nothing changed

        await w.VerifyAsync(w.W.Owner, Secret);
        Assert.Equal(2, (await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret)).ChallengePolicyVersion);
        // The rotation revoked the unlock: disabling needs the new passphrase now.
        Assert.Equal(RecordChallengeErrorCodes.UnlockRequired, (await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null))).ErrorCode);
        await w.VerifyAsync(w.W.Owner, OtherSecret);
        Assert.False((await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null)).IsChallengeEnabled);
    }

    // ---- OD-AI-5: dual-control recovery ----

    [Fact]
    public async Task RecoveryIsRequestedByTheOwnerDecidedByAnotherApproverAndCompletedOnceWithinTheWindow()
    {
        using var w = new World();
        w.W.Allow(ResourceTypeNames.Organization, w.W.Org, "manage_configuration", w.W.Owner); // the owner is also an organization owner
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.VerifyAsync(w.W.Owner, Secret); // a live unlock that completion must revoke
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "discover", w.W.Reader);

        Assert.Equal(RecordChallengeErrorCodes.RecoveryNotAllowed, (await Assert.ThrowsAsync<AuthorityException>(() => w.RequestAsync(w.W.Reader))).ErrorCode); // not the owner
        Assert.Equal(404, (await Assert.ThrowsAsync<AuthorityException>(() => w.RequestAsync(w.W.Other))).HttpStatusCode);
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, (await Assert.ThrowsAsync<AuthorityException>(() => w.RequestAsync(w.W.Owner, "too short"))).ErrorCode);
        var request = await w.RequestAsync(w.W.Owner);
        Assert.Equal((RecordChallengeRecoveryStatuses.Requested, true), (request.RecoveryStatusName, request.IsCallerRequester));
        Assert.Equal(RecordChallengeErrorCodes.RecoveryConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.RequestAsync(w.W.Owner))).ErrorCode); // one open request

        // Self-approval and non-approvers are refused; step-up is required.
        Assert.Equal(RecordChallengeErrorCodes.RecoveryNotAllowed, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.ApproveAsync(w.Actor(w.W.Owner), request.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(RecordChallengeErrorCodes.RecoveryNotAllowed, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.ApproveAsync(w.Actor(w.W.Reader), request.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(RecordChallengeErrorCodes.RecoveryNotAllowed, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.ListAsync(w.Actor(w.W.Reader), w.W.Org, null, Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.ApproveAsync(w.Actor(w.Approver), request.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org), Key(), Guid.CreateVersion7(), Ct))).ErrorCode);

        var listed = Assert.Single((await w.Recovery.ListAsync(w.Actor(w.Approver), w.W.Org, RecordChallengeRecoveryStatuses.Requested, Guid.CreateVersion7(), Ct)).Items);
        Assert.Equal((w.Record, w.W.Owner, false), (listed.FormRecordId, listed.RequestedByUserId, listed.IsCallerRequester));
        var approved = await w.Recovery.ApproveAsync(w.Actor(w.Approver), request.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct);
        Assert.Equal((RecordChallengeRecoveryStatuses.Approved, w.Clock.GetUtcNow() + RecordChallengeRecoveryService.CompletionWindow), (approved.RecoveryStatusName, approved.RecoveryCompletionDeadline!.Value));
        Assert.Equal(RecordChallengeErrorCodes.RecoveryConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.RejectAsync(w.Actor(w.Approver), request.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct))).ErrorCode);

        // The approver gains nothing on the record.
        Assert.False((await w.CheckAsync(w.Approver, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).Allowed);
        Assert.Equal(404, (await Assert.ThrowsAsync<AuthorityException>(() => w.StateAsync(w.Approver))).HttpStatusCode);
        Assert.Equal(RecordChallengeRecoveryStatuses.Approved, (await w.StateAsync(w.W.Owner)).RecoveryRequest!.RecoveryStatusName);

        // Only the requester completes it, once, without the old passphrase; every unlock and counter is reset.
        w.W.Store.RecordChallengeAttempts.Add(new RecordChallengeAttempt { RecordChallengeAttemptId = Guid.CreateVersion7(), OrganizationId = w.W.Org, FormRecordId = w.Record, AttemptScopeName = RecordChallengeAttemptScopes.Record, FailedAttemptCount = 7 });
        var completed = await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret, recovery: request.RecordChallengeRecoveryRequestId);
        Assert.Equal(2, completed.ChallengePolicyVersion);
        Assert.All(w.W.Store.RecordUnlocks, u => Assert.Equal(RecordUnlockRevocationReasons.RecoveryCompleted, u.UnlockRevocationReason));
        Assert.All(w.W.Store.RecordChallengeAttempts, a => Assert.Equal(0, a.FailedAttemptCount));
        Assert.Equal(RecordChallengeRecoveryStatuses.Completed, Assert.Single(w.W.Store.RecordChallengeRecoveryRequests).RecoveryStatusName);
        Assert.Contains(w.W.Store.Journal, j => j.JournalEventKind == RecordChallengeJournalKinds.RecoveryCompleted);
        Assert.All(w.W.Store.Journal, j => Assert.DoesNotContain(Reason, j.JournalEventBodyJson, StringComparison.Ordinal));
        Assert.Equal(RecordChallengeErrorCodes.RecoveryConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, Secret, recovery: request.RecordChallengeRecoveryRequestId))).ErrorCode);
        Assert.NotNull(await w.VerifyAsync(w.W.Owner, OtherSecret));
    }

    [Fact]
    public async Task RecoveryRequestsExpireAndApprovalsCloseAfterThirtyMinutesAndTheRequesterMayWithdraw()
    {
        using var w = new World();
        w.W.Allow(ResourceTypeNames.Organization, w.W.Org, "administer_security", w.Approver); // a security administrator approves too
        w.W.Deny(ResourceTypeNames.Organization, w.W.Org, "manage_configuration", w.Approver);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);

        var first = await w.RequestAsync(w.W.Owner);
        w.Clock.Advance(RecordChallengeRecoveryService.RequestLifetime);
        Assert.Equal(RecordChallengeRecoveryStatuses.Expired, Assert.Single((await w.Recovery.ListAsync(w.Actor(w.Approver), w.W.Org, RecordChallengeRecoveryStatuses.Expired, Guid.CreateVersion7(), Ct)).Items).RecoveryStatusName);
        Assert.Equal(RecordChallengeErrorCodes.RecoveryConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.ApproveAsync(w.Actor(w.Approver), first.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct))).ErrorCode);

        // An expired request does not block a new one; an approval unused for 30 minutes cannot be completed.
        var second = await w.RequestAsync(w.W.Owner);
        await w.Recovery.ApproveAsync(w.Actor(w.Approver), second.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct);
        w.Clock.Advance(RecordChallengeRecoveryService.CompletionWindow + TimeSpan.FromSeconds(1));
        Assert.Equal(RecordChallengeErrorCodes.RecoveryConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret, recovery: second.RecordChallengeRecoveryRequestId))).ErrorCode);
        Assert.Equal(1, Assert.Single(w.W.Store.RecordChallenges).ChallengePolicyVersion);

        // Withdraw: the requester only (others get the concealing 404).
        var third = await w.RequestAsync(w.W.Owner);
        Assert.Equal(404, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.WithdrawAsync(w.Actor(w.Approver), third.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org), Key(), Guid.CreateVersion7(), Ct))).HttpStatusCode);
        Assert.Equal(RecordChallengeRecoveryStatuses.Withdrawn, (await w.Recovery.WithdrawAsync(w.Actor(w.W.Owner), third.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org), Key(), Guid.CreateVersion7(), Ct)).RecoveryStatusName);
        // Someone else's recovery id never completes the caller's rotation.
        var fourth = await w.RequestAsync(w.W.Owner);
        await w.Recovery.ApproveAsync(w.Actor(w.Approver), fourth.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct);
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "transfer_ownership", w.W.Reader);
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "discover", w.W.Reader);
        Assert.Equal(RecordChallengeErrorCodes.RecoveryNotAllowed, (await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Reader, RecordChallengeActions.Rotate, OtherSecret, recovery: fourth.RecordChallengeRecoveryRequestId))).ErrorCode);
    }

    [Fact]
    public async Task C17AFrozenOrganizationRefusesPolicyChangesAndRecoveryRequestsAndDecisions()
    {
        using var w = new World();
        w.W.Allow(ResourceTypeNames.Organization, w.W.Org, "manage_configuration", w.W.Owner);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var open = await w.RequestAsync(w.W.Owner); // requested before the freeze
        var journal = w.W.Store.Journal.Count;
        w.W.State.OrganizationWriteFenceEnabled = true; // the offboarding freeze of this organization

        static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAsync<AuthorityException>(action)).ErrorCode;
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await Refused(() => w.SetFormAsync(w.Designer, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing)));
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await Refused(() => w.SetOrganizationAsync(w.W.Owner, RecordChallengeRequirements.Required, RecordDiscoveryModes.AuthorizedListing)));
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await Refused(() => w.RequestAsync(w.W.Owner)));
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await Refused(() => w.Recovery.ApproveAsync(w.Actor(w.Approver), open.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await Refused(() => w.Recovery.RejectAsync(w.Actor(w.Approver), open.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(journal, w.W.Store.Journal.Count); // nothing journaled while frozen

        // Once the fence is released the request is decided as before (the frozen attempts left it untouched).
        w.W.State.OrganizationWriteFenceEnabled = false;
        Assert.Equal(RecordChallengeRecoveryStatuses.Approved, (await w.Recovery.ApproveAsync(w.Actor(w.Approver), open.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct)).RecoveryStatusName);
    }

    // ---- AI review corrections ----

    [Fact]
    public async Task AnApprovedRecoveryCanBeWithdrawnUnusedAndEveryStoredRowSatisfiesTheDatabaseRules()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var request = await w.RequestAsync(w.W.Owner);
        await w.Recovery.ApproveAsync(w.Actor(w.Approver), request.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp), Key(), Guid.CreateVersion7(), Ct);

        var withdrawn = await w.Recovery.WithdrawAsync(w.Actor(w.W.Owner), request.RecordChallengeRecoveryRequestId, new DecideRecordChallengeRecoveryRequest(w.W.Org), Key(), Guid.CreateVersion7(), Ct);

        Assert.Equal(RecordChallengeRecoveryStatuses.Withdrawn, withdrawn.RecoveryStatusName);
        var stored = Assert.Single(w.W.Store.RecordChallengeRecoveryRequests);
        Assert.NotNull(stored.RecoveryCompletionDeadline); // the decision stays as recorded
        Assert.True(RecordChallengeRecoveryRules.IsConsistent(stored));
        // The approval can no longer be used.
        Assert.Equal(RecordChallengeErrorCodes.RecoveryConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret, recovery: request.RecordChallengeRecoveryRequestId))).ErrorCode);
    }

    [Fact]
    public void TheDomainMirrorsTheStoredTransitionAndRowRules()
    {
        var all = new[] { "Requested", "Approved", "Rejected", "Withdrawn", "Expired", "Completed" };
        var allowed = new HashSet<(string, string)> { ("Requested", "Approved"), ("Requested", "Rejected"), ("Requested", "Withdrawn"), ("Requested", "Expired"), ("Approved", "Completed"), ("Approved", "Withdrawn"), ("Approved", "Expired") };
        foreach (var from in all)
        {
            foreach (var to in all.Where(t => t != from))
            {
                Assert.Equal(allowed.Contains((from, to)), RecordChallengeRecoveryRules.AllowedTransitions.Contains((from, to)));
            }
        }

        var requester = Guid.CreateVersion7();
        RecordChallengeRecoveryRequest Row(string status, Guid? decidedBy = null, bool deadline = false, bool completed = false) => new()
        {
            RecordChallengeRecoveryRequestId = Guid.CreateVersion7(), RequestedByUserId = requester, RecoveryRequestReason = Reason, RecoveryRequestedOn = DateTimeOffset.UnixEpoch,
            RecoveryRequestExpiresOn = DateTimeOffset.UnixEpoch.AddDays(1), RecoveryStatusName = status, DecidedByUserId = decidedBy, RecoveryDecidedOn = decidedBy is null ? null : DateTimeOffset.UnixEpoch,
            RecoveryCompletionDeadline = deadline ? DateTimeOffset.UnixEpoch.AddMinutes(30) : null, RecoveryCompletedOn = completed ? DateTimeOffset.UnixEpoch.AddMinutes(5) : null,
        };
        var approver = Guid.CreateVersion7();
        Assert.True(RecordChallengeRecoveryRules.IsConsistent(Row("Withdrawn", approver, deadline: true))); // M-2
        Assert.True(RecordChallengeRecoveryRules.IsConsistent(Row("Expired", approver, deadline: true)));
        Assert.True(RecordChallengeRecoveryRules.IsConsistent(Row("Completed", approver, deadline: true, completed: true)));
        Assert.False(RecordChallengeRecoveryRules.IsConsistent(Row("Approved", requester, deadline: true))); // self-approval
        Assert.False(RecordChallengeRecoveryRules.IsConsistent(Row("Approved", approver)));                   // no deadline
        Assert.False(RecordChallengeRecoveryRules.IsConsistent(Row("Rejected", approver, deadline: true)));   // a rejection has no window
        Assert.False(RecordChallengeRecoveryRules.IsConsistent(Row("Completed", approver, deadline: true)));   // no completion time
        Assert.False(RecordChallengeRecoveryRules.IsConsistent(Row("Rejected")));                              // a decision without a decider
        Assert.Throws<InvalidOperationException>(() => RecordChallengeRecoveryRules.Require(Row("Approved", approver, deadline: true), "Rejected"));

        // The migration and the EF model carry exactly these rules.
        var migration = File.ReadAllText(Directory.EnumerateFiles(RepositoryRoot("src", "authority", "AuthorizationAuthority.Infrastructure", "Persistence", "Migrations"), "*_AuthorityC15bRecordSecurityPolicies.cs").Single());
        Assert.Contains(RecordChallengeRecoveryRules.DecisionCheckSql.Replace("\"", "\\\"", StringComparison.Ordinal), migration, StringComparison.Ordinal);
        Assert.Contains("(OLD.recovery_status_name = 'Requested' AND NEW.recovery_status_name IN ('Approved', 'Rejected', 'Withdrawn', 'Expired'))", migration, StringComparison.Ordinal);
        Assert.Contains("(OLD.recovery_status_name = 'Approved' AND NEW.recovery_status_name IN ('Completed', 'Withdrawn', 'Expired'))", migration, StringComparison.Ordinal);
        Assert.Contains("filter: \"" + RecordChallengeRecoveryRules.OpenRequestFilterSql + "\"", migration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecoveryCommandsReplayUnderTheirIdempotencyKeyAndReasonsCountCodePoints()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var emoji = string.Concat(Enumerable.Repeat("\U0001F512", 9)); // 18 UTF-16 units, 9 code points
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, (await Assert.ThrowsAsync<AuthorityException>(() => w.RequestAsync(w.W.Owner, emoji))).ErrorCode);

        var first = await w.RequestAsync(w.W.Owner, key: "request-key");
        var again = await w.RequestAsync(w.W.Owner, key: "request-key");
        Assert.Equal(first.RecordChallengeRecoveryRequestId, again.RecordChallengeRecoveryRequestId);
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.RequestAsync(w.W.Owner, "another reason for the request", "request-key"))).ErrorCode);
        Assert.Single(w.W.Store.RecordChallengeRecoveryRequests);

        var decide = new DecideRecordChallengeRecoveryRequest(w.W.Org, StepUp);
        var approved = await w.Recovery.ApproveAsync(w.Actor(w.Approver), first.RecordChallengeRecoveryRequestId, decide, "approve-key", Guid.CreateVersion7(), Ct);
        var retried = await w.Recovery.ApproveAsync(w.Actor(w.Approver), first.RecordChallengeRecoveryRequestId, decide, "approve-key", Guid.CreateVersion7(), Ct);
        Assert.Equal((RecordChallengeRecoveryStatuses.Approved, approved.RecoveryCompletionDeadline), (retried.RecoveryStatusName, retried.RecoveryCompletionDeadline));
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, (await Assert.ThrowsAsync<AuthorityException>(() => w.Recovery.RejectAsync(w.Actor(w.Approver), first.RecordChallengeRecoveryRequestId, decide, "approve-key", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(1, w.W.Store.Journal.Count(j => j.JournalEventKind == RecordChallengeJournalKinds.RecoveryApproved));
    }

    [Fact]
    public async Task OwnersAndManagersSeeOnlyTheLockPromptForAConcealedLockedRecordUntilTheyUnlockIt()
    {
        using var w = new World();
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "manage_access", w.W.Owner);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.ManageAccess)).Allowed); // listing mode: unchanged

        await w.SetFormAsync(w.Designer, RecordChallengeRequirements.Optional, RecordDiscoveryModes.Concealed);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.ManageAccess)).DenialReasonCode);
        var history = new RecordSecurityHistoryService(w.W.Store, w.Clock);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => history.GetAsync(w.Actor(w.W.Owner), w.W.Org, w.Record, ownershipView: true, Ct))).ErrorCode);

        await w.VerifyAsync(w.W.Owner, Secret);
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.ManageAccess)).Allowed);
        Assert.Equal(w.Record, (await history.GetAsync(w.Actor(w.W.Owner), w.W.Org, w.Record, ownershipView: true, Ct)).FormRecordId);
    }

    [Fact]
    public async Task TheStateNamesTheCallersUnlockOfTheRecordsOwnPassphrase()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record).FormRecordId;
        w.W.Allow(ResourceTypeNames.FormRecord, child, "transfer_ownership", w.W.Owner);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.Service.ConfigureAsync(w.Actor(w.W.Owner), child, new ConfigureRecordChallengeRequest(w.W.Org, RecordChallengeActions.Enable, OtherSecret, null, null, StepUp), Key(), Guid.CreateVersion7(), Ct);
        await w.Service.VerifyAsync(w.Actor(w.W.Owner), child, new VerifyRecordChallengeRequest(w.W.Org, OtherSecret), Guid.CreateVersion7(), Ct); // the child's own level only

        var state = await w.Service.GetStateAsync(w.Actor(w.W.Owner), w.W.Org, child, Guid.CreateVersion7(), Ct);

        Assert.Null(state.CallerUnlockExpiresOn);     // the parent still locks the content
        Assert.NotNull(state.CallerOwnUnlockExpiresOn); // but the child's own passphrase may be changed (OD-AI-4)
        await w.Service.ConfigureAsync(w.Actor(w.W.Owner), child, new ConfigureRecordChallengeRequest(w.W.Org, RecordChallengeActions.Rotate, Secret, null, null, StepUp), Key(), Guid.CreateVersion7(), Ct);
    }

    [Fact]
    public void EveryAuthorityDiscoverEnumerationAppliesTheConcealedFilter()
    {
        // Review M-1: every Authority surface that enumerates the caller's discoverable records omits Concealed locked ones.
        var application = RepositoryRoot("src", "authority", "AuthorizationAuthority.Application");
        var enumerating = Directory.EnumerateFiles(application, "*.cs", SearchOption.AllDirectories)
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"LookupResourcesAsync\([^;]*ResourceTypeNames\.FormRecord,\s*(""discover""|Discover\b)"))
            .ToList();
        Assert.Contains(enumerating, f => f.EndsWith("IndexedSearchService.RecordList.cs", StringComparison.Ordinal));
        Assert.True(enumerating.Count >= 5, string.Join(", ", enumerating));
        Assert.All(enumerating, f => Assert.Contains("ConcealedLocked", File.ReadAllText(f), StringComparison.Ordinal));
    }

    private static string RepositoryRoot(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory?.FullName ?? throw new InvalidOperationException("repository root not found"), .. parts]);
    }

    private const string Reason = "I lost the passphrase of this record";

    private static string Key() => "k-" + Guid.CreateVersion7().ToString("N");

    private static VerifiedActor Actor(Guid user) => ExportWorld.Actor(user);

    private static AuthorityRelationshipEdge Edge(Guid organizationId, string type, Guid id, string relation, string subjectType, Guid subject) => new()
    {
        AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = organizationId, ResourceTypeName = type, ResourceEntityId = id, RelationshipName = relation, SubjectTypeName = subjectType, SubjectEntityId = subject,
    };

    private sealed class World : IDisposable
    {
        public World()
        {
            Facts = W.AddRecord(W.FormA);
            Record = Facts.FormRecordId;
            W.Allow(ResourceTypeNames.FormRecord, Record, "transfer_ownership", W.Owner);
            W.Store.Edges.Add(Edge(W.Org, ResourceTypeNames.FormRecord, Record, "owner", ResourceTypeNames.User, W.Owner));
            W.AddUser(W.Org, Designer);
            W.AddUser(W.Org, Approver);
            W.Allow(ResourceTypeNames.FormDefinition, W.FormA, "design", Designer);
            W.Allow(ResourceTypeNames.Organization, W.Org, "manage_configuration", W.Owner);
            W.Allow(ResourceTypeNames.Organization, W.Org, "manage_configuration", Approver);
        }

        public ExportWorld W { get; } = new();

        public Guid Designer { get; } = Guid.CreateVersion7();

        public Guid Approver { get; } = Guid.CreateVersion7();

        public ManualClock Clock { get; } = new(DateTimeOffset.UtcNow);

        public ExportWorld.RecordFacts Facts { get; }

        public Guid Record { get; }

        private readonly RecordChallengeHashingLimiter hashing = new(new RecordChallengeOptions { VerifyRequestsPerMinute = 120 });

        public PermissionCheckService Permissions => new(W.Store, W.Verifier);

        public RecordChallengeService Service => new(W.Store, Permissions, W.StepUp, new FastHasher(), hashing, new UnlimitedVerifyRate(), Clock);

        public RecordSecurityPolicyService Policies => new(W.Store, Permissions, W.StepUp, Clock);

        public RecordChallengeRecoveryService Recovery => new(W.Store, Permissions, W.StepUp, Clock);

        public VerifiedActor Actor(Guid user, string? session = null) => ExportWorld.Actor(user) with { DelegatedSessionDigestBase64 = session ?? W.SessionOf(user) };

        public Task<FormRecordSecurityPolicyState> SetFormAsync(Guid user, string requirement, string discovery, long? expected = null, string? key = null, string? stepUp = StepUp) =>
            Policies.UpdateFormPolicyAsync(Actor(user), W.FormA, new UpdateRecordSecurityPolicyRequest(W.Org, requirement, discovery, expected, stepUp), key ?? "k-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);

        public Task<OrganizationRecordSecurityPolicyState> SetOrganizationAsync(Guid user, string requirement, string discovery) =>
            Policies.UpdateOrganizationPolicyAsync(Actor(user), new UpdateRecordSecurityPolicyRequest(W.Org, requirement, discovery, null, StepUp), "k-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);

        public Task<RecordChallengeState> ConfigureAsync(Guid user, string action, string? secret, Guid? recovery = null) =>
            Service.ConfigureAsync(Actor(user), Record, new ConfigureRecordChallengeRequest(W.Org, action, secret, null, null, StepUp, recovery), "key-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);

        public Task<RecordUnlockResult> VerifyAsync(Guid user, string secret) => Service.VerifyAsync(Actor(user), Record, new VerifyRecordChallengeRequest(W.Org, secret), Guid.CreateVersion7(), Ct);

        public Task<RecordChallengeState> StateAsync(Guid user) => Service.GetStateAsync(Actor(user), W.Org, Record, Guid.CreateVersion7(), Ct);

        public Task<RecordChallengeRecoveryRequestState> RequestAsync(Guid user, string reason = Reason, string? key = null) =>
            Recovery.RequestAsync(Actor(user), Record, new CreateRecordChallengeRecoveryRequest(W.Org, reason), key ?? Key(), Guid.CreateVersion7(), Ct);

        public Task<PermissionDecision> CheckAsync(Guid user, ResourceKind kind, Guid id, RequestedAction action, string? session = null) =>
            Permissions.CheckAsync(session == string.Empty ? ExportWorld.Actor(user) : Actor(user, session), new PermissionCheckRequest(W.Org, new ResourceRef(kind, id), action), Guid.CreateVersion7(), Ct);

        public async Task<IReadOnlyList<Guid>> DiscoverAsync(Guid user, string? session = null) =>
            (await Permissions.DiscoverAsync(Actor(user, session), new DiscoverRecordsRequest(W.Org, 250), Ct)).FormRecordIds;

        public void Dispose()
        {
            hashing.Dispose();
            W.Dispose();
        }
    }

    private sealed class UnlimitedVerifyRate : IRecordChallengeVerifyRateLimiter
    {
        public bool TryAcquire(Guid organizationId, VerifiedActor actor) => true;
    }

    /// <summary>A fast stand-in for Argon2id (salted HMAC-SHA-256).</summary>
    private sealed class FastHasher : IChallengeSecretHasher
    {
        public int CurrentParametersVersion => 1;

        public ChallengeSecretHash Hash(string normalizedSecret)
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            return new ChallengeSecretHash(HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(normalizedSecret)), salt, 1);
        }

        public bool Verify(string normalizedSecret, byte[] secretHash, byte[] hashSalt, int parametersVersion) =>
            parametersVersion == 1 && CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(hashSalt, Encoding.UTF8.GetBytes(normalizedSecret)), secretHash);
    }
}
