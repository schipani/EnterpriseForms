using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Application.Features.SearchAccess;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Retention;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 (OD-AI-9, G16, DR-C7-4): the Authority side of retention purges — the two-person authorization, the record purge transition
/// (a purged record reads as purged, never as an integrity failure, and accepts no content) and the disposed-field-history verification
/// (absent disposed rows are accepted only in earlier revisions; any present row is still verified; the head is never covered).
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
        return (new RetentionPurgeService(h.Store, permissions, gate, ContentRevisionCoordinator.WithoutIndex, TimeProvider.System), h);
    }

    private static async Task<Guid> ApprovedAsync(RetentionPurgeService service, ContentHistoryTests.Harness h)
    {
        var id = Guid.CreateVersion7();
        await service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Owner), new ProposeRetentionPurgeRequest(h.Org, id, RetentionDispositionBasisNames.RetentionPolicy, Digest), Guid.CreateVersion7(), Ct);
        await service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp), Guid.CreateVersion7(), Ct);
        return id;
    }

    [Fact]
    public async Task TheProposerCannotApproveAndOnlyAnApprovedAuthorizationDisposes()
    {
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(1));
        var id = Guid.CreateVersion7();
        var proposed = await service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Owner), new ProposeRetentionPurgeRequest(h.Org, id, RetentionDispositionBasisNames.RetentionPolicy, Digest), Guid.CreateVersion7(), Ct);
        Assert.Equal(RetentionPurgeAuthorizationStates.Proposed, proposed.AuthorizationStatus);

        // Two-person rule: the proposer's own approval is refused, with or without step-up.
        var self = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Owner), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp), Guid.CreateVersion7(), Ct));
        Assert.Equal((RetentionErrorCodes.SelfApprovalRefused, 403), (self.ErrorCode, self.HttpStatusCode));

        // Not yet approved: no disposition.
        var early = await Assert.ThrowsAsync<AuthorityException>(() => service.PurgeRecordContentAsync(id, new PurgeRecordContentRequest(h.Org, h.Record), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, early.ErrorCode);

        // A different administrator approves only with step-up.
        var noStepUp = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve), Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, noStepUp.ErrorCode);
        var approved = await service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Approve, StepUp), Guid.CreateVersion7(), Ct);
        Assert.Equal((RetentionPurgeAuthorizationStates.Approved, h.Reader), (approved.AuthorizationStatus, approved.DecidedByAuthorityUserId));

        // A decision is final.
        var reject = await Assert.ThrowsAsync<AuthorityException>(() => service.DecideAsync(ContentHistoryTests.Harness.Actor(h.Reader), id, new DecideRetentionPurgeRequest(h.Org, RetentionPurgeDecisions.Reject), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, reject.ErrorCode);

        // Another organization's id is not found; a user without either role cannot propose.
        h.SpiceDbControl.Allowed.Remove(("administer_security", h.Reader.ToString("D")));
        var denied = await Assert.ThrowsAsync<AuthorityException>(() => service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Reader), new ProposeRetentionPurgeRequest(h.Org, Guid.CreateVersion7(), RetentionDispositionBasisNames.RetentionPolicy, Digest), Guid.CreateVersion7(), Ct));
        Assert.Equal(RetentionErrorCodes.PermissionRequired, denied.ErrorCode);
    }

    [Fact]
    public async Task APurgedRecordReadsAsPurgedNotAsTamperingAndAcceptsNoContent()
    {
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(2));
        var id = await ApprovedAsync(service, h);
        var contentRevision = h.State.ContentIntegrityRevision;

        var purged = await service.PurgeRecordContentAsync(id, new PurgeRecordContentRequest(h.Org, h.Record), Guid.CreateVersion7(), Ct);
        Assert.False(purged.AlreadyPurged);
        Assert.NotNull(h.Head.ContentHeadPurgedOn);
        Assert.Equal(contentRevision + 1, h.State.ContentIntegrityRevision);
        var journaled = Assert.Single(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.RecordContentPurgedKind);
        Assert.Contains(h.Record.ToString("D"), journaled.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(SearchAccessJournalVerifier.ContentEventKinds, k => k == RetentionPurgeService.RecordContentPurgedKind);

        // The business rows are gone: verification reports purged, quarantines nothing and releases nothing.
        var verification = await h.Service.VerifyProjectionAsync(ContentHistoryTests.Harness.Actor(h.Owner), new VerifyRecordProjectionRequest(h.Org, h.Record, RequestedAction.Read, []), Guid.CreateVersion7(), Ct);
        Assert.Equal((false, RetentionErrorCodes.RecordPurged), (verification.Verified, verification.FailureReasonCode));
        Assert.Empty(verification.AuthorizedItems);
        Assert.False(h.Head.ContentHeadQuarantined);
        Assert.DoesNotContain(h.Store.Journal, j => j.JournalEventKind == "IntegrityVerificationFailed");

        var head = await Assert.ThrowsAsync<AuthorityException>(() => h.Service.GetHeadAsync(ContentHistoryTests.Harness.Actor(h.Owner), h.Org, h.Record, null, Guid.CreateVersion7(), Ct));
        Assert.Equal((RetentionErrorCodes.RecordPurged, 410), (head.ErrorCode, head.HttpStatusCode));
        var history = await Assert.ThrowsAsync<AuthorityException>(() => h.HistoryAsync(h.Owner));
        Assert.Equal(RetentionErrorCodes.RecordPurged, history.ErrorCode);
        var write = await Assert.ThrowsAsync<AuthorityException>(() => h.WriteAsync("a write after the purge"));
        Assert.Equal(RetentionErrorCodes.RecordPurged, write.ErrorCode);

        // A stranger still gets the concealment 404, never the purged answer.
        var stranger = await Assert.ThrowsAsync<AuthorityException>(() => h.Service.GetHeadAsync(ContentHistoryTests.Harness.Actor(Guid.CreateVersion7()), h.Org, h.Record, null, Guid.CreateVersion7(), Ct));
        Assert.NotEqual(RetentionErrorCodes.RecordPurged, stranger.ErrorCode);

        // Idempotent re-run; the immutable evidence (manifest commits and leaves, journal) is untouched.
        var commits = h.Store.Commits.Count(c => c.FormRecordId == h.Record);
        var again = await service.PurgeRecordContentAsync(id, new PurgeRecordContentRequest(h.Org, h.Record), Guid.CreateVersion7(), Ct);
        Assert.True(again.AlreadyPurged);
        Assert.Equal(commits, h.Store.Commits.Count(c => c.FormRecordId == h.Record));
        Assert.Single(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.RecordContentPurgedKind);
        Assert.Single(h.Store.RecordContentDispositions);
    }

    [Fact]
    public async Task AQuarantinedRecordIsNeverDisposedAutomatically()
    {
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(1));
        var id = await ApprovedAsync(service, h);
        h.Head.ContentHeadQuarantined = true;
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => service.PurgeRecordContentAsync(id, new PurgeRecordContentRequest(h.Org, h.Record), Guid.CreateVersion7(), Ct));
        Assert.Equal((RetentionErrorCodes.RecordQuarantined, 409), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Null(h.Head.ContentHeadPurgedOn);
    }

    [Fact]
    public async Task DisposedFieldHistoryVerifiesWithoutTheDisposedRowsButNeverForTheHeadOrATamperedRow()
    {
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(3));
        var id = await ApprovedAsync(service, h);
        var disposed = await service.DisposeFieldHistoryAsync(id, new DisposeFieldHistoryRequest(h.Org, h.Record, h.Field), Guid.CreateVersion7(), Ct);
        Assert.Equal(3, disposed.DisposedBeforeContentRevision);
        Assert.True((await service.DisposeFieldHistoryAsync(id, new DisposeFieldHistoryRequest(h.Org, h.Record, h.Field), Guid.CreateVersion7(), Ct)).AlreadyDisposed);
        Assert.Single(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.RecordFieldHistoryDisposedKind);

        // Revision 1 without its field row (the plaintext history the purge deleted): verified, the disposed item is reported.
        var withoutField = h.Snapshots[1].Where(i => i.ItemKind != ManifestItemKind.FieldValue).ToList();
        var historic = await h.VerifyHistoricAsync(h.Owner, 1, withoutField);
        Assert.True(historic.Verified);
        var item = Assert.Single(historic.RetentionDisposedItems!);
        Assert.Equal((ManifestItemKind.FieldValue, h.Item), (item.ItemKind, item.ItemId));
        Assert.DoesNotContain(historic.AuthorizedItems, a => a.ItemId == h.Item);

        // A row still present is verified as before; revision 2 complete also verifies.
        Assert.True((await h.VerifyHistoricAsync(h.Owner, 2)).Verified);

        // The current head is never covered: missing its field row is an integrity failure.
        var headWithout = h.Snapshots[3].Where(i => i.ItemKind != ManifestItemKind.FieldValue).ToList();
        var head = await h.Service.VerifyProjectionAsync(ContentHistoryTests.Harness.Actor(h.Owner), new VerifyRecordProjectionRequest(h.Org, h.Record, RequestedAction.Read, headWithout), Guid.CreateVersion7(), Ct);
        Assert.Equal((false, "MISSING_ITEM"), (head.Verified, head.FailureReasonCode));
    }

    [Fact]
    public async Task AHistoricRowSwappedForAnotherRevisionsRowStillFailsAfterDisposition()
    {
        var (service, h) = Create(await new ContentHistoryTests.Harness().WithRevisionsAsync(3));
        var id = await ApprovedAsync(service, h);
        await service.DisposeFieldHistoryAsync(id, new DisposeFieldHistoryRequest(h.Org, h.Record, h.Field), Guid.CreateVersion7(), Ct);

        // Revision 1 presented with revision 2's (validly signed) field row: present rows are still verified against revision 1's leaf.
        var swapped = h.Snapshots[1].Where(i => i.ItemKind != ManifestItemKind.FieldValue).Concat(h.Snapshots[2].Where(i => i.ItemKind == ManifestItemKind.FieldValue)).ToList();
        var result = await h.VerifyHistoricAsync(h.Owner, 1, swapped);
        Assert.False(result.Verified);
    }
}
