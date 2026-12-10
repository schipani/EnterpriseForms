using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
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

    /// <summary>As <see cref="RejectedAsync"/>, through one service instance (so its test seam applies).</summary>
    private static async Task RejectedWithAsync(ExportAuthorizationService service, ExportWorld w, ExportAuthorization authorization, ExportManifestV1 manifest, string reason)
    {
        var refused = await RefusedAsync(() => service.BindPublicationAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, w.Bind(manifest, w.Owner), Guid.CreateVersion7(), Ct), ExportErrorCodes.ManifestRejected);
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
        var attachment3 = Guid.Parse("01890000-0000-7000-8000-000000000003");
        ExportDocumentInventoryV1.Line[] lines =
        [
            new(recordB, attachment2, 1, ExportDocumentInventoryV1.Withheld, "Protected", 4, ExportDocumentInventoryV1.Retained),
            new(recordA, attachment1, 10, ExportDocumentInventoryV1.Included, "Secured", 0, ExportDocumentInventoryV1.Current),
            new(recordA, attachment1, 2, ExportDocumentInventoryV1.Included, "Secured", 0, ExportDocumentInventoryV1.Retained),
            new(recordB, attachment2, 3, ExportDocumentInventoryV1.Withheld, "Protected", 4, ExportDocumentInventoryV1.Current),
            new(recordB, attachment3, 1, ExportDocumentInventoryV1.Included, "Secured", 0, ExportDocumentInventoryV1.RemovedFromHead),
        ];

        var canonical = ExportDocumentInventoryV1.Canonical(lines);

        Assert.Equal(
            "EnterpriseForms/ExportDocumentInventory/v1\n"
            + "01890000-0000-7000-8000-00000000000a:01890000-0000-7000-8000-000000000001:2:Included:Secured:0:Retained\n"
            + "01890000-0000-7000-8000-00000000000a:01890000-0000-7000-8000-000000000001:10:Included:Secured:0:Current\n"
            + "01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000002:1:Withheld:Protected:4:Retained\n"
            + "01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000002:3:Withheld:Protected:4:Current\n"
            + "01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000003:1:Included:Secured:0:RemovedFromHead", canonical);
        Assert.Equal(InventoryTestVectorSha256, Convert.ToHexStringLower(ExportDocumentInventoryV1.Digest(lines)));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("EnterpriseForms/ExportDocumentInventory/v1"u8)), Convert.ToHexStringLower(ExportDocumentInventoryV1.Digest([])));
        Assert.Throws<EnterpriseForms.Integrity.IntegrityFormatException>(() => ExportDocumentInventoryV1.Canonical([lines[0] with { VersionNumber = 0 }]));
        Assert.Throws<EnterpriseForms.Integrity.IntegrityFormatException>(() => ExportDocumentInventoryV1.Canonical([lines[0] with { DocumentSecurityLevel = "Pro:tected" }]));
        Assert.Throws<EnterpriseForms.Integrity.IntegrityFormatException>(() => ExportDocumentInventoryV1.Canonical([lines[0] with { HeadDisposition = "Removed" }]));
    }

    private static readonly int[] BothVersions = [1, 2];
    private static readonly int[] UnknownAndCurrent = [2, 3];
    private static readonly int[] RetainedAndCurrent = [1, 3];

    internal const string InventoryTestVectorSha256 = "767c02d1aaf11ec6c610db38ca4100f5dd99c99570f34e228048d724d9d6ed1d";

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
            new ExportDocumentInventoryV1.Line(r.FormRecordId, r.AttachmentId!.Value, v, ExportDocumentInventoryV1.Included, "Secured", 0, v == 1 ? ExportDocumentInventoryV1.Retained : ExportDocumentInventoryV1.Current))));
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

    [Theory]
    [InlineData("disposed-in-place-of-a-retained-version")]
    [InlineData("out-of-range-in-place-of-a-removed-version")]
    public async Task DisposalAndRangeAreClassifiedBeforeTheCountBasedRenumbering(string shape)
    {
        // Review minor 3: a listed version that replaces an expected one keeps the count equal, yet a disposed version is
        // RETAINED_VERSION_DISPOSED and a version beyond every known version is RETAINED_VERSION_UNEXPECTED, never RENUMBERED.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        Guid? removed = null;
        if (shape == "disposed-in-place-of-a-retained-version")
        {
            Lengthen(w, record, 3);
            SetLeafVersion(w, record, 3, 3); // versions 1, 2 retained, 3 current
            Dispose(w, record, 2, DateTimeOffset.UtcNow.AddDays(-1));
        }
        else
        {
            removed = RemoveAttachmentFromHead(w, record); // versions 1 and 2 of an attachment no longer on the head
        }

        var (authorization, grant) = await SubmitAsync(world);
        var baseline = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        if (removed is null)
        {
            Assert.Equal([1, 3], baseline.Records.Single().Documents.Select(d => d.VersionNumber));
            await RejectedAsync(w, authorization, WithVersions(baseline, record, 2, 3), RetainedVersionReasons.Disposed);
            return;
        }

        await RejectedAsync(w, authorization, WithRemoved(w, baseline, record, removed.Value, [1, 5]), RetainedVersionReasons.Unexpected);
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
    public async Task AContentCommitDuringValidationIsCaughtByTheHeadRecheckBeforeSigning()
    {
        // Round-2 N7: the head moves after publication validated it (content commits do not take the organization lock). The inventory at
        // or below the exported revision is unchanged, so only the re-check immediately before signing can refuse it.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        var moved = false;
        // Fires under the organization lock (the locked re-count of the dispositions), after the head was validated and before signing.
        w.Store.DispositionCountsHook = () =>
        {
            if (!moved)
            {
                moved = true;
                AcceptCommit3(w, record);
            }
        };

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.ContentChanged);
        Assert.True(moved);
        Assert.Null(authorization.PublishedStatementSignature);
    }

    /// <summary>A new accepted revision 3 (attachment version 3) becomes the head.</summary>
    private static void AcceptCommit3(ExportWorld w, ExportWorld.RecordFacts record)
    {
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
    }

    // ---- owner decision C-255 item 3: the inventory is computed outside the organization lock and re-validated under it -------------

    [Fact]
    public async Task TheInventoryIsComputedBeforeTheOrganizationLockAndUsedOnceUnderIt()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        w.AddRecord(w.FormA);
        w.AddRecord(w.FormB);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        var reads = new List<int>();
        w.Store.AttachmentLeafRowsHook = rows =>
        {
            reads.Add(w.Store.OrganizationLocksHeld);
            return rows;
        };

        await BindAsync(w, authorization, manifest);

        // One read per record (two records), every one without the lock held, and none repeated under the lock.
        Assert.Equal([0, 0], reads);
        Assert.NotNull(authorization.PublishedStatementSignature);
        Assert.Equal(4, authorization.PublishedIncludedCurrentDocumentCount + authorization.PublishedIncludedRetainedDocumentCount);
    }

    [Fact]
    public async Task AContentCommitBetweenTheInventoryAndTheLockedRecheckIsRefusedAndNothingIsSigned()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        var service = w.Service;
        service.AfterInventoryPrecomputeForTests = _ =>
        {
            AcceptCommit3(w, record);
            return Task.CompletedTask;
        };

        await RejectedWithAsync(service, w, authorization, manifest, RetainedVersionReasons.ContentChanged);
        Assert.Null(authorization.PublishedStatementSignature);
    }

    [Fact]
    public async Task ADisposalBetweenTheInventoryAndTheLockedRecheckIsRefusedAsStaleAndNothingIsSigned()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        // Version 1 is in the manifest (retained) and the precomputed inventory; it is disposed after the inventory was computed.
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        var service = w.Service;
        service.AfterInventoryPrecomputeForTests = _ =>
        {
            Dispose(w, record, 1, DateTimeOffset.UtcNow);
            return Task.CompletedTask;
        };

        await RejectedWithAsync(service, w, authorization, manifest, RetainedVersionReasons.Stale);
        Assert.Null(authorization.PublishedStatementSignature);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("middle")]
    public async Task AGapInTheAcceptedHistoryFailsTheInventoryClosed(string missing)
    {
        // Round-2 minor 1: one aggregate (count R, lowest 1, highest R) proves the accepted commits 1 … R contiguous; a missing commit (and with
        // it its attachment leaves) is RETAINED_VERSION_INVENTORY_INVALID, never a smaller inventory.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        Lengthen(w, record, 12);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        var inventory = await w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct);
        Assert.Single(inventory.RetainedVersions);
        Assert.Equal(1, w.Store.RevisionSummaryQueryCount);

        var gap = w.Store.Commits.Single(c => c.OrganizationId == w.Org && c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == (missing == "first" ? 1 : 5));
        w.Store.Commits.Remove(gap);
        w.Store.ManifestLeaves.RemoveAll(l => l.RecordManifestCommitId == gap.RecordManifestCommitId);

        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct),
            AuthorityErrorCodes.IntegrityVerificationFailed);
        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Invalid);
    }

    [Fact]
    public async Task AnotherOrganizationsCommitDoesNotFillAGap()
    {
        // Round-2 minor 1: the aggregate counts only the organization's own commits of the record.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        var own = w.Store.Commits.Single(c => c.OrganizationId == w.Org && c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == 1);
        w.Store.Commits.Remove(own);
        w.Store.Commits.Add(new RecordManifestCommit
        {
            RecordManifestCommitId = Guid.CreateVersion7(), OrganizationId = w.OtherOrg, FormRecordId = record.FormRecordId, CommittedOperationId = Guid.CreateVersion7(),
            CommittedContentRevision = 1, ManifestRootDigest = RandomNumberGenerator.GetBytes(32), ManifestLeafCount = 1,
        });

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.Invalid);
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
                Assert.Equal(ExportDocumentInventoryV1.Digest(BothVersions.Select(v => new ExportDocumentInventoryV1.Line(record.FormRecordId, record.AttachmentId!.Value, v, ExportDocumentInventoryV1.Withheld, "Protected", 3, v == 1 ? ExportDocumentInventoryV1.Retained : ExportDocumentInventoryV1.Current))),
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

    // ---- attachments removed from the head (review M1) -----------------------------------------------------------------------------

    /// <summary>
    /// Review M1: a new accepted revision 3 carries every head leaf except the record's attachment (soft-deleted or unlinked); the head
    /// moves to it. The attachment's versions 1 (revision 1) and 2 (revision 2) are then removed from the head.
    /// </summary>
    private static Guid RemoveAttachmentFromHead(ExportWorld w, ExportWorld.RecordFacts record, int? legacyVersionAtRevision = null)
    {
        var attachment = record.AttachmentId!.Value;
        var previous = record.Head!;
        var commit = new RecordManifestCommit
        {
            RecordManifestCommitId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = record.FormRecordId, CommittedOperationId = Guid.CreateVersion7(),
            CommittedContentRevision = previous.CommittedContentRevision + 1, ManifestRootDigest = RandomNumberGenerator.GetBytes(32),
        };
        w.Store.Commits.Add(commit);
        var position = 0;
        foreach (var leaf in w.Store.ManifestLeaves.Where(l => l.RecordManifestCommitId == previous.RecordManifestCommitId && l.ManifestItemId != attachment).ToList())
        {
            AddLeaf(w, commit, (ManifestItemKind)leaf.ManifestItemKindCode, leaf.ManifestItemId, null, position++);
        }

        commit.ManifestLeafCount = position;
        var head = w.Store.Heads.Single(h => h.FormRecordId == record.FormRecordId);
        (head.CommittedContentRevision, head.CommittedOperationId, head.CurrentRecordManifestCommitId, head.CommittedManifestRoot) =
            (commit.CommittedContentRevision, commit.CommittedOperationId, commit.RecordManifestCommitId, commit.ManifestRootDigest);
        record.Head = commit;
        record.AttachmentId = null; // the manifest helpers list no current document for the record
        if (legacyVersionAtRevision is { } legacy)
        {
            var legacyCommit = w.Store.Commits.Single(c => c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == legacy);
            w.Store.ManifestLeaves.Single(l => l.RecordManifestCommitId == legacyCommit.RecordManifestCommitId && l.ManifestItemId == attachment).AttachmentVersionNumber = null;
        }

        return attachment;
    }

    /// <summary>Lists the removed attachment's versions: included (with a head disposition) and/or withheld, with its file field.</summary>
    private static ExportManifestV1 WithRemoved(ExportWorld w, ExportManifestV1 manifest, ExportWorld.RecordFacts record, Guid attachment, int[] included, int[]? withheld = null,
        string? headDisposition = ExportManifestJsonV1.HeadDispositionRemovedFromHead, long registrationRevision = 3)
    {
        var fileField = record.FormDefinitionId == w.FormA ? w.FileA : w.FileB;
        var fields = manifest.Fields.ToList();
        if (fields.All(f => f.FieldDefinitionId != fileField))
        {
            var entry = w.Store.PublishedVersions.Where(v => v.FormDefinitionId == record.FormDefinitionId).SelectMany(v => FieldSearchRules.ReadManifest(v)).First(f => f.FieldDefinitionId == fileField);
            fields.Add(new ExportManifestFieldV1(fileField, record.FormDefinitionId, entry.FieldLabel, entry.FieldDataType, entry.FieldClassification) { LabelLanguage = manifest.SchemaVersion >= ExportManifestJsonV1.SchemaVersion2 ? "en" : null });
        }

        var withheldEntries = (withheld ?? []).Select(v => new ExportManifestWithheldDocumentV1(record.FormRecordId, attachment, v, "Protected", registrationRevision, ExportManifestJsonV1.WithheldReasonPinRequired, headDisposition)).ToList();
        return manifest with
        {
            Fields = fields,
            Records = manifest.Records.Select(r => r.FormRecordId == record.FormRecordId
                ? r with { Documents = [.. r.Documents, .. included.Select(v => new ExportManifestDocumentReferenceV1(attachment, v))] } : r).ToList(),
            Documents = [.. manifest.Documents, .. included.Select(v => new ExportManifestDocumentV1(attachment, v, record.FormRecordId, "application/pdf", 10, new string('a', 64), null, null, headDisposition))],
            WithheldDocuments = withheldEntries.Count > 0 ? [.. manifest.WithheldDocuments ?? [], .. withheldEntries] : manifest.WithheldDocuments,
            Fidelity = withheldEntries.Count > 0 ? ExportManifestJsonV1.PartialFidelity : manifest.Fidelity,
        };
    }

    [Fact]
    public async Task VersionsOfAnAttachmentRemovedFromTheHeadAreRequiredAndClassified()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var attachment = RemoveAttachmentFromHead(w, record);
        var (authorization, grant) = await SubmitAsync(world);

        var inventory = await w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct);
        Assert.Equal([(attachment, 1, true), (attachment, 2, true)], inventory.RetainedVersions.Select(v => (v.FileAttachmentId, v.VersionNumber, v.RemovedFromHead)));
        Assert.Equal([1L, 2L], inventory.RetainedVersions.Select(v => v.SourceContentRevision));

        var baseline = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        Assert.Empty(baseline.Documents);
        await BindAsync(w, authorization, WithRemoved(w, baseline, record, attachment, [1, 2]));

        Assert.Equal((0, 0, 2, 0, 0, 0), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount, authorization.PublishedIncludedRemovedDocumentCount,
            authorization.PublishedWithheldCurrentDocumentCount, authorization.PublishedWithheldRetainedDocumentCount, authorization.PublishedWithheldRemovedDocumentCount));
        Assert.Equal(ExportDocumentInventoryV1.Digest(BothVersions.Select(v => new ExportDocumentInventoryV1.Line(record.FormRecordId, attachment, v, ExportDocumentInventoryV1.Included, "Secured", 0, ExportDocumentInventoryV1.RemovedFromHead))),
            authorization.PublishedDocumentInventorySha256);
        var published = await w.Store.ExportStore.GetPublishedExportDocumentInventoryAsync(w.Org, authorization.ExportAuthorizationId, Ct);
        Assert.Equal((2, 0), (published!.IncludedRemovedDocumentCount, published.WithheldRemovedDocumentCount));
    }

    [Theory]
    [InlineData("omitted")]
    [InlineData("one-omitted")]
    [InlineData("unclassified")]
    [InlineData("disposed-listed")]
    public async Task AnAttachmentRemovedFromTheHeadCannotBeOmittedOrMisclassified(string shape)
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var attachment = RemoveAttachmentFromHead(w, record);
        if (shape == "disposed-listed")
        {
            w.Store.RecordContentDispositions.Add(new RecordContentDisposition
            {
                RecordContentDispositionId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = record.FormRecordId, DispositionKindName = RecordContentDispositionKinds.AttachmentVersionDisposed,
                DisposedFileAttachmentId = attachment, DisposedAttachmentVersionNumber = 1, DisposedBeforeContentRevision = 2, RetentionPurgeAuthorizationId = Guid.CreateVersion7(), ContentDisposedOn = DateTimeOffset.UtcNow.AddDays(-1),
            });
        }

        var (authorization, grant) = await SubmitAsync(world);
        var baseline = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        var (manifest, reason) = shape switch
        {
            "omitted" => (baseline, RetainedVersionReasons.Missing),
            "one-omitted" => (WithRemoved(w, baseline, record, attachment, [2]), RetainedVersionReasons.Missing),
            "unclassified" => (WithRemoved(w, baseline, record, attachment, [1, 2], headDisposition: null), RetainedVersionReasons.HeadDispositionMismatch),
            _ => (WithRemoved(w, baseline, record, attachment, [1, 2]), RetainedVersionReasons.Disposed),
        };

        await RejectedAsync(w, authorization, manifest, reason);
    }

    [Fact]
    public async Task ADisposedVersionOfARemovedAttachmentIsCorrectlyExcluded()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var attachment = RemoveAttachmentFromHead(w, record);
        w.Store.RecordContentDispositions.Add(new RecordContentDisposition
        {
            RecordContentDispositionId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = record.FormRecordId, DispositionKindName = RecordContentDispositionKinds.AttachmentVersionDisposed,
            DisposedFileAttachmentId = attachment, DisposedAttachmentVersionNumber = 1, DisposedBeforeContentRevision = 2, RetentionPurgeAuthorizationId = Guid.CreateVersion7(), ContentDisposedOn = DateTimeOffset.UtcNow.AddDays(-1),
        });
        var (authorization, grant) = await SubmitAsync(world);

        await BindAsync(w, authorization, WithRemoved(w, DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, attachment, [2]));
        Assert.Equal(1, authorization.PublishedIncludedRemovedDocumentCount);
    }

    [Fact]
    public async Task AProtectedAttachmentRemovedFromTheHeadIsWithheldAndCounted()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        ExportWithholdingPublicationTests.Register(w, record, "Protected", 3);
        var attachment = RemoveAttachmentFromHead(w, record);
        var (authorization, grant) = await SubmitAsync(world);

        await BindAsync(w, authorization, WithRemoved(w, DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), record, attachment, [], [1, 2]));
        Assert.Equal((0, 2), (authorization.PublishedIncludedRemovedDocumentCount, authorization.PublishedWithheldRemovedDocumentCount));
        Assert.Equal(ExportDocumentInventoryV1.Digest(BothVersions.Select(v => new ExportDocumentInventoryV1.Line(record.FormRecordId, attachment, v, ExportDocumentInventoryV1.Withheld, "Protected", 3, ExportDocumentInventoryV1.RemovedFromHead))),
            authorization.PublishedDocumentInventorySha256);
    }

    [Fact]
    public async Task AHeadAttachmentClassifiedAsRemovedIsRefused()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        manifest = manifest with { Documents = manifest.Documents.Select(d => d with { HeadDisposition = ExportManifestJsonV1.HeadDispositionRemovedFromHead }).ToList() };

        await RejectedAsync(w, authorization, manifest, RetainedVersionReasons.HeadDispositionMismatch);
    }

    [Fact]
    public async Task ALegacyLeafOfARemovedAttachmentFailsClosed()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        RemoveAttachmentFromHead(w, record, legacyVersionAtRevision: 1);
        var (authorization, grant) = await SubmitAsync(world);

        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct),
            ExportErrorCodes.RetainedVersionEvidenceMissing);
        await RejectedAsync(w, authorization, DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver), ExportErrorCodes.RetainedVersionEvidenceMissing);
    }

    [Fact]
    public async Task AnOrdinaryExportCannotListAnAttachmentRemovedFromTheHead()
    {
        using var w = new ExportWorld();
        var record = w.AddRecord(w.FormA);
        var attachment = RemoveAttachmentFromHead(w, record);
        w.AllowExport(w.FormA, w.Owner);
        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [record.FormRecordId]), Guid.CreateVersion7(), Ct);
        var authorization = w.Store.ExportAuthorizations.Single();
        var manifest = w.Manifest(resolution, w.Owner);

        // A head disposition belongs to schema 3 (the strict parser refuses it in an ordinary manifest); without one the version is not authorized.
        await RejectedAsync(w, authorization, WithRemoved(w, manifest, record, attachment, [1]), "MANIFEST_UNREADABLE");
        using var again = new ExportWorld();
        var second = again.AddRecord(again.FormA);
        var secondAttachment = RemoveAttachmentFromHead(again, second);
        again.AllowExport(again.FormA, again.Owner);
        var secondResolution = await again.Service.ResolveAsync(ExportWorld.Actor(again.Owner), again.ListScope(ExportResolveModes.Submit, [second.FormRecordId]), Guid.CreateVersion7(), Ct);
        await RejectedAsync(again, again.Store.ExportAuthorizations.Single(), WithRemoved(again, again.Manifest(secondResolution, again.Owner), second, secondAttachment, [1], headDisposition: null), "DOCUMENT_NOT_AUTHORIZED");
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

    // ---- bounds, budget, organizations ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ALongHistoryIsInventoriedWithOneQueryPerRecordAndTheBoundFailsClosed()
    {
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var other = w.AddRecord(w.FormB);
        Lengthen(w, record, 620);
        var (authorization, grant) = await SubmitAsync(world, ExportIntents.MigrationPackage, history: true);

        var inventory = await w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct);
        var retained = Assert.Single(inventory.RetainedVersions);
        Assert.Equal((record.AttachmentId!.Value, 1, 1L, false), (retained.FileAttachmentId, retained.VersionNumber, retained.SourceContentRevision, retained.RemovedFromHead));
        Assert.Equal(620, inventory.ContentRevision);
        Assert.Equal(Enumerable.Range(620 - w.Options.MaximumHistoryRevisionsPerRecord, w.Options.MaximumHistoryRevisionsPerRecord).Select(r => (long)r),
            inventory.HistoryRevisions.Select(h => h.ContentRevision));
        Assert.Equal(1, w.Store.AttachmentLeafQueryCount); // review M3: one attachment-leaf query for the record, whatever its history length

        w.Store.AttachmentLeafQueryCount = 0;
        await BindAsync(w, authorization, DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver));
        Assert.Equal((2, 2), (authorization.PublishedIncludedCurrentDocumentCount, authorization.PublishedIncludedRetainedDocumentCount));
        Assert.Equal(2, w.Store.AttachmentLeafQueryCount); // one per record of the manifest
        _ = other;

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

    [Theory]
    [InlineData("commits")]
    [InlineData("leaves")]
    public async Task ThePublicationBudgetFailsClosedWithItsActionableCode(string budget)
    {
        // Review M3: two records, each within the per-record bound; together beyond the publication's aggregate budget.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var first = w.AddRecord(w.FormA);
        var second = w.AddRecord(w.FormB);
        Lengthen(w, first, 12);
        Lengthen(w, second, 12);
        if (budget == "commits")
        {
            w.Options.MaximumRetainedVersionCommitsPerPublication = 20; // 12 + 12 accepted commits
        }
        else
        {
            w.Options.MaximumRetainedVersionLeavesPerPublication = 15; // 12 + 12 attachment leaves
        }

        var (authorization, grant) = await SubmitAsync(world);

        // One record alone fits (the inventory route covers one record per call).
        var inventory = await w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, first), Guid.CreateVersion7(), Ct);
        Assert.Single(inventory.RetainedVersions);

        var refused = await RefusedAsync(() => BindAsync(w, authorization, DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver)), ExportErrorCodes.RetainedVersionInventoryBudgetExceeded);
        Assert.Equal(422, refused.HttpStatusCode);
        Assert.NotNull(authorization.AuthorizationRevokedOn);
        Assert.Null(authorization.PublishedOn);

        // The route refuses a single record beyond the budget with the same code.
        using var small = new DataGovernanceExportTests.World();
        var s = small.W;
        var only = s.AddRecord(s.FormA);
        Lengthen(s, only, 12);
        s.Options.MaximumRetainedVersionLeavesPerPublication = 5;
        var (smallAuthorization, _) = await SubmitAsync(small);
        await RefusedAsync(() => s.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(s.Owner), smallAuthorization.ExportAuthorizationId, InventoryRequest(s, smallAuthorization, only), Guid.CreateVersion7(), Ct),
            ExportErrorCodes.RetainedVersionInventoryBudgetExceeded);
    }

    [Fact]
    public void TheBudgetOptionsAreValidated()
    {
        ExportAuthorizationOptions.Validate(new ExportAuthorizationOptions());
        Assert.Equal((1_000_000, 250_000), (new ExportAuthorizationOptions().MaximumRetainedVersionCommitsPerPublication, new ExportAuthorizationOptions().MaximumRetainedVersionLeavesPerPublication));
        Assert.Throws<InvalidOperationException>(() => ExportAuthorizationOptions.Validate(new ExportAuthorizationOptions { MaximumRetainedVersionCommitsPerPublication = 0 }));
        Assert.Throws<InvalidOperationException>(() => ExportAuthorizationOptions.Validate(new ExportAuthorizationOptions { MaximumRetainedVersionCommitsPerPublication = 10_000_001 }));
        Assert.Throws<InvalidOperationException>(() => ExportAuthorizationOptions.Validate(new ExportAuthorizationOptions { MaximumRetainedVersionLeavesPerPublication = 0 }));
        Assert.Throws<InvalidOperationException>(() => ExportAuthorizationOptions.Validate(new ExportAuthorizationOptions { MaximumRetainedVersionLeavesPerPublication = 2_000_001 }));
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

    [Theory]
    [InlineData("foreign-organization")]
    [InlineData("foreign-record")]
    [InlineData("beyond-the-exported-revision")]
    [InlineData("other-operation-at-the-head")]
    public async Task ARowTheAuthorityQueryShouldNeverReturnFailsClosed(string shape)
    {
        // Review minor 4: the inventory re-checks every row of its one query (organization, record, revision range, head operation).
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var (authorization, grant) = await SubmitAsync(world);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver);
        w.Store.AttachmentLeafRowsHook = rows => rows.Select((row, i) => i != 0 ? row : shape switch
        {
            "foreign-organization" => row with { OrganizationId = w.OtherOrg },
            "foreign-record" => row with { FormRecordId = Guid.CreateVersion7() },
            "beyond-the-exported-revision" => row with { CommittedContentRevision = 3 },
            _ => row with { CommittedContentRevision = 2, CommittedOperationId = Guid.CreateVersion7() },
        }).ToList();

        var expected = shape == "other-operation-at-the-head" ? RetainedVersionReasons.ContentChanged : RetainedVersionReasons.Invalid;
        await RefusedAsync(() => w.Service.GetRetainedVersionInventoryAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, InventoryRequest(w, authorization, record), Guid.CreateVersion7(), Ct),
            shape == "other-operation-at-the-head" ? AuthorityErrorCodes.ContentRevisionConflict : AuthorityErrorCodes.IntegrityVerificationFailed);
        await RejectedAsync(w, authorization, manifest, expected);
    }

    // ---- record history ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRecordHistoryMustBeExact()
    {
        foreach (var shape in new[] { "missing-record", "missing-revision", "extra-revision", "head-revision", "head-only", "duplicated", "reordered", "renumbered" })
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
                "head-only" => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, [revisions[^1] with { ContentRevision = 4, CommittedOperationId = head.CommittedOperationId }])] },
                "duplicated" => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, [revisions[0], revisions[1], revisions[1]])] },
                "reordered" => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, [revisions[0], revisions[2], revisions[1]])] },
                _ => manifest with { Histories = [new ExportManifestHistoryV3(record.FormRecordId, [revisions[0], revisions[2] with { ContentRevision = 2 }, revisions[1] with { ContentRevision = 3 }])] },
            };
            tampered = tampered with { Entries = [.. manifest.Entries, .. (tampered.Histories ?? []).SelectMany(h => h.Revisions).Select(r => new ExportManifestEntryV1(r.EntryName, new string('d', 64), 10)).Where(e => manifest.Entries.All(m => m.EntryName != e.EntryName)).DistinctBy(e => e.EntryName)] };

            await RejectedAsync(w, authorization, tampered, shape switch
            {
                // Review minor 3: the exported head (or any revision outside the newest N below it), a duplicate or a wrong order is an extra
                // or mismatched revision, classified before the count-based classification (head-only carries fewer than N, still a mismatch).
                "extra-revision" or "head-revision" or "head-only" or "duplicated" or "reordered" => "HISTORY_MISMATCH",
                "renumbered" => "HISTORY_REVISION_UNCONFIRMED", // the revision numbers match, the accepted operations do not
                _ => "HISTORY_INCOMPLETE",
            });
        }
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("head")]
    public async Task AHistoryEntryForARecordWithNoEarlierRevisionIsAMismatch(string shape)
    {
        // Review minor 2: a record exported at revision 1 has no earlier revision (expected count 0); any history entry for it, even an
        // empty one, is an extra entry.
        using var world = new DataGovernanceExportTests.World();
        var w = world.W;
        var record = w.AddRecord(w.FormA, withAttachment: false);
        var earlier = w.Store.Commits.Single(c => c.FormRecordId == record.FormRecordId && c.CommittedContentRevision == 1);
        w.Store.Commits.Remove(earlier);
        w.Store.ManifestLeaves.RemoveAll(l => l.RecordManifestCommitId == earlier.RecordManifestCommitId);
        record.Head!.CommittedContentRevision = 1;
        w.Store.Heads.Single(h => h.FormRecordId == record.FormRecordId).CommittedContentRevision = 1;
        var (authorization, grant) = await SubmitAsync(world, ExportIntents.MigrationPackage, history: true);
        var manifest = DataGovernanceExportTests.GovernanceManifest(w, authorization, grant, world.Approver, record);
        Assert.Empty(manifest.Histories!);
        var head = record.Head;
        IReadOnlyList<ExportManifestHistoryRevisionV3> revisions = shape == "empty" ? [] : [new ExportManifestHistoryRevisionV3(1, head.CommittedOperationId, $"history/{record.FormRecordId:D}/1.json", head.ManifestLeafCount, [])];
        var tampered = manifest with
        {
            Histories = [new ExportManifestHistoryV3(record.FormRecordId, revisions)],
            Entries = [.. manifest.Entries, .. revisions.Select(r => new ExportManifestEntryV1(r.EntryName, new string('d', 64), 10))],
        };

        await RejectedAsync(w, authorization, tampered, "HISTORY_MISMATCH");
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
