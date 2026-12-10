using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Application.Features.SearchAccess;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Retention;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 (OD-AI-9, G16, DR-C7-4; C16-AIR-01..03): the Authority side of retention purges. The two-person authorization holds its
/// approved scope (categories, form, cut-offs) itself; every disposition is decided from Authority facts only — the registry, Authority-held
/// legal holds (whenever placed), the verified signed header status, the Authority's commit times and the field's recorded protection upgrade.
/// A forged business candidate (outside the scope, held, or not eligible) is refused. A purged record reads as purged, never as tampering.
/// </summary>
public sealed class RetentionPurgeTests
{
    private const string StepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence;
    private static readonly string Digest = new('a', 64);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (RetentionPurgeService Service, ContentHistoryTests.Harness Harness) Create(ContentHistoryTests.Harness h)
    {
        // Owner: Organization Owner; Reader: Security Administrator (both may propose and decide, never their own proposal).
        h.SpiceDbControl.Allowed.Add(("manage_configuration", h.Owner.ToString("D")));
        h.SpiceDbControl.Allowed.Add(("administer_security", h.Reader.ToString("D")));
        var permissions = new PermissionCheckService(h.Store, TestProjection.Verifier(h.Store, (ISpiceDbProjection)(object)h.SpiceDbControl));
        var gate = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");
        return (new RetentionPurgeService(h.Store, permissions, gate, ContentRevisionCoordinator.WithoutIndex, h.Service, TimeProvider.System, new AuthorityOffboardingExportEvidence(new OrganizationOffboardingTests.TestRetainedVersions(() => false))), h);
    }

    private static async Task<ContentHistoryTests.Harness> ArchivedAsync(int revisions)
    {
        var h = new ContentHistoryTests.Harness();
        for (var i = 1; i <= revisions; i++)
        {
            h.HeaderStatus = i == revisions ? "Archived" : "Draft";
            await h.WriteAsync("value " + i);
        }

        return h;
    }

    private static ProposeRetentionPurgeRequest Proposal(ContentHistoryTests.Harness h, Guid id, string category, DateTimeOffset cutoff, Guid? form = null) =>
        new(h.Org, id, RetentionDispositionBasisNames.RetentionPolicy, Digest, form is null ? RetentionScopeKinds.Organization : RetentionScopeKinds.Form, form, [category],
            [new RetentionCategoryCutoff(category, cutoff)]);

    private static async Task<Guid> ApprovedAsync(RetentionPurgeService service, ContentHistoryTests.Harness h, string category, DateTimeOffset? cutoff = null, Guid? form = null)
    {
        var id = Guid.CreateVersion7();
        await service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Owner), Proposal(h, id, category, cutoff ?? DateTimeOffset.UtcNow.AddDays(1), form), Guid.CreateVersion7(), Ct);
        await service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp, Shown(h, id, category, cutoff ?? DateTimeOffset.MinValue, form, service)), Guid.CreateVersion7(), Ct);
        return id;
    }

    /// <summary>C16-AIR-R04: the scope the approver is shown (the Authority-held one, as the approval screen reads it).</summary>
    private static RetentionApprovedScope Shown(ContentHistoryTests.Harness h, Guid id, string category, DateTimeOffset cutoff, Guid? form, RetentionPurgeService service)
    {
        var held = service.GetAsync(h.Org, id, CancellationToken.None).GetAwaiter().GetResult();
        return new RetentionApprovedScope(held.ScopeKind, held.FormDefinitionId, held.CategoryNames, held.Cutoffs);
    }

    private static PurgeRecordContentRequest Purge(ContentHistoryTests.Harness h, string category = RetentionAuthorizedCategories.ArchivedRecords) =>
        new(h.Org, h.Record, category, h.Head.CommittedOperationId!.Value, h.Snapshots[h.Head.CommittedContentRevision]);

    [Fact]
    public async Task TheProposerCannotApproveTheScopeIsHeldByTheAuthorityAndOnlyAnApprovedAuthorizationDisposes()
    {
        var (service, h) = Create(await ArchivedAsync(1));
        var id = Guid.CreateVersion7();
        var proposed = await service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Owner), Proposal(h, id, RetentionAuthorizedCategories.ArchivedRecords, DateTimeOffset.UtcNow.AddDays(1)), Guid.CreateVersion7(), Ct);
        Assert.Equal(RetentionPurgeAuthorizationStates.Proposed, proposed.AuthorizationStatus);
        Assert.Equal([RetentionAuthorizedCategories.ArchivedRecords], proposed.CategoryNames);

        var self = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Owner), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp), Guid.CreateVersion7(), Ct));
        Assert.Equal((RetentionErrorCodes.SelfApprovalRefused, 403), (self.ErrorCode, self.HttpStatusCode));
        var early = await Assert.ThrowsAsync<AuthorityException>(() => service.PurgeRecordContentAsync(id, Purge(h), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, early.ErrorCode);
        var noStepUp = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve), Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, noStepUp.ErrorCode);
        // C16-AIR-R04: an approval names the scope the approver saw; none, or a different one (here: another form), is refused.
        var unshown = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp), Guid.CreateVersion7(), Ct));
        Assert.Equal((RetentionErrorCodes.ScopeMismatch, 409), (unshown.ErrorCode, unshown.HttpStatusCode));
        var shown = Shown(h, id, RetentionAuthorizedCategories.ArchivedRecords, DateTimeOffset.MinValue, null, service);
        var other = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id,
            new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp, shown with { ScopeKind = RetentionScopeKinds.Form, FormDefinitionId = Guid.CreateVersion7() }), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.ScopeMismatch, other.ErrorCode);
        var later = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id,
            new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp, shown with { Cutoffs = [new RetentionCategoryCutoff(RetentionAuthorizedCategories.ArchivedRecords, shown.Cutoffs[0].CutoffOn.AddDays(1))] }), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.ScopeMismatch, later.ErrorCode);
        var approved = await service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp, shown), Guid.CreateVersion7(), Ct);
        Assert.Equal((RetentionPurgeAuthorizationStates.Approved, h.Reader), (approved.AuthorizationStatus, approved.DecidedByAuthorityUserId));

        // A retention-policy proposal without a cut-off for each category is refused; a user without either role cannot propose.
        var noCutoff = await Assert.ThrowsAsync<AuthorityException>(() => service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Owner),
            new ProposeRetentionPurgeRequest(h.Org, Guid.CreateVersion7(), RetentionDispositionBasisNames.RetentionPolicy, Digest, RetentionScopeKinds.Organization, null, [RetentionAuthorizedCategories.ArchivedRecords], []),
            Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, noCutoff.ErrorCode);
        h.SpiceDbControl.Allowed.Remove(("administer_security", h.Reader.ToString("D")));
        var denied = await Assert.ThrowsAsync<AuthorityException>(() => service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Reader), Proposal(h, Guid.CreateVersion7(), RetentionAuthorizedCategories.ArchivedRecords, DateTimeOffset.UtcNow), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.PermissionRequired, denied.ErrorCode);
    }

    [Fact]
    public async Task APurgedRecordReadsAsPurgedNotAsTamperingAndAcceptsNoContent()
    {
        var (service, h) = Create(await ArchivedAsync(2));
        var id = await ApprovedAsync(service, h, RetentionAuthorizedCategories.ArchivedRecords);
        var contentRevision = h.State.ContentIntegrityRevision;

        // C16-AIR-R01: attachment-version rows the Authority never accepted (here: a value row, and bytes that are not a row) yield no object key.
        var notAttachments = new[] { h.Snapshots[2].First(i => i.ItemKind == ManifestItemKind.FieldValue).CanonicalBytesBase64, Convert.ToBase64String("documents/x/y"u8.ToArray()) };
        var purged = await service.PurgeRecordContentAsync(id, Purge(h) with { AttachmentVersionRowsBase64 = notAttachments }, Guid.CreateVersion7(), Ct);
        Assert.False(purged.AlreadyPurged);
        Assert.Equal((0, 2), (purged.VerifiedStorageObjectKeys?.Count ?? 0, purged.UnverifiedAttachmentRowCount));
        Assert.NotNull(h.Head.ContentHeadPurgedOn);
        Assert.Equal(contentRevision + 1, h.State.ContentIntegrityRevision);
        var journaled = Assert.Single(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.RecordContentPurgedKind);
        Assert.Contains(h.Record.ToString("D"), journaled.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(SearchAccessJournalVerifier.ContentEventKinds, k => k == RetentionPurgeService.RecordContentPurgedKind);

        var verification = await h.Service.VerifyProjectionAsync(ContentHistoryTests.Harness.Actor(h.Owner), new VerifyRecordProjectionRequest(h.Org, h.Record, RequestedAction.Read, []), Guid.CreateVersion7(), Ct);
        Assert.Equal((false, RetentionErrorCodes.RecordPurged), (verification.Verified, verification.FailureReasonCode));
        Assert.False(h.Head.ContentHeadQuarantined);
        Assert.DoesNotContain(h.Store.Journal, j => j.JournalEventKind == "IntegrityVerificationFailed");
        Assert.Equal(RetentionErrorCodes.RecordPurged, (await Assert.ThrowsAsync<AuthorityException>(() => h.Service.GetHeadAsync(ContentHistoryTests.Harness.Actor(h.Owner), h.Org, h.Record, null, Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(RetentionErrorCodes.RecordPurged, (await Assert.ThrowsAsync<AuthorityException>(() => h.HistoryAsync(h.Owner))).ErrorCode);
        Assert.Equal(RetentionErrorCodes.RecordPurged, (await Assert.ThrowsAsync<AuthorityException>(() => h.WriteAsync("a write after the purge"))).ErrorCode);
        Assert.NotEqual(RetentionErrorCodes.RecordPurged, (await Assert.ThrowsAsync<AuthorityException>(() => h.Service.GetHeadAsync(ContentHistoryTests.Harness.Actor(Guid.CreateVersion7()), h.Org, h.Record, null, Guid.CreateVersion7(), Ct))).ErrorCode);

        Assert.True((await service.PurgeRecordContentAsync(id, Purge(h), Guid.CreateVersion7(), Ct)).AlreadyPurged);
        Assert.Single(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.RecordContentPurgedKind);
    }

    [Fact]
    public async Task ForgedBusinessCandidatesOutsideTheScopeOrNotEligibleAreRefused()
    {
        // Not archived (the signed header says Draft): a business row claiming "Archived" changes nothing.
        var (service, draft) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(1));
        var id = await ApprovedAsync(service, draft, RetentionAuthorizedCategories.ArchivedRecords);
        Assert.Equal(RetentionErrorCodes.NotEligible, (await Assert.ThrowsAsync<AuthorityException>(() => service.PurgeRecordContentAsync(id, Purge(draft), Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Null(draft.Head.ContentHeadPurgedOn);

        // Archived after the approved cut-off.
        var (late, h) = Create(await ArchivedAsync(1));
        var past = await ApprovedAsync(late, h, RetentionAuthorizedCategories.ArchivedRecords, DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Equal(RetentionErrorCodes.NotEligible, (await Assert.ThrowsAsync<AuthorityException>(() => late.PurgeRecordContentAsync(past, Purge(h), Guid.CreateVersion7(), Ct))).ErrorCode);

        // A category the authorization does not name, and a form outside the approved scope.
        var accessRequests = await ApprovedAsync(late, h, RetentionAuthorizedCategories.ResolvedAccessRequests);
        Assert.Equal(RetentionErrorCodes.OutOfScope, (await Assert.ThrowsAsync<AuthorityException>(() => late.PurgeRecordContentAsync(accessRequests, Purge(h), Guid.CreateVersion7(), Ct))).ErrorCode);
        var otherForm = Guid.CreateVersion7();
        h.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = h.Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = otherForm });
        var formScoped = await ApprovedAsync(late, h, RetentionAuthorizedCategories.ArchivedRecords, form: otherForm);
        Assert.Equal(RetentionErrorCodes.OutOfScope, (await Assert.ThrowsAsync<AuthorityException>(() => late.PurgeRecordContentAsync(formScoped, Purge(h), Guid.CreateVersion7(), Ct))).ErrorCode);

        // Rows that are not the accepted head (a forged, partial set) quarantine the record instead of purging it.
        var valid = await ApprovedAsync(late, h, RetentionAuthorizedCategories.ArchivedRecords);
        var forged = Purge(h) with { ObservedItems = h.Snapshots[1].Take(1).ToList() };
        Assert.Equal(RetentionErrorCodes.RecordQuarantined, (await Assert.ThrowsAsync<AuthorityException>(() => late.PurgeRecordContentAsync(valid, forged, Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.True(h.Head.ContentHeadQuarantined);
        Assert.Null(h.Head.ContentHeadPurgedOn);
    }

    [Fact]
    public async Task AnAuthorityHeldLegalHoldPlacedAfterApprovalBlocksTheDisposition()
    {
        var (service, h) = Create(await ArchivedAsync(1));
        var id = await ApprovedAsync(service, h, RetentionAuthorizedCategories.ArchivedRecords);
        var noStepUp = await Assert.ThrowsAsync<AuthorityException>(() => service.PlaceLegalHoldAsync(ContentHistoryTests.Harness.Actor(h.Reader),
            new PlaceRetentionLegalHoldRequest(h.Org, Guid.CreateVersion7(), RetentionLegalHoldScopes.Record, null, h.Record), Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, noStepUp.ErrorCode);
        h.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = h.Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = ContributorWriteFixtures.Ids.Form });
        var hold = await service.PlaceLegalHoldAsync(ContentHistoryTests.Harness.Actor(h.Reader),
            new PlaceRetentionLegalHoldRequest(h.Org, Guid.CreateVersion7(), RetentionLegalHoldScopes.Form, ContributorWriteFixtures.Ids.Form, null, StepUp), Guid.CreateVersion7(), Ct);
        Assert.Contains(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.LegalHoldPlacedKind);

        var held = await Assert.ThrowsAsync<AuthorityException>(() => service.PurgeRecordContentAsync(id, Purge(h), Guid.CreateVersion7(), Ct));
        Assert.Equal((RetentionErrorCodes.LegalHoldActive, 409), (held.ErrorCode, held.HttpStatusCode));
        Assert.Null(h.Head.ContentHeadPurgedOn);

        // Released (step-up, journaled): the same approved authorization disposes the record.
        await service.ReleaseLegalHoldAsync(ContentHistoryTests.Harness.Actor(h.Owner), hold.RetentionLegalHoldId, new ReleaseRetentionLegalHoldRequest(h.Org, StepUp), Guid.CreateVersion7(), Ct);
        Assert.Contains(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.LegalHoldReleasedKind);
        Assert.False((await service.PurgeRecordContentAsync(id, Purge(h), Guid.CreateVersion7(), Ct)).AlreadyPurged);
    }

    [Fact]
    public async Task AQuarantinedRecordIsNeverDisposedAutomatically()
    {
        var (service, h) = Create(await ArchivedAsync(1));
        var id = await ApprovedAsync(service, h, RetentionAuthorizedCategories.ArchivedRecords);
        h.Head.ContentHeadQuarantined = true;
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => service.PurgeRecordContentAsync(id, Purge(h), Guid.CreateVersion7(), Ct));
        Assert.Equal((RetentionErrorCodes.RecordQuarantined, 409), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Null(h.Head.ContentHeadPurgedOn);
    }

    [Fact]
    public async Task DisposedFieldHistoryExcusesOnlyRevisionsBeforeTheRecordedProtectionUpgrade()
    {
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(3));
        h.Store.AddFieldFormBindingForTest(new FieldFormBinding { OrganizationId = h.Org, FieldDefinitionId = h.Field, FormDefinitionId = ContributorWriteFixtures.Ids.Form });
        var id = await ApprovedAsync(service, h, RetentionAuthorizedCategories.PreEncryptionPlaintextHistory);

        // No Authority-recorded protection upgrade: nothing is disposed.
        Assert.Equal(RetentionErrorCodes.NotEligible, (await Assert.ThrowsAsync<AuthorityException>(() => service.DisposeFieldHistoryAsync(id, new DisposeFieldHistoryRequest(h.Org, h.Record, h.Field), Guid.CreateVersion7(), Ct))).ErrorCode);

        // The field was first upgraded between revisions 1 and 2: only revision 1 may lack the field's plaintext row (C16-AIR-03). The requirement
        // was re-published after revision 3 (a classification raise moves its registration time): the bound stays at the FIRST upgrade (C16-AIR-R02).
        var revision2 = h.Store.Commits.Single(c => c.FormRecordId == h.Record && c.CommittedContentRevision == 2).ManifestCommittedOn;
        var revision3 = h.Store.Commits.Single(c => c.FormRecordId == h.Record && c.CommittedContentRevision == 3).ManifestCommittedOn;
        h.Store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = h.Org, ResourceTypeName = ResourceTypeNames.FieldProtectionRequirement, ResourceEntityId = h.Field,
            ParentResourceEntityId = ContributorWriteFixtures.Ids.Form, ResourceRegisteredOn = revision3.AddTicks(1),
        });
        Assert.Equal(RetentionErrorCodes.NotEligible, (await Assert.ThrowsAsync<AuthorityException>(() => service.DisposeFieldHistoryAsync(id, new DisposeFieldHistoryRequest(h.Org, h.Record, h.Field), Guid.CreateVersion7(), Ct))).ErrorCode);
        h.Store.FieldProtectionFirstUpgrades.Add(new FieldProtectionFirstUpgrade
        {
            FieldProtectionFirstUpgradeId = Guid.CreateVersion7(), OrganizationId = h.Org, FieldDefinitionId = h.Field, FormDefinitionId = ContributorWriteFixtures.Ids.Form,
            FirstUpgradedOn = revision2.AddTicks(-1), FirstUpgradeSecurityCommandId = Guid.CreateVersion7(),
        });
        var disposed = await service.DisposeFieldHistoryAsync(id, new DisposeFieldHistoryRequest(h.Org, h.Record, h.Field), Guid.CreateVersion7(), Ct);
        Assert.Equal(2, disposed.DisposedBeforeContentRevision);
        Assert.Single(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.RecordFieldHistoryDisposedKind);

        var revision1 = await h.VerifyHistoricAsync(h.Owner, 1, h.Snapshots[1].Where(i => i.ItemKind != ManifestItemKind.FieldValue).ToList());
        Assert.True(revision1.Verified);
        var item = Assert.Single(revision1.RetentionDisposedItems!);
        Assert.Equal((ManifestItemKind.FieldValue, h.Item), (item.ItemKind, item.ItemId));
        Assert.Equal([h.Field], revision1.RetentionDisposedFieldDefinitionIds); // C16-AIR-04: a restore keeps this field's current value

        // Revision 2 was accepted after the upgrade: its missing row is tampering, not a disposition.
        var revision2Missing = await h.VerifyHistoricAsync(h.Owner, 2, h.Snapshots[2].Where(i => i.ItemKind != ManifestItemKind.FieldValue).ToList());
        Assert.Equal((false, "MISSING_ITEM"), (revision2Missing.Verified, revision2Missing.FailureReasonCode));
    }

    [Fact]
    public async Task AnAttachmentVersionNeverAcceptedIsNotDisposableAndNothingIsReportedDisposed()
    {
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(2));
        var id = await ApprovedAsync(service, h, RetentionAuthorizedCategories.SoftDeletedAttachmentVersions);
        var noRow = await Assert.ThrowsAsync<AuthorityException>(() => service.DisposeAttachmentVersionAsync(id, new DisposeAttachmentVersionRequest(h.Org, h.Record, Guid.CreateVersion7(), 1), Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, noRow.ErrorCode); // C16-AIR-R01: the version row is required
        var anyRow = h.Snapshots[2].First(i => i.ItemKind == ManifestItemKind.FieldValue).CanonicalBytesBase64; // a valid signed row, but not that accepted version
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => service.DisposeAttachmentVersionAsync(id, new DisposeAttachmentVersionRequest(h.Org, h.Record, Guid.CreateVersion7(), 1, anyRow), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.NotEligible, refused.ErrorCode);
        Assert.Empty(h.Store.RecordContentDispositions);
        var verification = await h.Service.VerifyProjectionAsync(ContentHistoryTests.Harness.Actor(h.Owner), new VerifyRecordProjectionRequest(h.Org, h.Record, RequestedAction.Read, h.Snapshots[2]), Guid.CreateVersion7(), Ct);
        Assert.Null(verification.RetentionDisposedAttachmentVersions); // nothing Authority-recorded: no document is "disposed"
    }

    [Fact]
    public async Task ADispositionNeverDecidesOnATruncatedHistory()
    {
        // C16-AIR-R09: an incomplete accepted history (a missing commit) is refused instead of scanned partially.
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(3));
        h.Store.AddFieldFormBindingForTest(new FieldFormBinding { OrganizationId = h.Org, FieldDefinitionId = h.Field, FormDefinitionId = ContributorWriteFixtures.Ids.Form });
        h.Store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = h.Org, ResourceTypeName = ResourceTypeNames.FieldProtectionRequirement, ResourceEntityId = h.Field,
            ParentResourceEntityId = ContributorWriteFixtures.Ids.Form, ResourceRegisteredOn = DateTimeOffset.UtcNow.AddDays(-1),
        });
        h.Store.FieldProtectionFirstUpgrades.Add(new FieldProtectionFirstUpgrade
        {
            FieldProtectionFirstUpgradeId = Guid.CreateVersion7(), OrganizationId = h.Org, FieldDefinitionId = h.Field, FirstUpgradedOn = DateTimeOffset.UtcNow.AddDays(-1), FirstUpgradeSecurityCommandId = Guid.CreateVersion7(),
        });
        var id = await ApprovedAsync(service, h, RetentionAuthorizedCategories.PreEncryptionPlaintextHistory);
        h.Store.Commits.RemoveAll(c => c.FormRecordId == h.Record && c.CommittedContentRevision == 2);

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => service.DisposeFieldHistoryAsync(id, new DisposeFieldHistoryRequest(h.Org, h.Record, h.Field), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.NotEligible, refused.ErrorCode);
        Assert.Empty(h.Store.RecordContentDispositions);
    }

    [Fact]
    public void AVersionDisposalIsRecordedOnlyForAKeyInTheVersionsOwnKeySpace()
    {
        // C16-AIR2-N03: checked before the disposal is journaled, so the Authority never records the disposal of an object the worker keeps.
        Guid org = Guid.CreateVersion7(), record = Guid.CreateVersion7(), attachment = Guid.CreateVersion7();
        var own = $"documents/{org:N}/{record:N}/{attachment:N}/v2-{Guid.CreateVersion7():N}";
        Assert.True(RetentionPurgeService.IsVersionObjectKey(own, org, record, attachment, 2));
        Assert.False(RetentionPurgeService.IsVersionObjectKey(own, org, record, attachment, 1));                    // another version
        Assert.False(RetentionPurgeService.IsVersionObjectKey($"documents/{org:N}/{record:N}/{attachment:N}/v20-x", org, record, attachment, 2)); // v2 vs v20
        Assert.False(RetentionPurgeService.IsVersionObjectKey(own, org, Guid.CreateVersion7(), attachment, 2));      // another record
        Assert.False(RetentionPurgeService.IsVersionObjectKey(own, Guid.CreateVersion7(), record, attachment, 2));   // another organization
        Assert.False(RetentionPurgeService.IsVersionObjectKey($"documents/{org:N}/{record:N}/{attachment:N}/v2-/../../other", org, record, attachment, 2));
        Assert.False(RetentionPurgeService.IsVersionObjectKey("exports/" + own, org, record, attachment, 2));
    }
}
