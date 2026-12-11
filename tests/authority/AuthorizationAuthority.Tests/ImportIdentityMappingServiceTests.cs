using System.Security.Cryptography;
using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C17 (OD-AI-16; PB13-04/05; review C17-M7): identity mapping of a migration import is resolved from Authority facts only. A target
/// of another organization, a disabled user or an unknown id is unavailable (no cross-tenant principal can be mapped); owner-type mappings
/// need an Organization Owner, and owner-type is classified by the Authority from the package it published (the source organization's
/// owners of the exported records), not from the business flag alone. Approval is step-up, persisted with its per-claim mapping, journaled,
/// and grants nothing; a later migration import TransferOwnership is accepted only for an owner-type entry of the live approval, by its
/// approver, who still holds organization_owner.
/// </summary>
public sealed class ImportIdentityMappingServiceTests
{
    private readonly ImportWorld world = new();
    private readonly Guid sourceOwner = Guid.CreateVersion7();
    private readonly Guid sourceReader = Guid.CreateVersion7();
    private readonly Guid sourceRecord = Guid.CreateVersion7();
    private readonly byte[] manifestSha256 = RandomNumberGenerator.GetBytes(32);
    private readonly Guid exportAuthorization = Guid.CreateVersion7();

    public ImportIdentityMappingServiceTests()
    {
        // A migration import creates forms: the importer and the Organization Owner hold the designer role.
        world.AddEdge(ResourceTypeNames.Organization, world.Org, OrganizationRoleNames.Designer, world.Importer);
        world.AddEdge(ResourceTypeNames.Organization, world.Org, OrganizationRoleNames.Designer, world.OrganizationOwner);

        // The package: a governance export of the other organization, targeting this organization (target approval recorded). Its one record
        // is owned at the source by sourceOwner; sourceReader is only another claim of the package.
        var grant = new DataGovernanceGrant
        {
            DataGovernanceGrantId = Guid.CreateVersion7(), OrganizationId = world.OtherOrg, TargetOrganizationId = world.Org, TargetApprovedByUserId = Guid.CreateVersion7(),
            GrantStatusName = DataGovernanceGrantStatuses.Executed,
        };
        world.Store.DataGovernanceGrants.Add(grant);
        world.Store.ExportAuthorizations.Add(new ExportAuthorization
        {
            ExportAuthorizationId = exportAuthorization, OrganizationId = world.OtherOrg, ExportJobId = Guid.CreateVersion7(), DataGovernanceGrantId = grant.DataGovernanceGrantId,
            PublishedManifestSha256 = manifestSha256,
            ResolvedRecordsJson = CanonicalJson.Serialize(new List<ExportResolvedRecord> { new(sourceRecord, Guid.CreateVersion7(), Guid.CreateVersion7(), 1, null) }),
        });
        world.Store.Edges.Add(new AuthorityRelationshipEdge
        {
            AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = world.OtherOrg, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = sourceRecord, RelationshipName = "owner",
            SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = sourceOwner, SubjectRelationName = string.Empty,
        });
    }

    private ImportIdentityMappingService Service => new(world.Store, world.Clock, world.StepUp, world.Options);

    private static string Digest => ImportWorld.RandomHex();

    private static ImportIdentityMappingTarget User(Guid id, bool owner = false, Guid? source = null) => new(ImportIdentityPrincipalKinds.User, id, owner, ImportIdentityPrincipalKinds.User, source ?? Guid.CreateVersion7());

    private ApproveImportIdentityMappingRequest Approval(Guid job, IReadOnlyList<ImportIdentityMappingTarget> targets, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence, byte[]? manifest = null) =>
        new(world.Org, job, Digest, targets, stepUp, exportAuthorization, ImportWorld.Hex(manifest ?? manifestSha256));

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
        var request = Approval(job, [User(world.Other, owner: true, source: sourceOwner)]);

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer), request, Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportIdentityMappingService.OwnerApprovalRequired, refused.ErrorCode);
        Assert.Empty(world.Store.IdentityMappingApprovals);

        var approval = await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), request, Guid.CreateVersion7(), ImportWorld.Ct);
        Assert.Equal((job, world.OrganizationOwner, 1, 1), (approval.MigrationImportJobId, approval.ApprovedByUserId, approval.MappedTargetCount, approval.OwnerMappingCount));
        Assert.Equal(before, world.State.AuthorizationRevision);
        Assert.Equal(edges, world.Store.Edges.Count);
        Assert.Contains(world.Store.Journal, e => e.JournalStreamName == JournalStreamNames.Audit && e.JournalEventKind == ImportIdentityMappingService.ApprovedJournalKind);

        // The approval is persisted with its per-claim mapping, bound to the package and the approver, with an expiry.
        var persisted = Assert.Single(world.Store.IdentityMappingApprovals);
        Assert.Equal((approval.ImportIdentityMappingApprovalId, exportAuthorization, world.OrganizationOwner, 1), (persisted.ImportIdentityMappingApprovalId, persisted.SourceExportAuthorizationId, persisted.ApprovedByAuthorityUserId, persisted.OwnerMappingCount));
        Assert.Equal(manifestSha256, persisted.PackageManifestSha256);
        Assert.Contains(sourceOwner.ToString("D"), persisted.ApprovedMappingJson, StringComparison.Ordinal);
        Assert.True(persisted.ApprovalExpiresOn > persisted.ApprovedOn);
    }

    [Fact]
    public async Task ANonOwnerCannotApproveASourceOwnerEvenWhenTheFlagIsForged()
    {
        // The business marks the source owner's claim as a plain (non-owner) mapping; the Authority sees, in the package it published, that the
        // claim owns an exported record, so the entry is owner-type and needs an Organization Owner.
        var forged = Approval(Guid.CreateVersion7(), [User(world.Other, owner: false, source: sourceOwner)]);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer), forged, Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportIdentityMappingService.OwnerApprovalRequired, refused.ErrorCode);
        Assert.Empty(world.Store.IdentityMappingApprovals);

        // A claim that owns nothing in the package is approvable by the importer (no Organization Owner needed).
        var plain = await Service.ApproveAsync(ImportWorld.Actor(world.Importer), Approval(Guid.CreateVersion7(), [User(world.Other, source: sourceReader)]), Guid.CreateVersion7(), ImportWorld.Ct);
        Assert.Equal(0, plain.OwnerMappingCount);
    }

    [Fact]
    public async Task ApprovalIsBoundToAPackageThisAuthorityPublishedForTheOrganization()
    {
        var wrongDigest = await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            Approval(Guid.CreateVersion7(), [User(world.Other, source: sourceReader)], manifest: RandomNumberGenerator.GetBytes(32)), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportIdentityMappingService.PackageNotRecognized, wrongDigest.ErrorCode);

        // A governance package whose target approval is not recorded is not this organization's package.
        world.Store.DataGovernanceGrants.Single().TargetApprovedByUserId = null;
        var notDestined = await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            Approval(Guid.CreateVersion7(), [User(world.Other, source: sourceReader)]), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportIdentityMappingService.PackageNotRecognized, notDestined.ErrorCode);
    }

    [Fact]
    public async Task BlDocSec01APartialPackageIsApprovedOnlyWithTheAcknowledgementOfItsPublishedManifestDigest()
    {
        world.Store.ExportAuthorizations.Single().PublishedWithheldDocumentCount = 3;
        var manifest = ImportWorld.Hex(manifestSha256);
        Task<ImportIdentityMappingApproval> ApproveAsync(string? acknowledged) => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            Approval(Guid.CreateVersion7(), [User(world.Other, source: sourceReader)]) with { AcknowledgedPartialPackageManifestSha256Hex = acknowledged }, Guid.CreateVersion7(), ImportWorld.Ct);

        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<AuthorityException>(() => ApproveAsync(null))).ErrorCode);
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<AuthorityException>(() => ApproveAsync(ImportWorld.RandomHex()))).ErrorCode);
        Assert.Empty(world.Store.IdentityMappingApprovals);

        var approved = await ApproveAsync(manifest);
        Assert.Equal((3, manifest), (approved.SourceWithheldDocumentCount, approved.AcknowledgedPartialPackageManifestSha256Hex));
        var persisted = Assert.Single(world.Store.IdentityMappingApprovals);
        Assert.Equal((3, manifest), (persisted.SourceWithheldDocumentCount, ImportWorld.Hex(persisted.AcknowledgedPartialPackageManifestSha256!)));

        // A complete package refuses an acknowledgement (only a partial package is acknowledged).
        world.Store.ExportAuthorizations.Single().PublishedWithheldDocumentCount = 0;
        Assert.Equal(ImportErrorCodes.ApprovalInvalid, (await Assert.ThrowsAsync<AuthorityException>(() => ApproveAsync(manifest))).ErrorCode);
    }

    [Fact]
    public async Task BlDocSec01AChallengedOnlyPartialPackageNeedsTheAcknowledgementOfItsPublishedManifestDigest()
    {
        // Owner decision C-255: nothing was withheld, but the export left challenged records out (the Authority's own count of the export).
        var export = world.Store.ExportAuthorizations.Single();
        export.PublishedWithheldDocumentCount = 0;
        export.ExcludedChallengedRecordCount = 4;
        var manifest = ImportWorld.Hex(manifestSha256);
        Task<ImportIdentityMappingApproval> ApproveAsync(string? acknowledged, string? package = null) => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            Approval(Guid.CreateVersion7(), [User(world.Other, source: sourceReader)]) with { AcknowledgedPartialPackageManifestSha256Hex = acknowledged, PackageManifestSha256Hex = package ?? manifest }, Guid.CreateVersion7(), ImportWorld.Ct);

        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<AuthorityException>(() => ApproveAsync(null))).ErrorCode);
        // The wrong digest: another acknowledged digest, or the right one acknowledged for a package digest the Authority did not publish.
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<AuthorityException>(() => ApproveAsync(ImportWorld.RandomHex()))).ErrorCode);
        var other = ImportWorld.RandomHex();
        Assert.Equal(ImportIdentityMappingService.PackageNotRecognized, (await Assert.ThrowsAsync<AuthorityException>(() => ApproveAsync(other, package: other))).ErrorCode);
        Assert.Empty(world.Store.IdentityMappingApprovals);

        var approved = await ApproveAsync(manifest);
        Assert.Equal((0, 4, manifest), (approved.SourceWithheldDocumentCount, approved.SourceExcludedChallengedRecordCount, approved.AcknowledgedPartialPackageManifestSha256Hex));
        var persisted = Assert.Single(world.Store.IdentityMappingApprovals);
        Assert.Equal((0, 4, manifest), (persisted.SourceWithheldDocumentCount, persisted.SourceExcludedChallengedRecordCount, ImportWorld.Hex(persisted.AcknowledgedPartialPackageManifestSha256!)));

        // A complete package (no withheld document, no excluded record) refuses an acknowledgement.
        export.ExcludedChallengedRecordCount = 0;
        Assert.Equal(ImportErrorCodes.ApprovalInvalid, (await Assert.ThrowsAsync<AuthorityException>(() => ApproveAsync(manifest))).ErrorCode);
    }

    [Fact]
    public async Task ApprovalNeedsStepUpAndRefusesForeignTargets()
    {
        var foreignUser = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, foreignUser);

        await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            Approval(Guid.CreateVersion7(), [User(world.Other, source: sourceReader)], stepUp: null), Guid.CreateVersion7(), ImportWorld.Ct));

        var crossTenant = await Assert.ThrowsAsync<AuthorityException>(() => Service.ApproveAsync(ImportWorld.Actor(world.Importer),
            Approval(Guid.CreateVersion7(), [User(foreignUser, source: sourceReader)]), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportIdentityMappingService.TargetUnavailable, crossTenant.ErrorCode);

        // A non-owner mapping is approvable by the importer itself (no Organization Owner needed).
        var approval = await Service.ApproveAsync(ImportWorld.Actor(world.Importer), Approval(Guid.CreateVersion7(), [User(world.Other, source: sourceReader)]), Guid.CreateVersion7(), ImportWorld.Ct);
        Assert.Equal(0, approval.OwnerMappingCount);
    }

    [Fact]
    public async Task AnActorOfAnotherOrganizationIsRefused()
    {
        var outsider = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, outsider);
        await Assert.ThrowsAsync<AuthorityException>(() => Service.ResolveAsync(ImportWorld.Actor(outsider), new ResolveImportIdentityMappingRequest(world.Org, Guid.CreateVersion7(), [User(world.Other)]), Guid.CreateVersion7(), ImportWorld.Ct));
    }

    [Fact]
    public async Task AMigrationTransferNeedsAMatchingOwnerEntryOfTheLiveApproval()
    {
        var job = Guid.CreateVersion7();
        await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner),
            Approval(job, [User(world.Other, owner: true, source: sourceOwner), User(world.Designer, source: sourceReader)]), Guid.CreateVersion7(), ImportWorld.Ct);
        var record = ImportedRecordOwnedBy(world.OrganizationOwner, job: job);

        // No approval for the named job, another claim, a non-owner entry, another target, another actor: refused.
        await RefusedAsync(world.OrganizationOwner, record, Migrated(record, Guid.CreateVersion7(), sourceOwner, world.Other));
        await RefusedAsync(world.OrganizationOwner, record, Migrated(record, job, Guid.CreateVersion7(), world.Other));
        await RefusedAsync(world.OrganizationOwner, record, Migrated(record, job, sourceReader, world.Designer));
        await RefusedAsync(world.OrganizationOwner, record, Migrated(record, job, sourceOwner, world.Designer));
        world.AddEdge(ResourceTypeNames.Organization, world.Org, OrganizationRoleNames.OrganizationOwner, world.Administrator);
        await RefusedAsync(world.Administrator, record, Migrated(record, job, sourceOwner, world.Other));

        // The covered transfer: accepted with no step-up presented (the approval's step-up is its assurance).
        await SubmitAsync(world.OrganizationOwner, record, Migrated(record, job, sourceOwner, world.Other));
        Assert.Contains(world.Store.Edges, e => e.ResourceEntityId == record && e.RelationshipName == "owner" && e.SubjectEntityId == world.Other && e.RemovedBySecurityCommandId is null);
        Assert.DoesNotContain(world.Store.Edges, e => e.ResourceEntityId == record && e.RelationshipName == "owner" && e.SubjectEntityId == world.OrganizationOwner && e.RemovedBySecurityCommandId is null);
    }

    [Fact]
    public async Task AMigrationTransferIsRefusedOnceTheApprovalExpiresOrTheApproverIsNoLongerAnOrganizationOwner()
    {
        var job = Guid.CreateVersion7();
        await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), Approval(job, [User(world.Other, owner: true, source: sourceOwner)]), Guid.CreateVersion7(), ImportWorld.Ct);

        var record = ImportedRecordOwnedBy(world.OrganizationOwner, job: job);
        Assert.Equal(24, world.Options.IdentityMappingApprovalLifetimeHours); // C17 re-review R-7: a day by default, not a week
        world.Clock.Advance(TimeSpan.FromHours(world.Options.IdentityMappingApprovalLifetimeHours + 1));
        await RefusedAsync(world.OrganizationOwner, record, Migrated(record, job, sourceOwner, world.Other));

        var renewed = Guid.CreateVersion7();
        await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), Approval(renewed, [User(world.Other, owner: true, source: sourceOwner)]), Guid.CreateVersion7(), ImportWorld.Ct);
        world.RemoveEdge(ResourceTypeNames.Organization, world.Org, OrganizationRoleNames.OrganizationOwner, world.OrganizationOwner);
        await RefusedAsync(world.OrganizationOwner, record, Migrated(record, renewed, sourceOwner, world.Other));
    }

    [Fact]
    public async Task C17N6AMigrationTransferAppliesOnlyToTheImportedCounterpartOfTheNamedPackageRecordAndItsApprovalTimeOwner()
    {
        var job = Guid.CreateVersion7();
        await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner),
            Approval(job, [User(world.Other, owner: true, source: sourceOwner), User(world.Designer, owner: true, source: sourceReader)]), Guid.CreateVersion7(), ImportWorld.Ct);

        // A record the approver created in the ordinary way (no migration provenance) is not the import's counterpart.
        var ordinary = ImportedRecordOwnedBy(world.OrganizationOwner);
        await RefusedAsync(world.OrganizationOwner, ordinary, Migrated(ordinary, job, sourceOwner, world.Other));

        // The job's record of another package record, or registered by another person, is not either.
        var otherSource = ImportedRecordOwnedBy(world.OrganizationOwner, job: job, source: Guid.CreateVersion7());
        await RefusedAsync(world.OrganizationOwner, otherSource, Migrated(otherSource, job, sourceOwner, world.Other));
        world.AddUser(world.Org, world.Importer);
        var foreign = ImportedRecordOwnedBy(world.OrganizationOwner, registeredBy: world.Importer, job: job);
        await RefusedAsync(world.OrganizationOwner, foreign, Migrated(foreign, job, sourceOwner, world.Other));

        // The counterpart, but a claim that did not own the package record when the mapping was approved (only marked owner-type).
        var imported = ImportedRecordOwnedBy(world.OrganizationOwner, job: job);
        await RefusedAsync(world.OrganizationOwner, imported, Migrated(imported, job, sourceReader, world.Designer));

        // The owners are those recorded with the approval: a later change in the source organization (here its owner edge is gone, as
        // after the source's own offboarding) does not block the transfer.
        world.Store.Edges.RemoveAll(e => e.OrganizationId == world.OtherOrg && e.ResourceEntityId == sourceRecord);
        await SubmitAsync(world.OrganizationOwner, imported, Migrated(imported, job, sourceOwner, world.Other));
        Assert.Contains(world.Store.Edges, e => e.ResourceEntityId == imported && e.RelationshipName == "owner" && e.SubjectEntityId == world.Other && e.RemovedBySecurityCommandId is null);
    }

    [Fact]
    public async Task C17N6ARecordImportedUnderAnEarlierApprovalIsTransferredUnderTheJobsReApproval()
    {
        var job = Guid.CreateVersion7();
        await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), Approval(job, [User(world.Other, owner: true, source: sourceOwner)]), Guid.CreateVersion7(), ImportWorld.Ct);
        var record = ImportedRecordOwnedBy(world.OrganizationOwner, job: job);

        // The job paused past the approval's lifetime: refused until the mapping is approved again, then accepted.
        world.Clock.Advance(TimeSpan.FromHours(world.Options.IdentityMappingApprovalLifetimeHours + 1));
        await RefusedAsync(world.OrganizationOwner, record, Migrated(record, job, sourceOwner, world.Other));
        await Service.ApproveAsync(ImportWorld.Actor(world.OrganizationOwner), Approval(job, [User(world.Other, owner: true, source: sourceOwner)]), Guid.CreateVersion7(), ImportWorld.Ct);
        await SubmitAsync(world.OrganizationOwner, record, Migrated(record, job, sourceOwner, world.Other));
        Assert.Contains(world.Store.Edges, e => e.ResourceEntityId == record && e.RelationshipName == "owner" && e.SubjectEntityId == world.Other && e.RemovedBySecurityCommandId is null);
    }

    [Fact]
    public async Task AnOrdinaryTransferStillNeedsStepUp()
    {
        var record = ImportedRecordOwnedBy(world.OrganizationOwner);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => SubmitAsync(world.OrganizationOwner, record, new TransferOwnershipPayload(record, world.Other, null)));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, refused.ErrorCode);
    }

    /// <summary>
    /// A record registered now by <paramref name="registeredBy"/> (default: the owner) through a registration command; with a
    /// <paramref name="job"/>, the command carries the migration provenance (the job and <paramref name="source"/>, default the package record).
    /// </summary>
    private Guid ImportedRecordOwnedBy(Guid owner, Guid? registeredBy = null, Guid? job = null, Guid? source = null)
    {
        var record = Guid.CreateVersion7();
        var binding = world.Store.Bindings.Single(b => b.OrganizationId == world.Org && b.AuthorityUserId == (registeredBy ?? owner));
        var command = new SecurityCommand
        {
            SecurityCommandId = Guid.CreateVersion7(), OrganizationId = world.Org, ActorIdentityBindingId = binding.IdentityBindingId, CommandKindName = "RegisterFormRecord",
            CommandIdempotencyKey = "register-" + record.ToString("N"), CommandRequestDigest = new byte[32], CommandStateName = SecurityCommandStates.Effective, CommandCreatedOn = world.Clock.GetUtcNow(),
            CommandModifiedOn = world.Clock.GetUtcNow(),
            CommandPayloadJson = CanonicalJson.Serialize(new RegisterRecordPayload(record, world.FormA, MigrationImportJobId: job, MigrationSourceFormRecordId: job is null ? null : source ?? sourceRecord)),
        };
        world.Store.Commands.Add(command);
        world.AddResource(ResourceTypeNames.FormRecord, record, world.FormA);
        world.Store.Resources.Single(r => r.ResourceEntityId == record).RegisteredBySecurityCommandId = command.SecurityCommandId;
        world.AddEdge(ResourceTypeNames.FormRecord, record, "owner", owner);
        return record;
    }

    private TransferOwnershipPayload Migrated(Guid record, Guid job, Guid sourceClaim, Guid newOwner, Guid? source = null) =>
        new(record, newOwner, null, null, job, ImportIdentityPrincipalKinds.User, sourceClaim, source ?? sourceRecord);

    private async Task RefusedAsync(Guid actor, Guid record, TransferOwnershipPayload payload)
    {
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => SubmitAsync(actor, record, payload));
        Assert.Equal(ImportIdentityMappingService.OwnerMappingNotApproved, refused.ErrorCode);
    }

    private async Task SubmitAsync(Guid actor, Guid record, TransferOwnershipPayload payload)
    {
        world.Settle();
        await world.Commands.SubmitAsync(ImportWorld.Actor(actor), new SecurityCommandRequest(world.Org, SecurityCommandKind.TransferOwnership, new ResourceRef(ResourceKind.FormRecord, record),
            world.State.AuthorizationRevision, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options)), "transfer-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), ImportWorld.Ct);
        world.Settle();
    }
}
