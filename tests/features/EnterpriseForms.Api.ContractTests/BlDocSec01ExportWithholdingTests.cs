using System.IO.Compression;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Exports;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C12ExportWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-254; proposal §5.5, §10.3, OD-DS-11b, OD-DS-11c): export generation withholds a document the Authority's release
/// decision refuses as withheld (a registered Protected document). The document is listed with its level and registration revision in the
/// signed manifest, never opened (never decrypted, never read from storage), and the export is labelled partial; every other refusal still
/// invalidates the export. The job response exposes the withheld count, the withheld identifiers and reason, and the full-fidelity flag.
/// </summary>
public sealed class BlDocSec01ExportWithholdingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AMixedExportIncludesTheSecuredDocumentAndWithholdsAndListsTheProtectedOne()
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        var records = world.Source.Records.Values.ToList();
        var secured = records[0].Documents.Single();
        var protectedDocument = records[1].Documents.Single();
        world.Source.DocumentSecurity.Levels[protectedDocument.FileAttachmentId] = (DocumentSecurityLevels.Protected, 3);
        var job = await world.SubmitAsync(documents: true);

        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);

        Assert.Equal(ExportJobStates.Ready, ready.ExportJobState);
        // Only the Secured document was decrypted; the Protected one never reached the source's open (decrypt) call.
        Assert.Equal([(secured.FileAttachmentId, secured.VersionNumber)], world.Source.Opened);
        Assert.Equal(1, ready.ExportedDocumentCount);
        Assert.Equal(1, ready.WithheldDocumentCount);
        var listed = Assert.Single(ready.WithheldDocuments!);
        Assert.Equal((records[1].FormRecordId, protectedDocument.FileAttachmentId, protectedDocument.VersionNumber, ExportManifestJsonV1.WithheldReasonPinRequired),
            (listed.FormRecordId, listed.FileAttachmentId, listed.VersionNumber, listed.WithheldReasonCode));
        Assert.False(ready.FullFidelity);

        // The signed manifest (the one the Authority bound) lists it with its level and registration revision and is labelled partial.
        var manifest = ExportManifestJsonV1.Parse(world.Authority.BoundManifests.Single());
        Assert.Equal([secured.FileAttachmentId], manifest.Documents.Select(d => d.FileAttachmentId));
        var withheld = Assert.Single(manifest.WithheldDocuments!);
        Assert.Equal(new ExportManifestWithheldDocumentV1(records[1].FormRecordId, protectedDocument.FileAttachmentId, protectedDocument.VersionNumber, DocumentSecurityLevels.Protected, 3,
            ExportManifestJsonV1.WithheldReasonPinRequired), withheld);
        Assert.Equal(ExportManifestJsonV1.PartialFidelity, manifest.Fidelity);
        Assert.False(ExportManifestJsonV1.IsFullFidelity(manifest));
        Assert.Empty(manifest.Records.Single(r => r.FormRecordId == records[1].FormRecordId).Documents);

        // The download delivers the same package; only the included document is re-evaluated, and the archive holds no withheld bytes.
        var archiveBytes = await world.DownloadAsync(As(Owner), job.ExportJobId);
        var downloadDecisions = world.Source.ReleaseRequests.Where(r => r.ReleasePurpose == DocumentContentReleasePurposes.ExportDownload).ToList();
        Assert.Equal([secured.FileAttachmentId], downloadDecisions.Select(r => r.FileAttachmentId));
        using var archive = new ZipArchive(new MemoryStream(archiveBytes), ZipArchiveMode.Read);
        Assert.DoesNotContain(archive.Entries, e => e.FullName.Contains(protectedDocument.FileAttachmentId.ToString("D"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ExportManifestJsonV1.PartialFidelity, (await ManifestOfAsync(archive)).Fidelity);

        // The generated audit event counts the withheld document (a count; never a file name).
        var generated = world.Store.Audit.Single(a => a.EventAction == "EXPORT_GENERATED");
        Assert.Equal(1, JsonDocument.Parse(generated.EventMetadataJson!).RootElement.GetProperty("withheldDocumentCount").GetInt32());
    }

    [Fact]
    public async Task AnExportWhoseOnlyDocumentIsProtectedIsReadyPartialAndOpensNothing()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        world.Source.DocumentSecurity.Level = (DocumentSecurityLevels.Protected, 1);
        var job = await world.SubmitAsync(documents: true);

        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);

        Assert.Equal((ExportJobStates.Ready, 0, 1, false), (ready.ExportJobState, ready.ExportedDocumentCount, ready.WithheldDocumentCount, ready.FullFidelity));
        Assert.Empty(world.Source.Opened);
        Assert.Empty(ExportManifestJsonV1.Parse(world.Authority.BoundManifests.Single()).Documents);
    }

    [Fact]
    public async Task AnAllSecuredExportIsFullFidelityAndItsManifestCarriesNoWithheldMembers()
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        var job = await world.SubmitAsync(documents: true);

        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);

        Assert.Equal((ExportJobStates.Ready, 0, true), (ready.ExportJobState, ready.WithheldDocumentCount, ready.FullFidelity));
        Assert.Null(ready.WithheldDocuments);
        var bytes = world.Authority.BoundManifests.Single();
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("withheldDocuments", text, StringComparison.Ordinal);
        Assert.DoesNotContain("fidelity", text, StringComparison.Ordinal);
        Assert.True(ExportManifestJsonV1.IsFullFidelity(ExportManifestJsonV1.Parse(bytes)));

        // Not yet ready is never labelled full fidelity.
        var pending = new C12ExportWorld(records: 1, documents: true);
        Assert.False((await pending.SubmitAsync(documents: true)).FullFidelity);
    }

    [Fact]
    public async Task AWithheldRefusalThatDoesNotReportARegisteredProtectedLevelStillInvalidates()
    {
        // The withheld code alone is not enough: the decision must report Protected at a registration revision (a Secured or unregistered
        // document refused as withheld is an inconsistent decision and fails closed).
        foreach (var (level, revision) in new[] { (DocumentSecurityLevels.Secured, 1L), (DocumentSecurityLevels.Protected, 0L), (DocumentSecurityLevels.Sealed, 1L) })
        {
            var world = new C12ExportWorld(records: 1, documents: true);
            var attachment = world.Source.Records.Values.Single().Documents.Single().FileAttachmentId;
            world.Source.DocumentSecurity.Levels[attachment] = (level, revision);
            world.Source.DocumentSecurity.ReleaseRefusals[attachment] = DocumentSecurityErrorCodes.WithheldFromExport;
            var job = await world.SubmitAsync(documents: true);

            await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));

            Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.AuthorizationChanged), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().InvalidationReasonCode));
            Assert.Empty(world.Source.Opened);
        }
    }

    [Fact]
    public async Task AWithheldDocumentThatBecameSecuredStaysWithheldAndTheDownloadIsUnchanged()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        var attachment = world.Source.Records.Values.Single().Documents.Single().FileAttachmentId;
        world.Source.DocumentSecurity.Levels[attachment] = (DocumentSecurityLevels.Protected, 2);
        var job = await world.SubmitAsync(documents: true);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);

        // The owner lowers the document to Secured after generation: the delivered package does not change (it stays withheld).
        world.Source.DocumentSecurity.Levels[attachment] = (DocumentSecurityLevels.Secured, 3);
        using var archive = new ZipArchive(new MemoryStream(await world.DownloadAsync(As(Owner), job.ExportJobId)), ZipArchiveMode.Read);

        var manifest = await ManifestOfAsync(archive);
        Assert.Equal(attachment, Assert.Single(manifest.WithheldDocuments!).FileAttachmentId);
        Assert.Empty(manifest.Documents);
        Assert.Empty(world.Source.Opened);
        Assert.DoesNotContain(world.Source.ReleaseRequests, r => r.ReleasePurpose == DocumentContentReleasePurposes.ExportDownload);
        Assert.Equal(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState);
    }

    [Fact]
    public async Task AnIncludedDocumentThatChangedLevelStillRefusesTheDownload()
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        var records = world.Source.Records.Values.ToList();
        world.Source.DocumentSecurity.Levels[records[1].Documents.Single().FileAttachmentId] = (DocumentSecurityLevels.Protected, 1);
        var job = await world.SubmitAsync(documents: true);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);

        // The included (Secured) document became Protected: the download is refused with the DS-1 code and the export invalidated.
        world.Source.DocumentSecurity.Levels[records[0].Documents.Single().FileAttachmentId] = (DocumentSecurityLevels.Protected, 1);
        var refusal = await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));

        Assert.Equal((409, DocumentSecurityErrorCodes.ExportDocumentSecurityChanged), (refusal.HttpStatusCode, refusal.ErrorCode));
        Assert.Equal(ExportJobStates.Invalidated, world.Store.Jobs.Single().ExportJobState);
    }

    [Fact]
    public void TheWithholdingRuleIsTheSameForGovernancePackages()
    {
        // FullTenantAuthorized and MigrationPackage generation use the same rule with the GovernancePackage purpose (one mechanism).
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        DocumentContentReleaseDecision Decision(bool released, string? code, string level, long revision, int? version) =>
            new(released, code, level, revision, 1, 1, Guid.CreateVersion7(), record, attachment, version);

        Assert.True(ExportDocumentWithholding.Withholds(Decision(false, DocumentSecurityErrorCodes.WithheldFromExport, DocumentSecurityLevels.Protected, 4, 2), record, attachment, 2, false));
        Assert.True(ExportDocumentWithholding.Withholds(Decision(false, DocumentSecurityErrorCodes.WithheldFromExport, DocumentSecurityLevels.Protected, 4, 1), record, attachment, 1, true));
        Assert.False(ExportDocumentWithholding.Withholds(Decision(false, DocumentSecurityErrorCodes.WithheldFromExport, DocumentSecurityLevels.Protected, 4, 3), record, attachment, 2, false));
        Assert.False(ExportDocumentWithholding.Withholds(Decision(false, DocumentSecurityErrorCodes.LevelUnavailable, DocumentSecurityLevels.Sealed, 4, 2), record, attachment, 2, false));
        Assert.False(ExportDocumentWithholding.Withholds(Decision(false, DocumentSecurityErrorCodes.PinRequired, DocumentSecurityLevels.Protected, 4, 2), record, attachment, 2, false));
        Assert.False(ExportDocumentWithholding.Withholds(Decision(true, null, DocumentSecurityLevels.Secured, 4, 2), record, attachment, 2, false));

        var entry = ExportDocumentWithholding.Entry(Decision(false, DocumentSecurityErrorCodes.WithheldFromExport, DocumentSecurityLevels.Protected, 4, 2), record, attachment, 2);
        Assert.Equal(new ExportManifestWithheldDocumentV1(record, attachment, 2, DocumentSecurityLevels.Protected, 4, ExportManifestJsonV1.WithheldReasonPinRequired), entry);
    }

    [Fact]
    public async Task TheManifestReaderRefusesEveryTamperedWithheldShape()
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        var records = world.Source.Records.Values.ToList();
        var protectedAttachment = records[1].Documents.Single().FileAttachmentId;
        world.Source.DocumentSecurity.Levels[protectedAttachment] = (DocumentSecurityLevels.Protected, 3);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var manifest = ExportManifestJsonV1.Parse(world.Authority.BoundManifests.Single());
        var withheld = manifest.WithheldDocuments!.Single();
        var included = manifest.Documents.Single();

        ExportManifestV1[] tampered =
        [
            manifest with { WithheldDocuments = null },                                                   // the entry dropped, the label kept
            manifest with { Fidelity = null },                                                            // the label dropped
            manifest with { WithheldDocuments = [] , Fidelity = ExportManifestJsonV1.PartialFidelity },   // an empty list
            manifest with { WithheldDocuments = [withheld with { DocumentSecurityLevel = DocumentSecurityLevels.Secured }] }, // a level changed
            manifest with { WithheldDocuments = [withheld with { DocumentSecurityLevel = DocumentSecurityLevels.Sealed }] },
            manifest with { WithheldDocuments = [withheld with { RegistrationRevision = 0 }] },
            manifest with { WithheldDocuments = [withheld with { WithheldReasonCode = "OTHER" }] },
            manifest with { WithheldDocuments = [withheld, withheld] },                                    // listed twice
            manifest with { WithheldDocuments = [withheld with { FormRecordId = Guid.CreateVersion7() }] }, // of no exported record
            // An included document moved to the withheld list while still included.
            manifest with { WithheldDocuments = [withheld, new ExportManifestWithheldDocumentV1(included.FormRecordId, included.FileAttachmentId, included.VersionNumber, DocumentSecurityLevels.Protected, 1, ExportManifestJsonV1.WithheldReasonPinRequired)] },
            manifest with { Fidelity = "Complete" },
        ];

        foreach (var candidate in tampered)
        {
            Assert.Throws<IntegrityFormatException>(() => ExportManifestJsonV1.Parse(ExportManifestJsonV1.Serialize(candidate)));
        }

        // The untouched manifest round-trips byte for byte (the withheld list is part of the signed bytes).
        Assert.Equal(world.Authority.BoundManifests.Single(), ExportManifestJsonV1.Serialize(ExportManifestJsonV1.Parse(world.Authority.BoundManifests.Single())));
    }

    [Fact]
    public void AppendingWithheldHintsAccumulatesIdentifiersAndTheReasonOnly()
    {
        var first = new ExportManifestWithheldDocumentV1(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, DocumentSecurityLevels.Protected, 2, ExportManifestJsonV1.WithheldReasonPinRequired);
        var second = first with { FileAttachmentId = Guid.CreateVersion7(), VersionNumber = 3 };
        var json = ExportJobLifecycle.AppendWithheld(ExportJobLifecycle.AppendWithheld(null, [first]), [second]);

        using var parsed = JsonDocument.Parse(json);
        Assert.Equal(2, parsed.RootElement.GetArrayLength());
        Assert.All(parsed.RootElement.EnumerateArray(), e => Assert.Equal(["formRecordId", "fileAttachmentId", "versionNumber", "withheldReasonCode"], e.EnumerateObject().Select(p => p.Name)));
    }

    private static async Task<ExportManifestV1> ManifestOfAsync(ZipArchive archive)
    {
        using var manifestStream = new MemoryStream();
        await using (var entry = archive.GetEntry("manifest.json")!.Open())
        {
            await entry.CopyToAsync(manifestStream, Ct);
        }

        return ExportManifestJsonV1.Parse(manifestStream.ToArray());
    }
}
