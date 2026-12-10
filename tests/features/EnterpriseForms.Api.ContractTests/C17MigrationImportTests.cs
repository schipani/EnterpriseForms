using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Migration;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.Imports;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C17 (OD-AI-15, OD-AI-16; PB13-04, PB13-05, PB13-14 import side): a signed MigrationPackage (built here exactly as
/// docs/data-lifecycle/C17_MIGRATION_PACKAGE_FORMAT.md specifies) is verified, mapped and imported through the writer ports only. The
/// package signature is verified but confers nothing; foreign ids and owner claims never grant; owner mappings become ordinary ownership
/// transfers under the importer's context only after an approval; cross-organization packages need the signed target approval; history is
/// replayed as successive revisions with provenance; another user's or organization's job is not found.
/// </summary>
public sealed class C17MigrationImportTests
{
    internal const string KeyName = "export-manifest-seal-v1";
    private const string SessionDigest = "c2Vzc2lvbi1hLWRpZ2VzdC0wMDAwMDAwMDAwMDAwMDA=";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    internal static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid OtherOrganization = Guid.CreateVersion7();
    internal static readonly Guid Importer = Guid.CreateVersion7();
    private static readonly Guid Colleague = Guid.CreateVersion7();

    private static RequestContext Context(Guid? user = null, Guid? organization = null) =>
        new(organization ?? Organization, user ?? Importer, "https://issuer.test", (user ?? Importer).ToString("D"), "Importer", "assertion", Guid.CreateVersion7()) { SessionDigestBase64 = SessionDigest };

    // ---------------------------------------------------------------- tests

    [Fact]
    public async Task RoundTripCreatesFormsVersionsRecordsAndHistoryThroughTheWriterPortsOnly()
    {
        using var package = new Package();
        var world = new World(package);
        var job = await world.VerifiedAsync();
        Assert.Equal(MigrationImportJobStates.Verified, job.MigrationJobState);
        Assert.Equal((2, 3, 2, 2), (job.FormCount, job.VersionCount, job.RecordCount, job.HistoryRevisionCount));

        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);

        Assert.Equal(MigrationImportJobStates.Completed, done.MigrationJobState);
        Assert.Equal((2, 3, 2, 4), (done.ImportedFormCount, done.PublishedVersionCount, done.ImportedRecordCount, done.ImportedRevisionCount));
        Assert.Equal(2, job.DocumentCount);
        Assert.Equal(0, job.ExcludedChallengedRecordCount); // a complete package: nothing left out by the exporter
        Assert.Equal(MigrationImportJobStates.Verified, job.MigrationJobState);

        // Forms: new ids, the same stable keys; versions published in order with every source id rewritten.
        var caseForm = world.Forms.Single(f => f.Name == "Case");
        Assert.NotEqual(package.CaseForm, caseForm.Id);
        Assert.Equal(["evidence", "family_name", "notes", "phone", "status"], caseForm.Fields.Select(f => f.Key).Order(StringComparer.Ordinal));
        Assert.Equal(2, caseForm.Published.Count);
        Assert.All(world.Forms.SelectMany(f => f.Published), layout => Assert.DoesNotContain(package.SourceIds, id => layout.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(caseForm.Fields.Single(f => f.Key == "family_name").Id.ToString("D"), caseForm.Published[1], StringComparison.Ordinal);

        // History: created from revision 1 while the imported version 1 was current, then only the changes of each later revision, each under
        // the imported counterpart of its version (revision 3 under version 2); phone (dropped by version 2) stays stored and is never sent again.
        var root = world.Records.Single(r => r.ParentId is null);
        Assert.Equal(["Tremblay", "Tremblay-Roy", "Roy"], root.Revisions.Select(v => v.GetValueOrDefault("family_name")));
        Assert.Equal([1, 1, 2], root.PublishedVersionsAtRevision);
        Assert.Equal(("open", "555-0100"), (root.Revisions[0]["status"], root.Revisions[0]["phone"]));
        Assert.False(root.Revisions[1].ContainsKey("status"));
        Assert.Equal(string.Empty, root.Revisions[2]["status"]);
        Assert.All(root.Revisions.Skip(1), revision => Assert.False(revision.ContainsKey("phone")));
        Assert.Equal(0, done.SkippedValueCount);

        // Documents: both versions through the upload pipeline, in order, with the verified bytes; version 2 replaces version 1's attachment.
        Assert.Equal(2, world.Documents.Sessions.Count);
        Assert.Equal(package.DocumentV1, DocumentWriter.Bytes(world.Documents.Sessions[0]));
        Assert.Equal(package.DocumentV2, DocumentWriter.Bytes(world.Documents.Sessions[1]));
        Assert.Null(world.Documents.Sessions[0].Replaces);
        Assert.Equal(world.Documents.Sessions[0].Response.FileAttachmentId, world.Documents.Sessions[1].Replaces);
        Assert.All(world.Documents.Sessions, session => Assert.Equal(UploadSessionStates.Committed, session.Response.SessionState));
        Assert.Equal(0, done.SkippedDocumentCount);

        // Lifecycle: the root's Submitted status through the normal transition, after its content and children.
        Assert.Equal([(root.Id, "Submit")], world.Transitions);
        var child = world.Records.Single(r => r.ParentId is not null);
        Assert.Equal(root.Id, child.ParentId);
        Assert.Equal(world.Relationships.Single(), child.RelationshipId);

        // Provenance: one marker per committed revision, the source actor and time as metadata, never the native actor.
        // Target revisions: 1 create, 2 update, 3 document v1, 4 update, 5 document v2, 6 Submit.
        var provenance = world.Provenance.Where(p => p.FormRecordId == root.Id).OrderBy(p => p.ContentRevision).ToList();
        Assert.Equal([1L, 2L, 3L, 4L, 5L, 6L], provenance.Select(p => p.ContentRevision));
        Assert.Equal([1L, 2L, 2L, 3L, 3L, 3L], provenance.Select(p => p.SourceContentRevision));
        Assert.All(provenance, p => Assert.Equal((Importer, Organization), (p.ImportedByUserId, p.SourceOrganizationId)));
        Assert.Equal(package.Author, provenance[1].SourceActorPrincipalId);
        Assert.Equal(package.EditedOn, provenance[1].SourceAcceptedOn);
        Assert.Null(provenance[1].MappedActorUserId);
        Assert.Contains(world.Audit, a => a.EventAction == AuditActions.RecordRevisionImported);

        // Replaying a step after completion changes nothing (every write is keyed).
        var calls = world.WriterCalls;
        await world.Service.AdvanceAsync(Context(), job.MigrationImportJobId, Ct);
        Assert.Equal(calls, world.WriterCalls);
    }

    [Fact]
    public async Task AChildWhoseRelationshipWasNotImportedFailsAloneAndIsReported()
    {
        // Review C17-m12: the child's parent link names a relationship no definition of the package declares (so the definitions phase never
        // created it). That one record fails with a reported issue; the rest of the import completes.
        using var package = new Package();
        var unknown = Guid.CreateVersion7();
        var world = new World(package, edit: (name, bytes) => name == ExportEntryNames.Record(package.Child)
            ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(package.Relationship.ToString("D"), unknown.ToString("D"), StringComparison.Ordinal)) : bytes);
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);

        Assert.Contains(done.Issues, i => i.SourceEntityId == package.Child && i.Code == MigrationImportErrorCodes.RelationshipNotImported);
        Assert.Single(world.Records, r => r.ParentId is null);
        Assert.DoesNotContain(world.Records, r => r.ParentId is not null);
        Assert.True(done.FailedItemCount >= 1);
    }

    [Fact]
    public async Task ForgedOwnerAndCreatorIdsNeverGrantWithoutAnApprovedMapping()
    {
        // PB13-05: the owner claim names an id that is a real user of the importing organization; unmapped, it is ignored and reported.
        using var package = new Package { OwnerClaimUser = Colleague, CreatorClaimUser = Colleague };
        var world = new World(package);
        var job = await world.VerifiedAsync();
        var mapping = await world.Service.GetMappingAsync(Context(), job.MigrationImportJobId, Ct);
        Assert.Contains(mapping.Claims, c => c.SourcePrincipalId == Colleague && c.Usages.Contains(MigrationClaimUsages.Owner) && c.TargetPrincipalId is null);

        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);

        Assert.Empty(world.Transfers);
        Assert.All(world.Records, r => Assert.Equal(Importer, r.CreatedBy));
        Assert.Equal(0, done.AppliedOwnerCount);
        Assert.True(done.IgnoredClaimCount >= 1);
        Assert.All(world.Provenance, p => Assert.Null(p.MappedActorUserId));
    }

    [Fact]
    public async Task OwnerMappingIsApprovedByTheAuthorityAndAppliedAsAnOrdinaryTransferUnderTheImportersContext()
    {
        using var package = new Package();
        var world = new World(package);
        var job = await world.VerifiedAsync();
        var mapping = await world.Service.GetMappingAsync(Context(), job.MigrationImportJobId, Ct);
        var entries = mapping.Claims.Select(c => new MigrationIdentityMappingEntry(c.PrincipalKind, c.SourcePrincipalId, c.SourcePrincipalId == package.Owner ? Colleague : null)).ToList();
        var saved = await world.Service.UpdateMappingAsync(Context(), job.MigrationImportJobId, new UpdateMigrationIdentityMappingRequest(entries), job.ETag, Ct);

        // The importer is not an Organization Owner: the Authority refuses the owner mapping (approval is the Authority's).
        world.Identity.OrganizationOwners.Clear();
        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Service.ApproveAsync(Context(), job.MigrationImportJobId, new ApproveMigrationImportRequest(true), saved.ETag, Ct));
        Assert.Equal(AuthorityImportIdentityErrorCodes.OwnerApprovalRequired, refused.ErrorCode);
        Assert.Single(world.Identity.Approvals, a => a.Targets.Single().IsOwnerMapping);

        world.Identity.OrganizationOwners.Add(Importer);
        await world.Service.ApproveAsync(Context(), job.MigrationImportJobId, new ApproveMigrationImportRequest(true), saved.ETag, Ct);
        var done = await world.RunAsync(job.MigrationImportJobId);

        var transfer = Assert.Single(world.Transfers);
        Assert.Equal((Importer, Colleague, (Guid?)null), (transfer.Actor, transfer.Request.NewOwnerUserId, transfer.Request.NewOwnerTeamId));
        // Review C17-M7: the transfer names the job and the mapped source claim; no step-up flag is carried.
        Assert.Equal((job.MigrationImportJobId, "User", package.Owner), (transfer.Request.MigrationImportJobId, transfer.Request.SourcePrincipalKind, transfer.Request.SourcePrincipalId));
        Assert.Equal(world.Records.Single(r => r.ParentId is null).Id, transfer.RecordId);
        Assert.Equal(1, done.AppliedOwnerCount);
    }

    [Fact]
    public async Task ATargetThatIsNotAnActivePrincipalOfThisOrganizationIsRefused()
    {
        // PB13-04: a principal of another organization (or any unknown id) cannot be a mapping target.
        using var package = new Package();
        var world = new World(package);
        var job = await world.VerifiedAsync();
        var mapping = await world.Service.GetMappingAsync(Context(), job.MigrationImportJobId, Ct);
        var foreign = Guid.CreateVersion7();
        var entries = mapping.Claims.Select(c => new MigrationIdentityMappingEntry(c.PrincipalKind, c.SourcePrincipalId, foreign)).ToList();
        var ex = await Assert.ThrowsAsync<BusinessException>(() => world.Service.UpdateMappingAsync(Context(), job.MigrationImportJobId, new UpdateMigrationIdentityMappingRequest(entries), job.ETag, Ct));
        Assert.Equal(AuthorityImportIdentityErrorCodes.TargetUnavailable, ex.ErrorCode);

        // A mapping that names a claim the package does not hold, or leaves one out, is refused too.
        var forged = entries.Take(entries.Count - 1).Append(new MigrationIdentityMappingEntry("User", Guid.CreateVersion7(), null)).ToList();
        Assert.Equal(MigrationImportErrorCodes.MappingInvalid, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.UpdateMappingAsync(Context(), job.MigrationImportJobId, new UpdateMigrationIdentityMappingRequest(forged), job.ETag, Ct))).ErrorCode);
        Assert.Equal(MigrationImportErrorCodes.MappingIncomplete, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.UpdateMappingAsync(Context(), job.MigrationImportJobId, new UpdateMigrationIdentityMappingRequest(entries.Take(1).Select(e => e with { TargetPrincipalId = null }).ToList()), job.ETag, Ct))).ErrorCode);
    }

    [Fact]
    public async Task APackageOfAnotherOrganizationNeedsItsSignedTargetAndTheTargetApproval()
    {
        // Not destined here.
        using (var foreign = new Package { SourceOrganization = OtherOrganization })
        {
            var refused = await new World(foreign).RefusedAsync();
            Assert.Equal(MigrationPackageErrorCodes.TargetOrganizationMismatch, refused.ErrorCode);
        }

        // Destined here, but this organization never approved.
        using (var unapproved = new Package { SourceOrganization = OtherOrganization, TargetOrganization = Organization })
        {
            var refused = await new World(unapproved).RefusedAsync();
            Assert.Equal(MigrationPackageErrorCodes.CrossOrganizationNotApproved, refused.ErrorCode);
        }

        // Destined for a third organization although exported from this one.
        using (var elsewhere = new Package { TargetOrganization = OtherOrganization, TargetApprovedBy = Guid.CreateVersion7() })
        {
            Assert.Equal(MigrationPackageErrorCodes.TargetOrganizationMismatch, (await new World(elsewhere).RefusedAsync()).ErrorCode);
        }

        using var approved = new Package { SourceOrganization = OtherOrganization, TargetOrganization = Organization, TargetApprovedBy = Guid.CreateVersion7() };
        var world = new World(approved);
        var job = await world.VerifiedAsync();
        Assert.True(job.IsCrossOrganization);
        Assert.Equal(OtherOrganization, job.SourceOrganizationId);
    }

    [Fact]
    public async Task ASignatureFromAnotherKeyOrAChangedEntryIsRefusedBeforeAnythingIsCreated()
    {
        using var package = new Package();
        using (var otherKey = new Package())
        {
            var world = new World(package, keys: otherKey.Keys());
            Assert.Equal("IMPORT_ARCHIVE_SIGNATURE_INVALID", (await world.RefusedAsync()).ErrorCode);
        }

        var tampered = new World(package, edit: (name, bytes) => name.StartsWith("history/", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("Tremblay-Roy", "Tremblay-Rox", StringComparison.Ordinal)) : bytes, editAfterListing: true);
        Assert.Equal("IMPORT_ARCHIVE_INVALID", (await tampered.RefusedAsync()).ErrorCode);
        Assert.Empty(tampered.Forms);
        Assert.Equal(0, tampered.WriterCalls);

        // A document whose bytes differ from the signed manifest is refused when the package is completed, before anything is created.
        var document = new World(package, edit: (name, bytes) => name.StartsWith("documents/", StringComparison.Ordinal) && name.EndsWith("/2/evidence.pdf", StringComparison.Ordinal) ? bytes.Select((b, i) => i == 0 ? (byte)(b ^ 1) : b).ToArray() : bytes, editAfterListing: true);
        Assert.Equal("IMPORT_ARCHIVE_INVALID", (await document.RefusedAsync()).ErrorCode);
        Assert.Equal(0, document.WriterCalls);

        // An AuthorizedProjection archive is not a migration package.
        using var projection = new Package { Intent = "AuthorizedProjection" };
        Assert.Equal(MigrationPackageErrorCodes.IntentNotSupported, (await new World(projection).RefusedAsync()).ErrorCode);
    }

    [Fact]
    public async Task AnotherUsersOrAnotherOrganizationsJobIsNotFound()
    {
        using var package = new Package();
        var world = new World(package);
        var job = await world.VerifiedAsync();
        Assert.Equal(MigrationImportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.GetAsync(Context(Colleague), job.MigrationImportJobId, Ct))).ErrorCode);
        Assert.Equal(MigrationImportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.GetMappingAsync(Context(organization: OtherOrganization), job.MigrationImportJobId, Ct))).ErrorCode);
        Assert.Equal(MigrationImportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.AdvanceAsync(Context(Colleague), job.MigrationImportJobId, Ct))).ErrorCode);
    }

    [Fact]
    public async Task NothingRunsBeforeTheMappingIsApproved()
    {
        using var package = new Package();
        var world = new World(package);
        var job = await world.VerifiedAsync();
        Assert.Equal(MigrationImportErrorCodes.StateInvalid, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.AdvanceAsync(Context(), job.MigrationImportJobId, Ct))).ErrorCode);
        Assert.Equal(0, world.WriterCalls);
    }

    // ---------------------------------------------------------------- the package (C17_MIGRATION_PACKAGE_FORMAT.md)

    // ---------------------------------------------------------------- BL-DOCSEC-01 DS-2a review M1: partial packages

    [Fact]
    public async Task BlDocSec01APartialPackageIsIdentifiedAndNeedsTheAcknowledgementOfItsManifestDigest()
    {
        using var package = new Package { WithheldVersions = 2 };
        var world = new World(package);
        world.Identity.PublishedWithheldDocumentCount = 2;
        var job = await world.VerifiedAsync();
        Assert.Equal(MigrationImportJobStates.Verified, job.MigrationJobState);
        Assert.Equal((2, true, package.ManifestSha256Hex), (job.WithheldDocumentCount, job.PartialPackage, job.PackageManifestSha256Hex));
        Assert.Contains(job.Issues, i => i.SourceEntityId == package.Root && i.Code == MigrationImportErrorCodes.DocumentsWithheld);
        Assert.Equal(0, job.ExcludedChallengedRecordCount);

        // Without the acknowledgement, or with the acknowledgement of another digest, the approval is refused before the Authority is asked.
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<BusinessException>(() => world.MapAndApproveAsync(job, ignoreAll: true))).ErrorCode);
        var current = await world.Service.GetAsync(Context(), job.MigrationImportJobId, Ct);
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<BusinessException>(() => world.MapAndApproveAsync(current, ignoreAll: true, new string('c', 64)))).ErrorCode);
        Assert.Empty(world.Identity.Approvals);

        // A modified client that skips the business check: the Authority refuses without the acknowledgement of its own publication.
        var user = new DelegatedUserContext("https://issuer.test", Importer.ToString("D"), Organization, "assertion");
        var forged = new AuthorityApproveImportIdentityMappingRequest(Organization, job.MigrationImportJobId, new string('d', 64), [], "step-up", package.ExportAuthorizationId, package.ManifestSha256Hex);
        Assert.Equal("IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED", (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Identity.ApproveAsync(user, forged, Ct))).ErrorCode);

        // Nothing runs before an acknowledged approval.
        await Assert.ThrowsAsync<BusinessException>(() => world.Service.AdvanceAsync(Context(), job.MigrationImportJobId, Ct));
        Assert.Equal(0, world.WriterCalls);
    }

    [Fact]
    public async Task BlDocSec01AnAcknowledgedPartialPackageImportsWithoutTheWithheldVersionsAndEndsPartiallyCompleted()
    {
        using var package = new Package { WithheldVersions = 2, ExcludedChallengedRecords = 3 };
        var world = new World(package);
        world.Identity.PublishedWithheldDocumentCount = 2;
        world.Identity.PublishedExcludedChallengedRecordCount = 3;
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true, package.ManifestSha256Hex);
        Assert.Equal(package.ManifestSha256Hex, world.Identity.Accepted.Single().Request.AcknowledgedPartialPackageManifestSha256Hex);
        var done = await world.RunAsync(job.MigrationImportJobId);

        Assert.Equal(MigrationImportJobStates.PartiallyCompleted, done.MigrationJobState);
        Assert.Equal((2, true), (done.WithheldDocumentCount, done.PartialPackage));
        Assert.Equal(3, done.ExcludedChallengedRecordCount);
        Assert.Equal(2, world.Documents.Sessions.Count); // the two included versions only
        Assert.Equal(0, done.SkippedDocumentCount);
        Assert.Contains(done.Issues, i => i.SourceEntityId == package.Root && i.Code == MigrationImportErrorCodes.DocumentsWithheld);

        // The audit evidence keeps both exclusion classifications (withheld Protected documents, excluded challenged records) as counts.
        var ended = world.Audit.Last();
        Assert.Contains("\"withheldDocumentCount\":2", ended.EventMetadataJson, StringComparison.Ordinal);
        Assert.Contains("\"excludedChallengedRecordCount\":3", ended.EventMetadataJson, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- owner decision C-255: a package that excluded challenged records is partial

    [Fact]
    public async Task BlDocSec01AChallengedOnlyPartialPackageNeedsTheAcknowledgementOfItsManifestDigest()
    {
        using var package = new Package { ExcludedChallengedRecords = 3 };
        var world = new World(package);
        world.Identity.PublishedExcludedChallengedRecordCount = 3;
        var job = await world.VerifiedAsync();
        Assert.Equal(MigrationImportJobStates.Verified, job.MigrationJobState);
        Assert.Equal((0, 3, true, package.ManifestSha256Hex), (job.WithheldDocumentCount, job.ExcludedChallengedRecordCount, job.PartialPackage, job.PackageManifestSha256Hex));

        // Without the acknowledgement, or with the acknowledgement of another digest, the approval is refused before the Authority is asked.
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<BusinessException>(() => world.MapAndApproveAsync(job, ignoreAll: true))).ErrorCode);
        var current = await world.Service.GetAsync(Context(), job.MigrationImportJobId, Ct);
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<BusinessException>(() => world.MapAndApproveAsync(current, ignoreAll: true, new string('c', 64)))).ErrorCode);
        Assert.Empty(world.Identity.Approvals);

        // A modified client that skips the business check: the Authority refuses without the acknowledgement, or with another digest, of its own publication.
        var user = new DelegatedUserContext("https://issuer.test", Importer.ToString("D"), Organization, "assertion");
        var forged = new AuthorityApproveImportIdentityMappingRequest(Organization, job.MigrationImportJobId, new string('d', 64), [], "step-up", package.ExportAuthorizationId, package.ManifestSha256Hex);
        Assert.Equal("IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED", (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Identity.ApproveAsync(user, forged, Ct))).ErrorCode);
        Assert.Equal("IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED", (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Identity.ApproveAsync(user, forged with { AcknowledgedPartialPackageManifestSha256Hex = new string('c', 64) }, Ct))).ErrorCode);

        // Nothing runs before an acknowledged approval.
        await Assert.ThrowsAsync<BusinessException>(() => world.Service.AdvanceAsync(Context(), job.MigrationImportJobId, Ct));
        Assert.Equal(0, world.WriterCalls);
    }

    [Fact]
    public async Task BlDocSec01AnAcknowledgedChallengedOnlyPartialPackageImportsAndEndsPartiallyCompletedNeverComplete()
    {
        using var package = new Package { ExcludedChallengedRecords = 3 };
        var world = new World(package);
        world.Identity.PublishedExcludedChallengedRecordCount = 3;
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true, package.ManifestSha256Hex);
        Assert.Equal(package.ManifestSha256Hex, world.Identity.Accepted.Single().Request.AcknowledgedPartialPackageManifestSha256Hex);
        var done = await world.RunAsync(job.MigrationImportJobId);

        Assert.Equal(MigrationImportJobStates.PartiallyCompleted, done.MigrationJobState);
        Assert.Equal((0, 3, true), (done.WithheldDocumentCount, done.ExcludedChallengedRecordCount, done.PartialPackage));
        Assert.Equal(0, done.FailedItemCount + done.SkippedDocumentCount + done.SkippedValueCount); // nothing else is incomplete: only the exclusion makes it partial

        // The mapping approval and the end of the import carry the Authority's count and the package's, never a complete outcome.
        var approved = world.Audit.Single(e => e.EventMetadataJson.Contains("mappingDigest", StringComparison.Ordinal));
        Assert.Contains("\"excludedChallengedRecordCount\":3", approved.EventMetadataJson, StringComparison.Ordinal);
        var ended = world.Audit.Last();
        Assert.Contains("\"withheldDocumentCount\":0", ended.EventMetadataJson, StringComparison.Ordinal);
        Assert.Contains("\"excludedChallengedRecordCount\":3", ended.EventMetadataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BlDocSec01AChallengedOnlyStepWithoutTheRecordedAcknowledgementIsRefusedAndTheAuthorityCountMustAgree()
    {
        using var package = new Package { ExcludedChallengedRecords = 2 };
        var world = new World(package);
        world.Identity.PublishedExcludedChallengedRecordCount = 2;
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true, package.ManifestSha256Hex);

        // A retry or resume after the acknowledgement was removed from the job (a BusinessDb write) is refused before anything is written.
        world.StoredJobs.Single().AcknowledgedPartialPackageManifestSha256Hex = null;
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.AdvanceAsync(Context(), job.MigrationImportJobId, Ct))).ErrorCode);
        Assert.Equal(0, world.WriterCalls);

        // The Authority publishing a different count than the sealed package states is not accepted (the approval is refused, not recorded).
        using var other = new Package { ExcludedChallengedRecords = 2 };
        var disagreeing = new World(other);
        disagreeing.Identity.PublishedExcludedChallengedRecordCount = 5;
        var verified = await disagreeing.VerifiedAsync();
        Assert.Equal("AUTHORITY_RESPONSE_INVALID", (await Assert.ThrowsAsync<BusinessException>(() => disagreeing.MapAndApproveAsync(verified, ignoreAll: true, other.ManifestSha256Hex))).ErrorCode);
        Assert.Null(disagreeing.StoredJobs.Single().AcknowledgedPartialPackageManifestSha256Hex);
    }

    [Fact]
    public async Task BlDocSec01AStepWithoutTheRecordedAcknowledgementIsRefusedAndACompletePackageNeedsNone()
    {
        using var package = new Package { WithheldVersions = 1 };
        var world = new World(package);
        world.Identity.PublishedWithheldDocumentCount = 1;
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true, package.ManifestSha256Hex);

        // A retry or resume after the acknowledgement was removed from the job (a BusinessDb write) is refused before anything is written.
        world.StoredJobs.Single().AcknowledgedPartialPackageManifestSha256Hex = null;
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<BusinessException>(() => world.Service.AdvanceAsync(Context(), job.MigrationImportJobId, Ct))).ErrorCode);
        Assert.Equal(0, world.WriterCalls);

        using var complete = new Package();
        var other = new World(complete);
        var verified = await other.VerifiedAsync();
        Assert.False(verified.PartialPackage);
        await other.MapAndApproveAsync(verified, ignoreAll: true);
        Assert.Null(other.Identity.Accepted.Single().Request.AcknowledgedPartialPackageManifestSha256Hex);
        Assert.Equal(MigrationImportJobStates.Completed, (await other.RunAsync(verified.MigrationImportJobId)).MigrationJobState);
    }

    [Fact]
    public async Task BlDocSec01AVersionRemovedFromTheSourceHeadIsReportedAndNeverMadeALiveDocument()
    {
        using var package = new Package { RemovedDocument = true };
        var world = new World(package);
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);

        // WP-D review M1: the package keeps the removed version's bytes as evidence; the import uploads only the two head versions and
        // reports the removed one per document.
        Assert.Equal(2, world.Documents.Sessions.Count);
        Assert.Equal(1, done.SkippedDocumentCount);
        Assert.Contains(done.Issues, i => i.SourceEntityId == package.RemovedAttachment && i.Code == MigrationImportErrorCodes.DocumentRemovedFromHead);
    }

    [Fact]
    public async Task BlDocSec01AVersionRemovedAfterEarlierRevisionsIsNeverMadeLiveThroughHistoryReplay()
    {
        // WP-D round-2 N1: the attachment was added at revision 2, soft-deleted at revision 4 and the record exported at revision 5 with
        // history. Revisions 2 and 3 reference it without any flag (it was on the record then); only the signed manifest's head disposition
        // says it is removed from the exported head, and the replay of revision 2 must not upload it.
        using var package = new Package { RemovedDocument = true, RemovedAfterHistory = true };
        var world = new World(package);
        var job = await world.VerifiedAsync();
        Assert.Equal(4, job.HistoryRevisionCount);
        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);

        Assert.Equal(2, world.Documents.Sessions.Count);
        Assert.DoesNotContain(world.Documents.Sessions, s => DocumentWriter.Bytes(s).SequenceEqual(package.RemovedDocumentBytes));
        Assert.Equal(1, done.SkippedDocumentCount);
        Assert.Contains(done.Issues, i => i.SourceEntityId == package.RemovedAttachment && i.Code == MigrationImportErrorCodes.DocumentRemovedFromHead);
        Assert.DoesNotContain(done.Issues, i => i.SourceEntityId == package.RemovedAttachment && i.Code != MigrationImportErrorCodes.DocumentRemovedFromHead);
    }

    [Fact]
    public async Task BlDocSec01ARemovedFromHeadFlagTheSignedManifestDoesNotCarryIsRefused()
    {
        using var package = new Package { RemovedDocument = true, RemovedDispositionUnsigned = true };
        var world = new World(package);
        Assert.Equal("IMPORT_ARCHIVE_INVALID", (await world.RefusedAsync()).ErrorCode);
        Assert.Equal(0, world.WriterCalls);
    }

    [Fact]
    public async Task BlDocSec01ALaterVersionIsImportedWhenEveryEarlierVersionIsAbsentFromTheCertifiedPackage()
    {
        // WP-D review minor 7: version 1 was disposed under retention before the export (the Authority-certified package does not carry it);
        // version 2 starts the imported document instead of being skipped as missing bytes.
        using var package = new Package { FirstVersionDisposed = true };
        var world = new World(package);
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);

        var session = Assert.Single(world.Documents.Sessions);
        Assert.Equal(package.DocumentV2, DocumentWriter.Bytes(session));
        Assert.Null(session.Replaces);
        // The history revision that referenced the disposed version still reports its absence (never filled in).
        Assert.Equal(1, done.SkippedDocumentCount);
        Assert.Contains(done.Issues, i => i.SourceEntityId == package.Attachment && i.Code == MigrationImportErrorCodes.DocumentBytesMissing);
    }

    [Fact]
    public async Task BlDocSec01AVersionGapOfAPackagePublishedBeforeWpDIsReportedAsMissingBytes()
    {
        // WP-D round-2 N3: without the signed retainedVersionsComplete marker the Authority never verified the retained-version inventory, so
        // the absent version 1 may be an omission: version 2 is not started as a new document and the gap is reported.
        using var package = new Package { FirstVersionDisposed = true, PublishedBeforeWpD = true };
        var world = new World(package);
        var job = await world.VerifiedAsync();
        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);

        Assert.Empty(world.Documents.Sessions);
        Assert.Equal(2, done.SkippedDocumentCount);
        Assert.Contains(done.Issues, i => i.SourceEntityId == package.Attachment && i.Code == MigrationImportErrorCodes.DocumentBytesMissing);
    }

    [Fact]
    public async Task BlDocSec01AWithheldListChangedWithoutTheSealOrADisagreeingRecordCountIsRefused()
    {
        using var stripped = new Package { WithheldVersions = 1, ManifestAfterSigning = bytes =>
        {
            var node = JsonNode.Parse(bytes)!.AsObject();
            node.Remove("withheldDocuments");
            node.Remove("fidelity");
            return Encoding.UTF8.GetBytes(node.ToJsonString());
        } };
        var first = new World(stripped);
        Assert.IsType<BusinessException>(await Record.ExceptionAsync(first.UploadAsync));
        Assert.Equal(0, first.WriterCalls);

        using var disagreeing = new Package { WithheldVersions = 2, RecordWithheldCountOverride = 1 };
        var second = new World(disagreeing);
        Assert.Equal("IMPORT_ARCHIVE_INVALID", (await second.RefusedAsync()).ErrorCode);
        Assert.Equal(0, second.WriterCalls);
    }

    internal sealed class Package : IDisposable
    {
        public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public Guid SourceOrganization { get; set; } = Organization;
        public Guid? TargetOrganization { get; set; }
        public Guid? TargetApprovedBy { get; set; }
        public string Intent { get; set; } = "MigrationPackage";
        public Guid Owner { get; } = Guid.CreateVersion7();
        public Guid Author { get; } = Guid.CreateVersion7();
        public Guid? OwnerClaimUser { get; set; }
        public Guid? CreatorClaimUser { get; set; }
        public DateTimeOffset EditedOn { get; } = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);

        public Guid CaseForm { get; } = Guid.CreateVersion7();
        public Guid AddressForm { get; } = Guid.CreateVersion7();
        public Guid FamilyName { get; } = Guid.CreateVersion7();
        public Guid Notes { get; } = Guid.CreateVersion7();
        public Guid Status { get; } = Guid.CreateVersion7();
        public Guid Open { get; } = Guid.CreateVersion7();
        public Guid Closed { get; } = Guid.CreateVersion7();
        public Guid Witnesses { get; } = Guid.CreateVersion7();
        public Guid Street { get; } = Guid.CreateVersion7();
        public Guid Phone { get; } = Guid.CreateVersion7();
        public Guid Evidence { get; } = Guid.CreateVersion7();
        public Guid Attachment { get; } = Guid.CreateVersion7();
        public byte[] DocumentV1 { get; set; } = Encoding.UTF8.GetBytes("%PDF-1.7 first version of the evidence");
        public byte[] DocumentV2 { get; set; } = Encoding.UTF8.GetBytes("%PDF-1.7 second version of the evidence, longer");
        public string RootStatus { get; set; } = "Submitted";
        public Guid Relationship { get; } = Guid.CreateVersion7();
        public Guid CaseV1 { get; } = Guid.CreateVersion7();
        public Guid CaseV2 { get; } = Guid.CreateVersion7();
        public Guid AddressV1 { get; } = Guid.CreateVersion7();
        public Guid Root { get; } = Guid.CreateVersion7();
        public Guid Child { get; } = Guid.CreateVersion7();

        /// <summary>BL-DOCSEC-01 DS-2a review M1: the number of Protected document versions the signed manifest withholds (a partial package).</summary>
        public int WithheldVersions { get; set; }

        /// <summary>Owner decision C-255: the challenged records the export left out (the sealed governance block's count). Above zero the package is partial.</summary>
        public int ExcludedChallengedRecords { get; set; }

        /// <summary>When set, the root record entry states this withheld count instead of the manifest's.</summary>
        public int? RecordWithheldCountOverride { get; set; }

        public Guid ProtectedAttachment { get; } = Guid.CreateVersion7();

        /// <summary>WP-D review M1: the root record carries a version of a second attachment removed from its head before the export.</summary>
        public bool RemovedDocument { get; set; }

        /// <summary>When set with <see cref="RemovedDocument"/>, the signed manifest does not classify it RemovedFromHead (an entry/manifest disagreement).</summary>
        public bool RemovedDispositionUnsigned { get; set; }

        public Guid RemovedAttachment { get; } = Guid.CreateVersion7();

        /// <summary>
        /// WP-D round-2 N1 (with <see cref="RemovedDocument"/>): the removed attachment was added at revision 2 and soft-deleted at revision 4;
        /// the record is exported at revision 5 with history 1 … 4, so revisions 2 and 3 reference it while it was still on the record.
        /// </summary>
        public bool RemovedAfterHistory { get; set; }

        /// <summary>WP-D round-2 N3: the signed governance block has no <c>retainedVersionsComplete</c> marker (a package published before WP-D).</summary>
        public bool PublishedBeforeWpD { get; set; }

        /// <summary>WP-D review minor 7: version 1 of the evidence was disposed under retention before the export (absent from the package).</summary>
        public bool FirstVersionDisposed { get; set; }

        public byte[] RemovedDocumentBytes { get; } = Encoding.UTF8.GetBytes("%PDF-1.7 a document removed from the record");

        /// <summary>The export authorization and manifest digest of the last build (the Authority's publication of it).</summary>
        public Guid ExportAuthorizationId { get; private set; }

        public string ManifestSha256Hex { get; private set; } = string.Empty;

        /// <summary>Rewrites the manifest after the statement is signed (members added or removed without a valid seal).</summary>
        public Func<byte[], byte[]>? ManifestAfterSigning { get; set; }

        public IReadOnlyList<Guid> SourceIds => [CaseForm, AddressForm, FamilyName, Notes, Status, Open, Closed, Witnesses, Street, Relationship, Phone, Evidence];

        public void Dispose() => Key.Dispose();

        public AuthorityExportSigningKeys Keys()
        {
            var spki = Key.ExportSubjectPublicKeyInfo();
            return new AuthorityExportSigningKeys("ES256", ExportManifestSealV1.Domain, true,
                [new AuthorityExportSigningKey(KeyName, 1, Convert.ToBase64String(spki), Convert.ToHexStringLower(SHA256.HashData(spki)), null, null, true)]);
        }

        private static object[] ItemsOf(object[] values) => values.Select(v => JsonSerializer.SerializeToNode(v)!)
            .Select(v => (object)new { itemKind = (string)v["itemKind"]!, itemId = (Guid)v["itemId"]!, fieldDefinitionId = (Guid)v["fieldDefinitionId"]!, formRecordGroupId = (Guid?)v["formRecordGroupId"] }).ToArray();

        private static string Layout(string title, params (Guid Field, string Label)[] fields) => JsonSerializer.Serialize(new
        {
            layoutSchemaVersion = 1,
            title,
            sections = new[] { new { sectionKey = "main", title, gridColumns = 4, elements = fields.Select(f => new { kind = "field", fieldDefinitionId = f.Field, control = "text", label = f.Label }).ToArray() } },
        });

        private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value);

        private static object Claim(Guid? id) => id is { } user ? new { principalKind = "User", sourcePrincipalId = user } : null!;

        private static JsonObject RecordEntry(Guid record, Guid form, Guid version, long revision, Guid operation, IEnumerable<object> values, IEnumerable<Guid> children, IEnumerable<object> childLinks,
            Guid? owner, Guid? creator, object? provenance = null, IEnumerable<object>? documents = null, string status = "Draft", DateTimeOffset? submittedOn = null, object? parentLink = null)
        {
            var node = JsonSerializer.SerializeToNode(new
            {
                schemaVersion = 2, formRecordId = record, formDefinitionId = form, formVersionId = version, contentRevision = revision, committedOperationId = operation,
                projection = "Complete", recordStatus = status, submittedOn, dateTimeTimeZone = "America/Toronto",
                values, childFormRecordIds = children, documents = documents ?? Array.Empty<object>(), ownerClaim = owner is null ? null : Claim(owner), createdByClaim = creator is null ? null : Claim(creator), parentLink,
            })!.AsObject();
            if (provenance is not null)
            {
                foreach (var (key, value) in JsonSerializer.SerializeToNode(provenance)!.AsObject().ToList())
                {
                    node[key] = value?.DeepClone();
                }
            }

            return node;
        }

        private static object Value(Guid field, Guid? group, string type, object value, Guid? option = null) =>
            new { fieldDefinitionId = field, formRecordGroupId = group, itemKind = option is null ? "FieldValue" : "FieldSelection", itemId = Guid.CreateVersion7(), fieldDataType = type, value = Element(value), fieldOptionId = option, optionLabel = (string?)null };

        /// <summary>C17 integration: builds the package another way (the export lane's typed format) instead of the hand-written entries below.</summary>
        public Func<Package, Task<byte[]>>? Builder { get; set; }

        public async Task<byte[]> BuildAsync(Func<string, byte[], byte[]>? edit = null, bool editAfterListing = false)
        {
            if (Builder is not null && edit is null)
            {
                return await Builder(this);
            }

            var entries = new List<(string Name, byte[] Data)>();
            var listed = new List<object>();
            void Add(string name, object content)
            {
                var data = content as byte[] ?? JsonSerializer.SerializeToUtf8Bytes(content, Web);
                if (!editAfterListing)
                {
                    data = edit?.Invoke(name, data) ?? data;
                }

                listed.Add(new { entryName = name, sha256 = Sha(data), byteLength = (long)data.Length });
                entries.Add((name, editAfterListing ? edit?.Invoke(name, data) ?? data : data));
            }

            var witnessEntry = Guid.CreateVersion7();
            var ops = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
            var rootRevision = RemovedAfterHistory ? 5L : 3L;
            // Phone is placed in version 1 only: its value stays stored (retained) in later revisions and is never sent again.
            var rootValues = new object[] { Value(FamilyName, null, "String", "Roy"), Value(Notes, witnessEntry, "String", "seen at noon"), Value(Phone, null, "String", "555-0100") };
            var doc1 = new { fileAttachmentId = Attachment, versionNumber = 1, fieldDefinitionId = Evidence, entryName = "documents/" + Attachment.ToString("D") + "/1/evidence.pdf", contentType = "application/pdf", byteLength = (long)DocumentV1.Length, sha256 = Sha(DocumentV1), retainedVersion = true };
            var doc2 = new { fileAttachmentId = Attachment, versionNumber = 2, fieldDefinitionId = Evidence, entryName = "documents/" + Attachment.ToString("D") + "/2/evidence.pdf", contentType = "application/pdf", byteLength = (long)DocumentV2.Length, sha256 = Sha(DocumentV2), retainedVersion = false };
            var removedDoc = new { fileAttachmentId = RemovedAttachment, versionNumber = 1, fieldDefinitionId = Evidence, entryName = "documents/" + RemovedAttachment.ToString("D") + "/1/removed.pdf", contentType = "application/pdf", byteLength = (long)RemovedDocumentBytes.Length, sha256 = Sha(RemovedDocumentBytes), retainedVersion = true, removedFromHead = true };
            var childValues = new object[] { Value(Street, null, "String", "1 rue Principale") };
            var rootEntry = RecordEntry(Root, CaseForm, CaseV2, rootRevision, ops[2], rootValues, [Child], [], OwnerClaimUser ?? Owner, CreatorClaimUser ?? Author,
                documents: (FirstVersionDisposed ? new object[] { doc2 } : [doc1, doc2]).Concat(RemovedDocument ? [removedDoc] : Array.Empty<object>()).ToArray(), status: RootStatus, submittedOn: RootStatus == "Draft" ? null : EditedOn.AddDays(1));
            if ((RecordWithheldCountOverride ?? WithheldVersions) is > 0 and var recordWithheld)
            {
                rootEntry["withheldDocumentCount"] = recordWithheld;
            }
            var childEntry = RecordEntry(Child, AddressForm, AddressV1, 1, ops[3], childValues, [], [], null, Author, parentLink: new { parentFormRecordId = Root, formRelationshipDefinitionId = Relationship, listSortOrder = 1L });
            var caseV1Layout = Layout("Case", (FamilyName, "Family name"), (Status, "Status"), (Phone, "Phone"), (Evidence, "Evidence"));
            var caseV2Layout = Layout("Case", (FamilyName, "Family name"), (Status, "Status"), (Notes, "Notes"), (Evidence, "Evidence"));
            var addressLayout = Layout("Address", (Street, "Street"));
            var history1Values = new object[] { Value(FamilyName, null, "String", "Tremblay"), Value(Status, null, "Option", Open.ToString("D"), Open), Value(Phone, null, "String", "555-0100") };
            var history2Values = new object[] { Value(FamilyName, null, "String", "Tremblay-Roy"), Value(Status, null, "Option", Open.ToString("D"), Open), Value(Phone, null, "String", "555-0100") };
            var history1 = RecordEntry(Root, CaseForm, CaseV1, 1, ops[0], history1Values, [], [], OwnerClaimUser ?? Owner, CreatorClaimUser ?? Author,
                new { acceptedOn = EditedOn.AddDays(-1), actorClaim = (object?)null, actorKind = "Unknown" });
            var attachmentReference = new { fileAttachmentId = Attachment, versionNumber = 1, fieldDefinitionId = Evidence };
            var removedReference = new { fileAttachmentId = RemovedAttachment, versionNumber = 1, fieldDefinitionId = Evidence };
            var history2 = RecordEntry(Root, CaseForm, CaseV1, 2, ops[1], history2Values, [], [], OwnerClaimUser ?? Owner, CreatorClaimUser ?? Author,
                new { acceptedOn = EditedOn, actorClaim = Claim(Author), actorKind = "User" }, documents: RemovedAfterHistory ? [attachmentReference, removedReference] : [attachmentReference]);
            // WP-D round-2 N1: revision 3 still carries the removed attachment; revision 4 soft-deleted it.
            var history3Values = new object[] { Value(FamilyName, null, "String", "Tremblay-Roy"), Value(Status, null, "Option", Open.ToString("D"), Open), Value(Phone, null, "String", "555-0101") };
            var history4Values = new object[] { Value(FamilyName, null, "String", "Tremblay-Roy"), Value(Status, null, "Option", Open.ToString("D"), Open), Value(Phone, null, "String", "555-0102") };
            var history3 = RecordEntry(Root, CaseForm, CaseV1, 3, ops[4], history3Values, [], [], OwnerClaimUser ?? Owner, CreatorClaimUser ?? Author,
                new { acceptedOn = EditedOn.AddHours(1), actorClaim = Claim(Author), actorKind = "User" }, documents: [attachmentReference, removedReference]);
            var history4 = RecordEntry(Root, CaseForm, CaseV1, 4, ops[5], history4Values, [], [], OwnerClaimUser ?? Owner, CreatorClaimUser ?? Author,
                new { acceptedOn = EditedOn.AddHours(2), actorClaim = Claim(Author), actorKind = "User" }, documents: [attachmentReference]);

            Add(ExportEntryNames.Record(Root), rootEntry);
            Add(ExportEntryNames.Record(Child), childEntry);
            if (!FirstVersionDisposed)
            {
                Add(doc1.entryName, DocumentV1);
            }

            Add(doc2.entryName, DocumentV2);
            if (RemovedDocument)
            {
                Add(removedDoc.entryName, RemovedDocumentBytes);
            }
            Add("layouts/" + CaseV2.ToString("D") + ".json", new { formVersionId = CaseV2 });
            Add("definitions/forms/" + CaseForm.ToString("D") + ".json", new
            {
                schemaVersion = 1, formDefinitionId = CaseForm, formDefinitionName = "Case", formDefinitionDescription = "", nameSourceLanguageCode = "en", versionBehavior = "Latest", lifecycleStatus = "Active", currentFormVersionId = CaseV2,
                fields = new object[]
                {
                    new { fieldDefinitionId = Phone, fieldKey = "phone", fieldDisplayName = "Phone", fieldDescription = "", fieldDataType = "String", fieldClassification = "Internal", fieldProtectionMode = "Standard", isSearchable = false, lifecycleStatus = "Available", optionSelectionMode = "Single", groupDefinitionId = (Guid?)null, options = Array.Empty<object>() },
                    new { fieldDefinitionId = Evidence, fieldKey = "evidence", fieldDisplayName = "Evidence", fieldDescription = "", fieldDataType = "File", fieldClassification = "Confidential", fieldProtectionMode = "ApplicationEncrypted", isSearchable = false, lifecycleStatus = "Available", optionSelectionMode = "Single", groupDefinitionId = (Guid?)null, options = Array.Empty<object>() },
                    new { fieldDefinitionId = FamilyName, fieldKey = "family_name", fieldDisplayName = "Family name", fieldDescription = "", fieldDataType = "String", fieldClassification = "Confidential", fieldProtectionMode = "ApplicationEncrypted", isSearchable = false, lifecycleStatus = "Available", optionSelectionMode = "Single", groupDefinitionId = (Guid?)null, options = Array.Empty<object>() },
                    new { fieldDefinitionId = Notes, fieldKey = "notes", fieldDisplayName = "Notes", fieldDescription = "", fieldDataType = "String", fieldClassification = "Confidential", fieldProtectionMode = "ApplicationEncrypted", isSearchable = false, lifecycleStatus = "Available", optionSelectionMode = "Single", groupDefinitionId = (Guid?)Witnesses, options = Array.Empty<object>() },
                    new { fieldDefinitionId = Status, fieldKey = "status", fieldDisplayName = "Status", fieldDescription = "", fieldDataType = "Option", fieldClassification = "Internal", fieldProtectionMode = "Standard", isSearchable = false, lifecycleStatus = "Available", optionSelectionMode = "Single", groupDefinitionId = (Guid?)null,
                        options = new object[] { new { fieldOptionId = Open, optionKey = "open", optionDisplayText = "Open", optionSortOrder = 1, isActive = true }, new { fieldOptionId = Closed, optionKey = "closed", optionDisplayText = "Closed", optionSortOrder = 2, isActive = false } } },
                },
                groups = new[] { new { groupDefinitionId = Witnesses, groupKey = "witnesses", groupDisplayName = "Witnesses", lifecycleStatus = "Available" } },
                relationships = new[] { new { formRelationshipDefinitionId = Relationship, relationshipDefinitionKey = "addresses", relationshipDisplayName = "Addresses", childFormDefinitionId = AddressForm, minimumChildCount = 0, maximumChildCount = 250, lifecycleStatus = "Active" } },
                versions = new[] { new { formVersionId = CaseV1, versionNumber = 1, layoutSchemaVersion = 1, publishedOn = EditedOn, changeReason = "first", restoredFromFormVersionId = (Guid?)null }, new { formVersionId = CaseV2, versionNumber = 2, layoutSchemaVersion = 1, publishedOn = EditedOn, changeReason = "second", restoredFromFormVersionId = (Guid?)null } },
            });
            Add("definitions/versions/" + CaseV1.ToString("D") + ".json", new { schemaVersion = 1, formVersionId = CaseV1, formDefinitionId = CaseForm, versionNumber = 1, layoutSchemaVersion = 1, layout = JsonNode.Parse(caseV1Layout) });
            Add("definitions/versions/" + CaseV2.ToString("D") + ".json", new { schemaVersion = 1, formVersionId = CaseV2, formDefinitionId = CaseForm, versionNumber = 2, layoutSchemaVersion = 1, layout = JsonNode.Parse(caseV2Layout) });
            Add("definitions/forms/" + AddressForm.ToString("D") + ".json", new
            {
                schemaVersion = 1, formDefinitionId = AddressForm, formDefinitionName = "Address", formDefinitionDescription = "", nameSourceLanguageCode = "fr", versionBehavior = "Latest", lifecycleStatus = "Active", currentFormVersionId = AddressV1,
                fields = new[] { new { fieldDefinitionId = Street, fieldKey = "street", fieldDisplayName = "Street", fieldDescription = "", fieldDataType = "String", fieldClassification = "Internal", fieldProtectionMode = "Standard", isSearchable = false, lifecycleStatus = "Available", optionSelectionMode = "Single", groupDefinitionId = (Guid?)null, options = Array.Empty<object>() } },
                groups = Array.Empty<object>(), relationships = Array.Empty<object>(),
                versions = new[] { new { formVersionId = AddressV1, versionNumber = 1, layoutSchemaVersion = 1, publishedOn = EditedOn, changeReason = "first", restoredFromFormVersionId = (Guid?)null } },
            });
            Add("definitions/versions/" + AddressV1.ToString("D") + ".json", new { schemaVersion = 1, formVersionId = AddressV1, formDefinitionId = AddressForm, versionNumber = 1, layoutSchemaVersion = 1, layout = JsonNode.Parse(addressLayout) });
            Add("identities/principals.json", new
            {
                schemaVersion = 1,
                users = new[] { OwnerClaimUser ?? Owner, CreatorClaimUser ?? Author, Author }.Distinct().Select(u => new { sourceUserId = u, displayNameClaim = "Person " + u.ToString("N")[..6], emailAddressClaim = (string?)null, subjectIdentifierClaim = "subject-" + u.ToString("N")[..6] }).ToArray(),
                teams = Array.Empty<object>(),
            });
            Add("history/" + Root.ToString("D") + "/1.json", history1);
            Add("history/" + Root.ToString("D") + "/2.json", history2);
            if (RemovedAfterHistory)
            {
                Add("history/" + Root.ToString("D") + "/3.json", history3);
                Add("history/" + Root.ToString("D") + "/4.json", history4);
            }

            var job = Guid.CreateVersion7();
            var authorization = Guid.CreateVersion7();
            var requester = Guid.CreateVersion7();
            var publishedOn = new DateTimeOffset(2026, 12, 3, 10, 30, 0, 123, TimeSpan.Zero);
            var records = new[]
            {
                (Id: Root, Form: CaseForm, Version: CaseV2, Revision: rootRevision, Op: ops[2], Values: rootValues, Children: new[] { Child }),
                (Id: Child, Form: AddressForm, Version: AddressV1, Revision: 1L, Op: ops[3], Values: childValues, Children: Array.Empty<Guid>()),
            };
            var recordSetDigest = ExportManifestSealV1.RecordSetDigest(records.Select(r => new ExportRecordLineV1(r.Id, r.Form, r.Op)));
            var manifest = new
            {
                schemaVersion = 3, exportJobId = job, organizationId = SourceOrganization, intent = Intent, format = "JsonArchive", createdOn = publishedOn.AddMinutes(-1), requestedByUserId = requester,
                exportAuthorizationId = authorization, recordSetDigest, authorizationRevision = 7L,
                records = records.Select(r => new
                {
                    formRecordId = r.Id, formDefinitionId = r.Form, formVersionId = r.Version, contentRevision = r.Revision, committedOperationId = r.Op, merkleRoot = new string('a', 64), leafCount = 3L,
                    items = r.Values.Select(v => JsonSerializer.SerializeToNode(v)!).Select(v => new { itemKind = (string)v["itemKind"]!, itemId = (Guid)v["itemId"]!, fieldDefinitionId = (Guid)v["fieldDefinitionId"]!, formRecordGroupId = (Guid?)v["formRecordGroupId"] }).ToArray(),
                    documents = r.Id == Root ? new object[] { new { fileAttachmentId = Attachment, versionNumber = 1 }, new { fileAttachmentId = Attachment, versionNumber = 2 } }.Skip(FirstVersionDisposed ? 1 : 0)
                        .Concat(RemovedDocument ? [new { fileAttachmentId = RemovedAttachment, versionNumber = 1 }] : Array.Empty<object>()).ToArray() : Array.Empty<object>(), childFormRecordIds = r.Children,
                }).ToArray(),
                documents = new object[]
                {
                    new { fileAttachmentId = Attachment, versionNumber = 1, formRecordId = Root, contentType = "application/pdf", byteLength = (long)DocumentV1.Length, sha256 = Sha(DocumentV1) },
                    new { fileAttachmentId = Attachment, versionNumber = 2, formRecordId = Root, contentType = "application/pdf", byteLength = (long)DocumentV2.Length, sha256 = Sha(DocumentV2) },
                }.Skip(FirstVersionDisposed ? 1 : 0).Concat(RemovedDocument
                    ? [new { fileAttachmentId = RemovedAttachment, versionNumber = 1, formRecordId = Root, contentType = "application/pdf", byteLength = (long)RemovedDocumentBytes.Length, sha256 = Sha(RemovedDocumentBytes),
                        headDisposition = RemovedDispositionUnsigned ? null : ExportManifestJsonV1.HeadDispositionRemovedFromHead }]
                    : Array.Empty<object>()).ToArray(),
                entries = listed,
                lossy = false,
                governance = new { dataGovernanceGrantId = Guid.CreateVersion7(), grantScopeKind = "Organization", scopeFormDefinitionId = (Guid?)null, approvedByUserId = Guid.CreateVersion7(), targetOrganizationId = TargetOrganization, targetApprovedByUserId = TargetApprovedBy, recordHistoryIncluded = true, excludedChallengedRecordCount = ExcludedChallengedRecords,
                    retainedVersionsComplete = PublishedBeforeWpD ? (bool?)null : true },
                definitions = new[]
                {
                    new { formDefinitionId = CaseForm, entryName = "definitions/forms/" + CaseForm.ToString("D") + ".json", versions = new[] { new { formVersionId = CaseV1, versionNumber = 1, entryName = "definitions/versions/" + CaseV1.ToString("D") + ".json", layoutDigest = FormLayoutDigests.CanonicalDigestHex(caseV1Layout) }, new { formVersionId = CaseV2, versionNumber = 2, entryName = "definitions/versions/" + CaseV2.ToString("D") + ".json", layoutDigest = FormLayoutDigests.CanonicalDigestHex(caseV2Layout) } } },
                    new { formDefinitionId = AddressForm, entryName = "definitions/forms/" + AddressForm.ToString("D") + ".json", versions = new[] { new { formVersionId = AddressV1, versionNumber = 1, entryName = "definitions/versions/" + AddressV1.ToString("D") + ".json", layoutDigest = FormLayoutDigests.CanonicalDigestHex(addressLayout) } } },
                },
                histories = new[] { new { formRecordId = Root, revisions = new[] { new { contentRevision = 1L, committedOperationId = ops[0], entryName = "history/" + Root.ToString("D") + "/1.json", leafCount = 4L, items = ItemsOf(history1Values) }, new { contentRevision = 2L, committedOperationId = ops[1], entryName = "history/" + Root.ToString("D") + "/2.json", leafCount = 5L, items = ItemsOf(history2Values) } }
                    .Concat(RemovedAfterHistory ? [new { contentRevision = 3L, committedOperationId = ops[4], entryName = "history/" + Root.ToString("D") + "/3.json", leafCount = 6L, items = ItemsOf(history3Values) },
                        new { contentRevision = 4L, committedOperationId = ops[5], entryName = "history/" + Root.ToString("D") + "/4.json", leafCount = 5L, items = ItemsOf(history4Values) }] : []).ToArray() } },
                identitiesEntryName = "identities/principals.json",
            };
            var manifestNode = JsonSerializer.SerializeToNode(manifest, Web)!.AsObject();
            if (WithheldVersions > 0)
            {
                manifestNode["withheldDocuments"] = JsonSerializer.SerializeToNode(Enumerable.Range(1, WithheldVersions)
                    .Select(v => new ExportManifestWithheldDocumentV1(Root, ProtectedAttachment, v, "Protected", 4, ExportManifestJsonV1.WithheldReasonPinRequired)).ToList(), Web);
                manifestNode["fidelity"] = ExportManifestJsonV1.PartialFidelity;
            }

            var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifestNode, Web);
            ExportAuthorizationId = authorization;
            ManifestSha256Hex = Sha(manifestBytes);
            var statement = new ExportManifestStatementV1(SourceOrganization, job, authorization, requester, recordSetDigest, Sha(manifestBytes), null, new string('b', 64), Intent, "JsonArchive", publishedOn, KeyName, 1);
            var statementBytes = ExportManifestSealV1.Serialize(statement);
            var signature = Key.SignData(statementBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var publication = new AuthorityExportPublication(statement.ManifestSha256, statement.RecordSetDigest, statement.ArtifactPartsDigest, null, [],
                Convert.ToBase64String(statementBytes), Convert.ToBase64String(signature), "ES256", KeyName, 1, publishedOn, publishedOn.AddDays(1));
            entries.Add((ExportEntryNames.Manifest, ManifestAfterSigning?.Invoke(manifestBytes) ?? manifestBytes));
            entries.Add((ExportEntryNames.ManifestSignature, ExportJson.Serialize(ExportSignatureDocuments.Build(publication))));
            using var output = new MemoryStream();
            var zip = new StoredZipWriter(output, publishedOn);
            foreach (var (name, data) in entries)
            {
                var crc = Crc32Accumulator.Create();
                crc.Append(data);
                await zip.BeginEntryAsync(new StoredZipEntry(name, data.Length, crc.Value), Ct);
                await zip.WriteAsync(data, Ct);
                zip.EndEntry();
            }

            await zip.FinishAsync(Ct);
            return output.ToArray();
        }

        public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    }

    // ---------------------------------------------------------------- the world

    internal sealed class World
    {
        private readonly Package package;
        private readonly Func<string, byte[], byte[]>? edit;
        private readonly bool editAfterListing;
        private readonly List<MigrationImportJob> jobs = [];
        private readonly List<MigrationImportJobPart> parts = [];

        public World(Package package, AuthorityExportSigningKeys? keys = null, Func<string, byte[], byte[]>? edit = null, bool editAfterListing = false)
        {
            this.package = package;
            this.edit = edit;
            this.editAfterListing = editAfterListing;
            Identity = new FakeIdentityAuthority();
            var storage = new C12ExportWorld.MemoryStorage();
            var cipher = new ImportStagingCipher(new LocalDevelopmentKeyProvider(Microsoft.Extensions.Options.Options.Create(new EncryptionOptions
            {
                KeyProvider = EncryptionOptions.LocalDevelopmentProviderName,
                LocalDevelopmentKekBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                LocalDevelopmentKeyReference = "local-dev-kek-v1",
            })));
            var clock = new C12ExportWorld.MovableClock(DateTimeOffset.UtcNow);
            var store = C12ExportWorld.Create<IBusinessStore>((m, _) => m.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(Scope()) : throw new NotSupportedException(m.Name));
            var authority = C12ExportWorld.Create<IAuthorizationAuthorityClient>((m, _) => m.Name == nameof(IAuthorizationAuthorityClient.CheckPermissionAsync)
                ? Task.FromResult(new PermissionDecision(true, null, 7, 7, null, Guid.CreateVersion7()))
                : throw new NotSupportedException(m.Name));
            var exportKeys = keys ?? package.Keys();
            var exports = C12ExportWorld.Create<IExportAuthorizationAuthority>((m, _) => m.Name == nameof(IExportAuthorizationAuthority.GetSigningKeysAsync) ? Task.FromResult(exportKeys) : throw new NotSupportedException(m.Name));
            var scanner = C12ExportWorld.Create<IFileMalwareScanner>((m, _) => Task.FromResult(new ScanResult(ScanVerdicts.Clean, "test", null, null)));
            Documents = new DocumentWriter(this);
            Service = new MigrationImportService(store, authority, Identity, exports, scanner, new MigrationPackageStore(store, cipher, storage, clock), new FormWriter(this), new RecordWriter(this), Documents, new ImportOptions(), clock);
        }

        public MigrationImportService Service { get; }

        /// <summary>The stored jobs (BusinessDb rows a hostile writer could change).</summary>
        public IReadOnlyList<MigrationImportJob> StoredJobs => jobs;

        public FakeIdentityAuthority Identity { get; }

        public DocumentWriter Documents { get; }

        public List<(Guid RecordId, string Transition)> Transitions { get; } = [];

        public List<FormState> Forms { get; } = [];

        public List<Guid> Relationships { get; } = [];

        public List<RecordState> Records { get; } = [];

        public List<(Guid Actor, Guid RecordId, MigratedOwnershipTransfer Request)> Transfers { get; } = [];

        public List<ImportedRecordRevision> Provenance { get; } = [];

        public List<AuditEvent> Audit { get; } = [];

        public int WriterCalls { get; set; }

        private IBusinessScope Scope() => C12ExportWorld.Create<IBusinessScope>((m, args) => m.Name switch
        {
            nameof(IBusinessScope.EnsureTenantAndUserProjectionAsync) => Task.CompletedTask,
            nameof(IBusinessScope.FindMigrationImportJobByIdempotencyKeyDigestAsync) => Task.FromResult(jobs.FirstOrDefault(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && j.IdempotencyKeyDigest == (string)args[2]!)),
            nameof(IBusinessScope.FindMigrationImportJobAsync) => Task.FromResult(jobs.FirstOrDefault(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && j.MigrationImportJobId == (Guid)args[2]!)),
            nameof(IBusinessScope.GetMigrationImportJobsOfRequesterAsync) => Task.FromResult(jobs.Where(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]!).ToList()),
            nameof(IBusinessScope.AddMigrationImportJob) => Add(jobs, (MigrationImportJob)args[0]!),
            nameof(IBusinessScope.AddMigrationImportJobPart) => Add(parts, (MigrationImportJobPart)args[0]!),
            nameof(IBusinessScope.GetMigrationImportJobPartsAsync) => Task.FromResult(parts.Where(p => p.MigrationImportJobId == (Guid)args[0]!).OrderBy(p => p.PartSequenceNumber).ToList()),
            nameof(IBusinessScope.AddImportedRecordRevision) => Add(Provenance, (ImportedRecordRevision)args[0]!),
            nameof(IBusinessScope.AddAuditEvent) => Add(Audit, (AuditEvent)args[0]!),
            nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(m.Name),
        });

        private static object? Add<T>(List<T> list, T item)
        {
            list.Add(item);
            return null;
        }

        public async Task<MigrationImportJobResponse> UploadAsync()
        {
            var bytes = await package.BuildAsync(edit, editAfterListing);
            var job = await Service.CreateAsync(Context(), "migration-" + Guid.NewGuid().ToString("N"), Ct);
            var chunk = MigrationPackageStore.ChunkBytes;
            var count = 0;
            for (var offset = 0; offset < bytes.Length; offset += chunk)
            {
                await Service.AcceptChunkAsync(Context(), job.MigrationImportJobId, ++count, bytes.AsMemory(offset, Math.Min(chunk, bytes.Length - offset)), Ct);
            }

            return await Service.CompleteAsync(Context(), job.MigrationImportJobId, new CompleteMigrationPackageRequest(count, bytes.Length), Ct);
        }

        public async Task<MigrationImportJobResponse> VerifiedAsync() => await UploadAsync();

        public async Task<BusinessException> RefusedAsync() => await Assert.ThrowsAsync<BusinessException>(UploadAsync);

        public async Task MapAndApproveAsync(MigrationImportJobResponse job, bool ignoreAll, string? acknowledgedPartialPackageManifestSha256Hex = null)
        {
            var mapping = await Service.GetMappingAsync(Context(), job.MigrationImportJobId, Ct);
            var saved = await Service.UpdateMappingAsync(Context(), job.MigrationImportJobId,
                new UpdateMigrationIdentityMappingRequest(mapping.Claims.Select(c => new MigrationIdentityMappingEntry(c.PrincipalKind, c.SourcePrincipalId, ignoreAll ? null : Colleague)).ToList()), job.ETag, Ct);
            await Service.ApproveAsync(Context(), job.MigrationImportJobId, new ApproveMigrationImportRequest(true, acknowledgedPartialPackageManifestSha256Hex), saved.ETag, Ct);
        }

        public async Task<MigrationImportJobResponse> RunAsync(Guid jobId)
        {
            for (var i = 0; i < 20; i++)
            {
                var response = await Service.AdvanceAsync(Context(), jobId, Ct);
                if (MigrationImportJobStates.IsTerminal(response.MigrationJobState))
                {
                    return response;
                }
            }

            throw new InvalidOperationException("the migration import did not finish");
        }
    }

    internal sealed class FakeIdentityAuthority : IImportIdentityMappingAuthority
    {
        public HashSet<Guid> ActivePrincipals { get; } = [Importer, Colleague];

        public HashSet<Guid> OrganizationOwners { get; } = [Importer];

        public List<AuthorityApproveImportIdentityMappingRequest> Approvals { get; } = [];

        /// <summary>BL-DOCSEC-01 DS-2a review M1: the withheld count the Authority holds for the published package (its own publication).</summary>
        public int PublishedWithheldDocumentCount { get; set; }

        /// <summary>Owner decision C-255: the excluded challenged record count the Authority holds for the published package (its own export row).</summary>
        public int PublishedExcludedChallengedRecordCount { get; set; }

        /// <summary>The approvals the fake Authority persisted (review C17-M7), with their approver.</summary>
        public List<(AuthorityApproveImportIdentityMappingRequest Request, Guid Approver)> Accepted { get; } = [];

        public Task<AuthorityImportIdentityMappingResolution> ResolveAsync(DelegatedUserContext user, AuthorityResolveImportIdentityMappingRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new AuthorityImportIdentityMappingResolution(request.Targets.Select(t => new AuthorityImportIdentityTargetResolution(t.PrincipalKind, t.TargetPrincipalId, Active(user, t))).ToList(),
                OrganizationOwners.Contains(Guid.Parse(user.SubjectIdentifier)), 7, Guid.CreateVersion7()));

        public Task<AuthorityImportIdentityMappingApproval> ApproveAsync(DelegatedUserContext user, AuthorityApproveImportIdentityMappingRequest request, CancellationToken cancellationToken)
        {
            Approvals.Add(request);
            if (request.StepUpEvidence is null)
            {
                throw new AuthorityClientException("STEP_UP_REQUIRED", 403, false);
            }

            if (request.Targets.Any(t => !Active(user, t)))
            {
                throw new AuthorityClientException(AuthorityImportIdentityErrorCodes.TargetUnavailable, 422, false);
            }

            // Review C17-M7: every entry names its source claim, and the approval names the published package.
            if (request.Targets.Any(t => t.SourcePrincipalKind != t.PrincipalKind || t.SourcePrincipalId is null) || request.SourceExportAuthorizationId is null || request.PackageManifestSha256Hex?.Length != 64)
            {
                throw new AuthorityClientException("IMPORT_APPROVAL_INVALID", 422, false);
            }

            var approver = Guid.Parse(user.SubjectIdentifier);
            if (request.Targets.Any(t => t.IsOwnerMapping) && !OrganizationOwners.Contains(approver))
            {
                throw new AuthorityClientException(AuthorityImportIdentityErrorCodes.OwnerApprovalRequired, 403, false);
            }

            // The real ApproveImportIdentityMapping (DS-2a review M1): a partial publication requires the acknowledgement of exactly the published
            // manifest digest (a journaled 422 refusal otherwise); an acknowledgement of a complete publication is invalid.
            var partial = PublishedWithheldDocumentCount > 0 || PublishedExcludedChallengedRecordCount > 0;
            if (partial ? request.AcknowledgedPartialPackageManifestSha256Hex != request.PackageManifestSha256Hex : request.AcknowledgedPartialPackageManifestSha256Hex is not null)
            {
                throw new AuthorityClientException(partial ? "IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED" : "IMPORT_APPROVAL_INVALID", 422, false);
            }

            Accepted.Add((request, approver));

            return Task.FromResult(new AuthorityImportIdentityMappingApproval(request.OrganizationId, request.MigrationImportJobId, request.MappingDigestHex, approver, DateTimeOffset.UtcNow,
                request.Targets.Count, request.Targets.Count(t => t.IsOwnerMapping), 7, Guid.CreateVersion7(), PublishedWithheldDocumentCount,
                partial ? request.AcknowledgedPartialPackageManifestSha256Hex : null, PublishedExcludedChallengedRecordCount));
        }

        private bool Active(DelegatedUserContext user, AuthorityImportIdentityMappingTarget target) => user.OrganizationId == Organization && ActivePrincipals.Contains(target.TargetPrincipalId);
    }

    internal sealed class FormState
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public List<(Guid Id, string Key, List<FieldOptionResponse> Options)> Fields { get; } = [];
        public List<GroupDefinitionResponse> Groups { get; } = [];
        public List<RelationshipDefinitionResponse> Relationships { get; } = [];
        public List<string> Published { get; } = [];
        public List<Guid> VersionIds { get; } = [];
        public string? Draft { get; set; }
        public long DraftRevision { get; set; } = 1;
    }

    internal sealed class RecordState
    {
        public Guid Id { get; init; }
        public Guid FormId { get; init; }
        public Guid? ParentId { get; init; }
        public Guid? RelationshipId { get; init; }
        public Guid CreatedBy { get; init; }
        public List<Dictionary<string, string>> Revisions { get; } = [];
        public List<int> PublishedVersionsAtRevision { get; } = [];
        public int ContentRevision { get; set; }
    }

    private sealed class FormWriter(World world) : IMigrationFormWriter
    {
        private FormState Form(Guid id) => world.Forms.Single(f => f.Id == id);

        private static FormDefinitionDetailResponse Detail(FormState form) => new(
            new FormDefinitionSummaryResponse(form.Id, form.Name, string.Empty, "Active", form.Published.Count == 0 ? null : form.Published.Count, form.VersionIds.LastOrDefault(), true, true, true, DateTimeOffset.UtcNow, 1),
            form.Fields.Select(f => new FieldDefinitionResponse(f.Id, f.Key, f.Key, string.Empty, "String", "Internal", "Available", f.Options)).ToList(),
            form.Published.Count == 0 ? null : new FormVersionResponse(form.VersionIds[^1], form.Published.Count, 1, form.Published[^1], "c", null, DateTimeOffset.UtcNow, Importer),
            new FormDraftResponse(Guid.CreateVersion7(), null, 1, form.Draft ?? "{}", form.DraftRevision, DateTimeOffset.UtcNow),
            form.Relationships, form.Groups);

        public Task<FormDefinitionDetailResponse> CreateFormAsync(RequestContext context, CreateFormDefinitionV2Request request, string idempotencyKey, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            Assert.Contains(context.LocalUserId, request.FormUserUserIds);
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)).AsSpan(0, 16));
            var form = world.Forms.SingleOrDefault(f => f.Id == id) ?? new FormState { Id = id, Name = request.FormDefinitionName };
            if (!world.Forms.Contains(form))
            {
                world.Forms.Add(form);
            }

            return Task.FromResult(Detail(form));
        }

        public Task<FormDefinitionDetailResponse> GetFormAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken) => Task.FromResult(Detail(Form(formDefinitionId)));

        public Task<GroupDefinitionResponse> CreateGroupAsync(RequestContext context, Guid formDefinitionId, CreateGroupDefinitionRequest request, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var group = new GroupDefinitionResponse(Guid.CreateVersion7(), request.GroupKey, request.GroupDisplayName, "Available");
            Form(formDefinitionId).Groups.Add(group);
            return Task.FromResult(group);
        }

        public Task<FieldDefinitionResponse> AddFieldAsync(RequestContext context, Guid formDefinitionId, AddFieldDefinitionRequest request, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var options = (request.Options ?? []).Select((o, i) => new FieldOptionResponse(Guid.CreateVersion7(), o.OptionKey, o.OptionDisplayText, i + 1, true)).ToList();
            var id = Guid.CreateVersion7();
            Form(formDefinitionId).Fields.Add((id, request.FieldKey, options));
            return Task.FromResult(new FieldDefinitionResponse(id, request.FieldKey, request.FieldDisplayName, string.Empty, request.FieldDataType, request.FieldClassification ?? "Internal", "Available", options));
        }

        public Task<FieldDefinitionResponse> UpdateOptionsAsync(RequestContext context, Guid formDefinitionId, Guid fieldDefinitionId, UpdateFieldOptionsRequest request, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var options = request.Changes.Select(c => new FieldOptionResponse(c.FieldOptionId!.Value, c.OptionKey, c.OptionDisplayText, c.OptionSortOrder, c.IsActive)).ToList();
            var form = Form(formDefinitionId);
            var index = form.Fields.FindIndex(f => f.Id == fieldDefinitionId);
            form.Fields[index] = (fieldDefinitionId, form.Fields[index].Key, options);
            return Task.FromResult(new FieldDefinitionResponse(fieldDefinitionId, form.Fields[index].Key, form.Fields[index].Key, string.Empty, "Option", "Internal", "Available", options));
        }

        public Task<RelationshipDefinitionResponse> CreateRelationshipAsync(RequestContext context, Guid parentFormDefinitionId, CreateRelationshipDefinitionRequest request, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var relationship = new RelationshipDefinitionResponse(Guid.CreateVersion7(), parentFormDefinitionId, request.ChildFormDefinitionId, "child", request.RelationshipDefinitionKey, request.RelationshipDisplayName, request.MinimumChildCount, request.MaximumChildCount, "Active");
            Form(parentFormDefinitionId).Relationships.Add(relationship);
            world.Relationships.Add(relationship.FormRelationshipDefinitionId);
            return Task.FromResult(relationship);
        }

        public Task<FormDraftResponse> SaveDraftAsync(RequestContext context, Guid formDefinitionId, SaveDraftRequest request, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var form = Form(formDefinitionId);
            Assert.Equal(form.DraftRevision, request.ExpectedDraftRevision);
            form.Draft = request.LayoutJson;
            form.DraftRevision++;
            return Task.FromResult(new FormDraftResponse(Guid.CreateVersion7(), null, 1, request.LayoutJson, form.DraftRevision, DateTimeOffset.UtcNow));
        }

        public Task<FormVersionResponse> PublishAsync(RequestContext context, Guid formDefinitionId, PublishFormRequest request, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var form = Form(formDefinitionId);
            Assert.Equal(form.Published.Count, request.ExpectedCurrentVersionNumber);
            Assert.Equal(form.DraftRevision, request.ExpectedDraftRevision);
            form.Published.Add(form.Draft!);
            form.VersionIds.Add(Guid.CreateVersion7());
            return Task.FromResult(new FormVersionResponse(form.VersionIds[^1], form.Published.Count, 1, form.Draft!, request.ChangeReason, null, DateTimeOffset.UtcNow, Importer));
        }
    }

    /// <summary>
    /// The upload pipeline stand-in: Begin, chunks, Complete (Processing), the Worker (a session found again is Processed), Commit (a content
    /// revision of its record). Replacement versions keep their attachment.
    /// </summary>
    internal sealed class DocumentWriter(World world) : IImportDocumentWriter
    {
        public sealed class Session
        {
            public required UploadSessionResponse Response { get; set; }
            public required string Key { get; init; }
            public Guid? Replaces { get; init; }
            public SortedDictionary<int, byte[]> Chunks { get; } = [];
        }

        public List<Session> Sessions { get; } = [];

        public static byte[] Bytes(Session session) => session.Chunks.Values.SelectMany(c => c).ToArray();

        public Task<UploadSessionResponse?> FindAsync(RequestContext context, string idempotencyKey, CancellationToken cancellationToken)
        {
            var session = Sessions.SingleOrDefault(s => s.Key == idempotencyKey);
            if (session?.Response.SessionState == UploadSessionStates.Processing)
            {
                session.Response = session.Response with { SessionState = UploadSessionStates.Processed, FileAttachmentId = session.Replaces ?? Guid.CreateVersion7() };
            }

            return Task.FromResult(session?.Response);
        }

        /// <summary>BL-DOCSEC-01 DS-1: the server-side content binding of every Begin (the signed package's document digest).</summary>
        public List<ServerDocumentContentBinding> Bindings { get; } = [];

        public Task<UploadSessionResponse> BeginAsync(RequestContext context, BeginUploadRequest request, string idempotencyKey, ServerDocumentContentBinding binding, CancellationToken cancellationToken)
        {
            Bindings.Add(binding);
            world.WriterCalls++;
            var response = new UploadSessionResponse(Guid.CreateVersion7(), request.FormRecordId, request.FieldDefinitionId, request.OriginalFileName, request.SizeBytes, IImportDocumentWriter.ChunkSizeBytes,
                (int)Math.Max(1, (request.SizeBytes + IImportDocumentWriter.ChunkSizeBytes - 1) / IImportDocumentWriter.ChunkSizeBytes), [], 0, UploadSessionStates.Open, null, "Upload", DateTimeOffset.UtcNow.AddHours(1), null, null, null);
            Sessions.Add(new Session { Response = response, Key = idempotencyKey, Replaces = request.ReplacesFileAttachmentId });
            return Task.FromResult(response);
        }

        public async Task AcceptChunkAsync(RequestContext context, Guid uploadSessionId, int chunkIndex, Stream content, long length, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Sessions.Single(s => s.Response.UploadSessionId == uploadSessionId).Chunks[chunkIndex] = buffer.ToArray();
        }

        public Task<UploadSessionResponse> CompleteAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken)
        {
            var session = Sessions.Single(s => s.Response.UploadSessionId == uploadSessionId);
            session.Response = session.Response with { SessionState = UploadSessionStates.Processing };
            return Task.FromResult(session.Response);
        }

        public Task<UploadSessionResponse> GetAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken) =>
            Task.FromResult(Sessions.Single(s => s.Response.UploadSessionId == uploadSessionId).Response);

        public Task<UploadSessionResponse> CommitAsync(RequestContext context, Guid uploadSessionId, string idempotencyKey, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var session = Sessions.Single(s => s.Response.UploadSessionId == uploadSessionId);
            Assert.Equal(UploadSessionStates.Processed, session.Response.SessionState);
            session.Response = session.Response with { SessionState = UploadSessionStates.Committed };
            world.Records.Single(r => r.Id == session.Response.FormRecordId).ContentRevision++;
            return Task.FromResult(session.Response);
        }
    }

    private sealed class RecordWriter(World world) : IMigrationRecordWriter
    {
        private readonly Dictionary<string, FormRecordResponse> replies = [];

        private static FormRecordResponse Response(RecordState record) =>
            new(record.Id, Organization, record.FormId, "Draft", record.ContentRevision, Guid.CreateVersion7(), 7, true, [], "Committed",
                [new RecordGroupResponse(Guid.CreateVersion7(), "witnesses", [new RecordOccurrenceResponse(Guid.CreateVersion7(), 1)])]);

        private FormRecordResponse Create(RequestContext context, Guid form, Guid? parent, Guid? relationship, IReadOnlyDictionary<string, string> values, string key)
        {
            world.WriterCalls++;
            if (replies.TryGetValue(key, out var replay))
            {
                return replay;
            }

            var record = new RecordState { Id = Guid.CreateVersion7(), FormId = form, ParentId = parent, RelationshipId = relationship, CreatedBy = context.LocalUserId, ContentRevision = 1 };
            record.Revisions.Add(new Dictionary<string, string>(values));
            record.PublishedVersionsAtRevision.Add(world.Forms.SingleOrDefault(f => f.Id == form)?.Published.Count ?? -1);
            world.Records.Add(record);
            return replies[key] = Response(record);
        }

        public Task<FormRecordResponse> CreateAsync(RequestContext context, Guid formDefinitionId, CreateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken,
            Application.Features.FormRecords.CreateFormRecord.MigrationRecordProvenance? migration = null) =>
            Task.FromResult(Create(context, formDefinitionId, null, null, request.Values, idempotencyKey));

        public Task<FormRecordResponse> CreateChildAsync(RequestContext context, Guid parentFormRecordId, CreateChildRecordRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(Create(context, Guid.Empty, parentFormRecordId, request.FormRelationshipDefinitionId, request.Values, idempotencyKey));

        public Task<FormRecordResponse> UpdateAsync(RequestContext context, Guid formRecordId, UpdateFormRecordRequest request, string idempotencyKey, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            if (replies.TryGetValue(idempotencyKey, out var replay))
            {
                return Task.FromResult(replay);
            }

            var record = world.Records.Single(r => r.Id == formRecordId);
            if (request.ExpectedContentRevision != record.ContentRevision)
            {
                throw new BusinessException("CONTENT_REVISION_CONFLICT", 409);
            }

            record.ContentRevision++;
            record.Revisions.Add(new Dictionary<string, string>(request.Values));
            record.PublishedVersionsAtRevision.Add(world.Forms.Single(f => f.Id == record.FormId).Published.Count);
            return Task.FromResult(replies[idempotencyKey] = Response(record));
        }

        public Task<long> ContentRevisionAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult((long)world.Records.Single(r => r.Id == formRecordId).ContentRevision);

        public Task<RecordLifecycleResponse> TransitionAsync(RequestContext context, Guid formRecordId, string transition, RecordLifecycleRequest request, string idempotencyKey, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var record = world.Records.Single(r => r.Id == formRecordId);
            Assert.Equal(record.ContentRevision, request.ExpectedContentRevision);
            record.ContentRevision++;
            world.Transitions.Add((formRecordId, transition));
            return Task.FromResult(new RecordLifecycleResponse(formRecordId, transition, "Draft", transition == "Submit" ? "Submitted" : "Archived", DateTimeOffset.UtcNow, record.ContentRevision, Guid.CreateVersion7(), "\"e\"", []));
        }

        public Task<CommandStatusResponse> TransferOwnershipAsync(RequestContext context, Guid formRecordId, TransferOwnershipRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a migration import transfers ownership only through its approved identity mapping (review C17-M7)");

        /// <summary>Review C17-M7: as the Authority, accepts only an owner-type entry of the job's approval made by this importer, for exactly this target.</summary>
        public Task<CommandStatusResponse> TransferMigratedOwnershipAsync(RequestContext context, Guid formRecordId, MigratedOwnershipTransfer transfer, string idempotencyKey, CancellationToken cancellationToken)
        {
            world.WriterCalls++;
            var approval = world.Identity.Accepted.LastOrDefault(a => a.Request.MigrationImportJobId == transfer.MigrationImportJobId);
            var target = transfer.NewOwnerUserId ?? transfer.NewOwnerTeamId;
            if (approval.Request is null || approval.Approver != context.LocalUserId || !approval.Request.Targets.Any(t => t.IsOwnerMapping && t.SourcePrincipalKind == transfer.SourcePrincipalKind
                    && t.SourcePrincipalId == transfer.SourcePrincipalId && t.TargetPrincipalId == target))
            {
                throw new AuthorityClientException(AuthorityImportIdentityErrorCodes.OwnerMappingNotApproved, 403, false);
            }

            world.Transfers.Add((context.LocalUserId, formRecordId, transfer));
            return Task.FromResult(new CommandStatusResponse(new CommandOutcome(Guid.CreateVersion7(), "Effective", 8, true)));
        }
    }
}
