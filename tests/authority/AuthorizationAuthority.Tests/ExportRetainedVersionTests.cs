using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Retention;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): retained-version completeness of governance exports (FullTenantAuthorized, MigrationPackage). The
/// Authority computes the expected document versions of each record from its own state only (current version plus every version on an
/// attachment leaf of an accepted commit at or below the exported revision, minus recorded disposals) and publishes only a manifest whose
/// included and withheld versions equal it exactly; legacy leaves without a version number fail closed; the record history is exact; the
/// verified inventory is persisted with the publication. Ordinary (C12) exports keep optional retained versions, each validated.
/// </summary>
public sealed class ExportRetainedVersionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AuthorityException> RefusedAsync(Func<Task> action, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    /// <summary>A governance export of the world's records, submitted; returns its authorization and grant.</summary>
    private static async Task<(ExportAuthorization Authorization, DataGovernanceGrantState Grant)> SubmitAsync(DataGovernanceExportTests.World world, string intent = ExportIntents.FullTenantAuthorized, bool history = false)
    {
        var w = world.W;
        var grant = await world.ApprovedAsync(intent, history);
        await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId, intent, history: history), Guid.CreateVersion7(), Ct);
        return (w.Store.ExportAuthorizations.Single(), grant);
    }

    private static Task<ExportPublication> BindAsync(ExportWorld w, ExportAuthorization authorization, ExportManifestV1 manifest) =>
        w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, w.Bind(manifest, w.Owner), Guid.CreateVersion7(), Ct);

    /// <summary>The manifest is refused with <paramref name="reason"/>; the authorization is revoked and nothing is published.</summary>
    private static async Task RejectedAsync(ExportWorld w, ExportAuthorization authorization, ExportManifestV1 manifest, string reason)
    {
        var refused = await RefusedAsync(() => BindAsync(w, authorization, manifest), ExportErrorCodes.ManifestRejected);
        Assert.Equal(reason, refused.Message);
        Assert.NotNull(authorization.AuthorizationRevokedOn);
        Assert.Null(authorization.PublishedOn);
    }

    /// <summary>Replaces the listed versions of the record's attachment (records and documents lists), keeping the document template.</summary>
    private static ExportManifestV1 WithVersions(ExportManifestV1 manifest, ExportWorld.RecordFacts record, params int[] versions)
    {
        var template = manifest.Documents.First(d => d.FormRecordId == record.FormRecordId);
        return manifest with
        {
            Records = manifest.Records.Select(r => r.FormRecordId == record.FormRecordId
                ? r with { Documents = versions.Select(v => new ExportManifestDocumentReferenceV1(record.AttachmentId!.Value, v)).ToList() } : r).ToList(),
            Documents = manifest.Documents.Where(d => d.FormRecordId != record.FormRecordId).Concat(versions.Select(v => template with { VersionNumber = v })).ToList(),
        };
    }

    /// <summary>Sets the version number of the record's attachment leaf in the commit at <paramref name="revision"/>.</summary>
    private static void SetLeafVersion(ExportWorld w, ExportWorld.RecordFacts record, long revision, int? version)
    {
        var commit = w.Store.Commits.Single(c => c.OrganizationId == w.Org && c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == revision);
        w.Store.ManifestLeaves.Single(l => l.RecordManifestCommitId == commit.RecordManifestCommitId && l.ManifestItemId == record.AttachmentId).AttachmentVersionNumber = version;
    }

    /// <summary>
    /// Lengthens the record's accepted history to <paramref name="revisions"/> commits: the head commit (attachment version 2) becomes
    /// revision <paramref name="revisions"/>, and commits 2..revisions-1 (a header leaf and the attachment at version 2) are inserted.
    /// </summary>
    private static void Lengthen(ExportWorld w, ExportWorld.RecordFacts record, int revisions)
    {
        var head = record.Head!;
        head.CommittedContentRevision = revisions;
        w.Store.Heads.Single(h => h.FormRecordId == record.FormRecordId).CommittedContentRevision = revisions;
        for (var revision = 2; revision < revisions; revision++)
        {
            var commit = new RecordManifestCommit
            {
                RecordManifestCommitId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = record.FormRecordId, CommittedOperationId = Guid.CreateVersion7(),
                CommittedContentRevision = revision, ManifestRootDigest = RandomNumberGenerator.GetBytes(32), ManifestLeafCount = 2,
            };
            w.Store.Commits.Add(commit);
            AddLeaf(w, commit, ManifestItemKind.RecordHeader, record.FormRecordId, null, 0);
            AddLeaf(w, commit, ManifestItemKind.Attachment, record.AttachmentId!.Value, 2, 1);
        }
    }

    private static void AddLeaf(ExportWorld w, RecordManifestCommit commit, ManifestItemKind kind, Guid item, int? version, int position) => w.Store.ManifestLeaves.Add(new RecordManifestLeaf
    {
        RecordManifestLeafId = Guid.CreateVersion7(), RecordManifestCommitId = commit.RecordManifestCommitId, ManifestLeafPosition = position, ManifestItemKindCode = (byte)kind, ManifestItemId = item,
        AttachmentVersionNumber = version, ManifestItemKey = [], CanonicalPayloadDigest = new byte[32], RowSignature = new byte[32], ManifestLeafDigest = new byte[32],
    });

    private static void Dispose(ExportWorld w, ExportWorld.RecordFacts record, int version, DateTimeOffset disposedOn) => w.Store.RecordContentDispositions.Add(new RecordContentDisposition
    {
        RecordContentDispositionId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = record.FormRecordId, DispositionKindName = RecordContentDispositionKinds.AttachmentVersionDisposed,
        DisposedFileAttachmentId = record.AttachmentId, DisposedAttachmentVersionNumber = version, DisposedBeforeContentRevision = 2, RetentionPurgeAuthorizationId = Guid.CreateVersion7(), ContentDisposedOn = disposedOn,
    });

    private static ExportRetainedVersionInventoryRequest InventoryRequest(ExportWorld w, ExportAuthorization authorization, ExportWorld.RecordFacts record) =>
        new(w.Org, w.SessionOf(w.Owner), record.FormRecordId, w.Store.Heads.Single(h => h.FormRecordId == record.FormRecordId).CommittedOperationId!.Value);

    // ---- the canonical published inventory ----------------------------------------------------------------------------------------

    [Fact]
    public void ThePublishedInventoryHasAFixedCanonicalEncodingAndTestVector()
    {
        // Format: export-manifest-seal-format.md "Published document inventory" (the same vector is documented there).
        var recordA = Guid.Parse("01890000-0000-7000-8000-00000000000a");
        var recordB = Guid.Parse("01890000-0000-7000-8000-00000000000b");
        var attachment1 = Guid.Parse("01890000-0000-7000-8000-000000000001");
        var attachment2 = Guid.Parse("01890000-0000-7000-8000-000000000002");
        ExportDocumentInventoryV1.Line[] lines =
        [
            new(recordB, attachment2, 1, ExportDocumentInventoryV1.Withheld, "Protected", 4, true),
            new(recordA, attachment1, 10, ExportDocumentInventoryV1.Included, "Secured", 0, false),
            new(recordA, attachment1, 2, ExportDocumentInventoryV1.Included, "Secured", 0, true),
            new(recordB, attachment2, 3, ExportDocumentInventoryV1.Withheld, "Protected", 4, false),
        ];

        var canonical = ExportDocumentInventoryV1.Canonical(lines);

        Assert.Equal(
            "EnterpriseForms/ExportDocumentInventory/v1\n"
            + "01890000-0000-7000-8000-00000000000a:01890000-0000-7000-8000-000000000001:2:Included:Secured:0\n"
            + "01890000-0000-7000-8000-00000000000a:01890000-0000-7000-8000-000000000001:10:Included:Secured:0\n"
            + "01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000002:1:Withheld:Protected:4\n"
            + "01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000002:3:Withheld:Protected:4", canonical);
        Assert.Equal(InventoryTestVectorSha256, Convert.ToHexStringLower(ExportDocumentInventoryV1.Digest(lines)));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("EnterpriseForms/ExportDocumentInventory/v1"u8)), Convert.ToHexStringLower(ExportDocumentInventoryV1.Digest([])));
        Assert.Throws<EnterpriseForms.Integrity.IntegrityFormatException>(() => ExportDocumentInventoryV1.Canonical([lines[0] with { VersionNumber = 0 }]));
        Assert.Throws<EnterpriseForms.Integrity.IntegrityFormatException>(() => ExportDocumentInventoryV1.Canonical([lines[0] with { DocumentSecurityLevel = "Pro:tected" }]));
    }

    private static readonly int[] BothVersions = [1, 2];
    private static readonly int[] UnknownAndCurrent = [2, 3];
    private static readonly int[] RetainedAndCurrent = [1, 3];

    internal const string InventoryTestVectorSha256 = "033bd09d621543cda4dc86899d64458c5901c6f04ba5b94beb8735c74170a230";

    // ---- governance completeness --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AGovernancePackageWithEveryRetainedVersionIsPublishedWithItsInventory()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var first = w.AddRecord(w.FormA);
        var second = w.AddRecord(w.FormB);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        Assert.Equal(4, manifest.Documents.Count); // versions 1 (retained) and 2 (current) of both attachments

        await BindAsync(w, authorization, manifest);

        Assert.Equal((2, 2, 0, 0), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount,
            authorization.PublishedWithheldCurrentDocumentCount, authorization.PublishedWithheldRetainedDocumentCount));
        var expected = ExportDocumentInventoryV1.Digest(new[] { first, second }.SelectMany(r => BothVersions.Select(v =>
            new ExportDocumentInventoryV1.Line(r.FormRecordId, r.AttachmentId!.Value, v, ExportDocumentInventoryV1.Included, "Secured", 0, v == 1))));
        Assert.Equal(expected, authorization.PublishedDocumentInventorySha256);

        var published = await w.Store.ExportStore.GetPublishedExportDocumentInventoryAsync(w.Org, authorization.ExportAuthorizationId, Ct);
        Assert.NotNull(published);
        Assert.Equal((authorization.ExportJobId, 2, 2, 0, 0), (published!.ExportJobId, published.IncludedCurrentDocumentCount, published.IncludedRetainedDocumentCount, published.WithheldCurrentDocumentCount, published.WithheldRetainedDocumentCount));
        Assert.Equal(expected, published.DocumentInventorySha256);
        Assert.Null(await w.Store.ExportStore.GetPublishedExportDocumentInventoryAsync(w.OtherOrg, authorization.ExportAuthorizationId, Ct));
    }

    [Fact]
    public async Task AnUnpublishedExportHasNoPublishedInventory()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        w.AddRecord(w.FormA);
        var (authorization, _) = await SubmitAsync(world);
        Assert.Null(await w.Store.ExportStore.GetPublishedExportDocumentInventoryAsync(w.Org, authorization.ExportAuthorizationId, Ct));
    }

    [Fact]
    public async Task ARetainedVersionLeftOutIsRefusedAsMissing()
    {
        // Also the shape of a version wrongly excluded as if it had been disposed: no disposal is recorded, so it is expected.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = WithVersions(DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, 2);

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Missing);
    }

    [Fact]
    public async Task ALeftOutCurrentVersionIsStillIncomplete()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = WithVersions(DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, 1);

        await RejectedAsync(w, authorization, manifest, "DOCUMENTS_INCOMPLETE");
    }

    [Fact]
    public async Task RenumberedVersionsAreRefused()
    {
        // Versions 1 and 3 were accepted (version 2 never was); the package lists 2 and 3.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        SetLeafVersion(w, record, 2, 3);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        Assert.Equal([1, 3], manifest.Records.Single().Documents.Select(d => d.VersionNumber));

        await RejectedAsync(w, authorization, WithVersions(manifest, record, 2, 3), RetainedVersionReasons.Renumbered);
    }

    [Fact]
    public async Task AnUnexpectedVersionIsRefused()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        SetLeafVersion(w, record, 2, 3);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = WithVersions(DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, 1, 2, 3);

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Unexpected);
    }

    [Fact]
    public async Task AVersionNewerThanTheHeadIsRefused()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = WithVersions(DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, 1, 2, 3);

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Unexpected);
    }

    [Fact]
    public async Task ADuplicatedVersionIsRefused()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = WithVersions(DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, 1, 1, 2);

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Duplicate);
    }

    [Fact]
    public async Task ADisposedVersionIsCorrectlyExcludedAndListingItIsRefused()
    {
        foreach (var listDisposed in new[] { false, true })
        {
            using var world = new DataGovernanceExportTests.World();
            var w = world.W;
            var record = w.AddRecord(w.FormA);
            Dispose(w, record, 1, DateTimeOffset.UtcNow.AddDays(-1));
            var (authorization, grant) = await SubmitAsync(world);
            var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
            Assert.Equal([2], manifest.Records.Single().Documents.Select(d => d.VersionNumber));
            if (listDisposed)
            {
                await RejectedAsync(w, authorization, WithVersions(manifest, record, 1, 2), RetainedVersionReasons.Disposed);
                continue;
            }

            await BindAsync(w, authorization, manifest);
            Assert.Equal((1, 0), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount));
        }
    }

    [Fact]
    public async Task ADisposalTheAuthorityCannotPlaceInTheHistoryIsInvalid()
    {
        // A disposal of a version no accepted commit carried (or of the current version) is inconsistent Authority state: fail closed.
        foreach (var version in new[] { 7, 2 })
        {
            using var world = new DataGovernanceExportTests.World();
            var w = world.W;
            var record = w.AddRecord(w.FormA);
            var (authorization, grant) = await SubmitAsync(world);
            var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
            Dispose(w, record, version, DateTimeOffset.UtcNow.AddDays(-1));

            await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Invalid);
        }
    }

    [Fact]
    public async Task ADisposalBetweenGenerationAndPublicationIsRefusedAsStale()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver); // generated with version 1
        Dispose(w, record, 1, DateTimeOffset.UtcNow.AddSeconds(1)); // a retention purge commits before publication

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Stale);
    }

    [Fact]
    public async Task AContentCommitBetweenGenerationAndPublicationIsRefused()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        // A new accepted revision 3 (attachment version 3) becomes the head after generation.
        var commit = new RecordManifestCommit
        {
            RecordManifestCommitId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = record.FormRecordId, CommittedOperationId = Guid.CreateVersion7(),
            CommittedContentRevision = 3, ManifestRootDigest = RandomNumberGenerator.GetBytes(32), ManifestLeafCount = 2,
        };
        w.Store.Commits.Add(commit);
        AddLeaf(w, commit, ManifestItemKind.RecordHeader, record.FormRecordId, null, 0);
        AddLeaf(w, commit, ManifestItemKind.Attachment, record.AttachmentId!.Value, 3, 1);
        var head = w.Store.Heads.Single(h => h.FormRecordId == record.FormRecordId);
        (head.CommittedContentRevision, head.CommittedOperationId, head.CurrentRecordManifestCommitId) = (3, commit.CommittedOperationId, commit.RecordManifestCommitId);

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.ContentChanged);
    }

    [Fact]
    public async Task AProtectedRetainedVersionWithheldAndListedIsAcceptedAndOmittingItIsRefused()
    {
        foreach (var shape in new[] { "every", "current-only", "included-and-withheld" })
        {
            using var world = new DataGovernanceExportTests.World();
            var w = world.W;
            var record = w.AddRecord(w.FormA);
            ExportWithholdingPublicationTests.Register(w, record, "Protected", 3);
            var (authorization, grant) = await SubmitAsync(world);
            var full = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
            var manifest = shape switch
            {
                "every" => DataGovernanceExportTests.WithholdingEveryVersion(full, record, 3),
                "current-only" => DataGovernanceExportTests.WithholdingEveryVersion(full, record, 3, [2]),
                _ => WithVersions(full, record, 1) with
                {
                    WithheldDocuments = DataGovernanceExportTests.WithholdingEveryVersion(full, record, 3, [1, 2]).WithheldDocuments,
                    Fidelity = ExportManifestJsonV1.PartialFidelity,
                },
            };

            if (shape == "every")
            {
                await BindAsync(w, authorization, manifest);
                Assert.Equal((0, 0, 1, 1), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount,
                    authorization.PublishedWithheldCurrentDocumentCount, authorization.PublishedWithheldRetainedDocumentCount));
                Assert.Equal(ExportDocumentInventoryV1.Digest(BothVersions.Select(v => new ExportDocumentInventoryV1.Line(record.FormRecordId, record.AttachmentId!.Value, v, ExportDocumentInventoryV1.Withheld, "Protected", 3, v == 1))),
                    authorization.PublishedDocumentInventorySha256);
                continue;
            }

            await RejectedAsync(w, authorization, manifest, shape == "current-only" ? RetainedVersionReasons.Missing : RetainedVersionReasons.IncludedAndWithheld);
        }
    }

    [Fact]
    public async Task AVersionWithheldTwiceIsADuplicate()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        ExportWithholdingPublicationTests.Register(w, record, "Protected", 3);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.WithholdingEveryVersion(DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, 3, [1, 1, 2]);

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Duplicate);
    }

    // ---- legacy leaves -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ALegacyLeafFailsAGovernanceExportClosedWithItsCode()
    {
        foreach (var legacyRevision in new[] { 1L, 2L })
        {
            using var world = new DataGovernanceExportTests.World();
            var w = world.W;
            var record = w.AddRecord(w.FormA);
            var (authorization, grant) = await SubmitAsync(world);
            var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
            SetLeafVersion(w, record, legacyRevision, null); // accepted before C10 WP8: no version number

            // Generation is told at once (the inventory route) and publication refuses the same way: nothing is inferred or repaired.
            await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct),
                ExportErrorCodes.RetainedVersionEvidenceMissing);
            await RejectedAsync(w, authorization, manifest, ExportErrorCodes.RetainedVersionEvidenceMissing);
        }
    }

    [Fact]
    public async Task AnOrdinaryExportKeepsTodaysBehaviourWithALegacyEarlierLeaf()
    {
        // C12: retained versions are optional. The current version exports; a retained version with no version evidence is unconfirmed.
        foreach (var listRetained in new[] { false, true })
        {
            using var w = new ExportWorld();
            var record = w.AddRecord(w.FormA);
            SetLeafVersion(w, record, 1, null);
            w.AllowExport(w.FormA, w.Owner);
            var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [record.FormRecordId]), Guid.CreateVersion7(), Ct);
            var authorization = w.Store.ExportAuthorizations.Single();
            var manifest = w.Manifest(resolution, w.Owner);
            if (!listRetained)
            {
                await BindAsync(w, authorization, manifest);
                Assert.Equal((1, 0), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount));
                continue;
            }

            await RejectedAsync(w, authorization, WithVersions(manifest, record, 1, 2), "DOCUMENT_VERSION_UNCONFIRMED");
        }
    }

    [Fact]
    public async Task AnOrdinaryExportValidatesEachListedRetainedVersion()
    {
        foreach (var shape in new[] { "valid", "disposed", "unknown" })
        {
            using var w = new ExportWorld();
            var record = w.AddRecord(w.FormA);
            SetLeafVersion(w, record, 2, 3);
            if (shape == "disposed")
            {
                Dispose(w, record, 1, DateTimeOffset.UtcNow.AddDays(-1));
            }

            w.AllowExport(w.FormA, w.Owner);
            var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [record.FormRecordId]), Guid.CreateVersion7(), Ct);
            var authorization = w.Store.ExportAuthorizations.Single();
            var manifest = WithVersions(w.Manifest(resolution, w.Owner), record, shape == "unknown" ? UnknownAndCurrent : RetainedAndCurrent);
            if (shape == "valid")
            {
                await BindAsync(w, authorization, manifest);
                Assert.Equal((1, 1), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount));
                continue;
            }

            await RejectedAsync(w, authorization, manifest, shape == "disposed" ? RetainedVersionReasons.Disposed : "DOCUMENT_VERSION_UNCONFIRMED");
        }
    }

    // ---- bounds, paging, organizations ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AHistoryLongerThanOnePageIsInventoriedCompletelyAndTheBoundFailsClosed()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        Lengthen(w, record, RetainedVersionInventory.PageSize + 120);
        var (authorization, grant) = await SubmitAsync(world, ExportIntents.MigrationPackage, history: true);

        var inventory = await w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct);
        var retained = Assert.Single(inventory.RetainedVersions);
        Assert.Equal((record.AttachmentId!.Value, 1, 1L), (retained.FileAttachmentId, retained.VersionNumber, retained.SourceContentRevision));
        Assert.Equal(RetainedVersionInventory.PageSize + 120, inventory.ContentRevision);
        Assert.Equal(Enumerable.Range(RetainedVersionInventory.PageSize + 120 - w.Options.MaximumHistoryRevisionsPerRecord, w.Options.MaximumHistoryRevisionsPerRecord).Select(r => (long)r),
            inventory.HistoryRevisions.Select(h => h.ContentRevision));

        await BindAsync(w, authorization, DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver));
        Assert.Equal((1, 1), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount));

        // A bound below the record's history fails closed (route and publication).
        using var bounded = new DataGovernanceExportTests.World();
        var b = bounded.W;
        var long_ = b.AddRecord(b.FormA);
        Lengthen(b, long_, 30);
        b.Options.MaximumRetainedVersionHistoryCommits = 20;
        var (boundedAuthorization, boundedGrant) = await SubmitAsync(bounded);
        await RefusedAsync(() => b.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(b.Owner), boundedAuthorization.ExportAuthorizationId, InventoryRequest(b, boundedAuthorization, long_), Guid.CreateVersion7(), Ct),
            ExportErrorCodes.RetainedVersionInventoryBoundExceeded);
        await RejectedAsync(b, boundedAuthorization, DataGovernanceExportTests.GovernanceManifest(b, boundedAuthorization, boundedGrant, bounded.Approver), ExportErrorCodes.RetainedVersionInventoryBoundExceeded);
    }

    [Fact]
    public async Task AnotherOrganizationsLeavesAreNeverCounted()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        // The record's own revision 1 carried no attachment; a foreign organization's commit (same record id, revision 1) carries version 1.
        var own = w.Store.Commits.Single(c => c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == 1);
        w.Store.ManifestLeaves.RemoveAll(l => l.RecordManifestCommitId == own.RecordManifestCommitId && l.ManifestItemId == record.AttachmentId);
        var foreign = new RecordManifestCommit
        {
            RecordManifestCommitId = Guid.CreateVersion7(), OrganizationId = w.OtherOrg, FormRecordId = record.FormRecordId, CommittedOperationId = Guid.CreateVersion7(),
            CommittedContentRevision = 1, ManifestRootDigest = RandomNumberGenerator.GetBytes(32), ManifestLeafCount = 1,
        };
        w.Store.Commits.Add(foreign);
        AddLeaf(w, foreign, ManifestItemKind.Attachment, record.AttachmentId!.Value, 1, 0);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        Assert.Equal([2], manifest.Records.Single().Documents.Select(d => d.VersionNumber));

        var inventory = await w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct);
        Assert.Empty(inventory.RetainedVersions);
        await RejectedAsync(w, authorization, WithVersions(manifest, record, 1, 2), RetainedVersionReasons.Unexpected);
    }

    [Fact]
    public async Task AGapInTheAuthoritysOwnHistoryIsInvalid()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        Lengthen(w, record, 5);
        w.Store.Commits.RemoveAll(c => c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == 3);
        var (authorization, _) = await SubmitAsync(world);

        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct),
            AuthorityErrorCodes.IntegrityVerificationFailed);
    }

    // ---- record history ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRecordHistoryMustBeExact()
    {
        foreach (var shape in new[] { "missing-record", "missing-revision", "extra-revision", "head-revision", "renumbered" })
        {
            using var world = new DataGovernanceExportTests.World();
            var w = world.W;
            var record = w.AddRecord(w.FormA);
            Lengthen(w, record, 4);
            var (authorization, grant) = await SubmitAsync(world, ExportIntents.MigrationPackage, history: true);
            var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver, record);
            var revisions = manifest.Histories!.Single().Revisions;
            Assert.Equal([1L, 2L, 3L], revisions.Select(r => r.ContentRevision));
            var head = record.Head!;
            var tampered = shape switch
            {
                "missing-record" => manifest with { Histories = [] },
                "missing-revision" => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, revisions.Skip(1).ToList())] },
                "extra-revision" => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, [.. revisions, revisions[^1] with { ContentRevision = 4, CommittedOperationId = head.CommittedOperationId }])] },
                "head-revision" => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, [.. revisions.Skip(1), revisions[^1] with { ContentRevision = 4, CommittedOperationId = head.CommittedOperationId }])] },
                _ => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, [revisions[0], revisions[2] with { ContentRevision = 2 }, revisions[1] with { ContentRevision = 3 }])] },
            };
            tampered = tampered with { Entries = [.. manifest.Entries, .. (tampered.Histories ?? []).SelectMany(h => h.Revisions).Select(r => new ExportManifestEntryV1(r.EntryName, new string('d', 64), 10)).Where(e => manifest.Entries.All(m => m.EntryName != e.EntryName)).DistinctBy(e => e.EntryName)] };

            await RejectedAsync(w, authorization, tampered, shape switch
            {
                "extra-revision" => "HISTORY_MISMATCH",
                "renumbered" => "HISTORY_REVISION_UNCONFIRMED", // the revision numbers match, the accepted operations do not
                _ => "HISTORY_INCOMPLETE",
            });
        }
    }

    // ---- the inventory route -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheInventoryRouteServesOnlyItsOwnGovernanceExportAtTheAcceptedHead()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, _) = await SubmitAsync(world, ExportIntents.MigrationPackage, history: true);
        var request = InventoryRequest(w, authorization, record);

        var inventory = await w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, request, Guid.CreateVersion7(), Ct);
        Assert.Equal((2L, 1), (inventory.ContentRevision, inventory.RetainedVersions.Single().VersionNumber));
        Assert.Equal(w.Store.Commits.Single(c => c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == 1).CommittedOperationId, inventory.HistoryRevisions.Single().CommittedOperationId);

        // Another user, another committed operation, another record: refused (the generation check's preconditions apply).
        await Assert.ThrowsAsync<AuthorityException>(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(world.Approver), authorization.ExportAuthorizationId, request with { SessionDigestBase64 = w.SessionOf(world.Approver) }, Guid.CreateVersion7(), Ct));
        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, request with { CommittedOperationId = Guid.CreateVersion7() }, Guid.CreateVersion7(), Ct), AuthorityErrorCodes.InvalidCommand);
        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, request with { FormRecordId = Guid.CreateVersion7() }, Guid.CreateVersion7(), Ct), AuthorityErrorCodes.InvalidCommand);

        // The head moved: the exported operation is no longer the accepted one.
        var head = w.Store.Heads.Single(h => h.FormRecordId == record.FormRecordId);
        var exportedOperation = head.CommittedOperationId;
        head.CommittedOperationId = Guid.CreateVersion7();
        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, request, Guid.CreateVersion7(), Ct), AuthorityErrorCodes.ContentRevisionConflict);
        head.CommittedOperationId = exportedOperation;

        head.ContentHeadQuarantined = true;
        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, request, Guid.CreateVersion7(), Ct), AuthorityErrorCodes.IntegrityQuarantine);
    }

    [Fact]
    public async Task TheInventoryRouteRefusesAnOrdinaryExport()
    {
        using var w = new ExportWorld();
        var record = w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [record.FormRecordId]), Guid.CreateVersion7(), Ct);
        var authorization = w.Store.ExportAuthorizations.Single();

        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.InvalidCommand);
    }
}
