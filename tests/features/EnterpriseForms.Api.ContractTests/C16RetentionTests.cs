using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Organizations.Retention;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations.Retention;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 (OD-AI-9, G16): the retention purge workflow over the in-memory store — no policy means nothing is eligible, the two-person rule,
/// legal holds observed at execution (a hold placed after approval still blocks), tenant isolation, idempotent and resumable runs, bytes and
/// rows gone after a purge while immutable evidence is retained, and a purged record is never classified as tampering.
/// </summary>
public sealed class C16RetentionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NoPolicyMeansNothingIsEligibleAndNothingCanBeProposed()
    {
        var w = new C16RetentionWorld();
        w.AddArchivedRecord(ageDays: 4000);

        var preview = await w.Handlers.PreviewAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new RetentionEligibilityRequest("Organization", null, [RetentionCategories.ArchivedRecords]), Ct);
        var row = Assert.Single(preview.Categories);
        Assert.Equal((false, 0), (row.HasPolicy, row.EligibleCount));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => w.Handlers.ProposeAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner),
            new ProposeRetentionPurgeRequest("Organization", null, [RetentionCategories.ArchivedRecords], "Annual retention review"), Ct));
        Assert.Equal(RetentionProblemCodes.PolicyRequired, refused.ErrorCode);

        // A disabled policy is "retain indefinitely" too.
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30, enabled: false);
        Assert.Empty(RetentionRules.Cutoffs(w.Store.Policies, RetentionCategories.Configurable, w.Clock.GetUtcNow()));
        Assert.Empty(w.Authority.Authorizations);
    }

    [Fact]
    public async Task OnlyTheOwnerSetsPeriodsAndTheProposerCannotApprove()
    {
        var w = new C16RetentionWorld();
        var notOwner = await Assert.ThrowsAsync<BusinessException>(() => w.Handlers.UpdatePolicyAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), RetentionCategories.ArchivedRecords,
            new UpdateRetentionPolicyRequest(30, true, null), Ct));
        Assert.Equal(("FORBIDDEN", 403), (notOwner.ErrorCode, notOwner.HttpStatusCode));
        var member = await Assert.ThrowsAsync<BusinessException>(() => w.Handlers.GetOverviewAsync(C16RetentionWorld.Context(C16RetentionWorld.Member), Ct));
        Assert.Equal(403, member.HttpStatusCode);

        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        w.AddArchivedRecord(ageDays: 40);
        var proposal = await w.Handlers.ProposeAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner),
            new ProposeRetentionPurgeRequest("Organization", null, [RetentionCategories.ArchivedRecords], "Annual retention review"), Ct);
        Assert.Equal((1, "Proposed"), (proposal.EstimatedItemCount, proposal.ProposalStatusName));

        var self = await Assert.ThrowsAsync<BusinessException>(() => w.Handlers.DecideAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), proposal.RetentionPurgeProposalId, new DecideRetentionPurgeRequest(true, null, true), Ct));
        Assert.Equal((RetentionProblemCodes.SelfApprovalRefused, 403), (self.ErrorCode, self.HttpStatusCode));
        Assert.Empty(w.Store.Runs);

        // The Authority enforces the rule independently (a forged business proposer still meets the Authority's refusal).
        w.Store.Proposals.Single().ProposedByUserId = Guid.CreateVersion7();
        var authority = await Assert.ThrowsAsync<BusinessException>(() => w.Handlers.DecideAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), proposal.RetentionPurgeProposalId, new DecideRetentionPurgeRequest(true, null, true), Ct));
        Assert.Equal(RetentionProblemCodes.SelfApprovalRefused, authority.ErrorCode);
        Assert.Empty(w.Store.Runs);

        var approved = await w.Handlers.DecideAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), proposal.RetentionPurgeProposalId, new DecideRetentionPurgeRequest(true, null, true), Ct);
        Assert.Equal("Approved", approved.ProposalStatusName);
        Assert.Equal(RetentionPurgeRunStates.Queued, Assert.Single(w.Store.Runs).RunStatusName);
        Assert.Contains(w.Store.Audit, a => a.EventAction == AuditActions.RetentionPurgeProposed);
        Assert.Contains(w.Store.Audit, a => a.EventAction == AuditActions.RetentionPurgeApproved);
    }

    [Fact]
    public async Task AnApprovedRunPurgesEligibleRecordsBytesAndRowsAndRetainsImmutableEvidence()
    {
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var old = w.AddArchivedRecord(ageDays: 40);
        var young = w.AddArchivedRecord(ageDays: 10);
        var key = w.Store.Versions.Single(v => v.FormRecordId == old.FormRecordId).StorageObjectKey;
        await w.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);
        var auditBefore = await w.Store.CountAuditEventsAsync(C16RetentionWorld.Organization, Ct);

        var step = await w.Worker.StepAsync("test", Ct);

        Assert.True(step.Completed);
        Assert.Equal(("Deleted", 0), (old.RecordStatus, old.ContentRowCount));
        Assert.DoesNotContain(key, w.Storage.Objects);
        Assert.DoesNotContain(w.Store.Versions, v => v.FormRecordId == old.FormRecordId);
        Assert.Contains(old.FormRecordId, w.Authority.PurgedRecords); // the Authority now answers RECORD_PURGED for it
        Assert.Equal(("Archived", 5), (young.RecordStatus, young.ContentRowCount)); // inside its retention period
        var run = Assert.Single(w.Store.Runs);
        Assert.Equal(RetentionPurgeRunStates.Completed, run.RunStatusName);
        var report = await w.Engine.ReportAsync(run, Ct);
        Assert.Equal(1, report.Single(c => c.CategoryName == RetentionCategories.ArchivedRecords).DeletedCount);
        var evidence = report.Single(c => c.CategoryName == RetentionCategories.ImmutableSecurityEvidence);
        // Every audit event is retained (none removed; the completion itself is audited) and reported as never disposed.
        var auditAfter = await w.Store.CountAuditEventsAsync(C16RetentionWorld.Organization, Ct);
        Assert.True(auditAfter > auditBefore);
        Assert.Equal((0, auditAfter), (evidence.DeletedCount, evidence.RetainedByImmutableAuditPolicyCount));
        Assert.Contains(w.Store.Audit, a => a.EventAction == AuditActions.RetentionPurgeCompleted);
    }

    [Fact]
    public async Task AHoldPlacedAfterApprovalStillBlocksThePurge()
    {
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var held = w.AddArchivedRecord(ageDays: 40);
        var other = w.AddArchivedRecord(ageDays: 40);
        await w.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), new PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Litigation matter 2026-114"), Ct);

        await w.Worker.StepAsync("test", Ct);

        Assert.Equal(("Archived", 5), (held.RecordStatus, held.ContentRowCount));
        Assert.DoesNotContain(held.FormRecordId, w.Authority.PurgeCalls); // never even sent to the Authority
        Assert.Equal("Deleted", other.RecordStatus);
        Assert.Equal(RetentionDispositionOutcomes.RetainedByLegalHold, w.Store.Items.Single(i => i.DisposedEntityId == held.FormRecordId).DispositionOutcomeName);

        // An organization-wide hold blocks everything in a later run.
        var w2 = new C16RetentionWorld();
        await w2.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var record = w2.AddArchivedRecord(ageDays: 40);
        await w2.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);
        await w2.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new PlaceLegalHoldRequest("Organization", null, null, "Regulatory inquiry, all records"), Ct);
        await w2.Worker.StepAsync("test", Ct);
        Assert.Equal("Archived", record.RecordStatus);
        Assert.Empty(w2.Authority.PurgeCalls);
    }

    [Fact]
    public async Task ARerunIsIdempotentAndAQuarantinedRecordNeedsManualReview()
    {
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var a = w.AddArchivedRecord(ageDays: 40);
        var quarantined = w.AddArchivedRecord(ageDays: 40);
        w.Authority.QuarantinedRecords.Add(quarantined.FormRecordId);
        var operation = await w.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);
        var request = new RetentionDispositionRequest(C16RetentionWorld.Organization, operation, RetentionDispositionBases.RetentionPolicy, RetentionDispositionScopes.Organization, null, null, null, null);

        var first = await w.Engine.DisposeAsync(request, Ct);
        var itemsAfterFirst = w.Store.Items.Count;
        var callsAfterFirst = w.Authority.PurgeCalls.Count;
        var second = await w.Engine.DisposeAsync(request, Ct);

        Assert.True(first.IsComplete && second.IsComplete);
        Assert.Equal(itemsAfterFirst, w.Store.Items.Count); // nothing repeated, nothing double-counted
        Assert.Equal(callsAfterFirst, w.Authority.PurgeCalls.Count);
        Assert.Equal(first.Categories, second.Categories);
        Assert.Equal("Deleted", a.RecordStatus);
        Assert.Equal("Archived", quarantined.RecordStatus);
        var review = w.Store.Items.Single(i => i.DisposedEntityId == quarantined.FormRecordId);
        Assert.Equal((RetentionDispositionOutcomes.ExceptionRequiresManualReview, "RECORD_QUARANTINED"), (review.DispositionOutcomeName, review.DispositionReasonCode));
    }

    [Fact]
    public async Task ARunNeverTouchesAnotherOrganization()
    {
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var mine = w.AddArchivedRecord(ageDays: 40);
        var theirs = w.AddArchivedRecord(ageDays: 40, organization: C16RetentionWorld.OtherOrganization, form: Guid.CreateVersion7());
        var operation = await w.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);

        await w.Worker.StepAsync("test", Ct);

        Assert.Equal("Deleted", mine.RecordStatus);
        Assert.Equal(("Archived", 5), (theirs.RecordStatus, theirs.ContentRowCount));
        Assert.Contains(w.Store.Versions, v => v.FormRecordId == theirs.FormRecordId);
        // The other organization cannot run (or read) this organization's operation, and sees none of its state.
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Engine.DisposeAsync(
            new RetentionDispositionRequest(C16RetentionWorld.OtherOrganization, operation, RetentionDispositionBases.RetentionPolicy, RetentionDispositionScopes.Organization, null, null, null, null), Ct));
        var foreign = await w.Handlers.GetOverviewAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner, C16RetentionWorld.OtherOrganization), Ct);
        Assert.Empty(foreign.Proposals);
        Assert.Empty(foreign.Runs);
    }

    [Fact]
    public async Task AnUnapprovedOrRejectedPurgeDisposesNothing()
    {
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var record = w.AddArchivedRecord(ageDays: 40);
        var proposal = await w.Handlers.ProposeAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner),
            new ProposeRetentionPurgeRequest("Organization", null, [RetentionCategories.ArchivedRecords], "Annual retention review"), Ct);
        await w.Handlers.DecideAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), proposal.RetentionPurgeProposalId, new DecideRetentionPurgeRequest(false, "Not this quarter", null), Ct);

        Assert.Empty(w.Store.Runs);
        Assert.False((await w.Worker.StepAsync("test", Ct)).RanAny);
        Assert.Equal("Archived", record.RecordStatus);
        Assert.Contains(w.Store.Audit, a => a.EventAction == AuditActions.RetentionPurgeRejected);
    }

    [Fact]
    public void APurgedRecordIsNeverClassifiedAsTampering()
    {
        Assert.Null(SecurityIncidentClassifier.FromVerificationFailure("RECORD_PURGED"));
        Assert.NotNull(SecurityIncidentClassifier.FromVerificationFailure("MISSING_ITEM"));
        Assert.Null(SecurityIncidentClassifier.FromAuthorityError(new Application.Common.Authority.AuthorityClientException("RECORD_PURGED", 410, false)));
    }

    [Fact]
    public async Task OffboardingDisposesAtOrganizationScopeThroughThePortAndKeepsHolds()
    {
        var w = new C16RetentionWorld();
        var archived = w.AddArchivedRecord(ageDays: 1);
        var held = w.AddArchivedRecord(ageDays: 1);
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Matter retained past offboarding"), Ct);
        var operation = Guid.CreateVersion7();
        // The offboarding flow holds its own Approved Authority authorization (basis OrganizationOffboarding).
        w.Authority.Authorizations[operation] = new AuthorityRetentionPurgeAuthorization(operation, C16RetentionWorld.Organization, RetentionDispositionBases.OrganizationOffboarding, "Approved", new string('a', 64),
            C16RetentionWorld.Owner, DateTimeOffset.UtcNow, C16RetentionWorld.SecurityAdministrator, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
        var result = await ((IRetentionDispositionService)w.Engine).DisposeAsync(new RetentionDispositionRequest(C16RetentionWorld.Organization, operation, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, C16RetentionWorld.Owner), Ct);

        Assert.True(result.IsComplete);
        Assert.Equal("Deleted", archived.RecordStatus); // no retention period applies under offboarding
        Assert.Equal("Archived", held.RecordStatus);
        var records = result.Categories.Single(c => c.CategoryName == RetentionCategories.ArchivedRecords);
        Assert.Equal((1, 1), (records.DeletedCount, records.RetainedByLegalHoldCount));
        Assert.True(result.Categories.Single(c => c.CategoryName == RetentionCategories.ImmutableSecurityEvidence).RetainedByImmutableAuditPolicyCount > 0);
    }
}
