using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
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
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), new PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Litigation matter 2026-114", true), Ct);

        await w.Worker.StepAsync("test", Ct);

        Assert.Equal(("Archived", 5), (held.RecordStatus, held.ContentRowCount));
        Assert.DoesNotContain(held.FormRecordId, w.Authority.PurgedRecords); // the Authority refused it from its own hold
        Assert.Equal("Deleted", other.RecordStatus);
        Assert.Equal(RetentionDispositionOutcomes.RetainedByLegalHold, w.Store.Items.Single(i => i.DisposedEntityId == held.FormRecordId).DispositionOutcomeName);

        // An organization-wide hold blocks everything in a later run.
        var w2 = new C16RetentionWorld();
        await w2.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var record = w2.AddArchivedRecord(ageDays: 40);
        await w2.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);
        await w2.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new PlaceLegalHoldRequest("Organization", null, null, "Regulatory inquiry, all records", true), Ct);
        await w2.Worker.StepAsync("test", Ct);
        Assert.Equal("Archived", record.RecordStatus);
        Assert.Empty(w2.Authority.PurgedRecords);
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
        Assert.Equal((RetentionDispositionOutcomes.ExceptionRequiresManualReview, AuthorityRetentionErrorCodes.RecordQuarantined), (review.DispositionOutcomeName, review.DispositionReasonCode));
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
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Matter retained past offboarding", true), Ct);
        var operation = Guid.CreateVersion7();
        // The offboarding flow holds its own Approved Authority authorization (basis OrganizationOffboarding).
        w.Authority.Authorizations[operation] = new AuthorityRetentionPurgeAuthorization(operation, C16RetentionWorld.Organization, RetentionDispositionBases.OrganizationOffboarding, "Approved", new string('a', 64),
            C16RetentionWorld.Owner, DateTimeOffset.UtcNow, C16RetentionWorld.SecurityAdministrator, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), "Organization", null, RetentionCategories.Configurable.ToList(), []);
        var result = await ((IRetentionDispositionService)w.Engine).DisposeAsync(new RetentionDispositionRequest(C16RetentionWorld.Organization, operation, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, C16RetentionWorld.Owner), Ct);

        Assert.True(result.IsComplete);
        Assert.Equal("Deleted", archived.RecordStatus); // no retention period applies under offboarding
        Assert.Equal("Archived", held.RecordStatus);
        var records = result.Categories.Single(c => c.CategoryName == RetentionCategories.ArchivedRecords);
        Assert.Equal((1, 1), (records.DeletedCount, records.RetainedByLegalHoldCount));
        Assert.True(result.Categories.Single(c => c.CategoryName == RetentionCategories.ImmutableSecurityEvidence).RetainedByImmutableAuditPolicyCount > 0);
    }

    [Fact]
    public async Task TheAuthorityRefusesForgedBusinessCandidatesFromItsOwnFacts()
    {
        // C16-AIR-01: the business store says every record is an old archived record of the approved form; the Authority's own facts disagree.
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var legitimate = w.AddArchivedRecord(ageDays: 40);
        var otherForm = w.AddArchivedRecord(ageDays: 40);
        w.Authority.Records[otherForm.FormRecordId] = w.Authority.Records[otherForm.FormRecordId] with { FormDefinitionId = Guid.CreateVersion7() }; // planted into the form
        var live = w.AddArchivedRecord(ageDays: 40);
        w.Authority.Records[live.FormRecordId] = w.Authority.Records[live.FormRecordId] with { HeaderStatus = "Draft" }; // business status forged to Archived
        var young = w.AddArchivedRecord(ageDays: 40);
        w.Authority.Records[young.FormRecordId] = w.Authority.Records[young.FormRecordId] with { HeadCommittedOn = w.Clock.GetUtcNow().AddDays(-2) }; // business date backdated
        var held = w.AddArchivedRecord(ageDays: 40);
        var proposal = await w.Handlers.ProposeAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner),
            new ProposeRetentionPurgeRequest("Form", C16RetentionWorld.Form, [RetentionCategories.ArchivedRecords], "Retention review of archived records"), Ct);
        await w.Handlers.DecideAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), proposal.RetentionPurgeProposalId, new DecideRetentionPurgeRequest(true, null, true), Ct);
        // A hold placed after approval, whose business projection a hostile writer then deletes: the Authority still holds it.
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), new PlaceLegalHoldRequest("Record", null, held.FormRecordId, "Litigation matter 2026-115", true), Ct);
        w.Store.Holds.Clear();

        await w.Worker.StepAsync("test", Ct);

        Assert.Equal(new HashSet<Guid> { legitimate.FormRecordId }, w.Authority.PurgedRecords);
        Assert.Equal("Deleted", legitimate.RecordStatus);
        foreach (var (record, outcome, code) in new[]
                 {
                     (otherForm, RetentionDispositionOutcomes.ExceptionRequiresManualReview, (string?)AuthorityRetentionErrorCodes.OutOfScope),
                     (live, RetentionDispositionOutcomes.ExceptionRequiresManualReview, AuthorityRetentionErrorCodes.NotEligible),
                     (young, RetentionDispositionOutcomes.ExceptionRequiresManualReview, AuthorityRetentionErrorCodes.NotEligible),
                     (held, RetentionDispositionOutcomes.RetainedByLegalHold, null),
                 })
        {
            Assert.Equal(("Archived", 5), (record.RecordStatus, record.ContentRowCount)); // nothing deleted in the business database either
            var item = w.Store.Items.Single(i => i.DisposedEntityId == record.FormRecordId);
            Assert.Equal((outcome, code), (item.DispositionOutcomeName, item.DispositionReasonCode));
        }
    }

    [Fact]
    public async Task LegalHoldsAreAuthorityHeldAndNeedStepUp()
    {
        var w = new C16RetentionWorld();
        var record = w.AddArchivedRecord(ageDays: 40);
        await Assert.ThrowsAsync<AuthorityClientException>(() => w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner),
            new PlaceLegalHoldRequest("Record", null, record.FormRecordId, "Litigation matter 2026-116"), Ct));
        Assert.Empty(w.Store.Holds); // no business row without the Authority hold
        Assert.Empty(w.Authority.Holds);

        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new PlaceLegalHoldRequest("Record", null, record.FormRecordId, "Litigation matter 2026-116", true), Ct);
        var hold = Assert.Single(w.Store.Holds);
        Assert.Equal(hold.LegalHoldId, Assert.Single(w.Authority.Holds).RetentionLegalHoldId); // the business row projects the Authority hold
        await w.Handlers.ReleaseHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), hold.LegalHoldId, new ReleaseLegalHoldRequest("Matter closed by counsel", hold.HoldRevision, true), Ct);
        Assert.Equal("Released", Assert.Single(w.Authority.Holds).HoldStatusName);
    }

    [Fact]
    public async Task TheAuthorizationBasisMustBeTheRunBasis()
    {
        // C16-AIR-07: an approved retention-policy authorization cannot drive an organization-offboarding disposal.
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var record = w.AddArchivedRecord(ageDays: 1);
        var operation = await w.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ((IRetentionDispositionService)w.Engine).DisposeAsync(
            new RetentionDispositionRequest(C16RetentionWorld.Organization, operation, RetentionDispositionBases.OrganizationOffboarding, RetentionDispositionScopes.Organization, null, null, null, C16RetentionWorld.Owner), Ct));
        Assert.Empty(w.Authority.PurgeCalls);
        Assert.Equal("Archived", record.RecordStatus);
    }

    [Fact]
    public async Task ABusinessDisposalFailureIsRetriedThenSentToManualReview()
    {
        // C16-AIR-08: the Authority purge committed, the business deletion fails; bounded retries, then manual review (never an endless re-lease).
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var record = w.AddArchivedRecord(ageDays: 40);
        w.Store.FailingDeletes.Add(record.FormRecordId);
        var operation = await w.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);
        var request = new RetentionDispositionRequest(C16RetentionWorld.Organization, operation, RetentionDispositionBases.RetentionPolicy, RetentionDispositionScopes.Organization, null, null, null, null);

        var first = await w.Engine.DisposeAsync(request, Ct);
        Assert.False(first.IsComplete);
        Assert.Empty(w.Store.Items);
        Assert.Contains(record.FormRecordId, w.Authority.PurgedRecords);

        // C16-AIR-R08: counted per item. A run's many leases do not count; the item's own failures do.
        w.Store.Runs.Single().RunAttemptCount = 100;
        for (var attempt = 2; attempt < w.Options.MaximumItemAttempts; attempt++)
        {
            Assert.False((await w.Engine.DisposeAsync(request, Ct)).IsComplete);
            Assert.Empty(w.Store.Items);
        }

        var last = await w.Engine.DisposeAsync(request, Ct);
        Assert.True(last.IsComplete);
        Assert.Equal(w.Options.MaximumItemAttempts, w.Store.ItemFailures.Values.Single());
        var item = Assert.Single(w.Store.Items);
        Assert.Equal((RetentionDispositionOutcomes.ExceptionRequiresManualReview, "BUSINESS_DISPOSAL_FAILED"), (item.DispositionOutcomeName, item.DispositionReasonCode));
    }

    [Fact]
    public async Task ACurrentAttachmentVersionIsNeverDisposedEvenWhenTheBusinessRowSaysSuperseded()
    {
        // C16-AIR-02: the business "current" flag is forged; the Authority refuses a version of the current head and the ciphertext stays.
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.SoftDeletedAttachmentVersions, 30);
        var record = w.AddArchivedRecord(ageDays: 40);
        var version = w.Store.Versions.Single(v => v.FormRecordId == record.FormRecordId);
        var index = w.Store.Versions.IndexOf(version);
        w.Store.Versions[index] = version with { Current = false };
        await w.ProposeAndApproveAsync(RetentionCategories.SoftDeletedAttachmentVersions);

        await w.Worker.StepAsync("test", Ct);

        Assert.Contains(version.StorageObjectKey, w.Storage.Objects);
        Assert.Empty(w.Authority.DisposedVersions);
        var item = w.Store.Items.Single(i => i.DisposedEntityId == version.FileAttachmentVersionId);
        Assert.Equal((RetentionDispositionOutcomes.ExceptionRequiresManualReview, AuthorityRetentionErrorCodes.NotEligible), (item.DispositionOutcomeName, item.DispositionReasonCode));

        // A version that really left the head is disposed and recorded by the Authority before its ciphertext is deleted.
        var w2 = new C16RetentionWorld();
        await w2.SetPolicyAsync(RetentionCategories.SoftDeletedAttachmentVersions, 30);
        var record2 = w2.AddArchivedRecord(ageDays: 40);
        var old = w2.Store.Versions.Single(v => v.FormRecordId == record2.FormRecordId);
        w2.Store.Versions[w2.Store.Versions.IndexOf(old)] = old with { Current = false };
        w2.Authority.CurrentVersions.Remove((old.FileAttachmentId, 1));
        await w2.ProposeAndApproveAsync(RetentionCategories.SoftDeletedAttachmentVersions);
        await w2.Worker.StepAsync("test", Ct);
        Assert.Contains((old.FileAttachmentId, 1), w2.Authority.DisposedVersions);
        Assert.DoesNotContain(old.StorageObjectKey, w2.Storage.Objects);
    }

    [Fact]
    public async Task OnlyObjectKeysTheAuthorityVerifiedAreDeletedAndARepointedKeyIsNever()
    {
        // C16-AIR-R01: a business writer repoints a superseded version's key at another record's current document; the worker deletes only
        // keys the Authority verified against the rows it accepted (and only inside the record's key space).
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.SoftDeletedAttachmentVersions, 30);
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var victim = w.AddArchivedRecord(ageDays: 1); // not eligible itself
        var victimKey = w.Store.Versions.Single(v => v.FormRecordId == victim.FormRecordId).StorageObjectKey;
        var record = w.AddArchivedRecord(ageDays: 40);
        var old = w.Store.Versions.Single(v => v.FormRecordId == record.FormRecordId);
        w.Authority.CurrentVersions.Remove((old.FileAttachmentId, 1)); // it really left the record
        w.Store.Versions[w.Store.Versions.IndexOf(old)] = old with { Current = false, StorageObjectKey = victimKey }; // the tampered business row
        // A planted extra version row on the record pointing at the victim's object (never accepted by the Authority).
        w.Store.Versions.Add(new MemoryRetentionStore.VersionRow(Guid.CreateVersion7(), record.FormRecordId, record.TenantId, victimKey, Current: true, record.ModifiedOn)
        {
            FileAttachmentId = Guid.CreateVersion7(), VersionNumber = 1,
        });
        await w.ProposeAndApproveAsync(RetentionCategories.SoftDeletedAttachmentVersions, RetentionCategories.ArchivedRecords);

        await w.Worker.StepAsync("test", Ct);

        Assert.Contains(victimKey, w.Storage.Objects); // the victim's ciphertext is untouched
        Assert.Empty(w.Authority.DisposedVersions);    // the repointed row is not the accepted row: refused
        Assert.Equal("Deleted", record.RecordStatus);  // the record itself was purged
        Assert.Contains(old.StorageObjectKey, w.Storage.Objects); // its real object is never deleted on the strength of a forged row (an orphan, kept)
        var refusedVersion = w.Store.Items.Single(i => i.DisposedEntityId == old.FileAttachmentVersionId);
        Assert.Equal((RetentionDispositionOutcomes.ExceptionRequiresManualReview, AuthorityRetentionErrorCodes.NotEligible), (refusedVersion.DispositionOutcomeName, refusedVersion.DispositionReasonCode));
        Assert.Equal(("Archived", 5), (victim.RecordStatus, victim.ContentRowCount));
        // C16-AIR2-N01: the purged record's item counts the key outside its key space that was kept (never followed).
        Assert.Equal(RetentionObjectKeys.UnverifiedObjectsReason(0, 1), w.Store.Items.Single(i => i.DisposedEntityId == record.FormRecordId).DispositionReasonCode);
        Assert.True(RetentionObjectKeys.IsVersionKey(victimKey, victim.TenantId, victim.FormRecordId, w.Store.Versions.Single(v => v.FormRecordId == victim.FormRecordId).FileAttachmentId, 1));
        Assert.False(RetentionObjectKeys.IsRecordKey(victimKey, record.TenantId, record.FormRecordId));
    }

    [Fact]
    public async Task AnApproverDecidesTheScopeTheAuthorityHoldsAndAMismatchIsRefused()
    {
        // C16-AIR-R04: the approval screen reads the Authority-held scope; when it differs from the proposal, approval is refused.
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        w.AddArchivedRecord(ageDays: 40);
        var proposal = await w.Handlers.ProposeAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner),
            new ProposeRetentionPurgeRequest("Form", C16RetentionWorld.Form, [RetentionCategories.ArchivedRecords], "Retention review of archived records"), Ct);
        var scope = await w.Handlers.GetAuthorityScopeAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), proposal.RetentionPurgeProposalId, Ct);
        Assert.Equal(("Form", C16RetentionWorld.Form, true), (scope.ScopeKind, scope.FormDefinitionId, scope.MatchesProposal));
        Assert.Equal([RetentionCategories.ArchivedRecords], scope.Cutoffs.Select(c => c.CategoryName));

        w.Authority.HeldScopeDiffers = true; // a compromised proposer sent the Authority a wider scope than the proposal row shows
        Assert.False((await w.Handlers.GetAuthorityScopeAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), proposal.RetentionPurgeProposalId, Ct)).MatchesProposal);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => w.Handlers.DecideAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), proposal.RetentionPurgeProposalId,
            new DecideRetentionPurgeRequest(true, null, true), Ct));
        Assert.Equal((RetentionProblemCodes.ScopeMismatch, 409), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Equal("Proposed", w.Authority.Authorizations[proposal.RetentionPurgeProposalId].AuthorizationStatus);
        Assert.Empty(w.Store.Runs);
    }

    [Fact]
    public async Task HoldsAreListedFromTheAuthorityEvenWithoutTheirBusinessCopyAndCanBeReleased()
    {
        // C16-AIR-R07: the business row is only a display copy; a hold whose copy is missing is still shown (and still blocks) and can be released.
        var w = new C16RetentionWorld();
        var record = w.AddArchivedRecord(ageDays: 40);
        await w.Handlers.PlaceHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), new PlaceLegalHoldRequest("Record", null, record.FormRecordId, "Litigation matter 2026-117", true), Ct);
        w.Store.Holds.Clear();

        var hold = Assert.Single((await w.Handlers.GetOverviewAsync(C16RetentionWorld.Context(C16RetentionWorld.Owner), Ct)).Holds);
        Assert.Equal(("Active", true, record.FormRecordId), (hold.HoldStatusName, hold.BusinessDetailsMissing, hold.FormRecordId));

        var released = await w.Handlers.ReleaseHoldAsync(C16RetentionWorld.Context(C16RetentionWorld.SecurityAdministrator), hold.LegalHoldId, new ReleaseLegalHoldRequest("Matter closed by counsel", hold.HoldRevision, true), Ct);
        Assert.Equal("Released", released.HoldStatusName);
        Assert.Equal("Released", Assert.Single(w.Authority.Holds).HoldStatusName);
    }

    [Fact]
    public async Task APurgeDeletesEveryObjectInTheRecordsKeySpaceAndCountsTheUnverifiedOnes()
    {
        // C16-AIR2-N01: an upload processed but never saved (a row the Authority never accepted) has its object deleted with the record, and the
        // item says so instead of a bare Deleted.
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var record = w.AddArchivedRecord(ageDays: 40);
        var accepted = w.Store.Versions.Single(v => v.FormRecordId == record.FormRecordId).StorageObjectKey;
        var attachment = Guid.CreateVersion7();
        var abandoned = $"documents/{record.TenantId:N}/{record.FormRecordId:N}/{attachment:N}/v1-{Guid.CreateVersion7():N}";
        w.Store.Versions.Add(new MemoryRetentionStore.VersionRow(Guid.CreateVersion7(), record.FormRecordId, record.TenantId, abandoned, Current: false, record.ModifiedOn) { FileAttachmentId = attachment, VersionNumber = 1 });
        w.Storage.Objects.Add(abandoned);
        await w.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);

        await w.Worker.StepAsync("test", Ct);

        Assert.DoesNotContain(accepted, w.Storage.Objects);
        Assert.DoesNotContain(abandoned, w.Storage.Objects);
        var item = w.Store.Items.Single(i => i.DisposedEntityId == record.FormRecordId);
        Assert.Equal((RetentionDispositionOutcomes.Deleted, RetentionObjectKeys.UnverifiedObjectsReason(1, 0)), (item.DispositionOutcomeName, item.DispositionReasonCode));
        // A fully verified purge stays a bare Deleted.
        var w2 = new C16RetentionWorld();
        await w2.SetPolicyAsync(RetentionCategories.ArchivedRecords, 30);
        var clean = w2.AddArchivedRecord(ageDays: 40);
        await w2.ProposeAndApproveAsync(RetentionCategories.ArchivedRecords);
        await w2.Worker.StepAsync("test", Ct);
        Assert.Null(w2.Store.Items.Single(i => i.DisposedEntityId == clean.FormRecordId).DispositionReasonCode);
    }

    [Fact]
    public async Task AnAcceptedVersionKeyOutsideTheVersionsKeySpaceIsNeitherDisposedNorDeleted()
    {
        // C16-AIR2-N03: the Authority refuses before recording the disposal, so no "disposed by retention" is ever claimed for a kept object.
        var w = new C16RetentionWorld();
        await w.SetPolicyAsync(RetentionCategories.SoftDeletedAttachmentVersions, 30);
        var record = w.AddArchivedRecord(ageDays: 40);
        var version = w.Store.Versions.Single(v => v.FormRecordId == record.FormRecordId);
        var foreign = $"documents/{record.TenantId:N}/{Guid.CreateVersion7():N}/{version.FileAttachmentId:N}/v1-x";
        var odd = version with { Current = false, StorageObjectKey = foreign };
        w.Store.Versions[w.Store.Versions.IndexOf(version)] = odd;
        w.Authority.CurrentVersions.Remove((version.FileAttachmentId, 1));
        w.Authority.AcceptedVersionRows[(version.FileAttachmentId, 1)] = MemoryRetentionStore.FakeRow(odd); // accepted with an unusual key
        w.Storage.Objects.Add(foreign);
        await w.ProposeAndApproveAsync(RetentionCategories.SoftDeletedAttachmentVersions);

        await w.Worker.StepAsync("test", Ct);

        Assert.Empty(w.Authority.DisposedVersions);
        Assert.Contains(foreign, w.Storage.Objects);
        var item = w.Store.Items.Single(i => i.DisposedEntityId == version.FileAttachmentVersionId);
        Assert.Equal((RetentionDispositionOutcomes.ExceptionRequiresManualReview, AuthorityRetentionErrorCodes.NotEligible), (item.DispositionOutcomeName, item.DispositionReasonCode));
    }
}
