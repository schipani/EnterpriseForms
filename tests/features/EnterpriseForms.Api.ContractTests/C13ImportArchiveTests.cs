using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.8, §3.10; AC-C13-08, -09, -15): re-import of a same-organization C12 JsonArchive through the whole job — signed
/// statement, manifest-verified entries, Draft records with their groups and children, and every document version in order through the
/// document pipeline with deterministic Begin/Commit keys; a rejected version stops its chain; bytes that do not match the signed manifest stop
/// the job before any chunk reaches the pipeline.
/// </summary>
public sealed class C13ImportArchiveTests
{
    private const string KeyName = "export-manifest-seal-v1";
    private static readonly CancellationToken Ct = CancellationToken.None;

    internal sealed class Archive : IDisposable
    {
        public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public Guid Root { get; } = Guid.CreateVersion7();

        public Guid Child { get; } = Guid.CreateVersion7();

        public Guid Attachment { get; } = Guid.CreateVersion7();

        public byte[] Version1 { get; set; } = Encoding.UTF8.GetBytes("%PDF-1.7 first version");

        public byte[] Version2 { get; set; } = Encoding.UTF8.GetBytes("%PDF-1.7 second version");

        /// <summary>Every version of the document in order (default: <see cref="Version1"/>, <see cref="Version2"/>).</summary>
        public List<byte[]>? Versions { get; set; }

        private List<byte[]> AllVersions => Versions ?? [Version1, Version2];

        public Guid Requester { get; set; } = C13ImportWorld.Importer;

        public Guid Organization { get; set; } = C13ImportWorld.Organization;

        /// <summary>BL-DOCSEC-01 DS-2a review M1: the number of Protected document versions the signed manifest withholds (a partial package).</summary>
        public int WithheldVersions { get; set; }

        /// <summary>When set, the root record entry states this withheld count instead of the manifest's (a record entry that disagrees).</summary>
        public int? RecordWithheldCountOverride { get; set; }

        /// <summary>The Protected attachment whose versions are withheld.</summary>
        public Guid ProtectedAttachment { get; } = Guid.CreateVersion7();

        /// <summary>The export authorization and manifest digest of the last build (the Authority's publication of it).</summary>
        public Guid ExportAuthorizationId { get; private set; }

        public string ManifestSha256Hex { get; private set; } = string.Empty;

        /// <summary>Rewrites the manifest after the statement is signed (members added or removed without a valid seal).</summary>
        public Func<byte[], byte[]>? ManifestAfterSigning { get; set; }

        public void Dispose() => Key.Dispose();

        public AuthorityExportSigningKeys Keys()
        {
            var spki = Key.ExportSubjectPublicKeyInfo();
            return new AuthorityExportSigningKeys("ES256", ExportManifestSealV1.Domain, true,
                [new AuthorityExportSigningKey(KeyName, 1, Convert.ToBase64String(spki), Convert.ToHexStringLower(SHA256.HashData(spki)), null, null, true)]);
        }

        public async Task<byte[]> BuildAsync(C13ImportWorld.FormCatalog catalog, Func<string, byte[], byte[]>? contentEdit = null)
        {
            static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();
            var group = Guid.CreateVersion7();
            var records = new List<ExportRecordEntryV1>
            {
                new(1, Root, catalog.Case, catalog.CaseVersion, 3, Guid.CreateVersion7(), "Complete", "Submitted", DateTimeOffset.UtcNow, "America/Toronto",
                [
                    new(catalog.Name, null, "FieldValue", Guid.CreateVersion7(), "String", Element("\"archived case\""), null, null),
                    new(catalog.Amount, null, "FieldValue", Guid.CreateVersion7(), "Decimal", Element("12.50"), null, null),
                    new(catalog.Status, null, "FieldSelection", Guid.CreateVersion7(), "Option", Element("\"" + catalog.Open.ToString("D") + "\""), catalog.Open, "Open"),
                    new(catalog.Note, group, "FieldValue", Guid.CreateVersion7(), "String", Element("\"a note\""), null, null),
                    new(catalog.Retired, null, "FieldValue", Guid.CreateVersion7(), "String", Element("\"retired value\""), null, null),
                ],
                [Child],
                AllVersions.Select((bytes, i) => new ExportRecordDocumentV1(Attachment, i + 1, catalog.Files, ExportEntryNames.Document(Attachment, i + 1, "report.pdf"), "application/pdf", bytes.Length, Sha(bytes), i == 0)).ToList(),
                WithheldDocumentCount: RecordWithheldCountOverride ?? WithheldVersions),
                new(1, Child, catalog.Party, catalog.PartyVersion, 1, Guid.CreateVersion7(), "Complete", "Draft", null, "America/Toronto",
                    [new(catalog.PartyName, null, "FieldValue", Guid.CreateVersion7(), "String", Element("\"a party\""), null, null)], [], []),
            };
            var entries = new List<(string Name, byte[] Data)>();
            var manifestEntries = new List<ExportManifestEntryV1>();
            void Add(string name, byte[] data)
            {
                data = contentEdit?.Invoke(name, data) ?? data;
                entries.Add((name, data));
                manifestEntries.Add(new ExportManifestEntryV1(name, Sha(data), data.Length));
            }

            foreach (var record in records)
            {
                Add(ExportEntryNames.Record(record.FormRecordId), ExportJson.Serialize(record));
                foreach (var document in record.Documents)
                {
                    Add(document.EntryName, AllVersions[document.VersionNumber - 1]);
                }
            }

            var job = Guid.CreateVersion7();
            var authorization = Guid.CreateVersion7();
            var withheld = WithheldVersions > 0
                ? Enumerable.Range(1, WithheldVersions).Select(v => new ExportManifestWithheldDocumentV1(Root, ProtectedAttachment, v, "Protected", 4, ExportManifestJsonV1.WithheldReasonPinRequired)).ToList()
                : null;
            var publishedOn = new DateTimeOffset(2026, 11, 29, 10, 30, 0, 123, TimeSpan.Zero);
            var manifestRecords = records.Select(r => new ExportManifestRecordV1(r.FormRecordId, r.FormDefinitionId, r.FormVersionId, r.ContentRevision, r.CommittedOperationId, new string('a', 64), 9,
                r.Values.Select(v => new ExportManifestItemV1(v.ItemKind, v.ItemId, v.FieldDefinitionId, v.FormRecordGroupId)).ToList(),
                r.Documents.Select(d => new ExportManifestDocumentReferenceV1(d.FileAttachmentId, d.VersionNumber)).ToList(), r.ChildFormRecordIds)).ToList();
            var recordSetDigest = ExportManifestSealV1.RecordSetDigest(manifestRecords.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId)));
            var manifest = new ExportManifestV1(ExportManifestJsonV1.SchemaVersion, job, Organization, "AuthorizedProjection", "JsonArchive", publishedOn.AddMinutes(-1), Requester, authorization,
                recordSetDigest, 7, new ExportManifestValueConventionsV1(ExportManifestJsonV1.InvariantValueFormat, "America/Toronto"),
                new ExportManifestIdentityMappingV1(ExportManifestJsonV1.OrganizationLocalIdentifiers, true),
                [new ExportManifestFieldV1(catalog.Name, catalog.Case, "Name", "String", "Internal")], manifestRecords,
                records.SelectMany(r => r.Documents.Select(d => new ExportManifestDocumentV1(d.FileAttachmentId, d.VersionNumber, r.FormRecordId, d.ContentType, d.ByteLength, d.Sha256))).ToList(),
                manifestEntries, false, null, WithheldDocuments: withheld, Fidelity: withheld is null ? null : ExportManifestJsonV1.PartialFidelity);
            var manifestBytes = ExportManifestJsonV1.Serialize(manifest);
            var statement = new ExportManifestStatementV1(Organization, job, authorization, Requester, recordSetDigest, Sha(manifestBytes), null, new string('b', 64), "AuthorizedProjection", "JsonArchive", publishedOn, KeyName, 1);
            ExportAuthorizationId = authorization;
            ManifestSha256Hex = statement.ManifestSha256;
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

    internal static async Task<(C13ImportWorld World, ImportJobResponse Job)> DryRunAsync(Archive archive, Func<string, byte[], byte[]>? contentEdit = null, Action<C13ImportWorld>? prepare = null)
    {
        var world = new C13ImportWorld { SigningKeys = archive.Keys() };
        prepare?.Invoke(world);
        var job = await world.DryRunAsync(await archive.BuildAsync(world.Catalog, contentEdit), C13ImportWorld.KeyMapping(excludeNotInVersion: true));
        return (world, job);
    }

    [Fact]
    public async Task Ac09ASameOrganizationRoundTripImportsValuesGroupsChildrenAndEveryDocumentVersionInOrder()
    {
        using var archive = new Archive();
        var (world, job) = await DryRunAsync(archive);
        Assert.Equal(ImportSourceFormats.JsonArchive, job.SourceFormat);
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        Assert.Equal(2, job.ValidItemCount);
        Assert.Equal(2, job.DocumentEntryCount);
        await world.ApproveAsync(job.ImportJobId);
        var done = await world.RunToEndAsync(job.ImportJobId);

        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        var root = world.Records.Created.Single(c => c.ParentFormRecordId is null);
        Assert.Equal("archived case", root.Values["name"]);
        Assert.Equal("open", root.Values["status"]);
        Assert.Equal("a note", Assert.Single(Assert.Single(root.Groups!).Occurrences).Values["note"]);
        var child = world.Records.Created.Single(c => c.ParentFormRecordId is not null);
        Assert.Equal(world.Catalog.Relationship, child.FormRelationshipDefinitionId);

        // Two versions, in order, through the document pipeline: v2 replaces v1's attachment; the bytes are the signed manifest's.
        var sessions = world.Documents.Sessions;
        Assert.Equal(2, sessions.Count);
        Assert.Null(sessions[0].Request.ReplacesFileAttachmentId);
        Assert.Equal(sessions[0].AttachmentId, sessions[1].Request.ReplacesFileAttachmentId);
        Assert.Equal(archive.Version1, C13ImportWorld.FakeDocumentWriter.Bytes(sessions[0]));
        Assert.Equal(archive.Version2, C13ImportWorld.FakeDocumentWriter.Bytes(sessions[1]));
        Assert.All(sessions, s => Assert.Equal(1, s.Commits));

        // The accepted head holds one leaf for the document, at version 2 (a replacement replaces the leaf, as the real evidence reports it).
        var leaf = Assert.Single(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments);
        Assert.Equal(sessions[0].AttachmentId, leaf.AttachmentVersionItemId);
        Assert.Equal(2, leaf.AttachmentVersionNumber);
        Assert.Equal(2, done.CommittedDocumentVersionCount);
    }

    [Fact]
    public async Task Ac09ReplayedDocumentStepsNeverAddAVersionTwice()
    {
        using var archive = new Archive();
        var (world, job) = await DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);

        // Advance without letting the Worker process; every step replays Begin with the same deterministic key.
        for (var i = 0; i < 5; i++)
        {
            await world.Execution.AdvanceAsync(C13ImportWorld.ImporterContext, job.ImportJobId, new AdvanceImportRequest(), Ct);
        }

        Assert.Single(world.Documents.Sessions);
        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(2, world.Documents.Sessions.Count);
        Assert.Equal(2, Assert.Single(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments).AttachmentVersionNumber);
    }

    [Fact]
    public async Task Ac08Ac09ARejectedVersionIsNeverVisibleAndStopsItsChain()
    {
        using var archive = new Archive { Version1 = Encoding.UTF8.GetBytes("%PDF " + C13ImportWorld.FakeDocumentWriter.MalwareMarker) };
        var (world, job) = await DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        var done = await world.RunToEndAsync(job.ImportJobId);

        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Equal(1, done.RejectedDocumentCount);
        Assert.Single(world.Documents.Sessions); // version 2 is never imported (DocumentChainStopped)
        Assert.Equal(UploadSessionStates.Rejected, world.Documents.Sessions[0].State);
        Assert.Empty(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportDocumentRejected);
        Assert.All(world.Store.Audit, e => Assert.DoesNotContain("report.pdf", e.EventMetadataJson ?? string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ac15DocumentBytesThatDoNotMatchTheSignedManifestStopTheJobBeforeTheyReachThePipeline()
    {
        using var archive = new Archive();
        var (world, job) = await DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        // A hostile storage writer replaces a source part with a re-encrypted part of different plaintext: the parts digest no longer holds.
        var part = world.Store.Parts.First(p => p.PartContentKindName == ImportPartKinds.SourcePart);
        world.Storage.Objects[(Application.Features.Documents.Ports.StorageArea.Staging, part.StorageObjectKey)] = RandomNumberGenerator.GetBytes((int)part.CiphertextByteLength);
        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Empty(world.Documents.Sessions);
        Assert.Empty(world.Authority.Registrations);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single().ImportJobState);
    }

    [Fact]
    public async Task Ac15AnArchiveOfAnotherOrganizationOrAnotherRequesterIsRefusedBeforeAnyRow()
    {
        using var foreign = new Archive { Organization = C13ImportWorld.OtherOrganization };
        var world = new C13ImportWorld { SigningKeys = foreign.Keys() };
        var job = await world.UploadAsync(await foreign.BuildAsync(world.Catalog));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping());
        Assert.Equal("IMPORT_ARCHIVE_ORGANIZATION_MISMATCH", (await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct))).ErrorCode);
        Assert.Empty(world.Store.Rows);

        using var colleague = new Archive { Requester = C13ImportWorld.Stranger };
        var second = new C13ImportWorld { SigningKeys = colleague.Keys() };
        var other = await second.UploadAsync(await colleague.BuildAsync(second.Catalog));
        await second.MapAsync(other.ImportJobId, C13ImportWorld.KeyMapping());
        Assert.Equal("IMPORT_ARCHIVE_REQUESTER_MISMATCH", (await Assert.ThrowsAsync<BusinessException>(() => second.DryRun.RunAsync(C13ImportWorld.ImporterContext, other.ImportJobId, Ct))).ErrorCode);

        using var unknownKey = new Archive();
        var third = new C13ImportWorld { SigningKeys = new Archive().Keys() };
        var unsigned = await third.UploadAsync(await unknownKey.BuildAsync(third.Catalog));
        await third.MapAsync(unsigned.ImportJobId, C13ImportWorld.KeyMapping());
        Assert.Equal("IMPORT_ARCHIVE_SIGNATURE_INVALID", (await Assert.ThrowsAsync<BusinessException>(() => third.DryRun.RunAsync(C13ImportWorld.ImporterContext, unsigned.ImportJobId, Ct))).ErrorCode);
    }

    [Fact]
    public async Task Ac03FieldsNotInTheTargetVersionAreRowErrorsUnlessExplicitlyExcluded()
    {
        using var archive = new Archive();
        var world = new C13ImportWorld { SigningKeys = archive.Keys() };
        var job = await world.UploadAsync(await archive.BuildAsync(world.Catalog));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping());
        var strict = await world.DryRun.RunAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct);
        var root = strict.RowIssues.Single(r => r.RowNumber == 1);
        Assert.Contains(ImportIssueCodes.FieldNotInTargetVersion, root.Codes);
        Assert.Contains(ImportIssueCodes.ParentNotImported, strict.RowIssues.Single(r => r.RowNumber == 2).Codes);
        Assert.Equal(0, strict.ValidItemCount);

        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping(excludeNotInVersion: true));
        var lenient = await world.DryRun.RunAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct);
        Assert.Equal(2, lenient.ValidItemCount);
        Assert.Contains(ImportIssueCodes.ExcludedByMapping, lenient.RowIssues.Single(r => r.RowNumber == 1).Codes);
    }

    // ---------------------------------------------------------------- BL-DOCSEC-01 DS-2a review M1: partial packages

    private static async Task<(C13ImportWorld World, ImportJobResponse Job)> PartialDryRunAsync(Archive archive)
    {
        archive.WithheldVersions = 2;
        var world = new C13ImportWorld { SigningKeys = archive.Keys() };
        var bytes = await archive.BuildAsync(world.Catalog);
        world.Authority.PublishedExports[archive.ExportAuthorizationId] = (archive.ManifestSha256Hex, 2);
        var job = await world.DryRunAsync(bytes, C13ImportWorld.KeyMapping(excludeNotInVersion: true));
        return (world, job);
    }

    [Fact]
    public async Task BlDocSec01APartialArchiveIsIdentifiedInTheDryRunAndNeedsTheAcknowledgementOfItsManifestDigest()
    {
        using var archive = new Archive();
        var (world, job) = await PartialDryRunAsync(archive);

        // The dry run identifies the partial package: a non-blocking finding on the record, the withheld count and the manifest digest to acknowledge.
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        Assert.True(job.PartialSource);
        Assert.Equal(2, job.SourceWithheldDocumentCount);
        Assert.Equal(archive.ManifestSha256Hex, job.SourceManifestSha256Hex);
        Assert.Contains(ImportIssueCodes.DocumentsWithheld, job.RowIssues.Single(r => r.RowNumber == 1).Codes);
        Assert.Equal(2, job.ValidItemCount);
        Assert.Contains(world.Store.Audit, e => e.EventMetadataJson?.Contains("\"withheldDocumentCount\":2", StringComparison.Ordinal) == true);

        // Without the acknowledgement, or with the acknowledgement of another digest, the approval is refused before the Authority is asked.
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged, (await Assert.ThrowsAsync<BusinessException>(() => world.ApproveAsync(job.ImportJobId))).ErrorCode);
        Assert.Equal(ImportErrorCodes.PartialSourceNotAcknowledged,
            (await Assert.ThrowsAsync<BusinessException>(() => world.ApproveAsync(job.ImportJobId, acknowledgedPartialSourceManifestSha256Hex: new string('c', 64)))).ErrorCode);
        Assert.DoesNotContain("Approve", world.Authority.Calls);
        Assert.Empty(world.Authority.Authorizations);
    }

    [Fact]
    public async Task BlDocSec01TheAuthorityRefusesAPartialSourceWithoutTheAcknowledgementWhateverTheClientSends()
    {
        // A modified business client that skips its own check: the Authority compares the acknowledgement with its own publication.
        using var archive = new Archive();
        var (world, job) = await PartialDryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId, acknowledgedPartialSourceManifestSha256Hex: archive.ManifestSha256Hex);
        var approved = world.Authority.Authorizations.Single().Request;
        var forged = approved with { ImportJobId = Guid.CreateVersion7(), AcknowledgedPartialSourceManifestSha256Hex = null };
        var user = new DelegatedUserContext("https://issuer.test", "subject-" + C13ImportWorld.Importer.ToString("N"), C13ImportWorld.Organization, "assertion");
        Assert.Equal(AuthorityImportErrorCodes.PartialSourceNotAcknowledged,
            (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Authority.ApproveAsync(user, forged, Ct))).ErrorCode);
        Assert.Equal(AuthorityImportErrorCodes.PartialSourceNotAcknowledged,
            (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Authority.ApproveAsync(user, forged with { AcknowledgedPartialSourceManifestSha256Hex = new string('c', 64) }, Ct))).ErrorCode);
    }

    [Fact]
    public async Task BlDocSec01AnAcknowledgedPartialImportRunsAndEndsPartiallyCompletedWithTheWithheldCount()
    {
        using var archive = new Archive();
        var (world, job) = await PartialDryRunAsync(archive);
        var approved = await world.ApproveAsync(job.ImportJobId, acknowledgedPartialSourceManifestSha256Hex: archive.ManifestSha256Hex);
        Assert.Equal(ImportJobStates.Approved, approved.ImportJobState);
        var authorization = world.Authority.Authorizations.Single();
        Assert.Equal(2, authorization.SourceWithheldDocumentCount);
        Assert.Equal(archive.ManifestSha256Hex, authorization.Request.AcknowledgedPartialSourceManifestSha256Hex);
        Assert.Equal(archive.ExportAuthorizationId, authorization.Request.SourceExportAuthorizationId);

        // A repeated approval without the acknowledgement changes nothing: the job is already bound to the Authority's authorization, which
        // keeps the acknowledgement, and no second authorization is asked for.
        Assert.Equal(ImportJobStates.Approved, (await world.ApproveAsync(job.ImportJobId)).ImportJobState);
        Assert.Equal(1, world.Authority.Calls.Count(c => c == "Approve"));
        Assert.Equal(archive.ManifestSha256Hex, world.Authority.Authorizations.Single().Request.AcknowledgedPartialSourceManifestSha256Hex);

        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Equal((2, true), (done.SourceWithheldDocumentCount, done.PartialSource));
        Assert.Equal(2, done.CommittedDocumentVersionCount); // the included versions only; nothing withheld is fetched
        var ended = world.Store.Audit.Last(e => e.EventMetadataJson?.Contains("committedItemCount", StringComparison.Ordinal) == true);
        Assert.Contains("\"withheldDocumentCount\":2", ended.EventMetadataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BlDocSec01AnExecutionStepWithoutTheAuthorityHeldAcknowledgementIsRefused()
    {
        // Retry and resume read the acknowledgement from the Authority's authorization every step, never from the client or BusinessDb: an
        // authorization that does not hold it (here: the Authority's count no longer matches the sealed archive) stops the job.
        using var archive = new Archive();
        var (world, job) = await PartialDryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId, acknowledgedPartialSourceManifestSha256Hex: archive.ManifestSha256Hex);
        world.Authority.Authorizations.Single().SourceWithheldDocumentCount = 0;
        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Empty(world.Authority.Registrations);
        Assert.Empty(world.Documents.Sessions);
    }

    [Fact]
    public async Task BlDocSec01ACompleteArchiveNeedsNoAcknowledgementAndCompletes()
    {
        using var archive = new Archive();
        var (world, job) = await DryRunAsync(archive);
        Assert.False(job.PartialSource);
        Assert.Equal(0, job.SourceWithheldDocumentCount);
        await world.ApproveAsync(job.ImportJobId);
        Assert.Null(world.Authority.Authorizations.Single().Request.AcknowledgedPartialSourceManifestSha256Hex);
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(job.ImportJobId)).ImportJobState);
    }

    [Fact]
    public async Task BlDocSec01AWithheldListAddedOrRemovedWithoutTheSealOrARecordCountThatDisagreesIsRefused()
    {
        // Withheld members added after signing (no valid seal) are refused by the existing seal checks.
        using var added = new Archive
        {
            ManifestAfterSigning = bytes => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\"lossy\":false", "\"lossy\":false,\"fidelity\":\"PartialDocumentsWithheld\"", StringComparison.Ordinal)),
        };
        var first = new C13ImportWorld { SigningKeys = added.Keys() };
        var job = await first.UploadAsync(await added.BuildAsync(first.Catalog));
        await first.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping(excludeNotInVersion: true));
        Assert.IsType<BusinessException>(await Record.ExceptionAsync(() => first.DryRun.RunAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct)));
        Assert.Empty(first.Store.Rows);

        // A partial package whose withheld list was stripped after signing (to look complete) is refused the same way.
        using var stripped = new Archive { WithheldVersions = 1, ManifestAfterSigning = bytes => Strip(bytes) };
        var second = new C13ImportWorld { SigningKeys = stripped.Keys() };
        var other = await second.UploadAsync(await stripped.BuildAsync(second.Catalog));
        await second.MapAsync(other.ImportJobId, C13ImportWorld.KeyMapping(excludeNotInVersion: true));
        Assert.IsType<BusinessException>(await Record.ExceptionAsync(() => second.DryRun.RunAsync(C13ImportWorld.ImporterContext, other.ImportJobId, Ct)));
        Assert.Empty(second.Store.Rows);

        // A record entry whose withheld count disagrees with the signed manifest is refused.
        using var disagreeing = new Archive { WithheldVersions = 2, RecordWithheldCountOverride = 1 };
        var third = new C13ImportWorld { SigningKeys = disagreeing.Keys() };
        var thirdJob = await third.UploadAsync(await disagreeing.BuildAsync(third.Catalog));
        await third.MapAsync(thirdJob.ImportJobId, C13ImportWorld.KeyMapping(excludeNotInVersion: true));
        Assert.IsType<BusinessException>(await Record.ExceptionAsync(() => third.DryRun.RunAsync(C13ImportWorld.ImporterContext, thirdJob.ImportJobId, Ct)));
        Assert.Empty(third.Store.Rows);

        static byte[] Strip(byte[] bytes)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(bytes)!.AsObject();
            node.Remove("withheldDocuments");
            node.Remove("fidelity");
            return Encoding.UTF8.GetBytes(node.ToJsonString());
        }
    }
}
