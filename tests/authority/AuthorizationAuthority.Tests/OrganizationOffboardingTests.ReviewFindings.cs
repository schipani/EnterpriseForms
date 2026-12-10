using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-C AI review findings (C-255): B1 retained-version evidence (never Full while unverified; nothing is bound or destroyed
/// until it is verified) and B2 (the approvers of Verify, Freeze and Export see the inventory they approve, and Verify/Freeze statements bind
/// the preview).
/// </summary>
public sealed partial class OrganizationOffboardingTests
{
    private static string Hex(byte[]? digest) => Convert.ToHexStringLower(digest!);

    [Fact]
    public async Task DS2aUnverifiedRetainedVersionEvidenceIsNeverFullAndIsNeverBound()
    {
        // B1: the retained-version hook has no evidence (the unwired default; a publication from before WP-D).
        retainedVersionsVerified = false;
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        clock.Advance(TimeSpan.FromMinutes(1));
        PublishExport(clock.GetUtcNow());

        // The Export approver still sees the inventory it would bind: Unverified, not Full; the approval is refused with the named code.
        var review = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Export, dryRun: true), Guid.CreateVersion7(), Ct);
        Assert.Equal((false, AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified), (review.Eligible, review.RefusalCode));
        Assert.Equal((OffboardingExclusionInventory.BindingKind, OffboardingExclusionInventory.UnverifiedFidelity, OffboardingExclusionInventory.RetainedVersionsNotVerified, (int?)null),
            (review.StageInventory!.InventoryKind, review.StageInventory.ExportFidelity, review.StageInventory.RetainedVersionEvidence, review.StageInventory.IncludedRetainedVersionCount));
        var open = (await Service.GetDetailAsync(casey.Actor, caseId, Guid.CreateVersion7(), Ct, exportJob)).OpenStageInventory!;
        Assert.Equal((OffboardingExclusionInventory.UnverifiedFidelity, review.StageInventory.InventorySha256), (open.ExportFidelity, open.InventorySha256));
        Assert.Equal(AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Export)));
        Assert.Equal((OffboardingStates.Frozen, null), (Case(caseId).OffboardingStateName, Case(caseId).ExclusionInventoryJson));

        // Once the Authority verifies the evidence, the same export binds a Full inventory.
        retainedVersionsVerified = true;
        await StageAsync(caseId, OffboardingStages.Export);
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal((true, OffboardingExclusionInventory.FullFidelity, OffboardingExclusionInventory.RetainedVersionsAuthorityVerified),
            (inventory.Stored, inventory.ExportFidelity, inventory.RetainedVersionEvidence));
    }

    [Fact]
    public async Task DS2aUnverifiedRetainedVersionEvidenceRefusesTheDispositionAndItsExecution()
    {
        // A case exported before C-255 (no stored inventory): AuthorizeDisposition computes and binds the inventory, and is refused while the
        // retained-version evidence is not verified (the review still shows the inventory, Unverified).
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        var c = Case(caseId);
        (c.ExclusionInventoryJson, c.ExclusionInventorySha256, c.DestructionAcknowledgementRequired, c.ExclusionInventoryBoundOn) = (null, null, null, null);
        retainedVersionsVerified = false;
        var review = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, dryRun: true), Guid.CreateVersion7(), Ct);
        Assert.Equal((false, AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified, OffboardingExclusionInventory.UnverifiedFidelity),
            (review.Eligible, review.RefusalCode, review.StageInventory!.ExportFidelity));
        Assert.Equal(AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition)));
        Assert.Empty(Approvals(caseId, OffboardingStages.AuthorizeDisposition));

        retainedVersionsVerified = true;
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        Assert.True(OffboardingStages.DispositionAuthorized(Case(caseId)));

        // Execution-time revalidation: the evidence is no longer verified; every case-backed disposition is refused and the poll fails the case.
        retainedVersionsVerified = false;
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, Ct, ExportEvidence)));
        }

        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
        Assert.Equal((OffboardingStates.Failed, OffboardingEvidenceInvalidationCodes.EvidenceMismatch), (Case(caseId).OffboardingStateName, Case(caseId).LastFailureCode));
    }

    [Fact]
    public async Task DS2aRetainedVersionCountsEnterTheInventoryAndItsDigest()
    {
        // The publication included three versions (one retained) and withheld two Protected versions (one retained).
        var exported = RegisterRecordWithContent();
        retainedVersions = (1, 1);
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e =>
        {
            ShapePartial(e, [Withheld(exported, 1), Withheld(exported, 2)], exported);
            e.PublishedDocumentCount = 3;
        });
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal((OffboardingExclusionInventory.RetainedVersionsAuthorityVerified, (int?)1, (int?)1, 2, 2),
            (inventory.RetainedVersionEvidence, inventory.IncludedRetainedVersionCount, inventory.WithheldRetainedVersionCount, inventory.WithheldProtectedDocumentVersionCount, inventory.DestroyedWithoutTransferCount));
        using (var json = JsonDocument.Parse(inventory.InventoryJson))
        {
            var retained = json.RootElement.GetProperty("retained_versions");
            Assert.Equal((1, 1, 1, new string('e', 64)), (retained.GetProperty("included_retained_version_count").GetInt32(), retained.GetProperty("withheld_retained_version_count").GetInt32(),
                retained.GetProperty("destroyed_without_transfer_retained_version_count").GetInt32(), retained.GetProperty("published_document_inventory_sha256").GetString()));
        }

        // The counts are covered by the digest both operators acknowledge: different counts are a different inventory (and a changed export).
        var acknowledged = inventory.InventorySha256;
        retainedVersions = (0, 1);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionInventoryChanged, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: new Ack(true, acknowledged))));

        // Counts that disagree with the publication are never accepted (fail closed, never zero).
        retainedVersions = (4, 0);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: new Ack(true, acknowledged))));
        retainedVersions = (1, 1);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: new Ack(true, acknowledged));
        Assert.True(OffboardingStages.DispositionAuthorized(Case(caseId)));
    }

    [Fact]
    public async Task DS2aVerifyAndFreezeApproversReviewAndBindThePreview()
    {
        RegisterRecordWithContent();
        var caseId = (await RequestAsync(owner)).Case!.CaseId;

        // B2: while Verify is open the case detail carries the Authority's current preview; the review returns the same and the statement binds it.
        var open = (await DetailAsync(caseId)).OpenStageInventory!;
        Assert.Equal((OffboardingExclusionInventory.PreviewKind, false, OffboardingExclusionInventory.RetainedVersionsNotEvaluatedInPreview, 1),
            (open.InventoryKind, open.Stored, open.RetainedVersionEvidence, open.IncludedRecordCount));
        var review = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Verify, dryRun: true), Guid.CreateVersion7(), Ct);
        Assert.Equal(open.InventorySha256, review.StageInventory!.InventorySha256);
        Assert.Contains("\"verification_preview\":{\"inventory_kind\":\"VerificationPreview\",\"verification_inventory_sha256\":\"" + open.InventorySha256 + "\"", review.StatementJson, StringComparison.Ordinal);
        await StageAsync(caseId, OffboardingStages.Verify);
        Assert.Equal(open.InventorySha256, Hex(Case(caseId).VerificationInventorySha256));

        // Approve reviews no inventory; Freeze reviews the current preview again.
        Assert.Null((await DetailAsync(caseId)).OpenStageInventory);
        await StageAsync(caseId, OffboardingStages.Approve);
        Assert.Equal(OffboardingExclusionInventory.PreviewKind, (await DetailAsync(caseId)).OpenStageInventory!.InventoryKind);

        // A statement signed against one preview is refused once the preview changes (a record is registered before the freeze).
        var freezeReview = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Freeze, dryRun: true), Guid.CreateVersion7(), Ct);
        RegisterRecordWithContent();
        Assert.Equal(AuthorityErrorCodes.ApprovalStatementChanged, await RefusedAsync(() => Service.DecideAsync(alice.Actor, caseId,
            Input(OffboardingDecisions.Approve, OffboardingStages.Freeze, freezeReview.StatementSha256, Evidence(alice, OffboardingDecisions.Approve, caseId, org, freezeReview.StatementSha256)), Guid.CreateVersion7(), Ct)));
        Assert.Equal(2, (await DetailAsync(caseId)).OpenStageInventory!.IncludedRecordCount);
        await StageAsync(caseId, OffboardingStages.Freeze);
        Assert.Contains("\"inventory_kind\":\"VerificationPreview\"", Case(caseId).VerificationInventoryJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DS2aExportApproversSeeTheBindingInventoryBeforeApproving()
    {
        var exported = RegisterRecordWithContent();
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        Assert.Null((await DetailAsync(caseId)).OpenStageInventory); // no export named yet
        clock.Advance(TimeSpan.FromMinutes(1));
        PublishExport(clock.GetUtcNow());
        ShapePartial(store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob), [Withheld(exported)], exported);

        // The detail for the named export, and the review, carry the binding inventory the Export stage stores.
        var open = (await Service.GetDetailAsync(casey.Actor, caseId, Guid.CreateVersion7(), Ct, exportJob)).OpenStageInventory!;
        Assert.Equal((OffboardingExclusionInventory.BindingKind, false, OffboardingExclusionInventory.PartialFidelity, 1, true),
            (open.InventoryKind, open.Stored, open.ExportFidelity, open.WithheldProtectedDocumentVersionCount, open.DestructionAcknowledgementRequired));
        var review = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Export, dryRun: true), Guid.CreateVersion7(), Ct);
        Assert.Equal(open.InventorySha256, review.StageInventory!.InventorySha256);
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, (await Service.GetDetailAsync(casey.Actor, caseId, Guid.CreateVersion7(), Ct, Guid.CreateVersion7())).OpenStageInventoryUnavailableCode);

        await StageAsync(caseId, OffboardingStages.Export);
        Assert.Equal(open.InventorySha256, Hex(Case(caseId).ExclusionInventorySha256));
        Assert.Null((await DetailAsync(caseId)).OpenStageInventory); // EvaluateHolds reviews no inventory
    }
}
