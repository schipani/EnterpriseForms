using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Retention;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// C17 fix round 2: the C16 retention review fixes reconciled with offboarding. An <c>OrganizationOffboarding</c> disposition is authorized
/// only by the organization's offboarding case (two platform operators, disposition-authorized stage), passes the Authority's own content
/// verification and basis checks, observes the Authority-held legal holds and the hold snapshot the case evaluated, and no hold is released
/// while the organization is frozen.
/// </summary>
public sealed class OffboardingRetentionReconciliationTests
{
    private const string StepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence;
    private static readonly string Digest = new('a', 64);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RetentionPurgeService Create(ContentHistoryTests.Harness h)
    {
        h.SpiceDbControl.Allowed.Add(("manage_configuration", h.Owner.ToString("D")));
        h.SpiceDbControl.Allowed.Add(("administer_security", h.Reader.ToString("D")));
        var permissions = new PermissionCheckService(h.Store, TestProjection.Verifier(h.Store, (ISpiceDbProjection)(object)h.SpiceDbControl));
        var gate = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");
        return new RetentionPurgeService(h.Store, permissions, gate, ContentRevisionCoordinator.WithoutIndex, h.Service, TimeProvider.System);
    }

    /// <summary>A Revoked case whose disposition <paramref name="operators"/> distinct platform operators authorized, holding the fence.</summary>
    private static Guid FencedCase(ContentHistoryTests.Harness h, int operators = 2)
    {
        var now = DateTimeOffset.UtcNow;
        var caseId = Guid.CreateVersion7();
        var holds = h.Store.RetentionLegalHolds.Where(x => x.OrganizationId == h.Org && x.HoldStatusName == RetentionLegalHoldStates.Active).ToList();
        h.Store.OffboardingCases.Add(new OrganizationOffboardingCase
        {
            OrganizationOffboardingCaseId = caseId, OrganizationId = h.Org, OffboardingStateName = OffboardingStates.Revoked, RequestedByAuthorityUserId = h.Owner,
            RequestedByIdentityBindingId = Guid.CreateVersion7(), OffboardingReasonText = "The organization is closing its account", RequestIdempotencyKey = "offboarding-test-key",
            RequestDigestSha256 = new byte[32], OffboardingRequestedOn = now.AddHours(-2), OffboardingFrozenOn = now.AddHours(-1), HoldsEvaluatedOn = now.AddMinutes(-30),
            LegalHoldDeterminationName = holds.Count > 0 ? LegalHoldDeterminations.HoldsPresent : LegalHoldDeterminations.NoHoldsKnown, LegalHoldReferenceText = "LEGAL-2026-17",
            LegalHoldSnapshotDigestHex = RetentionPurgeService.LegalHoldSnapshotDigest(holds), LegalHoldSnapshotCount = holds.Count,
            AccessRevokedOn = now.AddMinutes(-20), DispositionAuthorizedOn = now.AddMinutes(-10),
        });
        for (var i = 0; i < operators; i++)
        {
            h.Store.OffboardingApprovals.Add(Approval(caseId, now.AddMinutes(-12 + i)));
        }

        h.State.OrganizationWriteFenceEnabled = true;
        h.State.OrganizationOffboardingCaseId = caseId;
        return caseId;
    }

    private static OrganizationOffboardingApproval Approval(Guid caseId, DateTimeOffset on) => new()
    {
        OrganizationOffboardingApprovalId = Guid.CreateVersion7(), OrganizationOffboardingCaseId = caseId, OffboardingStageName = OffboardingStages.AuthorizeDisposition,
        PlatformOperatorId = Guid.CreateVersion7(), ApprovalStatementSha256 = new byte[32], ApprovalJustificationText = "Disposition authorized after review",
        ApprovalEvidenceKindName = "OperatorSignature", ApprovalEvidenceSha256 = new byte[32], ApprovalEvidenceIdentifier = "evidence", ApprovalRecordedOn = on,
        ApprovalStateName = OnboardingApprovalStates.Consumed,
    };

    private static PurgeRecordContentRequest Purge(ContentHistoryTests.Harness h) =>
        new(h.Org, h.Record, RetentionAuthorizedCategories.DeletedRecords, h.Head.CommittedOperationId!.Value, h.Snapshots[h.Head.CommittedContentRevision]);

    private static RetentionLegalHold Hold(ContentHistoryTests.Harness h, string scope, Guid? record = null) => new()
    {
        RetentionLegalHoldId = Guid.CreateVersion7(), OrganizationId = h.Org, HoldScopeName = scope, FormRecordId = record, HoldStatusName = RetentionLegalHoldStates.Active,
        PlacedByAuthorityUserId = h.Owner, HoldPlacedOn = DateTimeOffset.UtcNow,
    };

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<AuthorityException>(action)).ErrorCode;

    [Fact]
    public async Task OnlyTheCaseAuthorizesAnOffboardingDispositionAndItPurgesThroughTheContentVerification()
    {
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(1);
        var service = Create(h);

        // No ordinary proposal can name the offboarding basis (it would bypass the operators' ceremony).
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => service.ProposeAsync(ContentHistoryTests.Harness.Actor(h.Owner),
            new ProposeRetentionPurgeRequest(h.Org, Guid.CreateVersion7(), RetentionDispositionBasisNames.OrganizationOffboarding, Digest, RetentionScopeKinds.Organization, null,
                [RetentionAuthorizedCategories.DeletedRecords], []), Guid.CreateVersion7(), Ct)));

        // A forged Approved row with the offboarding basis under any other id authorizes nothing.
        var forged = new RetentionPurgeAuthorization
        {
            RetentionPurgeAuthorizationId = Guid.CreateVersion7(), OrganizationId = h.Org, DispositionBasisName = RetentionDispositionBasisNames.OrganizationOffboarding,
            AuthorizationStatusName = RetentionPurgeAuthorizationStates.Approved, AuthorizationScopeDigestHex = Digest, ProposedByAuthorityUserId = h.Owner, DecidedByAuthorityUserId = h.Reader,
            AuthorizationProposedOn = DateTimeOffset.UtcNow, AuthorizationDecidedOn = DateTimeOffset.UtcNow, AuthorizationExpiresOn = DateTimeOffset.UtcNow.AddDays(1),
            AuthorizationModifiedOn = DateTimeOffset.UtcNow, AuthorizedScopeKindName = RetentionScopeKinds.Organization, AuthorizedCategoryNames = RetentionAuthorizedCategories.DeletedRecords,
        };
        h.Store.RetentionAuthorizations.Add(forged);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => service.PurgeRecordContentAsync(forged.RetentionPurgeAuthorizationId, Purge(h), Guid.CreateVersion7(), Ct)));
        h.Store.RetentionAuthorizations.Remove(forged);

        // One operator is not the two-person rule; while frozen nothing else disposes either.
        var caseId = FencedCase(h, operators: 1);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct)));
        Assert.Null(h.Head.ContentHeadPurgedOn);

        // The second distinct operator: the record (a draft, so DeletedRecords) is purged after the Authority verified its current content.
        h.Store.OffboardingApprovals.Add(Approval(caseId, DateTimeOffset.UtcNow));
        var purged = await service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct);
        Assert.False(purged.AlreadyPurged);
        Assert.NotNull(h.Head.ContentHeadPurgedOn);
        Assert.True((await service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct)).AlreadyPurged);
        var materialized = Assert.Single(h.Store.RetentionAuthorizations);
        Assert.Equal((caseId, RetentionDispositionBasisNames.OrganizationOffboarding, RetentionScopeKinds.Organization, "{}"),
            (materialized.RetentionPurgeAuthorizationId, materialized.DispositionBasisName, materialized.AuthorizedScopeKindName, materialized.AuthorizedCutoffsJson));
        Assert.Equal(RetentionAuthorizedCategories.All.Count, materialized.AuthorizedCategoryNames.Split(',').Length);
        Assert.Null(materialized.DecidedByAuthorityUserId); // C17 re-review m10: the completing platform operator is in its own column
        Assert.Equal(h.Store.OffboardingApprovals.Where(a => a.OrganizationOffboardingCaseId == caseId).OrderBy(a => a.ApprovalRecordedOn).Last().PlatformOperatorId, materialized.DecidedByPlatformOperatorId);
        Assert.Single(h.Store.Journal, j => j.JournalEventKind == RetentionPurgeService.RecordContentPurgedKind
                                            && j.JournalEventBodyJson.Contains(RetentionDispositionBasisNames.OrganizationOffboarding, StringComparison.Ordinal));
        Assert.Single(h.Store.RecordContentDispositions, d => d.RetentionPurgeAuthorizationId == caseId && d.DispositionKindName == RecordContentDispositionKinds.RecordPurged);
    }

    [Fact]
    public async Task AnAuthorityHeldHoldRetainsTheRecordAndAHoldSnapshotChangedSinceEvaluationStopsTheCase()
    {
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(1);
        var service = Create(h);
        h.Store.RetentionLegalHolds.Add(Hold(h, RetentionLegalHoldScopes.Record, h.Record));
        var caseId = FencedCase(h);

        Assert.Equal(RetentionErrorCodes.LegalHoldActive, await RefusedAsync(() => service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct)));
        Assert.Null(h.Head.ContentHeadPurgedOn);

        // A hold placed after the evaluation: the case no longer authorizes anything (a conflict, never "held", so nothing is miscounted).
        h.Store.RetentionLegalHolds.Add(Hold(h, RetentionLegalHoldScopes.Organization));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct)));
        Assert.Null(h.Head.ContentHeadPurgedOn);
    }

    [Fact]
    public async Task NoLegalHoldIsReleasedWhileTheOrganizationIsFrozenButAHoldCanStillBePlaced()
    {
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(1);
        var service = Create(h);
        var first = Guid.CreateVersion7();
        await service.PlaceLegalHoldAsync(ContentHistoryTests.Harness.Actor(h.Owner), new PlaceRetentionLegalHoldRequest(h.Org, first, RetentionLegalHoldScopes.Organization, null, null, StepUp), Guid.CreateVersion7(), Ct);

        h.State.OrganizationWriteFenceEnabled = true;
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => service.ReleaseLegalHoldAsync(ContentHistoryTests.Harness.Actor(h.Owner), first,
            new ReleaseRetentionLegalHoldRequest(h.Org, StepUp), Guid.CreateVersion7(), Ct)));
        Assert.Equal(RetentionLegalHoldStates.Active, h.Store.RetentionLegalHolds.Single(x => x.RetentionLegalHoldId == first).HoldStatusName);

        // Placing a hold stays possible (protective); the case's snapshot then no longer matches and its disposition stops.
        var second = await service.PlaceLegalHoldAsync(ContentHistoryTests.Harness.Actor(h.Owner), new PlaceRetentionLegalHoldRequest(h.Org, Guid.CreateVersion7(), RetentionLegalHoldScopes.Record, null, h.Record, StepUp),
            Guid.CreateVersion7(), Ct);
        Assert.Equal(RetentionLegalHoldStates.Active, second.HoldStatusName);

        h.State.OrganizationWriteFenceEnabled = false;
        var released = await service.ReleaseLegalHoldAsync(ContentHistoryTests.Harness.Actor(h.Owner), first, new ReleaseRetentionLegalHoldRequest(h.Org, StepUp), Guid.CreateVersion7(), Ct);
        Assert.Equal(RetentionLegalHoldStates.Released, released.HoldStatusName);
    }
}
