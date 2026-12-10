using System.IO.Compression;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Exports;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C12ExportWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§5.5, §10.3): export generation asks the Authority's content-release decision for every document before decrypting
/// it and records the reported level and registration revision in the signed manifest; an export download re-evaluates every document
/// with the recorded values. Refusals and an undecidable Authority fail closed (nothing is decrypted or delivered).
/// </summary>
public sealed class BlDocSec01ExportReleaseTests
{
    [Fact]
    public async Task GenerationAsksForEachDocumentWithTheExportPurposeAndRecordsTheLevelInTheManifest()
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        world.Source.DocumentSecurity.Level = (DocumentSecurityLevels.Secured, 7);
        var job = await world.SubmitAsync(documents: true);
        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);
        Assert.Equal(ExportJobStates.Ready, ready.ExportJobState);

        var generation = world.Source.ReleaseRequests.Where(r => r.ReleasePurpose == DocumentContentReleasePurposes.ExportGeneration).ToList();
        Assert.Equal(2, generation.Count);
        var authorizationId = world.Store.Jobs.Single().AuthorityExportAuthorizationId!.Value;
        Assert.All(generation, r => Assert.Equal(authorizationId, r.ExportAuthorizationId));
        Assert.Equal(2, world.Source.Opened.Count);

        using var archive = new ZipArchive(new MemoryStream(await world.DownloadAsync(As(Owner), job.ExportJobId)), ZipArchiveMode.Read);
        using var manifestStream = new MemoryStream();
        await using (var entry = archive.GetEntry("manifest.json")!.Open())
        {
            await entry.CopyToAsync(manifestStream, TestContext.Current.CancellationToken);
        }

        var manifest = ExportManifestJsonV1.Parse(manifestStream.ToArray());
        Assert.All(manifest.Documents, d => Assert.Equal((DocumentSecurityLevels.Secured, (long?)7), (d.DocumentSecurityLevel, d.RegistrationRevision)));

        // The download named exactly the recorded values for every document.
        var download = world.Source.ReleaseRequests.Where(r => r.ReleasePurpose == DocumentContentReleasePurposes.ExportDownload).ToList();
        Assert.Equal(2, download.Count);
        Assert.All(download, r => Assert.Equal((DocumentSecurityLevels.Secured, (long?)7, authorizationId), (r.RecordedDocumentSecurityLevel, r.RecordedRegistrationRevision, r.ExportAuthorizationId)));
    }

    [Theory]
    [InlineData(DocumentSecurityErrorCodes.RegistrationMissing)]
    [InlineData(DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(DocumentSecurityErrorCodes.PinRequired)]
    public async Task ARefusedDocumentFailsTheExportClosedBeforeAnyByteIsDecrypted(string refusal)
    {
        // DS-2a: only the Authority's withheld refusal of a Protected document withholds (BlDocSec01ExportWithholdingTests); every other
        // refusal still invalidates the export.
        var world = new C12ExportWorld(records: 1, documents: true);
        var attachment = world.Source.Records.Values.Single().Documents.Single().FileAttachmentId;
        world.Source.DocumentSecurity.ReleaseRefusals[attachment] = refusal;
        var job = await world.SubmitAsync(documents: true);

        var thrown = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));

        Assert.Equal(409, thrown.HttpStatusCode);
        Assert.Equal(ExportJobStates.Invalidated, world.Store.Jobs.Single().ExportJobState);
        Assert.Empty(world.Source.Opened);
    }

    [Fact]
    public async Task ADocumentReplacedBeforeItsReleaseDecisionIsAContentChangeNotAnAuthorizationChange()
    {
        // C-253 N-5: the record was read at version 1 of its document; the Authority's decision (current version) releases version 2. The
        // export is invalidated as before, labelled ContentChanged, and nothing is decrypted.
        var world = new C12ExportWorld(records: 1, documents: true);
        var attachment = world.Source.Records.Values.Single().Documents.Single().FileAttachmentId;
        world.Source.DocumentSecurity.CurrentVersions[attachment] = 2;
        var job = await world.SubmitAsync(documents: true);

        var refusal = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));

        Assert.Equal(409, refusal.HttpStatusCode);
        Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.ContentChanged), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().InvalidationReasonCode));
        Assert.Empty(world.Source.Opened);

        // A refused decision is still an authorization change.
        var refused = new C12ExportWorld(records: 1, documents: true);
        var refusedAttachment = refused.Source.Records.Values.Single().Documents.Single().FileAttachmentId;
        refused.Source.DocumentSecurity.ReleaseRefusals[refusedAttachment] = DocumentSecurityErrorCodes.RegistrationMissing;
        var refusedJob = await refused.SubmitAsync(documents: true);
        await Assert.ThrowsAsync<BusinessException>(() => refused.RunToEndAsync(As(Owner), refusedJob.ExportJobId));
        Assert.Equal(ExportInvalidationReasons.AuthorizationChanged, refused.Store.Jobs.Single().InvalidationReasonCode);
    }

    [Fact]
    public async Task AnUndecidableReleaseAtGenerationIsATransientPauseNotARelease()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        world.Source.DocumentSecurity.ReleaseThrows = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        var job = await world.SubmitAsync(documents: true);

        await Assert.ThrowsAnyAsync<Exception>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));

        Assert.NotEqual(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState);
        Assert.Empty(world.Source.Opened);
    }

    [Fact]
    public async Task ADownloadAfterTheDocumentSecurityChangedIsRefusedAndInvalidatesTheExport()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        var job = await world.SubmitAsync(documents: true);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);

        // The registration moved on after generation (a new registration revision).
        world.Source.DocumentSecurity.Level = (DocumentSecurityLevels.Secured, 3);
        var refusal = await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));

        Assert.Equal((409, DocumentSecurityErrorCodes.ExportDocumentSecurityChanged), (refusal.HttpStatusCode, refusal.ErrorCode));
        Assert.Equal(ExportJobStates.Invalidated, world.Store.Jobs.Single().ExportJobState);
    }

    [Fact]
    public async Task AnUnavailableAuthorityAtDownloadIsA503AndReleasesNothing()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        var job = await world.SubmitAsync(documents: true);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);

        world.Source.DocumentSecurity.ReleaseThrows = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        var refusal = await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));

        Assert.Equal((503, "AUTHORITY_UNAVAILABLE"), (refusal.HttpStatusCode, refusal.ErrorCode));
        Assert.Equal(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState); // retryable, not invalidated
    }

    [Fact]
    public async Task AnExportWithoutDocumentsAsksNoDocumentDecision()
    {
        var world = new C12ExportWorld(records: 2);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        await world.DownloadAsync(As(Owner), job.ExportJobId);
        Assert.Empty(world.Source.ReleaseRequests);
    }

    [Theory]
    [InlineData(""" "documentSecurityLevel":"Secured" """)]
    [InlineData(""" "registrationRevision":1 """)]
    [InlineData(""" "documentSecurityLevel":"Confidential","registrationRevision":1 """)]
    [InlineData(""" "documentSecurityLevel":"Secured","registrationRevision":-1 """)]
    public void TheManifestReaderRefusesAHalfOrInvalidRecordedLevel(string members)
    {
        var bytes = ManifestWithDocument("," + members.Trim());
        Assert.Throws<IntegrityFormatException>(() => ExportManifestJsonV1.Parse(bytes));
    }

    [Fact]
    public void AManifestWithoutRecordedLevelsKeepsItsEarlierBytesAndParses()
    {
        var document = new ExportManifestDocumentV1(Guid.CreateVersion7(), 1, Guid.CreateVersion7(), "application/pdf", 10, new string('a', 64));
        var json = System.Text.Json.JsonSerializer.Serialize(document, ExportManifestJsonV1.Options);
        Assert.DoesNotContain("documentSecurityLevel", json, StringComparison.Ordinal);
        Assert.DoesNotContain("registrationRevision", json, StringComparison.Ordinal);
        Assert.NotNull(ExportManifestJsonV1.Parse(ManifestWithDocument(string.Empty)));
        Assert.NotNull(ExportManifestJsonV1.Parse(ManifestWithDocument(""","documentSecurityLevel":"Secured","registrationRevision":0""")));
    }

    /// <summary>A minimal schema 1 manifest with one document (extra document members appended verbatim).</summary>
    private static byte[] ManifestWithDocument(string extraDocumentMembers)
    {
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        var json = "{\"schemaVersion\":1,\"exportJobId\":\"" + Guid.CreateVersion7() + "\",\"organizationId\":\"" + Guid.CreateVersion7() + "\",\"intent\":\"AuthorizedProjection\",\"format\":\"JsonArchive\","
                   + "\"createdOn\":\"2026-12-05T00:00:00+00:00\",\"requestedByUserId\":\"" + Guid.CreateVersion7() + "\",\"exportAuthorizationId\":\"" + Guid.CreateVersion7() + "\","
                   + "\"recordSetDigest\":\"" + new string('a', 64) + "\",\"authorizationRevision\":1,"
                   + "\"valueConventions\":{\"valueFormat\":\"Invariant\",\"dateTimeTimeZone\":\"America/Toronto\"},"
                   + "\"identityMapping\":{\"identifierScope\":\"OrganizationLocalAuthority\",\"reimportRequiresIdentityMapping\":true},"
                   + "\"fields\":[],\"records\":[],"
                   + "\"documents\":[{\"fileAttachmentId\":\"" + attachment + "\",\"versionNumber\":1,\"formRecordId\":\"" + record + "\",\"contentType\":\"application/pdf\",\"byteLength\":10,\"sha256\":\"" + new string('b', 64) + "\"" + extraDocumentMembers + "}],"
                   + "\"entries\":[],\"lossy\":false,\"csvContentSha256\":null}";
        return System.Text.Encoding.UTF8.GetBytes(json);
    }
}
