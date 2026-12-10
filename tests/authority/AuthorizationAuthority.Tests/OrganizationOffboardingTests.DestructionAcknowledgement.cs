using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using AuthorizationAuthority.Domain.Features.Retention;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255, proposal §10.5, C-251 A-9): offboarding destruction authorization. The Authority computes an exclusion
/// inventory (a preview at Verify/Freeze, the binding inventory from the bound export's publication evidence at Export); when it destroys
/// content that was not transferred (withheld Protected document versions, excluded challenged records), both AuthorizeDisposition operators
/// acknowledge that exact inventory digest; the disposition evidence they bind is revalidated, in the Authority, before every disposition, at
/// the report and when the business worker asks for pending cases; any change invalidates it and fails the case closed.
/// </summary>
public sealed partial class OrganizationOffboardingTests
{
    private Guid RegisterRecordWithContent(Guid? organizationId = null)
    {
        var organization = organizationId ?? org;
        var id = Guid.CreateVersion7();
        store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = organization, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = id, ParentResourceEntityId = Guid.CreateVersion7(),
            ResourceLifecycleState = ResourceLifecycleStates.Active, ResourceRegisteredOn = clock.GetUtcNow(),
        });
        store.Heads.Add(new RecordContentHead
        {
            RecordContentHeadId = Guid.CreateVersion7(), OrganizationId = organization, FormRecordId = id, CommittedContentRevision = 1, CommittedOperationId = Guid.CreateVersion7(),
            CurrentRecordManifestCommitId = Guid.CreateVersion7(), CommittedManifestRoot = new byte[32], SignatureKeyVersion = 1, ContentHeadModifiedOn = clock.GetUtcNow(),
        });
        return id;
    }

    /// <summary>The bound export resolved <paramref name="resolved"/> and withheld <paramref name="withheld"/> (as the Authority published it).</summary>
    private void ShapePartial(ExportAuthorization export, List<ExportManifestWithheldDocumentV1> withheld, params Guid[] resolved)
    {
        var records = resolved.Select(id =>
        {
            var head = store.Heads.Single(h => h.FormRecordId == id);
            return new ExportResolvedRecord(id, store.Resources.Single(r => r.ResourceEntityId == id).ParentResourceEntityId!.Value, head.CommittedOperationId!.Value, head.CommittedContentRevision, null);
        }).ToList();
        export.ResolvedRecordsJson = CanonicalJson.Serialize(records);
        export.ResolvedRecordCount = records.Count;
        export.PublishedRecordCount = records.Count;
        export.PublishedWithheldDocumentCount = withheld.Count;
        export.PublishedWithheldDocumentsJson = withheld.Count == 0 ? null : CanonicalJson.Serialize(withheld);
    }

    /// <summary>Review M5: an enabled challenge on the record (the record-challenge gate locks it on the bulk path).</summary>
    private Guid Challenged(Guid formRecordId)
    {
        store.RecordChallenges.Add(new RecordAccessChallenge
        {
            RecordAccessChallengeId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = formRecordId, IsChallengeEnabled = true, ChallengeTypeName = "Passphrase", ChallengeSecretHash = new byte[32], ChallengePolicyVersion = 1,
        });
        return formRecordId;
    }

    private static ExportManifestWithheldDocumentV1 Withheld(Guid formRecordId, int version = 1) => new(formRecordId, Guid.CreateVersion7(), version, DocumentSecurityLevels.Protected, 2, ExportManifestJsonV1.WithheldReasonPinRequired);

    /// <summary>A Revoked case whose bound export withheld one Protected document version of one exported record.</summary>
    private async Task<(Guid CaseId, Guid Record)> PartialCaseAsync()
    {
        var exported = RegisterRecordWithContent();
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e => ShapePartial(e, [Withheld(exported)], exported));
        return (caseId, exported);
    }

    private List<OrganizationOffboardingApproval> Approvals(Guid caseId, string stage) =>
        store.OffboardingApprovals.Where(a => a.OrganizationOffboardingCaseId == caseId && a.OffboardingStageName == stage).ToList();

    private Task<OffboardingCaseDetail> DetailAsync(Guid caseId) => Service.GetDetailAsync(casey.Actor, caseId, Guid.CreateVersion7(), Ct);

    [Fact]
    public async Task DS2aAPartialExportThenAnOrdinaryApprovalWithoutAcknowledgementIsRefused()
    {
        var (caseId, _) = await PartialCaseAsync();
        var c = Case(caseId);
        Assert.True(c.DestructionAcknowledgementRequired);
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal((OffboardingExclusionInventory.BindingKind, true, "Partial", 1, 1, true), (inventory.InventoryKind, inventory.Stored, inventory.ExportFidelity,
            inventory.WithheldProtectedDocumentVersionCount, inventory.DestroyedWithoutTransferCount, inventory.DestructionAcknowledgementRequired));
        Assert.Equal(OffboardingExclusionInventory.RetainedVersionsAuthorityVerified, inventory.RetainedVersionEvidence); // review B1: verified evidence (the WP-D hook's stand-in)
        Assert.NotNull((await DetailAsync(caseId)).VerificationPreview);

        // An ordinary approval (no acknowledgement) and a declined acknowledgement are refused; nothing is recorded.
        Assert.Equal(AuthorityErrorCodes.OffboardingDestructionAcknowledgementRequired, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition)));
        Assert.Equal(AuthorityErrorCodes.OffboardingDestructionAcknowledgementRequired, await RefusedAsync(() =>
            DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: new Ack(false, Acknowledge(caseId).InventorySha256))));
        Assert.Equal(AuthorityErrorCodes.OffboardingDestructionAcknowledgementRequired, await RefusedAsync(() =>
            DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: new Ack(true, null))));
        Assert.Empty(Approvals(caseId, OffboardingStages.AuthorizeDisposition));
        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);

        // Both operators acknowledge the inventory digest: the disposition is authorized against bound evidence generation 1.
        var statement = await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        Assert.Contains("\"destruction_acknowledged\":true", statement.StatementJson, StringComparison.Ordinal);
        Assert.Contains("\"exclusion_inventory_sha256\":\"" + Acknowledge(caseId).InventorySha256 + "\"", statement.StatementJson, StringComparison.Ordinal);
        Assert.Equal("StageCompleted", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))).Outcome);
        c = Case(caseId);
        Assert.Equal(1, c.DispositionEvidenceGeneration);
        Assert.True(OffboardingStages.DispositionAuthorized(c));
        Assert.All(Approvals(caseId, OffboardingStages.AuthorizeDisposition), a => Assert.True(a.DestructionAcknowledged && a.AcknowledgedExclusionInventorySha256!.AsSpan().SequenceEqual(c.ExclusionInventorySha256)
                                                                                         && a.BoundDispositionEvidenceSha256!.AsSpan().SequenceEqual(c.DispositionEvidenceSha256)));
        var detail = await DetailAsync(caseId);
        Assert.Equal((OffboardingDispositionEvidence.Current, 1), (detail.DispositionEvidenceState, detail.DispositionEvidenceGeneration));
        Assert.All(detail.Approvals.Where(a => a.Stage == OffboardingStages.AuthorizeDisposition), a => Assert.True(a.DestructionAcknowledged && a.StatementSchemaVersion == 2));
        Assert.Single((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
    }

    [Fact]
    public async Task DS2aChallengedRecordsTheExportExcludedJoinTheSameAcknowledgement()
    {
        // C17-D-05 is never an authorization to destroy: the excluded challenged records need the same explicit acknowledgement.
        var challenged = new[] { Challenged(RegisterRecordWithContent()), Challenged(RegisterRecordWithContent()) };
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e => e.ExcludedChallengedRecordCount = 2);
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal(("Partial", 0, 2, 2), (inventory.ExportFidelity, inventory.WithheldProtectedDocumentVersionCount, inventory.ExcludedChallengedRecordCount, inventory.DestroyedWithoutTransferCount));
        using (var json = JsonDocument.Parse(inventory.InventoryJson))
        {
            Assert.Equal(challenged.Order(), json.RootElement.GetProperty("excluded_challenged_records").GetProperty("form_record_ids").EnumerateArray().Select(e => e.GetGuid()));
        }

        Assert.Equal(AuthorityErrorCodes.OffboardingDestructionAcknowledgementRequired, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition)));
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        Assert.True(OffboardingStages.DispositionAuthorized(Case(caseId)));
    }

    [Fact]
    public async Task DS2aBothApproversMustAcknowledgeTheSameInventoryDigest()
    {
        var (caseId, _) = await PartialCaseAsync();
        Assert.Equal("ApprovalRecorded", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))).Outcome);

        // A different digest (the verification preview's, a random one) is refused with its own code (review minor 4); Alice's approval
        // over the real digest stays open.
        var preview = Convert.ToHexStringLower(Case(caseId).VerificationInventorySha256!);
        Assert.Equal(AuthorityErrorCodes.OffboardingAcknowledgedInventoryMismatch, await RefusedAsync(() =>
            DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: new Ack(true, preview))));
        Assert.Equal(AuthorityErrorCodes.OffboardingAcknowledgedInventoryMismatch, await RefusedAsync(() =>
            DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: new Ack(true, new string('a', 64)))));
        Assert.Equal(OnboardingApprovalStates.Valid, Assert.Single(Approvals(caseId, OffboardingStages.AuthorizeDisposition)).ApprovalStateName);
        Assert.False(OffboardingStages.DispositionAuthorized(Case(caseId)));

        Assert.Equal("StageCompleted", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))).Outcome);
    }

    [Fact]
    public async Task DS2aAnInventoryOrExportChangeAfterAnApprovalInvalidatesIt()
    {
        var (caseId, exported) = await PartialCaseAsync();
        var ack = Acknowledge(caseId);
        await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: ack);
        var blakesReview = await Service.DecideAsync(blake.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, dryRun: true, ack: ack), Guid.CreateVersion7(), Ct);
        Assert.True(blakesReview.Eligible);

        // The export's publication evidence changes (another withheld version appears). A review now reports the change without writing;
        // Blake's signed approval of the earlier review is refused and Alice's approval, given against evidence that no longer holds, is invalidated.
        var export = store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob);
        var original = (export.PublishedWithheldDocumentCount, export.PublishedWithheldDocumentsJson);
        ShapePartial(export, [.. JsonSerializer.Deserialize<List<ExportManifestWithheldDocumentV1>>(export.PublishedWithheldDocumentsJson!, CanonicalJson.Options)!, Withheld(exported, 2)], exported);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionInventoryChanged, await RefusedAsync(() => DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: ack)));
        Assert.Equal(OnboardingApprovalStates.Valid, Assert.Single(Approvals(caseId, OffboardingStages.AuthorizeDisposition)).ApprovalStateName);
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionInventoryChanged, await RefusedAsync(() => Service.DecideAsync(blake.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition,
            blakesReview.StatementSha256, Evidence(blake, OffboardingDecisions.Approve, caseId, org, blakesReview.StatementSha256), ack: ack), Guid.CreateVersion7(), Ct)));
        var alicesApproval = Assert.Single(Approvals(caseId, OffboardingStages.AuthorizeDisposition));
        Assert.Equal((OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.RequestChanged), (alicesApproval.ApprovalStateName, alicesApproval.ApprovalClosureReasonName));
        Assert.Contains(store.PlatformJournal, j => j.JournalEventKind == "OffboardingApprovalsInvalidated");

        // While the evidence differs nobody can authorize; once it holds again, two fresh acknowledgements do.
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionInventoryChanged, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, ack: ack)));
        (export.PublishedWithheldDocumentCount, export.PublishedWithheldDocumentsJson) = original;
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: ack);
        Assert.True(OffboardingStages.DispositionAuthorized(Case(caseId)));
    }

    [Fact]
    public async Task DS2aAnExportRevokedAfterAuthorizationFailsTheCaseAtExecution()
    {
        var (caseId, _) = await PartialCaseAsync();
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob).AuthorizationRevokedOn = clock.GetUtcNow();

        // Every case-backed disposition is refused by the Authority (revalidation at execution, not only at approval).
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct)));
        }

        // The worker's next poll fails the case for review and invalidates the evidence; nothing is reported or disposed.
        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
        var c = Case(caseId);
        Assert.Equal((OffboardingStates.Failed, OffboardingStates.Revoked, OffboardingEvidenceInvalidationCodes.EvidenceMismatch, 1),
            (c.OffboardingStateName, c.InterruptedStateName, c.LastFailureCode, c.DispositionEvidenceInvalidatedGeneration));
        Assert.Contains(alerts.Raised, a => a.AlertKind == "OffboardingDispositionEvidenceInvalidated");
        Assert.Equal(OffboardingDispositionEvidence.Invalidated, (await DetailAsync(caseId)).DispositionEvidenceState);

        // Resumed, the case awaits a fresh authorization, which the revoked export refuses.
        await DecideAsync(alice, caseId, OffboardingDecisions.Resume);
        Assert.Equal(OffboardingStages.AuthorizeDisposition, (await DetailAsync(caseId)).Case.NextStage);
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))));
        Assert.Equal(AuthorityErrorCodes.OffboardingStageNotAvailable, await RefusedAsync(() => Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct)));
    }

    [Fact]
    public async Task DS2aALegalHoldAddedAfterAuthorizationIsRefusedAtExecution()
    {
        var (caseId, record) = await PartialCaseAsync();
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        store.RetentionLegalHolds.Add(Hold(RetentionLegalHoldScopes.Record, recordId: record));

        // The hold prevails over the acknowledgement: no disposition runs, the report cannot be accepted, the case fails for review.
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct)));
        }

        var report = await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        Assert.Equal(OffboardingStates.Failed, report.State);
        Assert.Contains("DISPOSITION_EVIDENCE_CHANGED", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);
        Assert.Equal(1, Case(caseId).DispositionEvidenceInvalidatedGeneration);
        Assert.Null(Case(caseId).DispositionReportJson);
    }

    [Fact]
    public async Task DS2aAStaleOrReplayedStatementIsRefused()
    {
        var (caseId, _) = await PartialCaseAsync();
        var ack = Acknowledge(caseId);
        var stale = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, dryRun: true, ack: ack), Guid.CreateVersion7(), Ct);
        Assert.True(stale.Eligible);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: ack);

        // The holds are re-evaluated: the evidence generation 1 both operators bound is invalidated; the next statement binds generation 2.
        await StageAsync(caseId, OffboardingStages.ReevaluateHolds);
        Assert.Equal(OffboardingEvidenceInvalidationCodes.LegalHoldsReevaluated, Case(caseId).DispositionEvidenceInvalidationCode);
        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);

        // The generation-1 statement, signed and replayed, is refused; so is evidence signed for another case.
        Assert.Equal(AuthorityErrorCodes.ApprovalStatementChanged, await RefusedAsync(() => Service.DecideAsync(alice.Actor, caseId,
            Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, stale.StatementSha256, Evidence(alice, OffboardingDecisions.Approve, caseId, org, stale.StatementSha256), ack: ack), Guid.CreateVersion7(), Ct)));
        var fresh = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, dryRun: true, ack: ack), Guid.CreateVersion7(), Ct);
        Assert.NotEqual(stale.StatementSha256, fresh.StatementSha256);
        Assert.Contains("\"disposition_evidence_generation\":2", fresh.StatementJson, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AuthorityException>(() => Service.DecideAsync(alice.Actor, caseId,
            Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, fresh.StatementSha256, Evidence(alice, OffboardingDecisions.Approve, Guid.CreateVersion7(), org, fresh.StatementSha256), ack: ack), Guid.CreateVersion7(), Ct));
        await Assert.ThrowsAsync<AuthorityException>(() => Service.DecideAsync(alice.Actor, caseId,
            Input(OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition, fresh.StatementSha256, Evidence(alice, OffboardingDecisions.Approve, caseId, otherOrg, fresh.StatementSha256), ack: ack), Guid.CreateVersion7(), Ct));
        Assert.DoesNotContain(Approvals(caseId, OffboardingStages.AuthorizeDisposition), a => a.ApprovalStateName == OnboardingApprovalStates.Valid);

        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: ack);
        Assert.Equal(2, Case(caseId).DispositionEvidenceGeneration);
        Assert.True(OffboardingStages.DispositionAuthorized(Case(caseId)));
    }

    [Fact]
    public async Task DS2aAnAuthorizationGivenBeforeC255CannotProceed()
    {
        // A case authorized before C-255: two consumed statement-schema-1 approvals, no inventory, no evidence (the migration rewrote nothing).
        var exported = RegisterRecordWithContent();
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e => ShapePartial(e, [Withheld(exported)], exported));
        var c = Case(caseId);
        (c.ExclusionInventoryJson, c.ExclusionInventorySha256, c.DestructionAcknowledgementRequired, c.ExclusionInventoryBoundOn) = (null, null, null, null);
        c.DispositionAuthorizedOn = clock.GetUtcNow();
        foreach (var op in new[] { alice, blake })
        {
            store.OffboardingApprovals.Add(LegacyApproval(caseId, op, OnboardingApprovalStates.Consumed));
        }

        var detail = await DetailAsync(caseId);
        Assert.Equal((OffboardingStages.AuthorizeDisposition, OffboardingDispositionEvidence.RequiresReauthorization), (detail.Case.NextStage, detail.DispositionEvidenceState));
        Assert.False(detail.ExclusionInventory!.Stored); // computed for display; AuthorizeDisposition binds it
        Assert.True(detail.ExclusionInventory.DestructionAcknowledgementRequired);
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => RetentionPurgeService.RequireAuthorizationForDispositionAsync(scope, State(org), caseId, ExportEvidence, Ct)));
        }

        // The worker's poll detects it: Failed for review, the pre-change authorization invalidated (generation 0).
        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
        Assert.Equal((OffboardingStates.Failed, OffboardingEvidenceInvalidationCodes.LegacyAuthorization, 0), (Case(caseId).OffboardingStateName, Case(caseId).LastFailureCode, Case(caseId).DispositionEvidenceInvalidatedGeneration));

        // An open pre-change approval is invalidated by the first current approval; two acknowledged approvals authorize again.
        await DecideAsync(alice, caseId, OffboardingDecisions.Resume);
        var open = LegacyApproval(caseId, casey, OnboardingApprovalStates.Valid);
        store.OffboardingApprovals.Add(open);
        Assert.Equal(AuthorityErrorCodes.OffboardingDestructionAcknowledgementRequired, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition)));
        var digest = (await DetailAsync(caseId)).ExclusionInventory!.InventorySha256;
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: new Ack(true, digest));
        Assert.Equal((OnboardingApprovalStates.Invalidated, PlatformApprovalClosureReasons.RequestChanged), (open.ApprovalStateName, open.ApprovalClosureReasonName));
        c = Case(caseId);
        Assert.Equal((digest, 1, true), (Convert.ToHexStringLower(c.ExclusionInventorySha256!), c.DispositionEvidenceGeneration, OffboardingStages.DispositionAuthorized(c)));
        Assert.Single((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
    }

    private OrganizationOffboardingApproval LegacyApproval(Guid caseId, Op op, string state) => new()
    {
        OrganizationOffboardingApprovalId = Guid.CreateVersion7(), OrganizationOffboardingCaseId = caseId, OffboardingStageName = OffboardingStages.AuthorizeDisposition, PlatformOperatorId = op.Id,
        ApprovalStatementSha256 = new byte[32], ApprovalJustificationText = Justification, ApprovalEvidenceKindName = Synthetic, ApprovalEvidenceSha256 = Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray(),
        ApprovalEvidenceIdentifier = Guid.NewGuid().ToString("N"), ApprovalRecordedOn = clock.GetUtcNow(), ApprovalStateName = state, ApprovalStatementSchemaVersion = OffboardingStatementSchemas.Legacy,
    };

    [Fact]
    public async Task DS2aMissingExportEvidenceFailsClosedAndIsNeverZero()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        clock.Advance(TimeSpan.FromMinutes(1));
        PublishExport(clock.GetUtcNow());
        var export = store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob);

        // A withheld count without its list, a challenged count the registry does not support, an export without documents: never zero.
        export.PublishedWithheldDocumentCount = 1;
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Export)));
        export.PublishedWithheldDocumentCount = 0;
        export.ExcludedChallengedRecordCount = 1;
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Export)));
        export.ExcludedChallengedRecordCount = 0;
        export.DocumentsIncluded = false;
        Assert.Equal(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Export)));
        Assert.Equal((OffboardingStates.Frozen, null), (Case(caseId).OffboardingStateName, Case(caseId).ExclusionInventoryJson));
        Assert.Empty(Approvals(caseId, OffboardingStages.Export));

        export.DocumentsIncluded = true;
        await StageAsync(caseId, OffboardingStages.Export);
        Assert.Equal((OffboardingStates.Exported, false), (Case(caseId).OffboardingStateName, Case(caseId).DestructionAcknowledgementRequired!.Value));
    }

    [Fact]
    public async Task DS2aAFullFidelityExportNeedsNoAcknowledgementAndRefusesOne()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal(("Full", 0, false), (inventory.ExportFidelity, inventory.DestroyedWithoutTransferCount, inventory.DestructionAcknowledgementRequired));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId))));
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        Assert.True(OffboardingStages.DispositionAuthorized(Case(caseId)));
        Assert.All(Approvals(caseId, OffboardingStages.AuthorizeDisposition), a => Assert.False(a.DestructionAcknowledged));
    }

    [Fact]
    public async Task DS2aTheInventoryCarriesOnlyCountsClassificationsAndIdentifiers()
    {
        var withheldRecord = RegisterRecordWithContent();
        Challenged(RegisterRecordWithContent()); // challenged, excluded
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e =>
        {
            ShapePartial(e, [Withheld(withheldRecord)], withheldRecord);
            e.ExcludedChallengedRecordCount = 1;
        });
        var names = new List<string>();
        void Collect(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    names.Add(property.Name);
                    Collect(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item);
                }
            }
        }

        foreach (var json in new[] { Case(caseId).ExclusionInventoryJson!, Case(caseId).VerificationInventoryJson! })
        {
            using var document = JsonDocument.Parse(json);
            Collect(document.RootElement);
        }

        Assert.DoesNotContain(names, n => n.Contains("file_name", StringComparison.Ordinal) || n.Contains("original", StringComparison.Ordinal) || n.Contains("pin", StringComparison.Ordinal)
                                          || n.Contains("content", StringComparison.Ordinal) || n.Contains("label", StringComparison.Ordinal) || n.Contains("value", StringComparison.Ordinal)
                                          || n.Contains("display", StringComparison.Ordinal) || n.Contains("reason_text", StringComparison.Ordinal));
        Assert.All(names.Where(n => n.EndsWith("_id", StringComparison.Ordinal) || n.EndsWith("_ids", StringComparison.Ordinal)), n => Assert.Contains(n, InventoryIdentifierNames));
    }

    private static readonly string[] InventoryIdentifierNames =
    [
        "organization_id", "organization_offboarding_case_id", "export_job_id", "export_authorization_id", "form_record_id", "file_attachment_id", "form_record_ids",
    ];

    [Fact]
    public async Task DS2aTheInventoryAndTheExportBindingAreTenantIsolated()
    {
        // Another organization's records and exports never enter this organization's inventory or binding.
        RegisterRecordWithContent(otherOrg);
        var otherJob = Guid.CreateVersion7();
        store.ExportAuthorizations.Add(new ExportAuthorization
        {
            ExportAuthorizationId = Guid.CreateVersion7(), OrganizationId = otherOrg, ExportJobId = otherJob, RequestedByAuthorityUserId = otherOwner, ExportIntentName = ExportIntents.FullTenantAuthorized,
            ExportFormatName = "JsonArchive", ExportScopeKindName = ExportScopeKinds.Organization, AuthorizedOn = clock.GetUtcNow().AddDays(1), GenerationDeadlineOn = clock.GetUtcNow().AddDays(1),
            PublishedOn = clock.GetUtcNow().AddDays(1), PublishedManifestSha256 = manifest, ArtifactExpiresOn = clock.GetUtcNow().AddDays(7), DocumentsIncluded = true, RelatedRecordsIncluded = true,
        });
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        Assert.Equal(0, (await DetailAsync(caseId)).VerificationPreview!.IncludedRecordCount);
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Export, job: otherJob)));
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => new AuthorityOffboardingExportEvidence(new TestRetainedVersions(() => false)).GetAsync(scope, org, otherJob, Ct)));
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        PublishExport(clock.GetUtcNow());
        await StageAsync(caseId, OffboardingStages.Export);
        var inventory = (await DetailAsync(caseId)).ExclusionInventory!;
        Assert.Equal(("Full", 0, 0), (inventory.ExportFidelity, inventory.ExcludedChallengedRecordCount, inventory.OrganizationDeletedRecordCount));
        Assert.DoesNotContain(store.Resources.Single(r => r.OrganizationId == otherOrg).ResourceEntityId.ToString("D"), inventory.InventoryJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DS2aTheExclusionInventoryAndDispositionEvidenceDigestsAreCanonical()
    {
        // Test vector: fixed identifiers, one exported record (content revision 3: two superseded revisions) with one withheld Protected
        // version, one excluded challenged record, one record the organization deleted (not purged), verified retained-version evidence.
        var organization = Guid.Parse("01938a7c-0000-7000-8000-000000000001");
        var caseId = Guid.Parse("01938a7c-0000-7000-8000-000000000002");
        var exported = Guid.Parse("01938a7c-0000-7000-8000-000000000003");
        var challenged = Guid.Parse("01938a7c-0000-7000-8000-000000000004");
        var attachment = Guid.Parse("01938a7c-0000-7000-8000-000000000005");
        var job = Guid.Parse("01938a7c-0000-7000-8000-000000000006");
        var authorization = Guid.Parse("01938a7c-0000-7000-8000-000000000007");
        var deleted = Guid.Parse("01938a7c-0000-7000-8000-00000000000a");
        var vector = new InMemoryAuthorityStore();
        foreach (var (id, revision, lifecycle) in new[] { (exported, 3L, ResourceLifecycleStates.Active), (challenged, 1L, ResourceLifecycleStates.Active), (deleted, 2L, ResourceLifecycleStates.Revoked) })
        {
            vector.Resources.Add(new AuthorityResource
            {
                AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = organization, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = id,
                ParentResourceEntityId = Guid.Parse("01938a7c-0000-7000-8000-000000000008"), ResourceLifecycleState = lifecycle, ResourceRegisteredOn = DateTimeOffset.UnixEpoch,
            });
            vector.Heads.Add(new RecordContentHead
            {
                RecordContentHeadId = Guid.CreateVersion7(), OrganizationId = organization, FormRecordId = id, CommittedContentRevision = revision, CommittedOperationId = Guid.CreateVersion7(),
                CommittedManifestRoot = new byte[32], SignatureKeyVersion = 1, ContentHeadModifiedOn = DateTimeOffset.UnixEpoch,
            });
        }

        vector.RecordChallenges.Add(new RecordAccessChallenge
        {
            RecordAccessChallengeId = Guid.CreateVersion7(), OrganizationId = organization, FormRecordId = challenged, IsChallengeEnabled = true, ChallengeTypeName = "Passphrase", ChallengeSecretHash = new byte[32], ChallengePolicyVersion = 1,
        });
        var evidence = new OffboardingExportEvidence(authorization, job, new string('c', 64), new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero), [exported], 1, 3, 1,
            [new ExportManifestWithheldDocumentV1(exported, attachment, 2, DocumentSecurityLevels.Protected, 4, ExportManifestJsonV1.WithheldReasonPinRequired)],
            new OffboardingRetainedVersionEvidence(2, 1, 1, 0, new string('e', 64), 0, 0));
        await using var scope = await vector.BeginScopeAsync(Ct);
        var inventory = await OffboardingExclusionInventory.BindingAsync(scope, organization, caseId, evidence, Ct);
        Assert.Equal(ExpectedInventoryJson, inventory.Json);
        Assert.Equal(ExpectedInventorySha256, inventory.Sha256Hex);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(inventory.Json))), inventory.Sha256Hex);

        var bound = new OrganizationOffboardingCase
        {
            OrganizationOffboardingCaseId = caseId, OrganizationId = organization, ExportJobId = job, ExportAuthorizationId = authorization, ExportManifestSha256 = Convert.FromHexString(new string('c', 64)),
            LegalHoldSnapshotDigestHex = new string('d', 64), LegalHoldSnapshotCount = 0, RevocationSecurityCommandId = Guid.Parse("01938a7c-0000-7000-8000-000000000009"), RevocationAuthorizationRevision = 42,
        };
        Assert.Equal(ExpectedEvidenceJson, OffboardingDispositionEvidence.Json(bound, inventory.Sha256, true, 1));
        Assert.Equal(ExpectedEvidenceSha256, Convert.ToHexStringLower(OffboardingDispositionEvidence.Digest(bound, inventory.Sha256, true, 1)));
    }

    // Pinned test vector (C-255; recomputed for the review findings B1/M2/M3/M5): the canonical exclusion inventory JSON and its SHA-256, and the disposition evidence that binds it.
    private const string ExpectedInventoryJson = """
        {"inventory_format":"DynamicForms/OffboardingExclusionInventory/v1","inventory_kind":"Binding","organization_id":"01938a7c-0000-7000-8000-000000000001","organization_offboarding_case_id":"01938a7c-0000-7000-8000-000000000002","export":{"export_job_id":"01938a7c-0000-7000-8000-000000000006","export_authorization_id":"01938a7c-0000-7000-8000-000000000007","export_manifest_sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","export_published_on":"2026-12-05T12:00:00+00:00","export_evidence_sha256":"b0b7b53895f590c27e07b029836efba4832f65909c4ca4bffa36af47b626b781"},"export_fidelity":"Partial","included":{"record_count":1,"document_version_count":3},"retained_versions":{"evidence_state":"AuthorityVerified","included_retained_version_count":1,"withheld_retained_version_count":0,"destroyed_without_transfer_retained_version_count":0,"published_document_inventory_sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"},"withheld_protected_documents":{"document_count":1,"document_version_count":1,"record_count":1,"versions":[{"form_record_id":"01938a7c-0000-7000-8000-000000000003","file_attachment_id":"01938a7c-0000-7000-8000-000000000005","version_number":2,"document_security_level":"Protected","registration_revision":4,"withheld_reason_code":"DOCUMENT_PIN_REQUIRED"}]},"excluded_challenged_records":{"record_count":1,"form_record_ids":["01938a7c-0000-7000-8000-000000000004"]},"other_exclusions":[{"exclusion_class":"RecordValueHistory","record_count":1,"document_version_count":0,"superseded_revision_count":2,"treatment":"CurrentValuesOnlyInTheExport","destroyed_without_transfer":true,"destroyed_item_count":2,"form_record_ids":["01938a7c-0000-7000-8000-000000000003"]},{"exclusion_class":"OrganizationDeletedRecords","record_count":1,"document_version_count":0,"superseded_revision_count":0,"treatment":"DeletedByTheOrganizationBeforeOffboarding","destroyed_without_transfer":true,"destroyed_item_count":1,"form_record_ids":["01938a7c-0000-7000-8000-00000000000a"]},{"exclusion_class":"RegistrationsWithoutContent","record_count":0,"document_version_count":0,"superseded_revision_count":0,"treatment":"NoAcceptedContent","destroyed_without_transfer":false,"destroyed_item_count":0,"form_record_ids":[]}],"destroyed_without_transfer":{"withheld_protected_document_version_count":1,"excluded_challenged_record_count":1,"other_item_count":3,"total_item_count":5},"destruction_acknowledgement_required":true}
        """;

    private const string ExpectedInventorySha256 = "cb3776e731a0ffb827eda0d8e96efc675589dab07d01f916676c5b1a2dffbbab";

    private const string ExpectedEvidenceJson = """
        {"evidence_format":"DynamicForms/OffboardingDispositionEvidence/v1","organization_id":"01938a7c-0000-7000-8000-000000000001","organization_offboarding_case_id":"01938a7c-0000-7000-8000-000000000002","export_job_id":"01938a7c-0000-7000-8000-000000000006","export_authorization_id":"01938a7c-0000-7000-8000-000000000007","export_manifest_sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","exclusion_inventory_sha256":"cb3776e731a0ffb827eda0d8e96efc675589dab07d01f916676c5b1a2dffbbab","destruction_acknowledgement_required":true,"legal_hold_snapshot_digest_hex":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd","legal_hold_snapshot_count":0,"revocation_security_command_id":"01938a7c-0000-7000-8000-000000000009","revocation_authorization_revision":42,"disposition_evidence_generation":1}
        """;

    private const string ExpectedEvidenceSha256 = "b82c55e0c4f4b95824b9a070cc11c03a2d86a2eef4d15f6f2a7b6205193cdea0";
}
