using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C17 (OD-AI-16; PB13-04/05): identity mapping of a migration import is resolved from Authority facts only. A target of another
/// organization, a disabled user or an unknown id is unavailable (no cross-tenant principal can be mapped); owner-type mappings need an
/// Organization Owner; approval is step-up, journaled, and grants nothing (the authorization revision and the relationship graph never move).
/// </summary>
public sealed class ImportIdentityMappingServiceTests
{
    private readonly ImportWorld world = new();

    private ImportIdentityMappingService Service => new(world.Store, world.Clock, world.StepUp);

    private static string Digest => ImportWorld.RandomHex();

    private static ImportIdentityMappingTarget User(Guid id, bool owner = false) => new(ImportIdentityPrincipalKinds.User, id, owner);

    [Fact]
    public async Task ResolveReportsOnlyActivePrincipalsOfTheOrganization()
    {
        var foreignUser = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, foreignUser);
        var disabled = Guid.CreateVersion7();
        world.AddUser(world.Org, disabled);
        world.Store.Bindings.Single(b => b.OrganizationId == world.Org && b.AuthorityUserId == disabled).IdentityBindingEnabled = false;
        var unknownTeam = Guid.CreateVersion7();

        var result = await Service.ResolveAsync(ImportWorld.Actor(world.Importer), new ResolveImportIdentityMappingRequest(world.Org, Guid.CreateVersion7(),
            [User(world.Other), User(foreignUser), User(disabled), new(ImportIdentityPrincipalKinds.Team, world.Team, false), new(ImportIdentityPrincipalKinds.Team, unknownTeam, false)]), Guid.CreateVersion7(), ImportWorld.Ct);

        Assert.Equal([true, false, false, true, false], result.Targets.Select(t => t.IsAvailable));
        Assert.False(result.CallerMayApproveOwnerMappings);
    }

    [Fact]
    public async Task OwnerMappingsNeedAnOrganizationOwnerAndApprovalGrantsNothing()
    {
        var before = world.State.AuthorizationRevision;
        var edges = world.Store.Edges.Count;
        var job = Guid.CreateVersion7();
        var request = new ApproveImportIdentityMappingRequest(world.Org, job, Digest, [User(world.Other, owner: true)], HumanCommandStepUpGate.SyntheticStepUpEvidence);

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer), request, Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportIdentityMappingService.OwnerApprovalRequired, refused.ErrorCode);

        var approval = await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), request, Guid.CreateVersion7(), ImportWorld.Ct);
        Assert.Equal((job, world.OrganizationOwner, 1, 1), (approval.MigrationImportJobId, approval.ApprovedByUserId, approval.MappedTargetCount, approval.OwnerMappingCount));
        Assert.Equal(before, world.State.AuthorizationRevision);
        Assert.Equal(edges, world.Store.Edges.Count);
        Assert.Contains(world.Store.Journal, e => e.JournalStreamName == JournalStreamNames.Audit && e.JournalEventKind == ImportIdentityMappingService.ApprovedJournalKind);
    }

    [Fact]
    public async Task ApprovalNeedsStepUpAndRefusesForeignTargets()
    {
        var foreignUser = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, foreignUser);

        await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            new ApproveImportIdentityMappingRequest(world.Org, Guid.CreateVersion7(), Digest, [User(world.Other)], StepUpEvidence: null), Guid.CreateVersion7(), ImportWorld.Ct));

        var crossTenant = await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            new ApproveImportIdentityMappingRequest(world.Org, Guid.CreateVersion7(), Digest, [User(foreignUser)], HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportIdentityMappingService.TargetUnavailable, crossTenant.ErrorCode);

        // A non-owner mapping is approvable by the importer itself (no Organization Owner needed).
        var approval = await Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            new ApproveImportIdentityMappingRequest(world.Org, Guid.CreateVersion7(), Digest, [User(world.Other)], HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), ImportWorld.Ct);
        Assert.Equal(0, approval.OwnerMappingCount);
    }

    [Fact]
    public async Task AnActorOfAnotherOrganizationIsRefused()
    {
        var outsider = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, outsider);
        await Assert.ThrowsAsync<AuthorityException>(() => Service.ResolveAsync(ImportWorld.Actor(outsider), new ResolveImportIdentityMappingRequest(world.Org, Guid.CreateVersion7(), [User(world.Other)]), Guid.CreateVersion7(), ImportWorld.Ct));
    }
}
