using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Retention;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-C AI review findings (C-255): B1 retained-version evidence (never Full while unverified; nothing is bound or destroyed
/// until it is verified) and B2 (the approvers of Verify, Freeze and Export see the inventory they approve, and Verify/Freeze statements bind
/// the preview); M1 (the business worker's reads revalidate the case), M2/M3 (value history and deleted records destroyed without transfer),
/// M4 (the open gap of forgeable revalidation inputs), M5 (excluded challenged records verified through the gate) and the minor findings.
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
            Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct)));
        }

        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
        // Re-review: the case's failure code and the journal carry the distinct reason; the invalidation column keeps its admitted mismatch code.
        Assert.Equal((OffboardingStates.Failed, OffboardingEvidenceInvalidationCodes.RetainedVersionEvidenceUnverified, OffboardingEvidenceInvalidationCodes.EvidenceMismatch),
            (Case(caseId).OffboardingStateName, Case(caseId).LastFailureCode, Case(caseId).DispositionEvidenceInvalidationCode));
        Assert.Equal(AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified, OffboardingEvidenceInvalidationCodes.RetainedVersionEvidenceUnverified);
        var invalidated = store.PlatformJournal.Single(j => j.JournalEventKind == "OffboardingDispositionEvidenceInvalidated");
        using var body = JsonDocument.Parse(invalidated.JournalEventBodyJson);
        Assert.Equal((OffboardingEvidenceInvalidationCodes.EvidenceMismatch, OffboardingEvidenceInvalidationCodes.RetainedVersionEvidenceUnverified),
            (body.RootElement.GetProperty("detail").GetProperty("invalidation_code").GetString(), body.RootElement.GetProperty("detail").GetProperty("failure_code").GetString()));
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

    // ---- M1: the business worker's reads revalidate the case and never return a persisted row ----

    [Fact]
    public async Task DS2aTheWorkerReadsRevalidateTheCaseAndNeverReturnThePersistedRow()
    {
        var (caseId, _) = await PartialCaseAsync();
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        Assert.Equal((caseId, RetentionPurgeAuthorizationStates.Approved), ((await Retention.GetAsync(org, caseId, Ct)).RetentionPurgeAuthorizationId, (await Retention.GetAsync(org, caseId, Ct)).AuthorizationStatus));
        Assert.Empty(await Retention.GetActiveLegalHoldsAsync(org, caseId, Ct));

        // The first disposition materializes the case's authorization row under the case id.
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            await RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct);
            await scope.CommitAsync(Ct);
        }

        Assert.Contains(store.RetentionAuthorizations, a => a.RetentionPurgeAuthorizationId == caseId);

        // Mid-pass, the bound export is revoked: the worker's next class-boundary read is refused, as is the authorization read.
        var export = store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob);
        export.AuthorizationRevokedOn = clock.GetUtcNow();
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Retention.GetActiveLegalHoldsAsync(org, caseId, Ct)));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Retention.GetAsync(org, caseId, Ct)));

        // The poll fails the case; the persisted row stays, but a Failed case is never answered from it.
        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
        Assert.Equal(OffboardingStates.Failed, Case(caseId).OffboardingStateName);
        export.AuthorizationRevokedOn = null;
        Assert.Contains(store.RetentionAuthorizations, a => a.RetentionPurgeAuthorizationId == caseId);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Retention.GetAsync(org, caseId, Ct)));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Retention.GetActiveLegalHoldsAsync(org, caseId, Ct)));
    }

    [Fact]
    public async Task DS2aAHoldReevaluationMidPassStopsTheWorkerReads()
    {
        var (caseId, _) = await PartialCaseAsync();
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        Assert.Empty(await Retention.GetActiveLegalHoldsAsync(org, caseId, Ct));

        // Two operators re-evaluate the holds while the worker is between classes: the evidence is invalidated, the next read is refused.
        await StageAsync(caseId, OffboardingStages.ReevaluateHolds);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Retention.GetActiveLegalHoldsAsync(org, caseId, Ct)));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Retention.GetAsync(org, caseId, Ct)));

        // Two fresh acknowledgements authorize the next generation; the reads answer again.
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        Assert.Equal(2, Case(caseId).DispositionEvidenceGeneration);
        Assert.Empty(await Retention.GetActiveLegalHoldsAsync(org, caseId, Ct));
    }

    [Fact]
    public async Task DS2aConcurrentApprovalsAcrossAHoldReevaluationDoNotCombine()
    {
        var (caseId, record) = await PartialCaseAsync();
        Assert.Equal("ApprovalRecorded", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))).Outcome);
        var blakesReview = await Service.DecideAsync(blake.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, dryRun: true, ack: Acknowledge(caseId)), Guid.CreateVersion7(), Ct);

        // Between the two approvals, two other operators re-evaluate the holds and place a record hold.
        placeHold = (RetentionLegalHoldScopes.Record, null, record);
        await DecideAsync(casey, caseId, OffboardingDecisions.Approve, OffboardingStages.ReevaluateHolds, hold: LegalHoldDeterminations.HoldsPresent);
        Assert.Equal("StageCompleted", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.ReevaluateHolds, hold: LegalHoldDeterminations.HoldsPresent)).Outcome);
        placeHold = null;
        var alices = Assert.Single(Approvals(caseId, OffboardingStages.AuthorizeDisposition));
        Assert.Equal((OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.RequestChanged), (alices.ApprovalStateName, alices.ApprovalClosureReasonName));

        // Blake's statement signed before the re-evaluation is refused; a fresh one records one approval only, never completing with Alice's.
        Assert.Equal(AuthorityErrorCodes.ApprovalStatementChanged, await RefusedAsync(() => Service.DecideAsync(blake.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition,
            blakesReview.StatementSha256, Evidence(blake, OffboardingDecisions.Approve, caseId, org, blakesReview.StatementSha256), ack: Acknowledge(caseId)), Guid.CreateVersion7(), Ct)));
        Assert.Equal("ApprovalRecorded", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))).Outcome);
        Assert.False(OffboardingStages.DispositionAuthorized(Case(caseId)));
        Assert.Equal("StageCompleted", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))).Outcome);
        Assert.Contains("\"legal_hold_snapshot_count\":1", OffboardingDispositionEvidence.Json(Case(caseId), Case(caseId).ExclusionInventorySha256!, true, 1), StringComparison.Ordinal);
    }

    // ---- M2, M3: value history and deleted records are destroyed without transfer ----

    [Fact]
    public async Task DS2aValueHistoryAndDeletedRecordsAreDestroyedWithoutTransfer()
    {
        var exported = RegisterRecordWithContent();
        store.Heads.Single(h => h.FormRecordId == exported).CommittedContentRevision = 4; // three superseded revisions
        var deleted = RegisterRecordWithContent();
        var purged = RegisterRecordWithContent();
        foreach (var id in new[] { deleted, purged })
        {
            store.Resources.Single(r => r.ResourceEntityId == id).ResourceLifecycleState = ResourceLifecycleStates.Revoked; // deleted by the organization
        }

        store.Heads.Single(h => h.FormRecordId == purged).ContentHeadPurgedOn = clock.GetUtcNow(); // already purged: nothing left to destroy
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e => ShapePartial(e, [], exported));

        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal((OffboardingExclusionInventory.FullFidelity, 1, 3, 1, 4, true),
            (inventory.ExportFidelity, inventory.RecordValueHistoryRecordCount, inventory.RecordValueHistoryRevisionCount, inventory.OrganizationDeletedRecordCount, inventory.DestroyedWithoutTransferCount,
             inventory.DestructionAcknowledgementRequired));
        using (var json = JsonDocument.Parse(inventory.InventoryJson))
        {
            var others = json.RootElement.GetProperty("other_exclusions").EnumerateArray().ToDictionary(e => e.GetProperty("exclusion_class").GetString()!);
            var history = others[OffboardingExclusionInventory.RecordValueHistory];
            Assert.Equal([exported], history.GetProperty("form_record_ids").EnumerateArray().Select(e => e.GetGuid()));
            Assert.Equal((3, 3, true), (history.GetProperty("superseded_revision_count").GetInt32(), history.GetProperty("destroyed_item_count").GetInt32(), history.GetProperty("destroyed_without_transfer").GetBoolean()));
            Assert.Equal([deleted], others[OffboardingExclusionInventory.OrganizationDeletedRecords].GetProperty("form_record_ids").EnumerateArray().Select(e => e.GetGuid()));
            Assert.True(others[OffboardingExclusionInventory.OrganizationDeletedRecords].GetProperty("destroyed_without_transfer").GetBoolean());
        }

        // A full-fidelity export still destroys history and deleted records without transfer: the acknowledgement is required.
        Assert.Equal(AuthorityErrorCodes.OffboardingDestructionAcknowledgementRequired, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition)));
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        Assert.True(OffboardingStages.DispositionAuthorized(Case(caseId)));

        // The preview at Verify and Freeze showed the same destruction.
        Assert.Contains("\"exclusion_class\":\"RecordValueHistory\",\"record_count\":1", Case(caseId).VerificationInventoryJson, StringComparison.Ordinal);
    }

    // ---- M5: excluded challenged records are verified through the record-challenge gate ----

    [Fact]
    public async Task DS2aExcludedRecordsMustBeExactlyTheChallengeLockedRecords()
    {
        var exported = RegisterRecordWithContent();
        var unchallenged = RegisterRecordWithContent();
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        clock.Advance(TimeSpan.FromMinutes(1));
        PublishExport(clock.GetUtcNow());
        var export = store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob);

        // The export left out a record the gate does not lock (the count matches, the set does not): fail closed.
        ShapePartial(export, [], exported);
        export.ExcludedChallengedRecordCount = 1;
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Export)));

        // The export included a record the gate locks: fail closed as well.
        Challenged(exported);
        Challenged(unchallenged);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Export)));
        Assert.Null(Case(caseId).ExclusionInventoryJson);

        // Exactly the locked record excluded: bound.
        store.RecordChallenges.RemoveAll(ch => ch.FormRecordId == exported);
        await StageAsync(caseId, OffboardingStages.Export);
        Assert.Equal(1, (await DetailAsync(caseId)).ExclusionInventory!.ExcludedChallengedRecordCount);
    }

    // ---- M4: forgeable revalidation inputs (open gap) ----

    [Fact]
    public async Task DS2aOpenGapForgedSchema2ApprovalRowsAreAcceptedByTheRevalidation()
    {
        // OPEN GAP (owner decision pending, M-2 journal authentication): the execution-time revalidation trusts the Authority's own rows. A
        // compromised Authority runtime role that can write AuthorityDb can forge two schema-2 AuthorizeDisposition approvals, the evidence
        // generation and digest, and the stored inventory; the revalidation then accepts them, because the approvals' operator evidence is
        // verified when recorded, never again at execution. This test pins the current behaviour; it does not accept the risk.
        var (caseId, _) = await PartialCaseAsync();
        var c = Case(caseId);
        c.DispositionEvidenceGeneration = 1;
        c.DispositionEvidenceSha256 = OffboardingDispositionEvidence.Digest(c, c.ExclusionInventorySha256!, true, 1);
        c.DispositionEvidenceBoundOn = clock.GetUtcNow();
        c.DispositionAuthorizedOn = clock.GetUtcNow();
        foreach (var op in new[] { alice, blake })
        {
            store.OffboardingApprovals.Add(new OrganizationOffboardingApproval
            {
                OrganizationOffboardingApprovalId = Guid.CreateVersion7(), OrganizationOffboardingCaseId = caseId, OffboardingStageName = OffboardingStages.AuthorizeDisposition, PlatformOperatorId = op.Id,
                ApprovalStatementSha256 = new byte[32], ApprovalJustificationText = Justification, ApprovalEvidenceKindName = Synthetic, ApprovalEvidenceSha256 = new byte[32],
                ApprovalEvidenceIdentifier = "forged-" + op.Subject, ApprovalRecordedOn = clock.GetUtcNow(), ApprovalStateName = OnboardingApprovalStates.Consumed,
                ApprovalStatementSchemaVersion = OffboardingStatementSchemas.Current, DestructionAcknowledged = true, AcknowledgedExclusionInventorySha256 = c.ExclusionInventorySha256,
                BoundDispositionEvidenceSha256 = c.DispositionEvidenceSha256,
            });
        }

        await using var scope = await store.BeginScopeAsync(Ct);
        var accepted = await RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct);
        Assert.Equal(RetentionDispositionBasisNames.OrganizationOffboarding, accepted.DispositionBasisName); // OPEN GAP: forged rows accepted
    }

    // ---- minor 9: Complete on a changed inventory ----

    [Fact]
    public async Task DS2aCompleteIsRefusedWhenTheStoredInventoryOrItsAcknowledgementsChanged()
    {
        var (caseId, _) = await PartialCaseAsync();
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        store.Resources.RemoveAll(r => r.ResourceTypeName == ResourceTypeNames.FormRecord); // purged under the case
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        var c = Case(caseId);
        Assert.Equal(OffboardingStates.Disposed, c.OffboardingStateName);

        // The stored inventory no longer matches its digest.
        var original = c.ExclusionInventoryJson!;
        c.ExclusionInventoryJson = original.Replace("\"destruction_acknowledgement_required\":true", "\"destruction_acknowledgement_required\":false", StringComparison.Ordinal);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionInventoryChanged, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Complete)));
        c.ExclusionInventoryJson = original;

        // The bound approvals no longer acknowledge the stored digest.
        var approval = Approvals(caseId, OffboardingStages.AuthorizeDisposition).First();
        var acknowledged = approval.AcknowledgedExclusionInventorySha256;
        approval.AcknowledgedExclusionInventorySha256 = new byte[32];
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionInventoryChanged, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Complete)));
        approval.AcknowledgedExclusionInventorySha256 = acknowledged;

        await StageAsync(caseId, OffboardingStages.Complete);
        Assert.Equal(OffboardingStates.Completed, Case(caseId).OffboardingStateName);
        Assert.Contains("\"destruction_acknowledgement\":\"AcknowledgedByTwoOperators\"", Case(caseId).ReceiptJson, StringComparison.Ordinal);
    }
}
