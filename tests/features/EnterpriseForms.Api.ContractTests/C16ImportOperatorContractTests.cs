using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Operations;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 (C13 WP-0 §18 R4, R14): the business side of the import operator workflow over the C13 test world. A release writes ledger
/// entries only for what the Authority's evidence shows committed (never for a BusinessDb claim), needs the Authority to state the import's
/// authorization ended, and executes only an approval the Authority reports Approved; a rotation creates exactly the next MAC key version once,
/// keeps every earlier version, and source keys committed under an earlier version stay detected.
/// </summary>
public sealed class C16ImportOperatorContractTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static readonly Guid Operator = Guid.CreateVersion7();

    private static readonly Guid SecondOperator = Guid.CreateVersion7();

    private static ImportJob Job(C13ImportWorld world, Guid jobId) => world.Store.Jobs.Single(j => j.ImportJobId == jobId);

    private const string Header = "name,amount,due,status,key";

    /// <summary>An import of K1, K2, K3 with duplicate detection whose first two records committed before its reconciliation stopped on an integrity failure.</summary>
    private static async Task<Guid> StoppedImportAsync(C13ImportWorld world)
    {
        var job = await world.DryRunAsync(C13ImportWorld.Csv(Header, "a,1,2026-01-01,open,K1", "b,2,2026-01-02,open,K2", "c,3,2026-01-03,open,K3"), C13ImportWorld.StandardCsvMapping(duplicates: true));
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        await world.ApproveAsync(job.ImportJobId);
        await world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct);
        Assert.Equal(2, world.Records.Created.Count);

        world.Authority.EvidenceRepointed = true; // the binding looks re-pointed: the automatic reconciliation must stop
        await Assert.ThrowsAsync<BusinessException>(() => world.Execution.CancelAsync(Importer, job.ImportJobId, Ct));
        await world.Sweeper.SweepAsync(Ct);
        var stopped = Job(world, job.ImportJobId);
        Assert.True(ImportJobStates.IsTerminal(stopped.ImportJobState));
        Assert.Null(stopped.LedgerReconciledOn); // it holds its keys
        return job.ImportJobId;
    }

    private static ImportOperatorService Service(C13ImportWorld world, FakeOperatorAuthority authority) => new(world.Store, authority, world.Sweeper, world.Cipher, world.Clock);

    [Fact]
    public async Task AReleaseWritesLedgerEntriesOnlyForWhatTheAuthorityShowsCommitted()
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 2 });
        var jobId = await StoppedImportAsync(world);

        // A hostile BusinessDb claims the third row committed too; the Authority's evidence does not.
        var rows = world.Store.Rows.Where(r => r.ImportJobId == jobId).OrderBy(r => r.ItemOrdinal).ToList();
        rows[2].RowOutcomeCode = ImportRowOutcomes.Committed;
        var claimedMac = rows[2].SourceKeyMacHex;
        Assert.NotNull(claimedMac);
        // C16-AIR-11: it also clears the job's authorization binding columns; the release still asks the Authority by job.
        Job(world, jobId).AuthorityImportAuthorizationId = null;
        Job(world, jobId).ApprovedOn = null;

        var authority = new FakeOperatorAuthority(world, AuthorityImportOperatorActions.ReleaseImportSourceKeys, jobId);
        var released = await Service(world, authority).ApproveAsync(C13ImportWorld.As(SecondOperator), authority.ApprovalId, new DecideImportOperatorApprovalRequest(true), Ct);

        Assert.Equal(AuthorityImportOperatorApprovalStates.Completed, released.ApprovalStatusName);
        var job = Job(world, jobId);
        Assert.NotNull(job.LedgerReconciledOn); // the job no longer holds its keys
        var ledger = world.Store.DuplicateKeys.Where(k => k.ImportJobId == jobId && k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey).ToList();
        Assert.Equal(2, ledger.Count);
        Assert.Equal(rows.Take(2).Select(r => r.SourceKeyMacHex).Order(), ledger.Select(k => k.SourceKeyMacHex).Order());
        Assert.DoesNotContain(ledger, k => k.SourceKeyMacHex == claimedMac); // never from the BusinessDb claim
        Assert.Equal(released.ReleasedLedgerEntryCount, authority.Completion?.ReleasedLedgerEntryCount);
        var audit = Assert.Single(world.Store.Audit, e => e.EventAction == AuditActions.ImportSourceKeysReleased);
        Assert.Contains("\"committedItemCount\":2", audit.EventMetadataJson, StringComparison.Ordinal);

        // A later import: K1 is a ledger duplicate (recorded from the evidence); K3 is free (the claim created nothing).
        world.Authority.EvidenceRepointed = false;
        var again = await world.DryRunAsync(C13ImportWorld.Csv(Header, "d,4,2026-01-04,open,K1", "e,5,2026-01-05,open,K3"), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        var group = Assert.Single(again.CollisionGroups);
        Assert.Equal(ImportCollisionKinds.Ledger, group.CollisionKind);
        Assert.Equal([1], group.RowNumbers);
    }

    [Fact]
    public async Task NoReleaseWithoutTheAuthorityStatingTheImportEndedOrWithoutAnApprovedApproval()
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 2 });
        var jobId = await StoppedImportAsync(world);

        // The Authority has not answered the revocation and its expiry has not passed: nothing is released.
        world.Authority.Authorizations.Single(a => a.JobId == jobId).RevokedOn = null;
        world.Authority.FailNextRevoke = 1;
        var ledgerBefore = world.Store.DuplicateKeys.Count(k => k.ImportJobId == jobId);
        var authority = new FakeOperatorAuthority(world, AuthorityImportOperatorActions.ReleaseImportSourceKeys, jobId);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => Service(world, authority).ExecuteAsync(C13ImportWorld.As(SecondOperator), authority.ApprovalId, Ct));
        Assert.Equal(ImportErrorCodes.ReleaseEvidenceUnavailable, refused.ErrorCode);
        Assert.Null(Job(world, jobId).LedgerReconciledOn);
        Assert.Null(authority.Completion);

        // An approval the Authority does not report Approved (only requested: no second person yet) is never executed.
        var requestedOnly = new FakeOperatorAuthority(world, AuthorityImportOperatorActions.ReleaseImportSourceKeys, jobId, AuthorityImportOperatorApprovalStates.Requested);
        Assert.Equal(AuthorityImportOperatorErrorCodes.Conflict, (await Assert.ThrowsAsync<BusinessException>(() => Service(world, requestedOnly).ExecuteAsync(C13ImportWorld.As(Operator), requestedOnly.ApprovalId, Ct))).ErrorCode);
        Assert.Null(Job(world, jobId).LedgerReconciledOn);
        Assert.Equal(ledgerBefore, world.Store.DuplicateKeys.Count(k => k.ImportJobId == jobId));
    }

    [Fact]
    public async Task ARotationCreatesTheNextVersionOnceAndEarlierKeysStayDetected()
    {
        var world = new C13ImportWorld();
        await world.ImportCsvAsync(2, duplicates: true); // ledger entries under version 1
        Assert.Equal([1], world.Store.MacKeys.Select(k => k.DuplicateMacKeyVersion));

        var authority = new FakeOperatorAuthority(world, AuthorityImportOperatorActions.RotateImportDuplicateMacKey, null, expectedMacKeyVersion: 1);
        var service = Service(world, authority);
        var rotated = await service.ApproveAsync(C13ImportWorld.As(SecondOperator), authority.ApprovalId, new DecideImportOperatorApprovalRequest(true), Ct);
        Assert.Equal(2, rotated.CompletedMacKeyVersion);
        Assert.Equal([1, 2], world.Store.MacKeys.Select(k => k.DuplicateMacKeyVersion).Order());
        Assert.NotEqual(world.Store.MacKeys.Single(k => k.DuplicateMacKeyVersion == 1).WrappedMacKeyBytes, world.Store.MacKeys.Single(k => k.DuplicateMacKeyVersion == 2).WrappedMacKeyBytes);
        var audit = Assert.Single(world.Store.Audit, e => e.EventAction == AuditActions.ImportMacKeyRotated);
        Assert.Contains("\"previousMacKeyVersion\":1", audit.EventMetadataJson, StringComparison.Ordinal);
        Assert.Contains("\"newMacKeyVersion\":2", audit.EventMetadataJson, StringComparison.Ordinal);

        // Idempotent after an interruption: running the same approval again creates nothing more.
        authority.Status = AuthorityImportOperatorApprovalStates.Approved;
        await service.ExecuteAsync(C13ImportWorld.As(SecondOperator), authority.ApprovalId, Ct);
        Assert.Equal(2, world.Store.MacKeys.Count);

        // A second rotation requested against the old version is refused (concurrency token), never a silent third version.
        var stale = new FakeOperatorAuthority(world, AuthorityImportOperatorActions.RotateImportDuplicateMacKey, null, expectedMacKeyVersion: 1, decidedOn: world.Clock.GetUtcNow().AddHours(1));
        Assert.Equal(ImportErrorCodes.MacKeyVersionChanged, (await Assert.ThrowsAsync<BusinessException>(() => Service(world, stale).ExecuteAsync(C13ImportWorld.As(SecondOperator), stale.ApprovalId, Ct))).ErrorCode);
        Assert.Equal(2, world.Store.MacKeys.Count);

        // Source keys committed under version 1 are still detected after the switch.
        var again = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0009");
        Assert.Contains(again.CollisionGroups, g => g.CollisionKind == ImportCollisionKinds.Ledger);
    }

    [Fact]
    public async Task OnlyRecordsTheAuthorityAbandonedFreeTheirListSlotAndEachIdIsNominatedOncePerWindow()
    {
        var world = new C13ImportWorld();
        var abandoned = Guid.CreateVersion7();
        var refused = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        world.Store.AbandonmentCandidates.AddRange([(C13ImportWorld.Organization, abandoned), (C13ImportWorld.Organization, refused), (C13ImportWorld.OtherOrganization, other)]);
        foreach (var child in new[] { abandoned, refused, other })
        {
            world.Store.ChildLinks.Add(new EnterpriseForms.Domain.Features.RelatedForms.FormRecordRelationship
            {
                FormRecordRelationshipId = Guid.CreateVersion7(), TenantId = child == other ? C13ImportWorld.OtherOrganization : C13ImportWorld.Organization, FormRelationshipDefinitionId = Guid.CreateVersion7(),
                ParentFormRecordId = Guid.CreateVersion7(), ChildFormRecordId = child, LinkLifecycleState = "Active",
            });
        }

        var authority = new AbandoningAuthority(abandoned);
        var sweeper = new Application.Features.Imports.Sweeping.RegistrationAbandonmentSweeper(world.Store, authority, world.Clock, world.Options);
        var first = await sweeper.SweepAsync(Ct);

        Assert.Equal(3, first.NominatedRecords);
        Assert.Equal(1, first.AbandonedRecords);
        // One nomination per organization, each naming only its own records, then one confirming re-nomination of the abandoned id before
        // its cleanup (C16-AIR-12: the business acts only on the Authority's own answer).
        Assert.Equal(3, authority.Requests.Count);
        Assert.All(authority.Requests, r => Assert.All(r.FormRecordIds, id => Assert.Contains((r.OrganizationId, id), world.Store.AbandonmentCandidates)));
        Assert.Equal("Removed", world.Store.ChildLinks.Single(l => l.ChildFormRecordId == abandoned).LinkLifecycleState); // the slot is free
        Assert.Equal("Active", world.Store.ChildLinks.Single(l => l.ChildFormRecordId == refused).LinkLifecycleState); // a refusal frees nothing
        Assert.Equal("Active", world.Store.ChildLinks.Single(l => l.ChildFormRecordId == other).LinkLifecycleState);
        Assert.Single(world.Store.Audit, e => e.EventAction == AuditActions.RecordRegistrationAbandoned && e.FormRecordId == abandoned);

        // The next sweep nominates nothing again (terminal answer; refusals wait for the recheck interval) and records nothing twice.
        var second = await sweeper.SweepAsync(Ct);
        Assert.Equal(0, second.NominatedRecords);
        Assert.Single(world.Store.Audit, e => e.EventAction == AuditActions.RecordRegistrationAbandoned);
        world.Clock.Advance(TimeSpan.FromHours(world.Options.RegistrationAbandonmentRecheckHours + 1));
        Assert.Equal(2, (await sweeper.SweepAsync(Ct)).NominatedRecords);
    }

    [Fact]
    public async Task APlantedAbandonedCheckRowNeitherRemovesALiveChildLinkNorClaimsAnAbandonment()
    {
        // C16-AIR-12: a BusinessDb writer marks a live child record as abandoned; the Authority never abandoned it.
        var world = new C13ImportWorld();
        var live = Guid.CreateVersion7();
        world.Store.ChildLinks.Add(new EnterpriseForms.Domain.Features.RelatedForms.FormRecordRelationship
        {
            FormRecordRelationshipId = Guid.CreateVersion7(), TenantId = C13ImportWorld.Organization, FormRelationshipDefinitionId = Guid.CreateVersion7(),
            ParentFormRecordId = Guid.CreateVersion7(), ChildFormRecordId = live, LinkLifecycleState = "Active",
        });
        world.Store.AbandonmentChecks.Add(new RecordRegistrationAbandonmentCheck
        {
            RecordRegistrationAbandonmentCheckId = Guid.CreateVersion7(), TenantId = C13ImportWorld.Organization, FormRecordId = live, AbandonmentOutcomeName = AuthorityRecordRegistrationAbandonmentOutcomes.Abandoned,
            AbandonmentReasonCode = "PLANTED", AbandonmentSecurityCommandId = Guid.CreateVersion7(), AbandonmentCheckedOn = world.Clock.GetUtcNow(), AbandonmentCheckCount = 1,
        });

        var authority = new AbandoningAuthority(Guid.CreateVersion7()); // abandons nothing that exists here
        var result = await new Application.Features.Imports.Sweeping.RegistrationAbandonmentSweeper(world.Store, authority, world.Clock, world.Options).SweepAsync(Ct);

        Assert.Equal(0, result.CleanedUpRecords);
        Assert.Equal("Active", world.Store.ChildLinks.Single(l => l.ChildFormRecordId == live).LinkLifecycleState);
        Assert.DoesNotContain(world.Store.Audit, e => e.EventAction == AuditActions.RecordRegistrationAbandoned);
        Assert.Contains(authority.Requests, r => r.FormRecordIds.Contains(live)); // it was asked, not trusted
        Assert.NotNull(world.Store.AbandonmentChecks.Single().BusinessCleanupCompletedOn); // closed, so it is not asked every sweep
    }

    [Fact]
    public async Task AnOperatorWhoIsNeitherRequesterNorApproverCannotExecuteAnApprovedAction()
    {
        // C16-AIR-09: checked before anything runs, from the Authority's own approval record read as the caller.
        var world = new C13ImportWorld();
        await world.ImportCsvAsync(2, duplicates: true);
        var authority = new FakeOperatorAuthority(world, AuthorityImportOperatorActions.RotateImportDuplicateMacKey, null, expectedMacKeyVersion: 1, callerIsParty: false);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => Service(world, authority).ExecuteAsync(C13ImportWorld.As(Guid.CreateVersion7()), authority.ApprovalId, Ct));
        Assert.Equal(AuthorityImportOperatorErrorCodes.NotAllowed, refused.ErrorCode);
        Assert.Equal([1], world.Store.MacKeys.Select(k => k.DuplicateMacKeyVersion)); // nothing rotated
        Assert.Null(authority.Completion);
    }

    /// <summary>The Authority's abandonment answer: only <paramref name="abandon"/> is abandoned; everything else is not eligible.</summary>
    private sealed class AbandoningAuthority(Guid abandon) : IImportOperatorAuthority
    {
        public List<AuthorityAbandonRecordRegistrationsRequest> Requests { get; } = [];

        public Task<AuthorityAbandonRecordRegistrationsResult> AbandonRecordRegistrationsAsync(AuthorityAbandonRecordRegistrationsRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new AuthorityAbandonRecordRegistrationsResult([.. request.FormRecordIds.Select(id => id == abandon
                ? new AuthorityAbandonedRecordRegistration(id, AuthorityRecordRegistrationAbandonmentOutcomes.Abandoned, "STALE_REGISTRATION", Guid.CreateVersion7())
                : new AuthorityAbandonedRecordRegistration(id, AuthorityRecordRegistrationAbandonmentOutcomes.NotEligible, "RECORD_HAS_CHILDREN", null))], Guid.CreateVersion7()));
        }

        public Task<AuthorityImportOperatorApproval> RequestApprovalAsync(DelegatedUserContext user, AuthorityRequestImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApprovalList> ListApprovalsAsync(DelegatedUserContext user, AuthorityImportOperatorApprovalsQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApproval> GetApprovalAsync(DelegatedUserContext user, Guid importOperatorApprovalId, Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApproval> ApproveAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApproval> RejectAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApproval> WithdrawAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApproval> CompleteAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityCompleteImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>
    /// The Authority's operator approval port as the business sees it: one approval of the given action, decided by another person; the
    /// role, step-up and two-person checks themselves are the Authority's (covered by the Authority's C16ImportOperatorTests).
    /// </summary>
    private sealed class FakeOperatorAuthority(C13ImportWorld world, string action, Guid? jobId, string status = AuthorityImportOperatorApprovalStates.Approved, int? expectedMacKeyVersion = null, DateTimeOffset? decidedOn = null, bool callerIsParty = true)
        : IImportOperatorAuthority
    {
        public Guid ApprovalId { get; } = Guid.CreateVersion7();

        public string Status { get; set; } = status;

        public AuthorityCompleteImportOperatorApprovalRequest? Completion { get; private set; }

        private AuthorityImportOperatorApproval State() => new(ApprovalId, action, jobId, expectedMacKeyVersion, Operator, "results never confirmed after an outage", world.Clock.GetUtcNow().AddMinutes(-5),
            world.Clock.GetUtcNow().AddHours(23), Status, Status == AuthorityImportOperatorApprovalStates.Requested ? null : SecondOperator, decidedOn ?? world.Clock.GetUtcNow().AddMinutes(-1), null,
            Completion?.CompletedMacKeyVersion, Completion?.ReleasedLedgerEntryCount, false, Guid.CreateVersion7(), IsCallerDecider: callerIsParty); // the tests act as the approver

        public Task<AuthorityImportOperatorApproval> ApproveAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(State());

        public Task<AuthorityImportOperatorApproval> GetApprovalAsync(DelegatedUserContext user, Guid importOperatorApprovalId, Guid organizationId, CancellationToken cancellationToken) => Task.FromResult(State());

        public Task<AuthorityImportOperatorApproval> CompleteAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityCompleteImportOperatorApprovalRequest request, CancellationToken cancellationToken)
        {
            Completion = request;
            Status = AuthorityImportOperatorApprovalStates.Completed;
            return Task.FromResult(State());
        }

        public Task<AuthorityImportOperatorApproval> RequestApprovalAsync(DelegatedUserContext user, AuthorityRequestImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApprovalList> ListApprovalsAsync(DelegatedUserContext user, AuthorityImportOperatorApprovalsQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApproval> RejectAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityImportOperatorApproval> WithdrawAsync(DelegatedUserContext user, Guid importOperatorApprovalId, AuthorityDecideImportOperatorApprovalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorityAbandonRecordRegistrationsResult> AbandonRecordRegistrationsAsync(AuthorityAbandonRecordRegistrationsRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
