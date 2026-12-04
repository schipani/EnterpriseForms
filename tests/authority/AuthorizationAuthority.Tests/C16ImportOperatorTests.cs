using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 (C13 WP-0 §18 R4, R14; OD-AI-10): two-person import operator approvals (role, step-up, the requester never decides, one open
/// approval, expiry, organization isolation) and the AbandonRecordRegistration transition (Authority facts only, terminal, idempotent,
/// resumption refused, import authorizations must have ended).
/// </summary>
public sealed class C16ImportOperatorTests
{
    private readonly ImportWorld world = new();

    private static CancellationToken Ct => ImportWorld.Ct;

    private const string Reason = "results never confirmed after an outage";

    private ImportOperatorApprovalService Approvals => new(world.Store, world.Clock, world.StepUp);

    private RequestImportOperatorApprovalRequest Release(Guid? job = null, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence, string reason = Reason) =>
        new(world.Org, ImportOperatorActions.ReleaseImportSourceKeys, job ?? Guid.CreateVersion7(), null, reason, stepUp);

    private DecideImportOperatorApprovalRequest Decide(Guid? organization = null, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence) => new(organization ?? world.Org, stepUp);

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<AuthorityException>(action)).ErrorCode;

    [Fact]
    public async Task ADifferentOperatorWithStepUpMustApproveAndOnlyTheRequesterOrApproverCompletes()
    {
        var requested = await Approvals.RequestAsync(ImportWorld.Actor(world.Administrator), Release(), Guid.CreateVersion7(), Ct);
        Assert.Equal(ImportOperatorApprovalStates.Requested, requested.ApprovalStatusName);
        Assert.True(requested.IsCallerRequester);

        // The two-person rule: the requester can never decide, with or without step-up.
        Assert.Equal(ImportErrorCodes.OperatorApprovalNotAllowed, await RefusedAsync(() => Approvals.ApproveAsync(ImportWorld.Actor(world.Administrator), requested.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, await RefusedAsync(() => Approvals.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, Decide(stepUp: null), Guid.CreateVersion7(), Ct)));
        // Neither the importer nor a designer is an operator.
        Assert.Equal(ImportErrorCodes.OperatorApprovalNotAllowed, await RefusedAsync(() => Approvals.ApproveAsync(ImportWorld.Actor(world.Importer), requested.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct)));

        var approved = await Approvals.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct);
        Assert.Equal(ImportOperatorApprovalStates.Approved, approved.ApprovalStatusName);
        Assert.Equal(world.OrganizationOwner, approved.DecidedByUserId);
        Assert.Equal(ImportErrorCodes.OperatorApprovalConflict, await RefusedAsync(() => Approvals.RejectAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(ImportErrorCodes.OperatorApprovalNotAllowed, await RefusedAsync(() => Approvals.RejectAsync(ImportWorld.Actor(world.Designer), requested.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct)));

        // A rotation count on a release is refused; the release count completes it once (idempotent replay).
        Assert.Equal(ImportErrorCodes.OperatorApprovalInvalid, await RefusedAsync(() => Approvals.CompleteAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, new CompleteImportOperatorApprovalRequest(world.Org, 2, null), Guid.CreateVersion7(), Ct)));
        var completed = await Approvals.CompleteAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, new CompleteImportOperatorApprovalRequest(world.Org, null, 3), Guid.CreateVersion7(), Ct);
        Assert.Equal(ImportOperatorApprovalStates.Completed, completed.ApprovalStatusName);
        Assert.Equal(3, completed.ReleasedLedgerEntryCount);
        Assert.Equal(ImportOperatorApprovalStates.Completed, (await Approvals.CompleteAsync(ImportWorld.Actor(world.Administrator), requested.ImportOperatorApprovalId, new CompleteImportOperatorApprovalRequest(world.Org, null, 3), Guid.CreateVersion7(), Ct)).ApprovalStatusName);

        foreach (var kind in new[] { ImportOperatorJournalKinds.Requested, ImportOperatorJournalKinds.Approved, ImportOperatorJournalKinds.Completed })
        {
            var entry = Assert.Single(world.Store.Journal, e => e.JournalEventKind == kind);
            Assert.DoesNotContain(Reason, entry.JournalEventBodyJson, StringComparison.Ordinal); // never the reason text
        }

        Assert.Equal(7, world.State.AuthorizationRevision); // approvals are evidence, never security commands
    }

    [Fact]
    public async Task ARotationCompletesOnlyWithTheExpectedVersionPlusOneAndTheApproverIsMarkedAsDecider()
    {
        var requested = await Approvals.RequestAsync(ImportWorld.Actor(world.Administrator),
            new RequestImportOperatorApprovalRequest(world.Org, ImportOperatorActions.RotateImportDuplicateMacKey, null, 1, Reason, HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct);
        Assert.False(requested.IsCallerDecider);
        var approved = await Approvals.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct);
        Assert.True(approved.IsCallerDecider);
        Assert.False(approved.IsCallerRequester);

        // C16-AIR-10: any other reported version would journal evidence that misstates the key created.
        foreach (var wrong in new[] { 1, 3 })
        {
            Assert.Equal(ImportErrorCodes.OperatorApprovalInvalid, await RefusedAsync(() => Approvals.CompleteAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, new CompleteImportOperatorApprovalRequest(world.Org, wrong, null), Guid.CreateVersion7(), Ct)));
        }

        var completed = await Approvals.CompleteAsync(ImportWorld.Actor(world.OrganizationOwner), requested.ImportOperatorApprovalId, new CompleteImportOperatorApprovalRequest(world.Org, 2, null), Guid.CreateVersion7(), Ct);
        Assert.Equal(2, completed.CompletedMacKeyVersion);
    }

    [Fact]
    public async Task OnlyOperatorsWithStepUpAndAReasonMayRequest()
    {
        Assert.Equal(ImportErrorCodes.OperatorApprovalNotAllowed, await RefusedAsync(() => Approvals.RequestAsync(ImportWorld.Actor(world.Importer), Release(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(ImportErrorCodes.OperatorApprovalNotAllowed, await RefusedAsync(() => Approvals.RequestAsync(ImportWorld.Actor(world.Designer), Release(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, await RefusedAsync(() => Approvals.RequestAsync(ImportWorld.Actor(world.Administrator), Release(stepUp: null), Guid.CreateVersion7(), Ct)));
        Assert.Equal(ImportErrorCodes.OperatorApprovalInvalid, await RefusedAsync(() => Approvals.RequestAsync(ImportWorld.Actor(world.Administrator), Release(reason: "short"), Guid.CreateVersion7(), Ct)));
        Assert.Equal(ImportErrorCodes.OperatorApprovalInvalid, await RefusedAsync(() => Approvals.RequestAsync(ImportWorld.Actor(world.Administrator),
            new RequestImportOperatorApprovalRequest(world.Org, ImportOperatorActions.RotateImportDuplicateMacKey, Guid.CreateVersion7(), 1, Reason, HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct)));
        Assert.Empty(world.Store.ImportOperatorApprovals);
    }

    [Fact]
    public async Task OneOpenApprovalPerActionAndAnExpiredOneCanNoLongerBeDecided()
    {
        var job = Guid.CreateVersion7();
        var first = await Approvals.RequestAsync(ImportWorld.Actor(world.Administrator), Release(job), Guid.CreateVersion7(), Ct);
        Assert.Equal(ImportErrorCodes.OperatorApprovalConflict, await RefusedAsync(() => Approvals.RequestAsync(ImportWorld.Actor(world.OrganizationOwner), Release(job), Guid.CreateVersion7(), Ct)));

        world.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(ImportErrorCodes.OperatorApprovalConflict, await RefusedAsync(() => Approvals.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), first.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(ImportOperatorApprovalStates.Expired, (await Approvals.GetAsync(ImportWorld.Actor(world.OrganizationOwner), first.ImportOperatorApprovalId, world.Org, Guid.CreateVersion7(), Ct)).ApprovalStatusName);

        // After the expiry a new request for the same job is possible; the expired one is recorded as such.
        await Approvals.RequestAsync(ImportWorld.Actor(world.OrganizationOwner), Release(job), Guid.CreateVersion7(), Ct);
        Assert.Equal(ImportOperatorApprovalStates.Expired, world.Store.ImportOperatorApprovals.Single(a => a.ImportOperatorApprovalId == first.ImportOperatorApprovalId).ApprovalStatusName);
    }

    [Fact]
    public async Task AnotherOrganizationsOperatorNeitherSeesNorDecidesTheApproval()
    {
        var foreign = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, foreign);
        world.Store.Edges.Add(new AuthorityRelationshipEdge
        {
            AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = world.OtherOrg, ResourceTypeName = ResourceTypeNames.Organization, ResourceEntityId = world.OtherOrg,
            RelationshipName = OrganizationRoleNames.SystemAdministrator, SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = foreign, SubjectRelationName = string.Empty,
        });
        var requested = await Approvals.RequestAsync(ImportWorld.Actor(world.Administrator), Release(), Guid.CreateVersion7(), Ct);

        Assert.Equal(ImportErrorCodes.OperatorApprovalNotFound, await RefusedAsync(() => Approvals.GetAsync(ImportWorld.Actor(foreign), requested.ImportOperatorApprovalId, world.OtherOrg, Guid.CreateVersion7(), Ct)));
        Assert.Equal(ImportErrorCodes.OperatorApprovalNotFound, await RefusedAsync(() => Approvals.ApproveAsync(ImportWorld.Actor(foreign), requested.ImportOperatorApprovalId, Decide(world.OtherOrg), Guid.CreateVersion7(), Ct)));
        Assert.Empty((await Approvals.ListAsync(ImportWorld.Actor(foreign), new ImportOperatorApprovalsQuery(world.OtherOrg, OpenOnly: false), Guid.CreateVersion7(), Ct)).Items);
        // Bound only in the other organization: the caller cannot act in this one.
        Assert.Equal(AuthorityErrorCodes.ActorNotBound, await RefusedAsync(() => Approvals.ApproveAsync(ImportWorld.Actor(foreign), requested.ImportOperatorApprovalId, Decide(), Guid.CreateVersion7(), Ct)));
        Assert.Equal(ImportOperatorApprovalStates.Requested, world.Store.ImportOperatorApprovals.Single().ApprovalStatusName);
    }

    // ------------------------------------------------------------------ AbandonRecordRegistration (OD-AI-10)

    private RecordRegistrationAbandonmentService Abandonment => new(world.Store, world.Clock, world.Options);

    private async Task<(Guid Job, Guid Record)> RegisteredImportAsync()
    {
        var approved = await world.ApproveAsync(world.Approval([world.Root(1, "r/1")]));
        var item = (await world.ItemsAsync(approved.ImportAuthorizationId, "r/1")).Single();
        await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(item)]);
        return (approved.ImportJobId, item.FormRecordId);
    }

    private Task<AbandonRecordRegistrationsResult> AbandonAsync(params Guid[] records) => Abandonment.AbandonAsync(new AbandonRecordRegistrationsRequest(world.Org, records), Guid.CreateVersion7(), Ct);

    [Fact]
    public async Task AnImportRegistrationIsAbandonedOnlyOnceItsAuthorizationEndedAndThenForGood()
    {
        world.Options.RegistrationAbandonmentMinimumAgeHours = 1;
        var (job, record) = await RegisteredImportAsync();

        Assert.Equal(RecordRegistrationAbandonmentService.Reasons.TooRecent, (await AbandonAsync(record)).Items.Single().ReasonCode);
        world.Clock.Advance(TimeSpan.FromHours(2));
        var live = (await AbandonAsync(record)).Items.Single();
        Assert.Equal(RecordRegistrationAbandonmentOutcomes.NotEligible, live.OutcomeName);
        Assert.Equal(RecordRegistrationAbandonmentService.Reasons.ImportAuthorizationLive, live.ReasonCode); // a live import may still resume

        await world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, null, job, "STOPPED"), Guid.CreateVersion7(), Ct);
        var before = world.State.AuthorizationRevision;
        var abandoned = (await AbandonAsync(record)).Items.Single();
        Assert.Equal(RecordRegistrationAbandonmentOutcomes.Abandoned, abandoned.OutcomeName);
        Assert.Equal(RecordRegistrationAbandonmentService.Reasons.ImportAuthorizationEnded, abandoned.ReasonCode);
        Assert.Equal(before + 1, world.State.AuthorizationRevision); // one journaled security command

        var resource = world.Store.Resources.Single(r => r.ResourceEntityId == record);
        Assert.Equal(ResourceLifecycleStates.Abandoned, resource.ResourceLifecycleState);
        Assert.DoesNotContain(world.Store.Edges, e => e.ResourceEntityId == record && e.RemovedBySecurityCommandId is null); // no owner: no permission, no slot
        var command = Assert.Single(world.Store.Commands, c => c.CommandKindName == SecurityCommandKinds.AbandonRecordRegistration);
        Assert.Equal(abandoned.SecurityCommandId, command.SecurityCommandId);
        Assert.Equal(record, command.TargetFormRecordId);
        Assert.Single(world.Store.Journal, e => e.JournalEventKind == RecordRegistrationAbandonmentService.AbandonedEventKind);

        // Idempotent: nothing more is recorded.
        Assert.Equal(RecordRegistrationAbandonmentOutcomes.AlreadyAbandoned, (await AbandonAsync(record)).Items.Single().OutcomeName);
        Assert.Single(world.Store.Commands, c => c.CommandKindName == SecurityCommandKinds.AbandonRecordRegistration);
        Assert.Equal(before + 1, world.State.AuthorizationRevision);
    }

    [Fact]
    public async Task UnknownAndOtherOrganizationsRecordsAreNeverAbandoned()
    {
        world.Options.RegistrationAbandonmentMinimumAgeHours = 1;
        var (job, record) = await RegisteredImportAsync();
        await world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, null, job, "STOPPED"), Guid.CreateVersion7(), Ct);
        world.Clock.Advance(TimeSpan.FromHours(2));

        var unknown = Guid.CreateVersion7();
        Assert.Equal(RecordRegistrationAbandonmentService.Reasons.NotRegistered, (await AbandonAsync(unknown)).Items.Single().ReasonCode);
        var foreign = await Abandonment.AbandonAsync(new AbandonRecordRegistrationsRequest(world.OtherOrg, [record]), Guid.CreateVersion7(), Ct);
        Assert.Equal(RecordRegistrationAbandonmentService.Reasons.NotRegistered, foreign.Items.Single().ReasonCode);
        Assert.Equal(ResourceLifecycleStates.Active, world.Store.Resources.Single(r => r.ResourceEntityId == record).ResourceLifecycleState);
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, (await Assert.ThrowsAsync<AuthorityException>(() => AbandonAsync(record, record))).ErrorCode);
    }

    [Fact]
    public async Task AResumedCreationOfAnAbandonedRegistrationIsRefusedAndRecordsWithContentAreKept()
    {
        var h = new ContentHistoryTests.Harness();
        var binding = h.Store.Bindings.Single(b => b.AuthorityUserId == h.Owner);
        var registered = new SecurityCommand
        {
            SecurityCommandId = Guid.CreateVersion7(), OrganizationId = h.Org, ActorIdentityBindingId = binding.IdentityBindingId, CommandKindName = SecurityCommandKinds.RegisterRecord,
            CommandIdempotencyKey = "record:test", CommandRequestDigest = new byte[32], CommandPayloadJson = "{}", CommandStateName = SecurityCommandStates.Effective,
        };
        h.Store.Commands.Add(registered);
        var resource = h.Store.Resources.Single(r => r.ResourceEntityId == h.Record);
        resource.RegisteredBySecurityCommandId = registered.SecurityCommandId;
        resource.ResourceRegisteredOn = DateTimeOffset.UtcNow.AddDays(-2);
        var service = new RecordRegistrationAbandonmentService(h.Store, TimeProvider.System, new ImportAuthorizationOptions());

        var abandoned = (await service.AbandonAsync(new AbandonRecordRegistrationsRequest(h.Org, [h.Record]), Guid.CreateVersion7(), Ct)).Items.Single();
        Assert.Equal(RecordRegistrationAbandonmentOutcomes.Abandoned, abandoned.OutcomeName);
        Assert.Equal(RecordRegistrationAbandonmentService.Reasons.StaleRegistration, abandoned.ReasonCode);

        // The projector and the archive caught up with the abandonment command.
        h.State.ProjectionAppliedRevision = h.State.AuthorizationRevision;
        h.State.ProjectionZedToken = "zed-" + h.State.AuthorizationRevision;
        foreach (var entry in h.Store.Journal)
        {
            entry.ArchiveDeliveryState = AuthorizationAuthority.Domain.Features.Journal.ArchiveDeliveryStates.Anchored;
        }

        // The same creation resumed: its content Prepare is refused for ever with the typed code.
        Assert.Equal(AuthorityErrorCodes.RecordRegistrationAbandoned, (await Assert.ThrowsAsync<AuthorityException>(() => h.WriteAsync("resumed"))).ErrorCode);

        // A record with accepted content is never abandoned.
        var kept = new ContentHistoryTests.Harness();
        await kept.WriteAsync("accepted");
        kept.Store.Resources.Single(r => r.ResourceEntityId == kept.Record).ResourceRegisteredOn = DateTimeOffset.UtcNow.AddDays(-2);
        var refused = (await new RecordRegistrationAbandonmentService(kept.Store, TimeProvider.System, new ImportAuthorizationOptions())
            .AbandonAsync(new AbandonRecordRegistrationsRequest(kept.Org, [kept.Record]), Guid.CreateVersion7(), Ct)).Items.Single();
        Assert.Equal(RecordRegistrationAbandonmentService.Reasons.HasContent, refused.ReasonCode);
        Assert.Equal(ResourceLifecycleStates.Active, kept.Store.Resources.Single(r => r.ResourceEntityId == kept.Record).ResourceLifecycleState);
    }
}
