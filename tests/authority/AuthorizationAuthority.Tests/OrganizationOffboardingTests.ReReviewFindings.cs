using System.Text.Json;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-C AI re-review findings (C-255): N1 (a Freeze approval given against an earlier verification preview is invalidated
/// when another operator approves the current one, so its operator can approve again) and N2 (a full-fidelity preservation is claimed only
/// when the export is Full and nothing is destroyed without transfer).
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
        Assert.True(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.FullFidelity, 1));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.PartialFidelity, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(OffboardingExclusionInventory.UnverifiedFidelity, 0));
        Assert.False(OffboardingInventorySummary.IsFullFidelityPreservation(null, 0));
    }
}
