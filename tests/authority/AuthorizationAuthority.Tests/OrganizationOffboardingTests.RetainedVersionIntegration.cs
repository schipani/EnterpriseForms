using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Exports;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a integration (C-255): the Authority's published document inventory (WP-D) is the retained-version evidence of an offboarding
/// export (WP-C). Six counts and the lower-case hex inventory digest; a null inventory (published before WP-D) is unverified; the three-term sums
/// and the withheld list's removed-from-head entries must agree with the publication.
/// </summary>
public sealed partial class OrganizationOffboardingTests
{
    private static readonly byte[] InventoryDigest = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 1)).ToArray();

    private static AuthorityOffboardingExportEvidence StoreEvidence => new(new StoreOffboardingRetainedVersionEvidence());

    private async Task<OffboardingExportEvidence> StoreEvidenceAsync()
    {
        await using var scope = await store.BeginScopeAsync(Ct);
        return await StoreEvidence.GetAsync(scope, org, exportJob, Ct);
    }

    private ExportAuthorization PublishWithInventory(Guid exported, List<ExportManifestWithheldDocumentV1> withheld, int documents, (int Cur, int Ret, int Rem) included, (int Cur, int Ret, int Rem) withheldCounts, bool inventory = true)
    {
        PublishExport(clock.GetUtcNow());
        var export = store.ExportAuthorizations.Single(e => e.ExportJobId == exportJob);
        ShapePartial(export, withheld, exported);
        export.PublishedDocumentCount = documents;
        if (inventory)
        {
            (export.PublishedIncludedCurrentDocumentCount, export.PublishedIncludedRetainedDocumentCount, export.PublishedIncludedRemovedDocumentCount) = included;
            (export.PublishedWithheldCurrentDocumentCount, export.PublishedWithheldRetainedDocumentCount, export.PublishedWithheldRemovedDocumentCount) = withheldCounts;
            export.PublishedDocumentInventorySha256 = InventoryDigest;
        }

        return export;
    }

    [Fact]
    public async Task DS2aIntegrationAVerifiedInventoryIsTheRetainedVersionEvidence()
    {
        var exported = RegisterRecordWithContent();
        PublishWithInventory(exported, [Withheld(exported, 1), Withheld(exported, 2)], 3, (1, 1, 1), (1, 1, 0));
        var evidence = await StoreEvidenceAsync();
        Assert.Equal(new OffboardingRetainedVersionEvidence(1, 1, 1, 1, Convert.ToHexStringLower(InventoryDigest), 1, 0), evidence.RetainedVersions);
        Assert.Equal(64, evidence.RetainedVersions!.PublishedDocumentInventorySha256.Length);
    }

    [Fact]
    public async Task DS2aIntegrationAnInventoryFromBeforeWpDIsUnverifiedNeverZero()
    {
        var exported = RegisterRecordWithContent();
        PublishWithInventory(exported, [Withheld(exported)], 2, default, default, inventory: false);
        Assert.Null((await StoreEvidenceAsync()).RetainedVersions);

        // The case then stops at the Export stage: nothing is bound while the evidence is unverified.
        retainedVersionsVerified = false;
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        Assert.NotNull(caseId.ToString());
        Assert.Null(Case(caseId).ExclusionInventorySha256);
    }

    [Fact]
    public async Task DS2aIntegrationRemovedFromHeadCountsAreVerifiedAgainstTheWithheldList()
    {
        var exported = RegisterRecordWithContent();
        var removed = Withheld(exported, 1) with { HeadDisposition = ExportManifestJsonV1.HeadDispositionRemovedFromHead };
        PublishWithInventory(exported, [removed, Withheld(exported, 2)], 4, (2, 1, 1), (1, 0, 1));
        var evidence = await StoreEvidenceAsync();
        Assert.Equal((1, 1), (evidence.RetainedVersions!.IncludedRemovedFromHeadVersionCount, evidence.RetainedVersions.WithheldRemovedFromHeadVersionCount));

        // A removed count the withheld list does not carry (or the reverse), and sums that disagree with the publication, fail closed.
        store.ExportAuthorizations.Single(e => e.ExportJobId == exportJob).PublishedWithheldRemovedDocumentCount = 0;
        store.ExportAuthorizations.Single(e => e.ExportJobId == exportJob).PublishedWithheldCurrentDocumentCount = 2;
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(StoreEvidenceAsync));
        store.ExportAuthorizations.Single(e => e.ExportJobId == exportJob).PublishedWithheldRemovedDocumentCount = 1;
        store.ExportAuthorizations.Single(e => e.ExportJobId == exportJob).PublishedWithheldCurrentDocumentCount = 1;
        store.ExportAuthorizations.Single(e => e.ExportJobId == exportJob).PublishedIncludedRemovedDocumentCount = 0;
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(StoreEvidenceAsync));
    }

    [Fact]
    public async Task DS2aIntegrationTheEvidenceDigestPinsTheSixCountsAndTheInventoryDigest()
    {
        var exported = RegisterRecordWithContent();
        PublishWithInventory(exported, [Withheld(exported, 1) with { HeadDisposition = ExportManifestJsonV1.HeadDispositionRemovedFromHead }], 2, (1, 0, 1), (0, 0, 1));
        var evidence = await StoreEvidenceAsync();
        Assert.Contains("\"included_removed_from_head_version_count\":1", evidence.ToCanonicalJson(), StringComparison.Ordinal);
        Assert.Contains("\"withheld_removed_from_head_version_count\":1", evidence.ToCanonicalJson(), StringComparison.Ordinal);
        var changed = evidence with { RetainedVersions = evidence.RetainedVersions! with { WithheldRemovedFromHeadVersionCount = 0 } };
        Assert.NotEqual(evidence.Sha256Hex(), changed.Sha256Hex());
    }
}
