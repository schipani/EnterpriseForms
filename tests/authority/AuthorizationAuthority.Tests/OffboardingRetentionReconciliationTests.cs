using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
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
        return new RetentionPurgeService(h.Store, permissions, gate, ContentRevisionCoordinator.WithoutIndex, h.Service, TimeProvider.System, Evidence);
    }

    /// <summary>BL-DOCSEC-01 DS-2a (review B1): the export evidence port with verified retained-version evidence (the WP-D hook's stand-in).</summary>
    private static readonly AuthorityOffboardingExportEvidence Evidence = new(new OrganizationOffboardingTests.TestRetainedVersions(() => true));

    /// <summary>
    /// A Revoked case whose disposition <paramref name="operators"/> distinct platform operators authorized, holding the fence. BL-DOCSEC-01 DS-2a
    /// (C-255): the case binds a published full export of the organization's records, its binding exclusion inventory and disposition evidence
    /// generation 1, and every approval is bound to that evidence; <paramref name="legacy"/> builds a case authorized before C-255 instead (no
    /// inventory, no evidence, statement schema 1 approvals).
    /// </summary>
    private static async Task<Guid> FencedCaseAsync(ContentHistoryTests.Harness h, int operators = 2, bool legacy = false)
    {
        var now = DateTimeOffset.UtcNow;
        var caseId = Guid.CreateVersion7();
        var holds = h.Store.RetentionLegalHolds.Where(x => x.OrganizationId == h.Org && x.HoldStatusName == RetentionLegalHoldStates.Active).ToList();
        var export = PublishedExport(h, now.AddMinutes(-50));
        h.Store.ExportAuthorizations.Add(export);
        var offboardingCase = new OrganizationOffboardingCase
        {
            OrganizationOffboardingCaseId = caseId, OrganizationId = h.Org, OffboardingStateName = OffboardingStates.Revoked, RequestedByAuthorityUserId = h.Owner,
            RequestedByIdentityBindingId = Guid.CreateVersion7(), OffboardingReasonText = "The organization is closing its account", RequestIdempotencyKey = "offboarding-test-key",
            RequestDigestSha256 = new byte[32], OffboardingRequestedOn = now.AddHours(-2), OffboardingFrozenOn = now.AddHours(-1), HoldsEvaluatedOn = now.AddMinutes(-30),
            LegalHoldDeterminationName = holds.Count > 0 ? LegalHoldDeterminations.HoldsPresent : LegalHoldDeterminations.NoHoldsKnown, LegalHoldReferenceText = "LEGAL-2026-17",
            LegalHoldSnapshotDigestHex = RetentionPurgeService.LegalHoldSnapshotDigest(holds), LegalHoldSnapshotCount = holds.Count,
            AccessRevokedOn = now.AddMinutes(-20), DispositionAuthorizedOn = now.AddMinutes(-10), OffboardingExportedOn = now.AddMinutes(-45),
            ExportJobId = export.ExportJobId, ExportAuthorizationId = export.ExportAuthorizationId, ExportManifestSha256 = export.PublishedManifestSha256,
            RevocationSecurityCommandId = Guid.CreateVersion7(), RevocationAuthorizationRevision = h.State.AuthorizationRevision,
        };
        byte[]? evidence = null;
        if (!legacy)
        {
            await using var scope = await h.Store.BeginScopeAsync(Ct);
            var inventory = await OffboardingExclusionInventory.BindingAsync(scope, h.Org, caseId,
                await Evidence.GetAsync(scope, h.Org, export.ExportJobId, Ct), Ct);
            offboardingCase.ExclusionInventoryJson = inventory.Json;
            offboardingCase.ExclusionInventorySha256 = inventory.Sha256;
            offboardingCase.DestructionAcknowledgementRequired = inventory.Summary.DestructionAcknowledgementRequired;
            offboardingCase.ExclusionInventoryBoundOn = now.AddMinutes(-45);
            evidence = OffboardingDispositionEvidence.Digest(offboardingCase, inventory.Sha256, inventory.Summary.DestructionAcknowledgementRequired, 1);
            offboardingCase.DispositionEvidenceGeneration = 1;
            offboardingCase.DispositionEvidenceSha256 = evidence;
            offboardingCase.DispositionEvidenceBoundOn = now.AddMinutes(-10);
        }

        h.Store.OffboardingCases.Add(offboardingCase);
        for (var i = 0; i < operators; i++)
        {
            h.Store.OffboardingApprovals.Add(Approval(h, caseId, now.AddMinutes(-12 + i)));
        }

        h.State.OrganizationWriteFenceEnabled = true;
        h.State.OrganizationOffboardingCaseId = caseId;
        return caseId;
    }

    /// <summary>A published, full Organization-scope export of every record of the organization with accepted content (nothing withheld or excluded).</summary>
    private static ExportAuthorization PublishedExport(ContentHistoryTests.Harness h, DateTimeOffset authorizedOn)
    {
        var resolved = h.Store.Resources
            .Where(r => r.OrganizationId == h.Org && r.ResourceTypeName == ResourceTypeNames.FormRecord && r.ParentResourceEntityId is not null
                        && r.ResourceLifecycleState is ResourceLifecycleStates.Active or ResourceLifecycleStates.Quarantined)
            .Select(r => (Resource: r, Head: h.Store.Heads.SingleOrDefault(x => x.FormRecordId == r.ResourceEntityId)))
            .Where(x => x.Head is { CommittedContentRevision: > 0, CommittedOperationId: not null })
            .Select(x => new ExportResolvedRecord(x.Resource.ResourceEntityId, x.Resource.ParentResourceEntityId!.Value, x.Head!.CommittedOperationId!.Value, x.Head.CommittedContentRevision, null))
            .ToList();
        return new ExportAuthorization
        {
            ExportAuthorizationId = Guid.CreateVersion7(), OrganizationId = h.Org, ExportJobId = Guid.CreateVersion7(), RequestedByAuthorityUserId = h.Owner, ExportIntentName = ExportIntents.FullTenantAuthorized,
            ExportFormatName = "JsonArchive", ExportScopeKindName = ExportScopeKinds.Organization, AuthorizedOn = authorizedOn, GenerationDeadlineOn = authorizedOn.AddHours(1),
            PublishedOn = authorizedOn.AddMinutes(5), PublishedManifestSha256 = new byte[32], ArtifactExpiresOn = authorizedOn.AddDays(7), DocumentsIncluded = true, RelatedRecordsIncluded = true,
            ResolvedRecordsJson = CanonicalJson.Serialize(resolved), ResolvedRecordCount = resolved.Count, PublishedRecordCount = resolved.Count,
        };
    }

    private static OrganizationOffboardingApproval Approval(ContentHistoryTests.Harness h, Guid caseId, DateTimeOffset on)
    {
        var c = h.Store.OffboardingCases.Single(x => x.OrganizationOffboardingCaseId == caseId);
        var evidence = c.DispositionEvidenceSha256;
        return new OrganizationOffboardingApproval
        {
            OrganizationOffboardingApprovalId = Guid.CreateVersion7(), OrganizationOffboardingCaseId = caseId, OffboardingStageName = OffboardingStages.AuthorizeDisposition,
            PlatformOperatorId = Guid.CreateVersion7(), ApprovalStatementSha256 = new byte[32], ApprovalJustificationText = "Disposition authorized after review",
            ApprovalEvidenceKindName = "OperatorSignature", ApprovalEvidenceSha256 = new byte[32], ApprovalEvidenceIdentifier = "evidence", ApprovalRecordedOn = on,
            ApprovalStateName = OnboardingApprovalStates.Consumed,
            ApprovalStatementSchemaVersion = evidence is null ? OffboardingStatementSchemas.Legacy : OffboardingStatementSchemas.Current, BoundDispositionEvidenceSha256 = evidence,
            // Review M2: the record's superseded revisions are destroyed without transfer, so the approvers acknowledged the inventory digest.
            DestructionAcknowledged = c.DestructionAcknowledgementRequired == true, AcknowledgedExclusionInventorySha256 = c.DestructionAcknowledgementRequired == true ? c.ExclusionInventorySha256 : null,
        };
    }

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
        var caseId = await FencedCaseAsync(h, operators: 1);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct)));
        Assert.Null(h.Head.ContentHeadPurgedOn);

        // The second distinct operator: the record (a draft, so DeletedRecords) is purged after the Authority verified its current content.
        h.Store.OffboardingApprovals.Add(Approval(h, caseId, DateTimeOffset.UtcNow));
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
        var caseId = await FencedCaseAsync(h);

        Assert.Equal(RetentionErrorCodes.LegalHoldActive, await RefusedAsync(() => service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct)));
        Assert.Null(h.Head.ContentHeadPurgedOn);

        // A hold placed after the evaluation: the case no longer authorizes anything (a conflict, never "held", so nothing is miscounted).
        h.Store.RetentionLegalHolds.Add(Hold(h, RetentionLegalHoldScopes.Organization));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => service.PurgeRecordContentAsync(caseId, Purge(h), Guid.CreateVersion7(), Ct)));
        Assert.Null(h.Head.ContentHeadPurgedOn);
    }

    [Fact]
    public async Task DS2aADispositionAuthorizedBeforeC255OrWithChangedEvidenceDisposesNothing()
    {
        // BL-DOCSEC-01 DS-2a (C-255): two consumed approvals from before C-255 (statement schema 1, no evidence) never authorize a disposition.
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(1);
        var service = Create(h);
        var legacy = await FencedCaseAsync(h, legacy: true);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => service.PurgeRecordContentAsync(legacy, Purge(h), Guid.CreateVersion7(), Ct)));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => service.GetAsync(h.Org, legacy, Ct))); // review M1
        Assert.Null(h.Head.ContentHeadPurgedOn);

        // A current case whose bound export is revoked afterwards (export binding changed): refused at execution, in the Authority.
        var g = await new ContentHistoryTests.Harness().WithRevisionsAsync(1);
        var current = Create(g);
        var caseId = await FencedCaseAsync(g);
        var export = g.Store.ExportAuthorizations.Single();
        export.AuthorizationRevokedOn = DateTimeOffset.UtcNow;
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => current.PurgeRecordContentAsync(caseId, Purge(g), Guid.CreateVersion7(), Ct)));
        Assert.Null(g.Head.ContentHeadPurgedOn);

        // Restored, the evidence holds again; an approval bound to other evidence does not count as the second operator.
        export.AuthorizationRevokedOn = null;
        g.Store.OffboardingApprovals.Single(a => a.OrganizationOffboardingCaseId == caseId && a.ApprovalRecordedOn == g.Store.OffboardingApprovals.Max(x => x.ApprovalRecordedOn))
            .BoundDispositionEvidenceSha256 = new byte[32];
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => current.PurgeRecordContentAsync(caseId, Purge(g), Guid.CreateVersion7(), Ct)));
        Assert.Null(g.Head.ContentHeadPurgedOn);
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
