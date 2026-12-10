using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Imports;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §4; AC-C13-12/13/14/16): ApproveImport, CheckImport, RebindImportSession, RevokeImport and GetImportEvidence
/// against Authority facts only. None of them is a security command: the authorization revision never moves.
/// </summary>
public sealed class ImportAuthorizationServiceTests
{
    private readonly ImportWorld world = new();

    private static CancellationToken Ct => ImportWorld.Ct;

    private static async Task<AuthorityException> RefusedAsync(Func<Task> action, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    private List<string> AuditKinds() => world.Store.Journal.Where(e => e.JournalStreamName == JournalStreamNames.Audit).Select(e => e.JournalEventKind).ToList();

    // ---------------------------------------------------------------- BL-DOCSEC-01 DS-2a review M1: partial archive sources

    private (Guid Export, string ManifestHex) PublishedExport(int withheld, Guid? organization = null, int excluded = 0)
    {
        var manifest = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var export = Guid.CreateVersion7();
        world.Store.ExportAuthorizations.Add(new AuthorizationAuthority.Domain.Features.Exports.ExportAuthorization
        {
            ExportAuthorizationId = export, OrganizationId = organization ?? world.Org, ExportJobId = Guid.CreateVersion7(), PublishedManifestSha256 = manifest, PublishedWithheldDocumentCount = withheld, ExcludedChallengedRecordCount = excluded,
        });
        return (export, ImportWorld.Hex(manifest));
    }

    [Fact]
    public async Task BlDocSec01APartialSourceIsApprovedOnlyWithTheAcknowledgementOfItsPublishedManifestDigest()
    {
        var (export, manifest) = PublishedExport(withheld: 2);
        ApproveImportRequest Request(string? acknowledged, string? source = null, Guid? job = null) =>
            world.Approval([world.Root(1, "r/1")], job: job) with { SourceExportAuthorizationId = export, SourceManifestSha256Hex = source ?? manifest, AcknowledgedPartialSourceManifestSha256Hex = acknowledged };

        // Refused (and journaled) without the acknowledgement or with the acknowledgement of another digest, whatever the business client sends.
        await RefusedAsync(() => world.ApproveAsync(Request(null)), ImportErrorCodes.PartialSourceNotAcknowledged);
        await RefusedAsync(() => world.ApproveAsync(Request(ImportWorld.RandomHex())), ImportErrorCodes.PartialSourceNotAcknowledged);
        Assert.Empty(world.Store.ImportAuthorizations);

        // A digest this Authority did not publish, or another organization's export, is not a recognized source.
        await RefusedAsync(() => world.ApproveAsync(Request(manifest, source: ImportWorld.RandomHex())), ImportErrorCodes.ApprovalInvalid);
        var (foreign, foreignManifest) = PublishedExport(withheld: 2, organization: world.OtherOrg);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")]) with { SourceExportAuthorizationId = foreign, SourceManifestSha256Hex = foreignManifest, AcknowledgedPartialSourceManifestSha256Hex = foreignManifest }),
            ImportErrorCodes.ApprovalInvalid);

        // Acknowledged: the count and the acknowledgement are kept with the authorization and returned by Approve, Check and evidence.
        var job = Guid.CreateVersion7();
        var result = await world.ApproveAsync(Request(manifest, job: job));
        Assert.Equal((2, manifest), (result.SourceWithheldDocumentCount, result.AcknowledgedPartialSourceManifestSha256Hex));
        var stored = Assert.Single(world.Store.ImportAuthorizations);
        Assert.Equal((export, manifest, 2, manifest), (stored.SourceExportAuthorizationId, ImportWorld.Hex(stored.SourceManifestSha256!), stored.SourceWithheldDocumentCount, ImportWorld.Hex(stored.AcknowledgedPartialSourceManifestSha256!)));
        var check = await world.Service.CheckAsync(ImportWorld.Actor(world.Importer), result.ImportAuthorizationId, new CheckImportRequest(world.Org, world.Sessions[world.Importer]), Guid.CreateVersion7(), Ct);
        Assert.Equal((2, manifest), (check.SourceWithheldDocumentCount, check.AcknowledgedPartialSourceManifestSha256Hex));
        var evidence = await world.Service.GetEvidenceAsync(ImportWorld.Actor(world.Importer), new ImportEvidenceRequest(world.Org, job), Guid.CreateVersion7(), Ct);
        Assert.Equal(2, evidence.SourceWithheldDocumentCount);
    }

    [Fact]
    public async Task BlDocSec01AChallengedOnlyPartialSourceIsApprovedOnlyWithTheAcknowledgementOfItsPublishedManifestDigest()
    {
        // Owner decision C-255: no document was withheld, but the export left two challenged records out (the Authority's own count).
        var (export, manifest) = PublishedExport(withheld: 0, excluded: 2);
        ApproveImportRequest Request(string? acknowledged, string? source = null, Guid? job = null) =>
            world.Approval([world.Root(1, "r/1")], job: job) with { SourceExportAuthorizationId = export, SourceManifestSha256Hex = source ?? manifest, AcknowledgedPartialSourceManifestSha256Hex = acknowledged };

        await RefusedAsync(() => world.ApproveAsync(Request(null)), ImportErrorCodes.PartialSourceNotAcknowledged);
        await RefusedAsync(() => world.ApproveAsync(Request(ImportWorld.RandomHex())), ImportErrorCodes.PartialSourceNotAcknowledged);
        Assert.Empty(world.Store.ImportAuthorizations);

        var job = Guid.CreateVersion7();
        var result = await world.ApproveAsync(Request(manifest, job: job));
        Assert.Equal((0, 2, manifest), (result.SourceWithheldDocumentCount, result.SourceExcludedChallengedRecordCount, result.AcknowledgedPartialSourceManifestSha256Hex));
        var stored = Assert.Single(world.Store.ImportAuthorizations);
        Assert.Equal((0, 2, manifest), (stored.SourceWithheldDocumentCount, stored.SourceExcludedChallengedRecordCount, ImportWorld.Hex(stored.AcknowledgedPartialSourceManifestSha256!)));

        // Every later read (the step re-check) returns the Authority-held counts and acknowledgement; none can drop them.
        var check = await world.Service.CheckAsync(ImportWorld.Actor(world.Importer), result.ImportAuthorizationId, new CheckImportRequest(world.Org, world.Sessions[world.Importer]), Guid.CreateVersion7(), Ct);
        Assert.Equal((0, 2, manifest), (check.SourceWithheldDocumentCount, check.SourceExcludedChallengedRecordCount, check.AcknowledgedPartialSourceManifestSha256Hex));
        var evidence = await world.Service.GetEvidenceAsync(ImportWorld.Actor(world.Importer), new ImportEvidenceRequest(world.Org, job), Guid.CreateVersion7(), Ct);
        Assert.Equal((0, 2), (evidence.SourceWithheldDocumentCount, evidence.SourceExcludedChallengedRecordCount));
    }

    [Fact]
    public async Task BlDocSec01ACompleteSourceNeedsNoAcknowledgementAndRefusesOne()
    {
        var (export, manifest) = PublishedExport(withheld: 0);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")]) with { SourceExportAuthorizationId = export, SourceManifestSha256Hex = manifest, AcknowledgedPartialSourceManifestSha256Hex = manifest }),
            ImportErrorCodes.ApprovalInvalid);
        var result = await world.ApproveAsync(world.Approval([world.Root(1, "r/1")]) with { SourceExportAuthorizationId = export, SourceManifestSha256Hex = manifest });
        Assert.Equal((0, (string?)null), (result.SourceWithheldDocumentCount, result.AcknowledgedPartialSourceManifestSha256Hex));
    }

    // ---------------------------------------------------------------- approve

    [Fact]
    public async Task ApproveBindsEveryFieldWriteOnceAndAdvancesNoRevision()
    {
        var document = new ImportDocumentEntry(0, 1, world.FileField, ImportWorld.RandomHex(), 1234);
        var root = world.Root(1, "r/1", documents: [document, document with { DocumentVersionNumber = 2, ManifestSha256Hex = ImportWorld.RandomHex() }]);
        var child = world.Child(1, "r/1/c/0", "r/1");
        var job = Guid.CreateVersion7();
        var request = world.Approval([root, child], job: job);
        var before = world.State.AuthorizationRevision;

        var result = await world.ApproveAsync(request);

        var stored = Assert.Single(world.Store.ImportAuthorizations);
        Assert.Equal(result.ImportAuthorizationId, stored.ImportAuthorizationId);
        Assert.Equal((world.Org, job, world.Importer), (stored.OrganizationId, stored.ImportJobId, stored.RequestedByAuthorityUserId));
        Assert.Equal(Convert.FromBase64String(world.Sessions[world.Importer]), stored.BoundSessionDigest);
        Assert.Equal(request.DryRunDigestHex, ImportWorld.Hex(stored.DryRunDigest));
        Assert.Equal(request.PartsDigestHex, ImportWorld.Hex(stored.PartsDigest));
        Assert.Equal(request.JobSeedDigestHex, ImportWorld.Hex(stored.JobSeedDigest));
        Assert.Equal((ImportOwnerKinds.User, (Guid?)null), (stored.OwnerSubjectKindName, stored.OwnerTeamId));
        Assert.Equal(stored.ApprovedOn.AddHours(24), stored.AuthorizationExpiresOn);
        Assert.Equal(stored.OriginalExpiresOn, stored.AuthorizationExpiresOn);
        Assert.Equal((2, 2), (stored.ApprovedItemCount, stored.ApprovedDocumentEntryCount));
        Assert.Equal([new ImportApprovedFormVersion(world.FormA, world.VersionA, ImportWorld.Hex(world.LayoutA)), new ImportApprovedFormVersion(world.FormB, world.VersionB, ImportWorld.Hex(world.LayoutB))],
            result.FormVersions.OrderBy(f => f.FormDefinitionId == world.FormA ? 0 : 1));

        // The approved item set digest is the shared canonical digest, computed by the Authority from the items it holds.
        var expected = ImportApprovedItemSetV1.Digest([
            new ImportApprovedItemLineV1(0, 1, "r/1", null, world.FormA, world.VersionA, root.FormRecordId, null, root.ItemCandidateDigestHex,
                root.DocumentEntries.Select(d => new ImportApprovedDocumentLineV1(d.AttachmentOrdinal, d.DocumentVersionNumber, d.FileFieldDefinitionId, d.ManifestSha256Hex, d.DocumentSizeBytes)).ToList()),
            new ImportApprovedItemLineV1(1, 1, "r/1/c/0", "r/1", world.FormB, world.VersionB, child.FormRecordId, world.Relationship, child.ItemCandidateDigestHex, []),
        ]);
        Assert.Equal(expected, result.ApprovedItemSetDigestHex);

        var items = world.Store.ImportItems.OrderBy(i => i.ItemOrdinal).ToList();
        Assert.Equal(["r/1", "r/1/c/0"], items.Select(i => i.ItemPath));
        Assert.Equal(root.FormRecordId, items[1].ParentFormRecordId);
        Assert.Equal((world.Relationship, (Guid?)null), (items[1].FormRelationshipDefinitionId.GetValueOrDefault(), items[0].FormRelationshipDefinitionId));
        Assert.Equal(root.ItemCandidateDigestHex, ImportWorld.Hex(items[0].ItemCandidateDigest));
        Assert.All(items, i => Assert.Null(i.RegisteredBySecurityCommandId));
        var checkedItems = await world.ItemsAsync(result.ImportAuthorizationId, "r/1");
        Assert.Equal(root.DocumentEntries, Assert.Single(checkedItems).DocumentEntries);

        Assert.Equal(before, world.State.AuthorizationRevision);
        Assert.Contains(ImportJournalKinds.Authorized, AuditKinds());
        var journal = world.Store.Journal.Single(e => e.JournalEventKind == ImportJournalKinds.Authorized).JournalEventBodyJson;
        Assert.DoesNotContain("r/1", journal, StringComparison.Ordinal);
        Assert.DoesNotContain(root.FormRecordId.ToString("D"), journal, StringComparison.Ordinal);

        // An identical replay returns the same authorization; other inputs for the job are a conflict; another user's job is invisible.
        Assert.Equal(result.ImportAuthorizationId, (await world.ApproveAsync(request)).ImportAuthorizationId);
        await RefusedAsync(() => world.ApproveAsync(request with { DryRunDigestHex = ImportWorld.RandomHex() }), ImportErrorCodes.AuthorizationConflict);
        await RefusedAsync(() => world.ApproveAsync(request with { SessionDigestBase64 = world.Sessions[world.Other] }, world.Other), ImportErrorCodes.AuthorizationNotAvailable);
        Assert.Single(world.Store.ImportAuthorizations);
    }

    [Fact]
    public async Task ApproveNeedsStepUpAndJournalsTheRefusal()
    {
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")], stepUp: null)), AuthorityErrorCodes.StepUpRequired);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")], stepUp: "forged")), AuthorityErrorCodes.StepUpRequired);
        world.StepUp = HumanCommandStepUpGate.Unavailable;
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")])), HumanCommandStepUpGate.UnavailableReasonCode);
        Assert.Empty(world.Store.ImportAuthorizations);
        Assert.Equal(3, AuditKinds().Count(k => k == ImportJournalKinds.Refused));
    }

    [Fact]
    public async Task ApproveNeedsImportRecordsAndCreateRecordOnEveryForm()
    {
        // No role confers it: the Organization Owner, the Designer and the Security Administrator hold no record_importer edge.
        foreach (var user in new[] { world.OrganizationOwner, world.Designer, world.Administrator })
        {
            await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")], session: world.Sessions[user]), user), ImportErrorCodes.PermissionRequired);
        }

        // Other holds create_record but not import_records.
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")], session: world.Sessions[world.Other]), world.Other), ImportErrorCodes.PermissionRequired);

        // The importer without create_record on the child form, then without import_records on it.
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormB, "form_user", world.Importer);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1"), world.Child(1, "r/1/c/0", "r/1")])), ImportErrorCodes.PermissionRequired);
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormB, "form_user", world.Importer);
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormB, CommandPlanner.RecordImporterRelation, world.Importer);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1"), world.Child(1, "r/1/c/0", "r/1")])), ImportErrorCodes.PermissionRequired);
        Assert.Empty(world.Store.ImportAuthorizations);

        // A form of another organization (or none) is not registered here: no permission state is reported for it.
        var foreign = world.Root(1, "r/1") with { FormDefinitionId = Guid.CreateVersion7() };
        await RefusedAsync(() => world.ApproveAsync(world.Approval([foreign], forms: [new ImportApprovedFormVersion(foreign.FormDefinitionId, foreign.FormVersionId, ImportWorld.RandomHex())])),
            AuthorityErrorCodes.ResourceNotRegistered);
    }

    [Fact]
    public async Task ApproveNeedsTheCurrentRegisteredVersionAndLayoutDigest()
    {
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")], forms: [new ImportApprovedFormVersion(world.FormA, Guid.CreateVersion7(), ImportWorld.Hex(world.LayoutA))])),
            ImportErrorCodes.ApprovalInvalid); // the item names another version than the form list
        var stale = world.Root(1, "r/1") with { FormVersionId = Guid.CreateVersion7() };
        await RefusedAsync(() => world.ApproveAsync(world.Approval([stale], forms: [new ImportApprovedFormVersion(world.FormA, stale.FormVersionId, ImportWorld.Hex(world.LayoutA))])), ImportErrorCodes.FormVersionChanged);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")], forms: [new ImportApprovedFormVersion(world.FormA, world.VersionA, ImportWorld.RandomHex())])), ImportErrorCodes.FormVersionChanged);

        // A pending publication of the form, then a registered version without a C-188 publication.
        world.Store.Publications.Add(new FormVersionPublication { FormVersionPublicationId = Guid.CreateVersion7(), OrganizationId = world.Org, FormDefinitionId = world.FormA, FormVersionNumber = 2, BusinessFormVersionId = Guid.CreateVersion7(), LayoutDigest = world.LayoutA, PublicationStateName = FormVersionPublicationStates.Pending });
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")])), ImportErrorCodes.FormVersionChanged);
        world.Store.Publications.RemoveAll(p => p.PublicationStateName == FormVersionPublicationStates.Pending);
        world.Store.PublishedVersions.Add(new PublishedFormVersion { PublishedFormVersionId = Guid.CreateVersion7(), OrganizationId = world.Org, FormDefinitionId = world.FormA, FormVersionNumber = 2, LayoutDigest = world.LayoutA });
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")])), ImportErrorCodes.FormVersionNotRegistered);
    }

    [Fact]
    public async Task ApproveOwnerIsTheImporterOrOneOfTheImportersTeams()
    {
        var approved = await world.ApproveAsync(world.Approval([world.Root(1, "r/1")], owner: ImportOwnerSubjectKinds.Team, team: world.Team));
        Assert.Equal((ImportOwnerSubjectKinds.Team, (Guid?)world.Team), (approved.OwnerSubjectKind, approved.OwnerTeamId));

        var otherTeam = Guid.CreateVersion7();
        world.AddResource(ResourceTypeNames.Team, otherTeam, null);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/2")], owner: ImportOwnerSubjectKinds.Team, team: otherTeam)), ImportErrorCodes.OwnerNotAvailable);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/3")], owner: ImportOwnerSubjectKinds.Team, team: Guid.CreateVersion7())), ImportErrorCodes.OwnerNotAvailable);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/4")], owner: ImportOwnerSubjectKinds.User, team: world.Team)), ImportErrorCodes.ApprovalInvalid);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/5")], owner: "Organization")), ImportErrorCodes.ApprovalInvalid);
    }

    [Fact]
    public async Task ApproveRefusesRegisteredOrReservedRecordIds()
    {
        var registered = Guid.CreateVersion7();
        world.AddResource(ResourceTypeNames.FormRecord, registered, world.FormA);
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1", registered)])), ImportErrorCodes.RecordIdUnavailable);

        var reserved = Guid.CreateVersion7();
        await world.ApproveAsync(world.Approval([world.Root(1, "r/1", reserved)]));
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1", reserved)])), ImportErrorCodes.RecordIdUnavailable);
    }

    [Fact]
    public async Task ApproveRefusesMalformedSetsAndBoundsBeforeAnythingIsStaged()
    {
        var root = world.Root(1, "r/1");
        var invalid = new List<ApproveImportRequest>
        {
            world.Approval([]),
            world.Approval([root, root with { FormRecordId = Guid.CreateVersion7() }]),                         // duplicate path
            world.Approval([root, world.Root(2, "r/2", root.FormRecordId)]),                                  // duplicate record id
            world.Approval([world.Root(0, "r/1")]),                                                           // row number
            world.Approval([world.Root(1, "../x")]),                                                          // not a structural path
            world.Approval([world.Root(1, "r/1", digest: "ABC")]),                                            // candidate digest
            world.Approval([root, world.Child(1, "r/1/c/0", "r/9")]),                                         // missing parent
            world.Approval([world.Child(1, "a", "b"), world.Child(1, "b", "a")]),                               // cycle
            world.Approval([root, world.Child(1, "r/1/c/0", "r/1") with { FormRelationshipDefinitionId = null }]), // child without relationship
            world.Approval([root with { FormRelationshipDefinitionId = world.Relationship }]),                // root with relationship
            world.Approval([world.Root(1, "r/1", documents: [new ImportDocumentEntry(0, 2, world.FileField, ImportWorld.RandomHex(), 1), new ImportDocumentEntry(0, 1, world.FileField, ImportWorld.RandomHex(), 1)])]), // version order
            world.Approval([world.Root(1, "r/1", documents: [new ImportDocumentEntry(0, 1, world.FileField, ImportWorld.RandomHex(), 500L * 1024 * 1024 + 1)])]), // size
            world.Approval([world.Root(1, "r/1", documents: [new ImportDocumentEntry(0, 1, world.FileField, ImportWorld.RandomHex(), 1), new ImportDocumentEntry(0, 2, Guid.CreateVersion7(), ImportWorld.RandomHex(), 1)])]), // one field per attachment
            world.Approval([root]) with { DryRunDigestHex = "00" },
            world.Approval([root]) with { ImportJobId = Guid.Empty },
            world.Approval(Enumerable.Range(1, 2001).Select(i => world.Root(i, "r/" + i)).ToList()),        // 2,000 items
        };

        // Depth: a chain deeper than the bound.
        var chain = new List<ImportApprovedItem> { world.Root(1, "d/0") };
        for (var depth = 1; depth <= 9; depth++)
        {
            chain.Add(world.Child(1, "d/" + depth, "d/" + (depth - 1)));
        }

        invalid.Add(world.Approval(chain));
        foreach (var request in invalid)
        {
            await RefusedAsync(() => world.ApproveAsync(request), ImportErrorCodes.ApprovalInvalid);
        }

        Assert.Empty(world.Store.ImportAuthorizations);
        Assert.Empty(world.Store.ImportItems);

        // Exactly 2,000 items and a chain of eight levels are within the bounds.
        await world.ApproveAsync(world.Approval(Enumerable.Range(1, 2000).Select(i => world.Root(i, "r/" + i)).ToList()));
        await world.ApproveAsync(world.Approval(chain.Take(9).ToList()));
    }

    // ---------------------------------------------------------------- check

    private async Task<ImportAuthorizationResult> ApprovedAsync(string owner = ImportOwnerSubjectKinds.User, Guid? team = null) =>
        await world.ApproveAsync(world.Approval([world.Root(1, "r/1"), world.Child(1, "r/1/c/0", "r/1")], owner: owner, team: team));

    private Task<ImportAuthorizationResult> CheckAsync(Guid authorization, Guid? user = null, string? session = null) =>
        world.Service.CheckAsync(ImportWorld.Actor(user ?? world.Importer), authorization, new CheckImportRequest(world.Org, session ?? world.Sessions[user ?? world.Importer]), Guid.CreateVersion7(), Ct);

    [Fact]
    public async Task CheckReturnsTheBoundDigestsAndRecordsNothing()
    {
        var approved = await ApprovedAsync();
        var journal = world.Store.Journal.Count;
        var check = await CheckAsync(approved.ImportAuthorizationId);
        Assert.Equal((approved.DryRunDigestHex, approved.PartsDigestHex, approved.JobSeedDigestHex, approved.ApprovedItemSetDigestHex), (check.DryRunDigestHex, check.PartsDigestHex, check.JobSeedDigestHex, check.ApprovedItemSetDigestHex));
        Assert.Empty(check.Items);
        var items = await world.ItemsAsync(approved.ImportAuthorizationId, "r/1/c/0", "r/1", "r/unknown");
        Assert.Equal(["r/1", "r/1/c/0"], items.Select(i => i.ItemPath));
        Assert.Equal(journal, world.Store.Journal.Count);
        await RefusedAsync(() => world.Service.CheckAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new CheckImportRequest(world.Org, world.Sessions[world.Importer], Enumerable.Range(0, 101).Select(i => "p/" + i).ToList()), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.InvalidCommand);
    }

    [Fact]
    public async Task CheckFailsAfterAPermissionRevocation()
    {
        var approved = await ApprovedAsync();
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormB, CommandPlanner.RecordImporterRelation, world.Importer);
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.PermissionRequired);
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormB, CommandPlanner.RecordImporterRelation, world.Importer);
        await CheckAsync(approved.ImportAuthorizationId);
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, "form_user", world.Importer);
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.PermissionRequired);
    }

    [Fact]
    public async Task CheckFailsAfterARepublicationOrALayoutDigestChangeOrAPendingPublication()
    {
        var approved = await ApprovedAsync();
        world.Store.Publications.Add(new FormVersionPublication { FormVersionPublicationId = Guid.CreateVersion7(), OrganizationId = world.Org, FormDefinitionId = world.FormB, FormVersionNumber = 2, BusinessFormVersionId = Guid.CreateVersion7(), LayoutDigest = world.LayoutB, PublicationStateName = FormVersionPublicationStates.Pending });
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.FormVersionChanged);
        world.Store.Publications.RemoveAll(p => p.PublicationStateName == FormVersionPublicationStates.Pending);
        await CheckAsync(approved.ImportAuthorizationId);

        // The registered layout digest of the approved version changes (a hostile or corrected registry would be the only way).
        world.Store.Publications.Single(p => p.FormDefinitionId == world.FormA).LayoutDigest = world.LayoutB;
        world.Store.PublishedVersions.Single(p => p.FormDefinitionId == world.FormA).LayoutDigest = world.LayoutB;
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.FormVersionChanged);
        world.Store.Publications.Single(p => p.FormDefinitionId == world.FormA).LayoutDigest = world.LayoutA;
        world.Store.PublishedVersions.Single(p => p.FormDefinitionId == world.FormA).LayoutDigest = world.LayoutA;
        await CheckAsync(approved.ImportAuthorizationId);

        world.Publish(world.FormA, 2, Guid.CreateVersion7(), world.LayoutA);
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.FormVersionChanged);
    }

    [Fact]
    public async Task CheckFailsAfterTheOwnerTeamMembershipIsLost()
    {
        var approved = await ApprovedAsync(ImportOwnerSubjectKinds.Team, world.Team);
        await CheckAsync(approved.ImportAuthorizationId);
        world.RemoveEdge(ResourceTypeNames.Team, world.Team, "member", world.Importer);
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.OwnerNotAvailable);
    }

    [Fact]
    public async Task CheckIsBoundToTheImporterTheirLiveBoundSessionAndTheExpiry()
    {
        var approved = await ApprovedAsync();
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId, world.Other), ImportErrorCodes.AuthorizationNotAvailable);
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId, session: world.NewSession(world.Importer)), ImportErrorCodes.ResumeRequired);
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId, session: world.Sessions[world.Other]), ImportErrorCodes.SessionInvalid);
        await RefusedAsync(() => world.Service.CheckAsync(ImportWorld.Actor(world.Importer), Guid.CreateVersion7(), new CheckImportRequest(world.Org, world.Sessions[world.Importer]), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);

        var session = world.Store.Sessions.Single(s => s.SessionSecretDigest.AsSpan().SequenceEqual(Convert.FromBase64String(world.Sessions[world.Importer])));
        session.SessionRevokedOn = world.Clock.GetUtcNow(); // sign-out ends the session
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.SessionInvalid);
        session.SessionRevokedOn = null;
        world.Clock.Advance(TimeSpan.FromHours(24));
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.Expired);
    }

    [Fact]
    public async Task CheckFailsClosedWhileTheGateIsClosed()
    {
        var approved = await ApprovedAsync();
        world.State.ProjectionAppliedRevision = world.State.AuthorizationRevision - 1;
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), AuthorityErrorCodes.AuthorityNotReady);
    }

    [Fact]
    public async Task C17AFrozenOrganizationAcceptsNoImportApprovalOrRebindWhileAnotherOrganizationsFreezeChangesNothing()
    {
        world.State.OrganizationWriteFenceEnabled = true; // the offboarding freeze of this organization
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")])), AuthorityErrorCodes.OrganizationWriteFrozen);
        Assert.Empty(world.Store.ImportAuthorizations);

        world.State.OrganizationWriteFenceEnabled = false;
        world.Store.Organizations.Single(o => o.OrganizationId == world.OtherOrg).OrganizationWriteFenceEnabled = true; // another organization's freeze
        var approved = await ApprovedAsync();
        world.State.OrganizationWriteFenceEnabled = true;
        await RefusedAsync(() => world.Service.RebindAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, world.NewSession(world.Importer), HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct),
            AuthorityErrorCodes.OrganizationWriteFrozen);
    }

    // ---------------------------------------------------------------- rebind

    [Fact]
    public async Task RebindMovesTheBindingOnceExtendsTheExpiryOnceAndChangesNothingElse()
    {
        var approved = await ApprovedAsync();
        var stored = world.Store.ImportAuthorizations.Single();
        var digests = (ImportWorld.Hex(stored.DryRunDigest), ImportWorld.Hex(stored.ApprovedItemSetDigest));
        var second = world.NewSession(world.Importer);
        await RefusedAsync(() => world.Service.RebindAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, second), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.StepUpRequired);
        Assert.Equal(0, stored.SessionRebindCount);

        world.Clock.Advance(TimeSpan.FromHours(23));
        var rebound = await world.Service.RebindAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, second, HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct);
        Assert.Equal(1, rebound.SessionRebindCount);
        Assert.Equal(stored.OriginalExpiresOn.AddHours(24), rebound.ExpiresOn);
        Assert.NotNull(stored.ExpiryExtendedOn);
        Assert.Equal(digests, (ImportWorld.Hex(stored.DryRunDigest), ImportWorld.Hex(stored.ApprovedItemSetDigest)));
        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.ResumeRequired); // the old session no longer advances it
        await CheckAsync(approved.ImportAuthorizationId, session: second);

        // A second rebind moves the binding but never extends again; it cannot outlive the single extension.
        var third = world.NewSession(world.Importer);
        world.Clock.Advance(TimeSpan.FromHours(20));
        var again = await world.Service.RebindAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, third, HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct);
        Assert.Equal((2, rebound.ExpiresOn), (again.SessionRebindCount, again.ExpiresOn));
        world.Clock.Advance(TimeSpan.FromHours(6));
        await RefusedAsync(() => world.Service.RebindAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, world.NewSession(world.Importer), HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct), ImportErrorCodes.Expired);
        Assert.Equal(2, world.Store.Journal.Count(e => e.JournalEventKind == ImportJournalKinds.Rebound));
        await RefusedAsync(() => world.Service.RebindAsync(ImportWorld.Actor(world.Other), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, world.Sessions[world.Other], HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);
    }

    [Fact]
    public async Task RebindRechecksPermissions()
    {
        var approved = await ApprovedAsync();
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, CommandPlanner.RecordImporterRelation, world.Importer);
        await RefusedAsync(() => world.Service.RebindAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, world.NewSession(world.Importer), HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct), ImportErrorCodes.PermissionRequired);
        Assert.Equal(0, world.Store.ImportAuthorizations.Single().SessionRebindCount);
    }

    // ---------------------------------------------------------------- revoke

    [Fact]
    public async Task RevocationIsFinalIdempotentAndStopsCheckAndRebind()
    {
        var approved = await ApprovedAsync();
        await RefusedAsync(() => world.Service.RevokeAsync(ImportWorld.Actor(world.Other), new RevokeImportRequest(world.Org, approved.ImportAuthorizationId, null, "CANCELLED"), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);
        await RefusedAsync(() => world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, approved.ImportAuthorizationId, approved.ImportJobId, "CANCELLED"), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.InvalidCommand);
        await RefusedAsync(() => world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, approved.ImportAuthorizationId, null, "cancelled"), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.InvalidCommand);

        var revoked = await world.Service.RevokeAsync(ImportWorld.Actor(world.Importer), new RevokeImportRequest(world.Org, approved.ImportAuthorizationId, null, "CANCELLED"), Guid.CreateVersion7(), Ct);
        Assert.False(revoked.AlreadyRevoked);
        var again = await world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, null, approved.ImportJobId, "EXPIRED"), Guid.CreateVersion7(), Ct);
        Assert.True(again.AlreadyRevoked);
        Assert.Equal(("CANCELLED", revoked.RevokedOn), (again.ReasonCode, again.RevokedOn));
        Assert.Equal(ImportRevokers.Requester, world.Store.ImportAuthorizations.Single().AuthorizationRevokedByName);
        Assert.Single(world.Store.Journal, e => e.JournalEventKind == ImportJournalKinds.Revoked);

        await RefusedAsync(() => CheckAsync(approved.ImportAuthorizationId), ImportErrorCodes.AuthorizationRevoked);
        await RefusedAsync(() => world.Service.RebindAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new RebindImportSessionRequest(world.Org, world.NewSession(world.Importer), HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationRevoked);
        // Re-approving the same job cannot revive it.
        await RefusedAsync(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")], job: approved.ImportJobId)), ImportErrorCodes.AuthorizationConflict);
    }

    [Fact]
    public async Task TheWorkloadSweeperRevokesWithoutAUser()
    {
        var approved = await ApprovedAsync();
        world.Clock.Advance(TimeSpan.FromHours(25)); // past the Authority-held expiry
        var revoked = await world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, null, approved.ImportJobId, "EXPIRED"), Guid.CreateVersion7(), Ct);
        Assert.Equal("EXPIRED", revoked.ReasonCode);
        Assert.Equal(ImportRevokers.BusinessWorkload, world.Store.ImportAuthorizations.Single().AuthorizationRevokedByName);
        await RefusedAsync(() => world.Service.RevokeAsync(null, new RevokeImportRequest(world.OtherOrg, null, approved.ImportJobId, "EXPIRED"), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);
    }

    // C-226 (C13 R10): the revocation reason recorded by the Authority is a fixed code-path reason, permitted for the revoker and supported by
    // the Authority's own facts; a hostile BusinessDb cannot choose it.

    [Theory]
    [InlineData(true, "EXPIRED")] // the requester (user assertion) never sends the workload's expiry
    [InlineData(true, "FORM_VERSION_CHANGED")] // a business error code, formerly forwarded from the job's state
    [InlineData(true, "WITHDRAWN")]
    [InlineData(false, "CANCELLED")] // the workload cannot claim the importer cancelled
    [InlineData(false, "COMPLETED")] // nor the completion
    [InlineData(false, "APPROVAL_NOT_BOUND")]
    [InlineData(false, "ACTOR_NOT_BOUND")]
    public async Task R10AReasonNotPermittedForTheRevokerIsRefusedAndNothingIsRevoked(bool asRequester, string reason)
    {
        var approved = await ApprovedAsync();
        await RefusedAsync(() => world.Service.RevokeAsync(asRequester ? ImportWorld.Actor(world.Importer) : null, new RevokeImportRequest(world.Org, null, approved.ImportJobId, reason), Guid.CreateVersion7(), Ct),
            AuthorityErrorCodes.InvalidCommand);
        Assert.Null(world.Store.ImportAuthorizations.Single().AuthorizationRevokedOn);
        Assert.DoesNotContain(world.Store.Journal, e => e.JournalEventKind == ImportJournalKinds.Revoked);
    }

    [Fact]
    public async Task R10AnUnpermittedReasonIsRefusedBeforeTheOrganizationIsRead()
    {
        // The allowlist is checked first: an unregistered organization with an unpermitted reason is an invalid command, not "not registered".
        await RefusedAsync(() => world.Service.RevokeAsync(null, new RevokeImportRequest(Guid.CreateVersion7(), null, Guid.CreateVersion7(), "CANCELLED"), Guid.CreateVersion7(), Ct),
            AuthorityErrorCodes.InvalidCommand);
    }

    [Fact]
    public async Task R10AnExpiryBeforeTheAuthorityHeldExpiryIsRecordedAsStopped()
    {
        // A hostile BusinessDb moved the job's expiry forward, so the sweeper's expiry path revokes early: the Authority's own expiry has not
        // passed, so the neutral STOPPED is recorded, never an unsupported EXPIRED.
        var approved = await ApprovedAsync();
        world.Clock.Advance(TimeSpan.FromHours(23));
        var revoked = await world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, null, approved.ImportJobId, "EXPIRED"), Guid.CreateVersion7(), Ct);
        Assert.Equal(("STOPPED", false), (revoked.ReasonCode, revoked.AlreadyRevoked));
        Assert.Equal("STOPPED", world.Store.ImportAuthorizations.Single().AuthorizationRevocationReasonCode);
        var body = world.Store.Journal.Single(e => e.JournalEventKind == ImportJournalKinds.Revoked).JournalEventBodyJson;
        Assert.Contains("\"revocation_reason\":\"STOPPED\"", body, StringComparison.Ordinal);
        Assert.Contains("\"revoked_by\":\"BusinessWorkload\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R10ApprovalNotBoundIsRecordedOnlyWhileNothingIsRegistered()
    {
        var approved = await ApprovedAsync();
        var item = world.Store.ImportItems.OrderBy(i => i.ItemOrdinal).First();
        item.RegisteredBySecurityCommandId = Guid.CreateVersion7();
        item.RecordRegisteredOn = world.Clock.GetUtcNow();
        var revoked = await world.Service.RevokeAsync(ImportWorld.Actor(world.Importer), new RevokeImportRequest(world.Org, null, approved.ImportJobId, "APPROVAL_NOT_BOUND"), Guid.CreateVersion7(), Ct);
        Assert.Equal("STOPPED", revoked.ReasonCode);
        Assert.Equal(ImportRevokers.Requester, world.Store.ImportAuthorizations.Single().AuthorizationRevokedByName);
    }

    [Fact]
    public async Task R10ApprovalNotBoundIsRecordedForAnUnregisteredApproval()
    {
        var approved = await ApprovedAsync();
        var revoked = await world.Service.RevokeAsync(ImportWorld.Actor(world.Importer), new RevokeImportRequest(world.Org, null, approved.ImportJobId, "APPROVAL_NOT_BOUND"), Guid.CreateVersion7(), Ct);
        Assert.Equal("APPROVAL_NOT_BOUND", revoked.ReasonCode);
    }

    [Theory]
    [InlineData("CANCELLED")]
    [InlineData("COMPLETED")]
    [InlineData("STOPPED")]
    public async Task R10TheRequestersPermittedReasonsAreRecordedWithTheAuthorityHeldCounts(string reason)
    {
        var approved = await ApprovedAsync();
        var items = world.Store.ImportItems.OrderBy(i => i.ItemOrdinal).ToList();
        items[0].RegisteredBySecurityCommandId = Guid.CreateVersion7();
        items[0].RecordRegisteredOn = world.Clock.GetUtcNow();
        items[0].FirstContentOperationId = Guid.CreateVersion7();
        items[0].FirstContentCommittedOn = world.Clock.GetUtcNow();
        var revoked = await world.Service.RevokeAsync(ImportWorld.Actor(world.Importer), new RevokeImportRequest(world.Org, null, approved.ImportJobId, reason), Guid.CreateVersion7(), Ct);
        Assert.Equal(reason, revoked.ReasonCode);
        var body = world.Store.Journal.Single(e => e.JournalEventKind == ImportJournalKinds.Revoked).JournalEventBodyJson;
        Assert.Contains($"\"revocation_reason\":\"{reason}\"", body, StringComparison.Ordinal);
        Assert.Contains($"\"approved_item_count\":{items.Count}", body, StringComparison.Ordinal);
        Assert.Contains("\"registered_item_count\":1", body, StringComparison.Ordinal);
        Assert.Contains("\"first_content_committed_item_count\":1", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R10TheFirstRecordedReasonIsKeptAgainstALaterPermittedReason()
    {
        var approved = await ApprovedAsync();
        await world.Service.RevokeAsync(ImportWorld.Actor(world.Importer), new RevokeImportRequest(world.Org, null, approved.ImportJobId, "COMPLETED"), Guid.CreateVersion7(), Ct);
        world.Clock.Advance(TimeSpan.FromHours(25));
        var again = await world.Service.RevokeAsync(null, new RevokeImportRequest(world.Org, null, approved.ImportJobId, "EXPIRED"), Guid.CreateVersion7(), Ct);
        Assert.Equal(("COMPLETED", true), (again.ReasonCode, again.AlreadyRevoked));
        Assert.Single(world.Store.Journal, e => e.JournalEventKind == ImportJournalKinds.Revoked);
    }

    // ---------------------------------------------------------------- evidence

    [Fact]
    public async Task EvidenceCarriesEachItemsApprovedDocumentEntryCount()
    {
        // Seventh AI review F3: the business takes the expected document versions of an item from the Authority's immutable approved count.
        var approved = await world.ApproveAsync(world.Approval([
            world.Root(1, "r/1", documents: [new ImportDocumentEntry(0, 1, world.FileField, ImportWorld.RandomHex(), 10), new ImportDocumentEntry(0, 2, world.FileField, ImportWorld.RandomHex(), 10)]),
            world.Root(2, "r/2")]));
        var evidence = await world.Service.GetEvidenceAsync(null, new ImportEvidenceRequest(world.Org, approved.ImportJobId), Guid.CreateVersion7(), Ct);
        Assert.Equal([2, 0], evidence.Items.OrderBy(i => i.ItemOrdinal).Select(i => i.ApprovedDocumentEntryCount));
    }

    [Fact]
    public async Task EvidenceComesFromAuthorityTablesOnly()
    {
        var approved = await world.ApproveAsync(world.Approval(Enumerable.Range(1, 3).Select(i => world.Root(i, "r/" + i)).ToList()));
        var evidence = await world.Service.GetEvidenceAsync(ImportWorld.Actor(world.Importer), new ImportEvidenceRequest(world.Org, approved.ImportJobId), Guid.CreateVersion7(), Ct);
        Assert.Equal((3, 0, 0, (int?)null), (evidence.ApprovedItemCount, evidence.RegisteredItemCount, evidence.FirstContentCommittedItemCount, evidence.NextOffset));
        Assert.All(evidence.Items, i => Assert.Equal((false, 0L, (Guid?)null, false), (i.Registered, i.CommittedContentRevision, i.CommittedOperationId, i.FirstContentCommittedUnderImport)));

        // Item 0 registered with a committed first head under the import and one attachment version; item 1 registered only.
        var items = world.Store.ImportItems.OrderBy(i => i.ItemOrdinal).ToList();
        var command = Guid.CreateVersion7();
        var operation = Guid.CreateVersion7();
        var commit = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        foreach (var item in items.Take(2))
        {
            item.RegisteredBySecurityCommandId = command;
            item.RecordRegisteredOn = world.Clock.GetUtcNow();
            world.Store.Heads.Add(new RecordContentHead { RecordContentHeadId = Guid.CreateVersion7(), OrganizationId = world.Org, FormRecordId = item.DerivedFormRecordId, CommittedManifestRoot = new byte[32], SignatureKeyVersion = 1 });
        }

        items[0].FirstContentOperationId = operation;
        items[0].FirstContentCommittedOn = world.Clock.GetUtcNow();
        var head = world.Head(items[0].DerivedFormRecordId);
        (head.CommittedContentRevision, head.CommittedOperationId, head.CurrentRecordManifestCommitId) = (2, Guid.CreateVersion7(), commit);
        world.Store.ManifestLeaves.Add(new RecordManifestLeaf { RecordManifestLeafId = Guid.CreateVersion7(), RecordManifestCommitId = commit, ManifestItemKindCode = (byte)ManifestItemKind.Attachment, ManifestItemId = attachment, AttachmentVersionNumber = 2 });
        world.Store.ManifestLeaves.Add(new RecordManifestLeaf { RecordManifestLeafId = Guid.CreateVersion7(), RecordManifestCommitId = commit, ManifestItemKindCode = (byte)ManifestItemKind.RecordHeader, ManifestItemId = items[0].DerivedFormRecordId });

        var page = await world.Service.GetEvidenceAsync(null, new ImportEvidenceRequest(world.Org, approved.ImportJobId, 0, 2), Guid.CreateVersion7(), Ct);
        Assert.Equal((2, 1, (int?)2), (page.RegisteredItemCount, page.FirstContentCommittedItemCount, page.NextOffset));
        Assert.Equal((true, 2L, true, operation), (page.Items[0].Registered, page.Items[0].CommittedContentRevision, page.Items[0].FirstContentCommittedUnderImport, page.Items[0].FirstContentOperationId.GetValueOrDefault()));
        Assert.Equal(new ImportAttachmentVersionEvidence(attachment, 2), Assert.Single(page.Items[0].AttachmentVersions));
        Assert.Equal((true, 0L, false), (page.Items[1].Registered, page.Items[1].CommittedContentRevision, page.Items[1].FirstContentCommittedUnderImport));
        var rest = await world.Service.GetEvidenceAsync(null, new ImportEvidenceRequest(world.Org, approved.ImportJobId, 2, 2), Guid.CreateVersion7(), Ct);
        Assert.Equal(("r/3", false, (int?)null), (Assert.Single(rest.Items).ItemPath, rest.Items[0].Registered, rest.NextOffset));

        await RefusedAsync(() => world.Service.GetEvidenceAsync(ImportWorld.Actor(world.Other), new ImportEvidenceRequest(world.Org, approved.ImportJobId), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);
        await RefusedAsync(() => world.Service.GetEvidenceAsync(null, new ImportEvidenceRequest(world.Org, approved.ImportJobId, 0, 251), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.InvalidCommand);
        await RefusedAsync(() => world.Service.GetEvidenceAsync(null, new ImportEvidenceRequest(world.Org, Guid.Empty), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);
        await RefusedAsync(() => world.Service.GetEvidenceAsync(ImportWorld.Actor(world.Other), new ImportEvidenceRequest(world.Org, approved.ImportJobId, -1), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);
        await RefusedAsync(() => world.Service.GetEvidenceAsync(null, new ImportEvidenceRequest(world.Org, Guid.CreateVersion7()), Guid.CreateVersion7(), Ct), ImportErrorCodes.AuthorizationNotAvailable);
    }
}
