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
/// BL-DOCSEC-01 DS-2a WP-C AI re-review findings (C-255): N1 (a Freeze approval given against an earlier verification preview is invalidated
/// when another operator approves the current one, so its operator can approve again), N2 (a full-fidelity preservation is claimed only
/// when the export is Full and nothing is destroyed without transfer), N7 (a case-backed disposition uses the authorization computed from the
/// case now, never the row materialized at its first use) and N9 (an inventory stored by an earlier build is still summarized).
/// </summary>
public sealed partial class OrganizationOffboardingTests
{
    // ---- N1: Freeze approvals race on a live organization ----

    [Fact]
    public async Task DS2aN1AFreezeApprovalGivenAgainstAnEarlierPreviewIsClosedAndItsOperatorApprovesAgain()
    {
        RegisterRecordWithContent();
        var caseId = await AdvanceToAsync(OffboardingStates.Approved);

        // A approves against preview P1.
        Assert.Equal("ApprovalRecorded", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze)).Outcome);
        var first = Approvals(caseId, OffboardingStages.Freeze).Single();

        // The organization is still live: an edit changes the preview, then B approves against P2.
        RegisterRecordWithContent();
        var second = await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze);
        Assert.Equal("ApprovalRecorded", second.Outcome);
        Assert.Equal([first.OrganizationOffboardingApprovalId], second.InvalidatedApprovalIds);
        Assert.Equal((OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.RequestChanged), (first.ApprovalStateName, first.ApprovalClosureReasonName));
        Assert.Equal(OffboardingStates.Approved, Case(caseId).OffboardingStateName);

        // Journalled (replayable delta and body) and mirrored in the organization's audit stream.
        var recorded = store.PlatformJournal.Where(j => j.JournalEventKind == "OffboardingApprovalRecorded").OrderBy(j => j.PlatformJournalRevision).Last();
        using (var body = JsonDocument.Parse(recorded.JournalEventBodyJson))
        {
            Assert.Equal([first.OrganizationOffboardingApprovalId], body.RootElement.GetProperty("detail").GetProperty("invalidated_approvals").EnumerateArray().Select(e => e.GetGuid()));
        }

        Assert.Contains(first.OrganizationOffboardingApprovalId.ToString(), recorded.JournalEventBodyJson, StringComparison.Ordinal);

        // A is no longer "already approved": it approves the current preview, and the two current approvals complete the freeze.
        var again = await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze);
        Assert.Equal(("StageCompleted", OffboardingStates.Frozen), (again.Outcome, Case(caseId).OffboardingStateName));
        Assert.Empty(again.InvalidatedApprovalIds!);
        Assert.Equal(2, Approvals(caseId, OffboardingStages.Freeze).Count(a => a.ApprovalStateName == OnboardingApprovalStates.Consumed));
    }

    [Fact]
    public async Task DS2aN1AnApprovalOfTheSamePreviewInvalidatesNothing()
    {
        RegisterRecordWithContent();
        var caseId = await AdvanceToAsync(OffboardingStates.Approved);
        Assert.Empty((await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze)).InvalidatedApprovalIds!);
        var completed = await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze);
        Assert.Equal("StageCompleted", completed.Outcome);
        Assert.Empty(completed.InvalidatedApprovalIds!);
    }

    // ---- N2: full-fidelity preservation needs nothing destroyed without transfer ----

    [Fact]
    public async Task DS2aN2AFullExportThatDestroysValueHistoryIsNotAFullFidelityPreservation()
    {
        var exported = RegisterRecordWithContent();
        store.Heads.Single(h => h.FormRecordId == exported).CommittedContentRevision = 2; // one superseded revision, destroyed without transfer
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e => ShapePartial(e, [], exported));

        // The view: fidelity Full (nothing withheld or excluded, retained versions verified), but not a full-fidelity preservation.
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal((OffboardingExclusionInventory.FullFidelity, 1, false), (inventory.ExportFidelity, inventory.DestroyedWithoutTransferCount, inventory.FullFidelityPreservation));

        // The AuthorizeDisposition statement binds the same claim.
        var review = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, dryRun: true, ack: Acknowledge(caseId)), Guid.CreateVersion7(), Ct);
        Assert.Contains("\"full_fidelity_preservation\":false", review.StatementJson, StringComparison.Ordinal);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        store.Resources.RemoveAll(r => r.ResourceTypeName == ResourceTypeNames.FormRecord); // purged under the case
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);

        // The Complete statement and the receipt say so too.
        var complete = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Complete, dryRun: true), Guid.CreateVersion7(), Ct);
        Assert.True(complete.Eligible);
        Assert.Contains("\"full_fidelity_preservation\":false", complete.StatementJson, StringComparison.Ordinal);
        await StageAsync(caseId, OffboardingStages.Complete);
        var receipt = await Service.GetReceiptAsync(UserActor(owner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct);
        using var json = JsonDocument.Parse(receipt.ReceiptJson);
        var export = json.RootElement.GetProperty("export");
        Assert.Equal(("Full", false, 1), (export.GetProperty("export_fidelity").GetString(), export.GetProperty("full_fidelity_preservation").GetBoolean(),
            export.GetProperty("destroyed_without_transfer_count").GetInt32()));
    }

    [Fact]
    public async Task DS2aN2AFullExportThatDestroysNothingIsAFullFidelityPreservation()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal((OffboardingExclusionInventory.FullFidelity, 0, true), (inventory.ExportFidelity, inventory.DestroyedWithoutTransferCount, inventory.FullFidelityPreservation));
        var review = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, dryRun: true), Guid.CreateVersion7(), Ct);
        Assert.Contains("\"full_fidelity_preservation\":true", review.StatementJson, StringComparison.Ordinal);
    }

    [Fact]
    public void DS2aN2ThePreservationRuleNeedsFullFidelityAndNothingDestroyed()
    {
        const string Verified = OffboardingExclusionInventory.RetainedVersionsAuthorityVerified;
        Assert.True(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, Verified, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, Verified, 1));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.PartialFidelity, Verified, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.UnverifiedFidelity, Verified, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(null, Verified, 0));

        // Round-2 m1: retained versions not Authority-verified, or the destroyed count missing, is never a full-fidelity preservation.
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, OffboardingExclusionInventory.RetainedVersionsNotVerified, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, "PendingIntegration", 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, null, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, Verified, null));
    }

    // ---- N7: the case's authorization is computed, never the materialized row ----

    [Fact]
    public async Task DS2aN7ADispositionUsesTheCaseAuthorizationComputedNowNotTheMaterializedRow()
    {
        var (caseId, _) = await PartialCaseAsync();
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            await RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct);
            await scope.CommitAsync(Ct);
        }

        var row = store.RetentionAuthorizations.Single(a => a.RetentionPurgeAuthorizationId == caseId);
        var completing = row.DecidedByPlatformOperatorId;
        Assert.NotNull(completing);

        // The materialized row no longer says what the case authorizes (drifted or altered): the next disposition ignores it.
        row.DecidedByPlatformOperatorId = Guid.CreateVersion7();
        row.AuthorizedCategoryNames = RetentionAuthorizedCategories.ArchivedRecords;
        row.AuthorizationDecidedOn = row.AuthorizationDecidedOn!.Value.AddDays(-90);
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            var used = await RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct);
            Assert.NotSame(row, used);
            Assert.Equal((completing, Case(caseId).DispositionAuthorizedOn, string.Join(',', RetentionAuthorizedCategories.All.Order(StringComparer.Ordinal))),
                (used.DecidedByPlatformOperatorId, used.AuthorizationDecidedOn, used.AuthorizedCategoryNames));
            Assert.Equal((RetentionDispositionBasisNames.OrganizationOffboarding, RetentionPurgeAuthorizationStates.Approved), (used.DispositionBasisName, used.AuthorizationStatusName));
        }

        // A row of another basis stored under the case id still refuses.
        row.DispositionBasisName = RetentionDispositionBasisNames.RetentionPolicy;
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct)));
        }
    }

    // ---- N9: an inventory stored by an earlier build ----

    /// <summary>The shape stored before the value-history class, the destroyed item counts and the retained-version destruction count existed.</summary>
    private static string EarlierInventory(Guid organizationId, Guid caseId) => $$"""
        {"inventory_format":"DynamicForms/OffboardingExclusionInventory/v1","inventory_kind":"Binding","organization_id":"{{organizationId:D}}","organization_offboarding_case_id":"{{caseId:D}}",
         "export":{"export_job_id":"{{Guid.CreateVersion7():D}}","export_authorization_id":"{{Guid.CreateVersion7():D}}","export_manifest_sha256":"{{new string('a', 64)}}","export_published_on":"2026-11-01T00:00:00+00:00","export_evidence_sha256":"{{new string('b', 64)}}"},
         "export_fidelity":"Full","included":{"record_count":3,"document_version_count":2},
         "retained_versions":{"evidence_state":"PendingIntegration","included_retained_version_count":null,"withheld_retained_version_count":null,"published_document_inventory_sha256":null},
         "withheld_protected_documents":{"document_count":0,"document_version_count":0,"record_count":0,"versions":[]},
         "excluded_challenged_records":{"record_count":0,"form_record_ids":[]},
         "other_exclusions":[{"exclusion_class":"OrganizationDeletedRecords","record_count":1,"document_version_count":0,"treatment":"DeletedByTheOrganizationBeforeOffboarding","destroyed_without_transfer":false,"form_record_ids":[]}],
         "destroyed_without_transfer":{"withheld_protected_document_version_count":0,"excluded_challenged_record_count":0,"other_item_count":0,"total_item_count":0},
         "destruction_acknowledgement_required":false}
        """;

    [Fact]
    public void DS2aN9AnInventoryStoredByAnEarlierBuildIsSummarizedWithoutError()
    {
        var summary = OffboardingExclusionInventory.Summarize(EarlierInventory(org, Guid.CreateVersion7()));
        Assert.Equal(("Binding", "Full", 3, 2, 1, 0, 0), (summary.InventoryKind, summary.ExportFidelity, summary.IncludedRecordCount, summary.IncludedDocumentVersionCount,
            summary.OrganizationDeletedRecordCount, summary.RecordValueHistoryRecordCount, summary.RecordValueHistoryRevisionCount));
        Assert.Equal(("PendingIntegration", (int?)null, (int?)null, false), (summary.RetainedVersionEvidence, summary.IncludedRetainedVersionCount, summary.WithheldRetainedVersionCount, summary.DestructionAcknowledgementRequired));

        // Round-2 m1: the members the earlier build did not write are flagged, and the summary claims no full-fidelity preservation.
        Assert.False(summary.Complete);
        Assert.Equal(["other_exclusions[RecordValueHistory].record_count", "other_exclusions[RecordValueHistory].superseded_revision_count"], summary.MissingMembers!.Order(StringComparer.Ordinal));
        Assert.False(summary.FullFidelityPreservation);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, Assert.Throws<AuthorityException>(() => OffboardingExclusionInventory.RequireComplete(summary)).ErrorCode);

        // Members missing altogether read as zero counts and the conservative classifications, never as a server error; the acknowledgement
        // reads as required (never "nothing to acknowledge" without the member).
        var empty = OffboardingExclusionInventory.Summarize("{}");
        Assert.Equal((OffboardingExclusionInventory.UnverifiedFidelity, OffboardingExclusionInventory.RetainedVersionsNotVerified, 0, true, false, (string?)null),
            (empty.ExportFidelity, empty.RetainedVersionEvidence, empty.DestroyedWithoutTransferCount, empty.DestructionAcknowledgementRequired, empty.FullFidelityPreservation, empty.ExportEvidenceSha256));
        Assert.Contains("destroyed_without_transfer.total_item_count", empty.MissingMembers!);
        Assert.Contains("export.export_evidence_sha256", empty.MissingMembers!);
        var wrongKinds = OffboardingExclusionInventory.Summarize("""{"export_fidelity":7,"included":{"record_count":"three"},"other_exclusions":{},"retained_versions":[],"export":"x"}""");
        Assert.Equal((OffboardingExclusionInventory.UnverifiedFidelity, 0), (wrongKinds.ExportFidelity, wrongKinds.IncludedRecordCount));
        Assert.Contains("included.record_count", wrongKinds.MissingMembers!);
        Assert.Contains("export_fidelity", wrongKinds.MissingMembers!);
    }

    [Fact]
    public void DS2aM1ACompleteInventoryThatOmitsOnlyTheDestroyedCountIsNotAFullFidelityPreservation()
    {
        // Round-2 m1: Full fidelity and verified retained versions, but the destroyed-without-transfer member is missing: never optimistic.
        var json = $$"""
            {"inventory_format":"DynamicForms/OffboardingExclusionInventory/v1","inventory_kind":"Binding","export":{"export_evidence_sha256":"{{new string('b', 64)}}"},
             "export_fidelity":"Full","included":{"record_count":1,"document_version_count":0},
             "retained_versions":{"evidence_state":"AuthorityVerified","included_retained_version_count":0,"withheld_retained_version_count":0},
             "withheld_protected_documents":{"document_count":0,"document_version_count":0},"excluded_challenged_records":{"record_count":0},
             "other_exclusions":[{"exclusion_class":"RecordValueHistory","record_count":0,"superseded_revision_count":0},{"exclusion_class":"OrganizationDeletedRecords","record_count":0}],
             "destruction_acknowledgement_required":false}
            """;
        var summary = OffboardingExclusionInventory.Summarize(json);
        Assert.Equal((false, false, 0), (summary.Complete, summary.FullFidelityPreservation, summary.DestroyedWithoutTransferCount));
        Assert.Equal(["destroyed_without_transfer.total_item_count"], summary.MissingMembers!);

        // With the member present it is complete and a full-fidelity preservation.
        var complete = OffboardingExclusionInventory.Summarize(json.Replace("\"destruction_acknowledgement_required\"", "\"destroyed_without_transfer\":{\"total_item_count\":0},\"destruction_acknowledgement_required\"", StringComparison.Ordinal));
        Assert.Equal((true, true), (complete.Complete, complete.FullFidelityPreservation));
    }

    [Fact]
    public async Task DS2aN9TheDetailViewOfACaseWithAnEarlierStoredInventoryDoesNotFail()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        Case(caseId).ExclusionInventoryJson = EarlierInventory(org, caseId);
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal(("Full", 3, 0, "PendingIntegration"), (inventory.ExportFidelity, inventory.IncludedRecordCount, inventory.DestroyedWithoutTransferCount, inventory.RetainedVersionEvidence));
        // Round-2 m1: an incomplete inventory with unverified retained versions never claims a full-fidelity preservation.
        Assert.False(inventory.FullFidelityPreservation);
    }

    [Fact]
    public async Task DS2aM1EveryDecisionPathRefusesAnIncompleteStoredInventory()
    {
        // Round-2 m1: the view tolerates an inventory stored by an earlier build; AuthorizeDisposition and the execution-time revalidation do not.
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        var c = Case(caseId);
        c.ExclusionInventoryJson = EarlierInventory(org, caseId);
        c.ExclusionInventorySha256 = CanonicalJson.Digest(c.ExclusionInventoryJson);
        Assert.NotNull((await DetailAsync(caseId)).ExclusionInventory);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition)));
        Assert.DoesNotContain(Approvals(caseId, OffboardingStages.AuthorizeDisposition), a => a.ApprovalStateName == OnboardingApprovalStates.Valid);
        await using var scope = await store.BeginScopeAsync(Ct);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable,
            await RefusedAsync(() => OffboardingDispositionEvidence.RequireBoundInventoryCurrentAsync(scope, c, ExportEvidence, Ct)));
    }

    // ---- Round-2 M1: revocation is refused on evidence that could never authorize the disposition ----

    [Fact]
    public async Task DS2aM1RevokeIsRefusedWithoutVerifiedRetainedVersionEvidenceAndTheCaseStaysCancellable()
    {
        // A case exported before C-255 (no stored inventory) whose bound export's retained versions the Authority has not verified.
        var caseId = await AdvanceToAsync(OffboardingStates.HoldsEvaluated);
        var c = Case(caseId);
        (c.ExclusionInventoryJson, c.ExclusionInventorySha256, c.DestructionAcknowledgementRequired, c.ExclusionInventoryBoundOn) = (null, null, null, null);
        retainedVersionsVerified = false;
        var edgesBefore = ActiveEdges(org).Count;

        var review = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Revoke, dryRun: true), Guid.CreateVersion7(), Ct);
        Assert.Equal((false, AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified), (review.Eligible, review.RefusalCode));
        Assert.Equal(AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Revoke)));
        Assert.Equal((OffboardingStates.HoldsEvaluated, (DateTimeOffset?)null, edgesBefore), (Case(caseId).OffboardingStateName, Case(caseId).AccessRevokedOn, ActiveEdges(org).Count));
        Assert.Empty(Approvals(caseId, OffboardingStages.Revoke));

        // Not revoked, so still cancellable (two operators once frozen); the fence is released.
        await DecideAsync(alice, caseId, OffboardingDecisions.Cancel);
        await DecideAsync(blake, caseId, OffboardingDecisions.Cancel);
        Assert.Equal(OffboardingStates.Cancelled, Case(caseId).OffboardingStateName);
        Assert.False(State(org).OrganizationWriteFenceEnabled);
    }

    [Fact]
    public async Task DS2aM1RevokeIsRefusedWhenTheStoredInventoryNoLongerHoldsAndProceedsWhenItDoes()
    {
        // A stored binding inventory whose retained-version evidence the Authority no longer verifies: Revoke is refused (case cancellable).
        var caseId = await AdvanceToAsync(OffboardingStates.HoldsEvaluated);
        retainedVersionsVerified = false;
        Assert.Equal(AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Revoke)));
        Assert.Equal(OffboardingStates.HoldsEvaluated, Case(caseId).OffboardingStateName);

        // A revoked bound export is refused too (the case could never be authorized after revocation).
        retainedVersionsVerified = true;
        var export = store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob);
        export.AuthorizationRevokedOn = clock.GetUtcNow();
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Revoke)));

        // With the evidence current again, revocation proceeds as before.
        export.AuthorizationRevokedOn = null;
        await StageAsync(caseId, OffboardingStages.Revoke);
        Assert.Equal(OffboardingStates.Revoked, Case(caseId).OffboardingStateName);
    }
}
