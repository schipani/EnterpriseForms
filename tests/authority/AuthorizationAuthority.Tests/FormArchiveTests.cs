using System.Reflection;
using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 (OD-AI-7, incident C-74 item R3): form archive and unarchive at the Authority. Archive needs design on the form plus the
/// organization owner and step-up; an Archived form refuses every record registration (create, import approval and batches) with
/// <c>FORM_ARCHIVED</c> told only to a caller who may create, while design, reads of existing records and unarchive keep working.
/// </summary>
public sealed class FormArchiveTests
{
    private readonly ImportWorld world = new();

    public FormArchiveTests()
    {
        // The organization owner also designs FormA (archive needs both); the Designer designs FormA only (world default).
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormA, "designer", world.OrganizationOwner);
    }

    private AuthorityResource Form(Guid id) => world.Store.Resources.Single(r => r.OrganizationId == world.Org && r.ResourceEntityId == id && r.ResourceTypeName == ResourceTypeNames.FormDefinition);

    private SecurityCommandRequest Lifecycle(Guid form, bool archive, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence) =>
        new(world.Org, archive ? SecurityCommandKind.ArchiveFormDefinition : SecurityCommandKind.UnarchiveFormDefinition, new ResourceRef(ResourceKind.FormDefinition, form), world.State.AuthorizationRevision,
            JsonSerializer.SerializeToElement(new FormDefinitionLifecyclePayload(form, stepUp), CanonicalJson.Options), "retire the synthetic test form");

    private async Task<OperationStatus> SubmitAsync(Guid user, SecurityCommandRequest request)
    {
        var status = await world.Commands.SubmitAsync(ImportWorld.Actor(user), request, "c16-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), ImportWorld.Ct);
        world.Settle();
        return status;
    }

    private async Task<AuthorityException> RefusedAsync(Guid user, SecurityCommandRequest request, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(() => SubmitAsync(user, request));
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    private SecurityCommandRequest RegisterRecordRequest(Guid form)
    {
        var record = Guid.CreateVersion7();
        return new(world.Org, SecurityCommandKind.RegisterRecord, new ResourceRef(ResourceKind.FormRecord, record), world.State.AuthorizationRevision,
            JsonSerializer.SerializeToElement(new RegisterRecordPayload(record, form), CanonicalJson.Options));
    }

    [Fact]
    public async Task TheOwnerWhoDesignsTheFormArchivesItWithStepUpAndTheJournalKeepsNoEvidence()
    {
        var before = world.State.AuthorizationRevision;
        var status = await SubmitAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: true));
        Assert.Equal(ResourceLifecycleStates.Archived, Form(world.FormA).ResourceLifecycleState);
        Assert.Equal(before + 1, world.State.AuthorizationRevision);
        var command = world.Store.Commands.Single(c => c.SecurityCommandId == status.CommandId);
        Assert.Equal(nameof(SecurityCommandKind.ArchiveFormDefinition), command.CommandKindName);
        Assert.DoesNotContain(HumanCommandStepUpGate.SyntheticStepUpEvidence, command.CommandPayloadJson, StringComparison.Ordinal); // stripped (null), as for exporters
        Assert.Contains(world.FormA.ToString("D"), command.CommandPayloadJson, StringComparison.Ordinal);
        Assert.Equal(ResourceLifecycleStates.Active, Form(world.FormB).ResourceLifecycleState); // only the named form

        // C16-AIR-16: the committed journal body carries the registry transition, so a replay or rebuild restores Archived, never Active.
        var entry = world.Store.Journal.Single(e => e.SecurityCommandId == status.CommandId && e.JournalEventKind == "SecurityCommandCommitted");
        using var body = System.Text.Json.JsonDocument.Parse(entry.JournalEventBodyJson);
        var payload = body.RootElement.GetProperty("body").GetProperty("normalized_payload");
        Assert.Equal(ResourceLifecycleStates.Active, payload.GetProperty("previous_resource_lifecycle_state").GetString());
        Assert.Equal(ResourceLifecycleStates.Archived, payload.GetProperty("resource_lifecycle_state").GetString());
        Assert.Equal(world.FormA, payload.GetProperty("form_definition_id").GetGuid());
    }

    [Fact]
    public async Task ADesignOnlyCallerAnOwnerWithoutDesignAndAMissingStepUpAreRefusedAndNothingChanges()
    {
        await RefusedAsync(world.Designer, Lifecycle(world.FormA, archive: true), AuthorityErrorCodes.Forbidden); // design, not owner
        await RefusedAsync(world.OrganizationOwner, Lifecycle(world.FormB, archive: true), AuthorityErrorCodes.Forbidden); // owner, no design on FormB
        await RefusedAsync(world.Importer, Lifecycle(world.FormA, archive: true), AuthorityErrorCodes.Forbidden); // a form user
        await RefusedAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: true, stepUp: null), AuthorityErrorCodes.StepUpRequired);
        Assert.Equal(ResourceLifecycleStates.Active, Form(world.FormA).ResourceLifecycleState);
        Assert.Equal(ResourceLifecycleStates.Active, Form(world.FormB).ResourceLifecycleState);
        Assert.All(world.Store.Commands, c => Assert.Equal(SecurityCommandStates.Rejected, c.CommandStateName));
        Assert.All(world.Store.Commands, c => Assert.Equal("{}", c.CommandPayloadJson)); // refused: no untrusted step-up evidence kept
    }

    [Fact]
    public async Task AnArchivedFormRefusesRecordRegistrationUntilItIsUnarchived()
    {
        await SubmitAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: true));
        var refused = await RefusedAsync(world.Importer, RegisterRecordRequest(world.FormA), AuthorityErrorCodes.FormArchived);
        Assert.Equal(409, refused.HttpStatusCode);
        Assert.DoesNotContain(world.Store.Resources, r => r.ResourceTypeName == ResourceTypeNames.FormRecord);

        // A caller who could never create records on the form learns nothing about its state.
        await RefusedAsync(world.Designer, RegisterRecordRequest(world.FormA), AuthorityErrorCodes.Forbidden);

        await RefusedAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: true), AuthorityErrorCodes.FormLifecycleUnchanged);
        await SubmitAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: false));
        Assert.Equal(ResourceLifecycleStates.Active, Form(world.FormA).ResourceLifecycleState);
        await SubmitAsync(world.Importer, RegisterRecordRequest(world.FormA));
        Assert.Single(world.Store.Resources, r => r.ResourceTypeName == ResourceTypeNames.FormRecord && r.ParentResourceEntityId == world.FormA);
        await RefusedAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: false), AuthorityErrorCodes.FormLifecycleUnchanged);
    }

    [Fact]
    public async Task AnArchivedFormRefusesImportsAtThePermissionCheckAndAtApproval()
    {
        await SubmitAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: true));
        var check = await Assert.ThrowsAsync<AuthorityException>(() => world.Service.CheckPermissionAsync(ImportWorld.Actor(world.Importer), new CheckImportPermissionRequest(world.Org, [world.FormA]), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(AuthorityErrorCodes.FormArchived, check.ErrorCode);
        // Without the import permission the answer stays the undisclosing permission refusal.
        var other = await Assert.ThrowsAsync<AuthorityException>(() => world.Service.CheckPermissionAsync(ImportWorld.Actor(world.Other), new CheckImportPermissionRequest(world.Org, [world.FormA]), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportErrorCodes.PermissionRequired, other.ErrorCode);
        var approval = await Assert.ThrowsAsync<AuthorityException>(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")])));
        Assert.Equal(AuthorityErrorCodes.FormArchived, approval.ErrorCode);
    }

    [Fact]
    public async Task AFormOfAnotherOrganizationCannotBeArchived()
    {
        var foreign = Guid.CreateVersion7();
        world.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = world.OtherOrg, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = foreign, ResourceLifecycleState = ResourceLifecycleStates.Active });
        await RefusedAsync(world.OrganizationOwner, Lifecycle(foreign, archive: true), AuthorityErrorCodes.ResourceNotRegistered);
        Assert.Equal(ResourceLifecycleStates.Active, world.Store.Resources.Single(r => r.ResourceEntityId == foreign).ResourceLifecycleState);
    }

    [Fact]
    public async Task PermissionChecksKeepDesignAndRecordReadsAndDenyOnlyCreateRecordOnAnArchivedForm()
    {
        await SubmitAsync(world.OrganizationOwner, Lifecycle(world.FormA, archive: true));
        var record = Guid.CreateVersion7();
        world.AddResource(ResourceTypeNames.FormRecord, record, world.FormA); // an existing record of the form stays Active
        var proxy = DispatchProxy.Create<ISpiceDbProjection, ShareAccessExpiryTests.SpiceDb>();
        var spice = (ShareAccessExpiryTests.SpiceDb)(object)proxy;
        spice.Markers = _ => TestProjection.MarkerFor(world.State);
        spice.Grants = c => c.SubjectId == world.Importer.ToString("D") || (c.SubjectId == world.Designer.ToString("D") && c.Permission == "design");
        var transition = new ProjectionMarkerTransitionState();
        transition.MarkCompleted();
        var service = new PermissionCheckService(world.Store, new ProjectionIntegrityVerifier(world.Store, proxy, transition, new TestProjection.RecordingAlerts(), new ProjectionIntegrityMetrics(), TimeProvider.System));
        PermissionCheckRequest Check(ResourceKind kind, Guid id, RequestedAction action) => new(world.Org, new ResourceRef(kind, id), action);

        var importer = await service.CheckBatchAsync(ImportWorld.Actor(world.Importer),
            [Check(ResourceKind.FormDefinition, world.FormA, RequestedAction.CreateRecord), Check(ResourceKind.FormRecord, record, RequestedAction.Read), Check(ResourceKind.FormRecord, record, RequestedAction.Edit), Check(ResourceKind.FormDefinition, world.FormB, RequestedAction.CreateRecord)],
            Guid.CreateVersion7(), ImportWorld.Ct);
        Assert.Equal([false, true, true, true], importer.Select(d => d.Allowed));
        Assert.Equal(AuthorityErrorCodes.FormArchived, importer[0].DenialReasonCode);

        var designer = await service.CheckBatchAsync(ImportWorld.Actor(world.Designer), [Check(ResourceKind.FormDefinition, world.FormA, RequestedAction.DesignForm), Check(ResourceKind.FormDefinition, world.FormA, RequestedAction.CreateRecord)], Guid.CreateVersion7(), ImportWorld.Ct);
        Assert.True(designer[0].Allowed);
        Assert.False(designer[1].Allowed);
        Assert.Equal(AuthorityErrorCodes.Forbidden, designer[1].DenialReasonCode); // not a form user: the archive is not disclosed
    }
}
