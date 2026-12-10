using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Catalogue;
using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sharing;
using AuthorizationAuthority.Infrastructure.Archive;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Archive delivery invariants (G14, SEC-P12): the body that leaves the authority is byte-identical to the digested,
/// hash-chained body; redelivery is idempotent; a tampered or non-canonical body quarantines the organization instead
/// of being archived; an outage leaves the entry Pending without quarantine. A-F12 regression: the body column was
/// jsonb, so every archived body differed from its digest and the Azurite 409 read-back path quarantined SEC-P12.
/// </summary>
public sealed class ArchiveProcessorTests
{
    private static readonly Guid Org = Guid.CreateVersion7();

    /// <summary>
    /// SEC-BL-01 WP-5b (A-6 §26): every stream is D+-enabled, so the processor needs its durability (pinned sentinel, record stores, finding store);
    /// without it the stream is never evaluated (<see cref="ArchiveProcessor.DurabilityNotComposedCode"/>, fail closed).
    /// </summary>
    private static ArchiveProcessor DPlusProcessor(FakeStore store, InMemorySecurityEventArchive archive)
    {
        var stores = new DPlusTestStores();
        stores.ProvisionAsync(archive, DateTimeOffset.UtcNow).GetAwaiter().GetResult();
        return new ArchiveProcessor(store, archive, TimeProvider.System, null, new AuthorizationAuthority.Infrastructure.Archive.InMemoryJournalVerificationFindingStore(), stores.Durability);
    }

    [Fact]
    public void JournalChainDigestIsTheSha256OfTheExactStoredBodyBytes()
    {
        var state = new OrganizationAuthorizationState { OrganizationId = Org };
        var entry = JournalChain.Append(state, JournalStreamNames.Authorization, 1, "Test", new { value = "Café", n = 1 }, null, null, TimeProvider.System);
        Assert.Equal(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(entry.JournalEventBodyJson)), entry.JournalEventDigest);
        Assert.Equal(entry.JournalEventDigest, state.LatestSecurityJournalDigest);
    }

    [Fact]
    public async Task CanonicalEntryIsAnchoredAndRedeliveryOfTheSameBytesIsIdempotent()
    {
        var store = new FakeStore(Org);
        var entry = store.AddPending(1);
        var archive = new InMemorySecurityEventArchive();
        var processor = DPlusProcessor(store, archive);

        Assert.Equal(1, await processor.ProcessOrganizationAsync(Org, CancellationToken.None));
        Assert.Equal(ArchiveDeliveryStates.Anchored, entry.ArchiveDeliveryState);
        Assert.NotNull(entry.ArchiveReceiptReference);

        entry.ArchiveDeliveryState = ArchiveDeliveryStates.Pending; // simulate a lost acknowledgement
        Assert.Equal(1, await processor.ProcessOrganizationAsync(Org, CancellationToken.None));
        Assert.Equal(ArchiveDeliveryStates.Anchored, entry.ArchiveDeliveryState);
        Assert.False(store.State.IntegrityQuarantineEnabled);
    }

    [Fact]
    public async Task BodyThatNoLongerMatchesItsDigestIsNeverArchivedAndQuarantinesTheOrganization()
    {
        var store = new FakeStore(Org);
        var entry = store.AddPending(1);
        entry.JournalEventBodyJson = entry.JournalEventBodyJson.Replace("Test", "Tampered", StringComparison.Ordinal);
        var archive = new InMemorySecurityEventArchive();
        var processor = DPlusProcessor(store, archive);

        Assert.Equal(0, await processor.ProcessOrganizationAsync(Org, CancellationToken.None));
        Assert.Equal(ArchiveDeliveryStates.VerificationFailed, entry.ArchiveDeliveryState);
        Assert.Equal(ArchiveProcessor.JournalBodyDigestMismatch, entry.LastArchiveErrorCode);
        Assert.True(store.State.IntegrityQuarantineEnabled);
        Assert.Equal(ArchiveProcessor.JournalBodyDigestMismatch, store.State.IntegrityQuarantineReasonCode);
        Assert.Null(entry.ArchiveReceiptReference);
    }

    [Fact]
    public async Task ArchivedBytesThatDifferFromTheJournalAreAConflictNotAnOverwrite()
    {
        var store = new FakeStore(Org);
        var entry = store.AddPending(1);
        var archive = new InMemorySecurityEventArchive();
        var other = System.Text.Encoding.UTF8.GetBytes("{\"forged\":true}");
        await archive.AppendAsync(Org, JournalStreamNames.Authorization, 1, other, SHA256.HashData(other), CancellationToken.None);
        var processor = DPlusProcessor(store, archive);

        Assert.Equal(0, await processor.ProcessOrganizationAsync(Org, CancellationToken.None));
        Assert.Equal(ArchiveDeliveryStates.VerificationFailed, entry.ArchiveDeliveryState);
        Assert.Equal("ARCHIVE_BODY_MISMATCH", store.State.IntegrityQuarantineReasonCode);
    }

    [Fact]
    public async Task ArchiveOutageKeepsTheEntryPendingWithoutQuarantine()
    {
        // WP-5b: with D+ composed, an archive outage leaves the entry Pending with the outage message (no finding, no quarantine).
        var store = new FakeStore(Org);
        var entry = store.AddPending(1);
        var stores = new DPlusTestStores();
        await stores.PinAsync("pinned-instance", DateTimeOffset.UtcNow);
        var processor = new ArchiveProcessor(store, new UnavailableSecurityEventArchive("paused"), TimeProvider.System, null,
            new AuthorizationAuthority.Infrastructure.Archive.InMemoryJournalVerificationFindingStore(), stores.Durability);

        Assert.Equal(0, await processor.ProcessOrganizationAsync(Org, CancellationToken.None));
        Assert.Equal(ArchiveDeliveryStates.Pending, entry.ArchiveDeliveryState);
        Assert.Equal("paused", entry.LastArchiveErrorCode);
        Assert.Equal(1, entry.ArchiveAttemptCount);
        Assert.False(store.State.IntegrityQuarantineEnabled);

        // Without the D+ durability the stream is never evaluated (fail closed); nothing is delivered.
        var archive = new InMemorySecurityEventArchive();
        Assert.Equal(0, await new ArchiveProcessor(store, archive, TimeProvider.System).ProcessOrganizationAsync(Org, CancellationToken.None));
        Assert.Equal((ArchiveDeliveryStates.Pending, ArchiveProcessor.DurabilityNotComposedCode), (entry.ArchiveDeliveryState, entry.LastArchiveErrorCode));
        Assert.Null(await archive.ReadAsync(Org, JournalStreamNames.Authorization, 1, CancellationToken.None));
    }

    private sealed class FakeStore(Guid organizationId) : IAuthorityStore, IAuthorityScope
    {
        // E3-M2e ports (not used by these tests).
        public Task<List<ContentDataKeyBinding>> FindDataKeyBindingsAsync(IReadOnlyCollection<Guid> dataKeyIdentifiers, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> OrganizationHasDataKeyBindingsAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException(); // E3-M2f-2 (not used here)

        // E3-M2f-3b capability-refusal evidence port: not used by these tests.
        public Task SetCapabilityEvidenceLockTimeoutAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DateTimeOffset> StartCapabilityEvidenceLookupAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsCapabilityRefusalEvidenceIndexUsableAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CapabilityRefusalEvidenceRow>> GetNewestCapabilityRefusalEvidenceAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<ContentDataKeyBinding>> GetDataKeyBindingsForOperationAsync(Guid contentChangeOperationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddDataKeyBindings(IEnumerable<ContentDataKeyBinding> bindings) => throw new NotSupportedException();

        public Task RequireDataKeyLedgerAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<PlatformJournalEntry>> GetLatestPlatformJournalEntriesAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ISearchIndexStore SearchIndex => throw new NotSupportedException();

        public ISearchAccessStore SearchAccess => throw new NotSupportedException();

        public OrganizationAuthorizationState State { get; } = new() { OrganizationId = organizationId };

        public List<SecurityJournalEntry> Entries { get; } = [];

        public SecurityJournalEntry AddPending(long revision)
        {
            var entry = JournalChain.Append(State, JournalStreamNames.Authorization, revision, "Test", new { kind = "Test", revision }, null, null, TimeProvider.System);
            Entries.Add(entry);
            return entry;
        }

        public Task<IAuthorityScope> BeginScopeAsync(CancellationToken ct) => Task.FromResult<IAuthorityScope>(this);

        public Task<IAuthorityScope> BeginReadOnlySnapshotScopeAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetOrganizationsWithPendingWorkAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([organizationId]);

        public Task<IReadOnlyList<Guid>> GetAllOrganizationIdsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([organizationId]);

        public Task<IReadOnlyList<OrganizationChangeMarker>> GetOrganizationChangeMarkersAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<OrganizationAuthorizationState?> LockOrganizationAsync(Guid org, CancellationToken ct) => Task.FromResult<OrganizationAuthorizationState?>(org == organizationId ? State : null);

        public Task RequireContentAcceptanceFloorAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<List<SecurityJournalEntry>> GetPendingJournalEntriesAsync(Guid org, int limit, CancellationToken ct) => Task.FromResult(Entries.Where(e => e.OrganizationId == org && e.ArchiveDeliveryState == ArchiveDeliveryStates.Pending).Take(limit).ToList());

        public Task<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformJournalHead?> LockPlatformJournalAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformJournalHead?> ReadPlatformJournalAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddPlatformJournalHead(AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformJournalHead head) => throw new NotSupportedException();

        public void AddPlatformJournalEntry(AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformJournalEntry entry) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformJournalEntry>> GetPendingPlatformJournalEntriesAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountPendingPlatformArchiveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperator?> FindPlatformOperatorAsync(Guid platformOperatorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperator?> FindPlatformOperatorByIdentityAsync(string issuerUri, string subjectIdentifier, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperator>> GetPlatformOperatorsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddPlatformOperator(AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperator platformOperator) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorChangeProposal?> FindPlatformOperatorProposalAsync(Guid proposalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorChangeProposal>> GetPlatformOperatorProposalsAsync(DateTimeOffset createdSince, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddPlatformOperatorProposal(AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorChangeProposal proposal) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorApproval?> FindPlatformApprovalAsync(Guid platformOperatorApprovalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorApproval>> GetPlatformApprovalsForRequestAsync(Guid organizationMembershipRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorApproval>> GetPendingPlatformApprovalsForOperatorAsync(Guid platformOperatorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorApproval>> GetPlatformApprovalsForRequestsAsync(IReadOnlyCollection<Guid> organizationMembershipRequestIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddPlatformApproval(AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorApproval approval) => throw new NotSupportedException();

        public Task<bool> IsPlatformEvidenceUsedAsync(string evidenceUseIdentifier, byte[] evidenceUseSha256, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorEvidenceUse?> FindPlatformEvidenceUseAsync(Guid platformOperatorEvidenceUseId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddPlatformEvidenceUse(AuthorizationAuthority.Domain.Features.PlatformOperators.PlatformOperatorEvidenceUse evidenceUse) => throw new NotSupportedException();

        public Task<PlatformRequestStorePage> SearchMembershipRequestsAsync(PlatformMembershipRequestQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOnboardingRequest?> FindOnboardingRequestAsync(Guid organizationOnboardingRequestId, bool lockForUpdate, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOnboardingRequest?> FindOnboardingRequestByIdempotencyKeyAsync(Guid platformOperatorId, string idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOnboardingRequest?> FindOnboardingRequestByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<OrganizationOnboardingRequest>> GetOpenOnboardingRequestsByNameAsync(string normalizedName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddOnboardingRequest(OrganizationOnboardingRequest request) => throw new NotSupportedException();

        public Task<List<OrganizationOnboardingOwner>> GetOnboardingOwnersAsync(Guid organizationOnboardingRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOnboardingOwner?> FindOnboardingOwnerAsync(Guid organizationOnboardingOwnerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddOnboardingOwner(OrganizationOnboardingOwner owner) => throw new NotSupportedException();

        public Task<List<OrganizationOnboardingApproval>> GetOnboardingApprovalsAsync(Guid organizationOnboardingRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<OrganizationOnboardingApproval>> GetOnboardingApprovalsForRequestsAsync(IReadOnlyCollection<Guid> organizationOnboardingRequestIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOnboardingApproval?> FindOnboardingApprovalAsync(Guid organizationOnboardingApprovalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddOnboardingApproval(OrganizationOnboardingApproval approval) => throw new NotSupportedException();

        public Task<OnboardingRequestStorePage> SearchOnboardingRequestsAsync(OnboardingRequestQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<OrganizationDirectoryRow>> GetOrganizationDirectoryRowsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountOrganizationsBindingIdentityAsync(string issuerUri, string subjectIdentifier, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOwnerRecoveryCase?> FindOwnerRecoveryCaseAsync(Guid organizationOwnerRecoveryCaseId, bool lockForUpdate, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOwnerRecoveryCase?> FindOwnerRecoveryCaseByIdempotencyKeyAsync(Guid platformOperatorId, string idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOwnerRecoveryCase?> FindOpenOwnerRecoveryCaseAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddOwnerRecoveryCase(OrganizationOwnerRecoveryCase recoveryCase) => throw new NotSupportedException();

        public Task<List<OrganizationOwnerRecoverySubject>> GetOwnerRecoverySubjectsAsync(Guid organizationOwnerRecoveryCaseId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOwnerRecoverySubject?> FindOwnerRecoverySubjectAsync(Guid organizationOwnerRecoverySubjectId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddOwnerRecoverySubject(OrganizationOwnerRecoverySubject subject) => throw new NotSupportedException();

        public Task<List<OrganizationOwnerRecoveryApproval>> GetOwnerRecoveryApprovalsAsync(Guid organizationOwnerRecoveryCaseId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<OrganizationOwnerRecoveryApproval>> GetOwnerRecoveryApprovalsForCasesAsync(IReadOnlyCollection<Guid> organizationOwnerRecoveryCaseIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationOwnerRecoveryApproval?> FindOwnerRecoveryApprovalAsync(Guid organizationOwnerRecoveryApprovalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddOwnerRecoveryApproval(OrganizationOwnerRecoveryApproval approval) => throw new NotSupportedException();

        public Task<OwnerRecoveryStorePage> SearchOwnerRecoveryCasesAsync(OwnerRecoveryQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<OrganizationRecoveredOwnerProbation>> GetActiveRecoveredOwnerProbationsAsync(Guid organizationId, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(new List<OrganizationRecoveredOwnerProbation>());

        public Task<OrganizationRecoveredOwnerProbation?> FindRecoveredOwnerProbationAsync(Guid organizationRecoveredOwnerProbationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddRecoveredOwnerProbation(OrganizationRecoveredOwnerProbation probation) => throw new NotSupportedException();

        public Task<int> CountSessionsCreatedSinceAsync(Guid identityBindingId, DateTimeOffset since, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<OrganizationAuthorizationState?> ReadOrganizationAsync(Guid org, CancellationToken ct) => throw new NotSupportedException();

        public void AddOrganization(OrganizationAuthorizationState state) => throw new NotSupportedException();

        public Task<IdentityBinding?> FindIdentityBindingAsync(Guid org, string issuer, string subject, CancellationToken ct) => throw new NotSupportedException();

        public Task<IdentityBinding?> FindIdentityBindingByUserAsync(Guid org, Guid userId, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<IdentityBinding>> GetIdentityBindingsAsync(Guid org, CancellationToken ct) => throw new NotSupportedException();

        public void AddIdentityBinding(IdentityBinding binding) => throw new NotSupportedException();

        public Task<IdentityBinding?> FindIdentityBindingForUpdateAsync(Guid organizationId, Guid authorityUserId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.Sessions.AuthenticatedSession>> GetUnrevokedSessionsAsync(Guid identityBindingId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OrganizationRoleChangeProposal?> FindRoleChangeProposalAsync(Guid organizationId, Guid proposalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<OrganizationRoleChangeProposal>> GetRoleChangeProposalsAsync(Guid organizationId, DateTimeOffset createdSince, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddRoleChangeProposal(OrganizationRoleChangeProposal proposal) => throw new NotSupportedException();

        public Task<OrganizationMembershipRequest?> FindMembershipRequestAsync(Guid organizationId, Guid requestId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<OrganizationMembershipRequest>> GetMembershipRequestsAsync(Guid organizationId, DateTimeOffset createdSince, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddMembershipRequest(OrganizationMembershipRequest request) => throw new NotSupportedException();

        public Task<AuthorityResource?> FindResourceAsync(Guid org, string type, Guid id, CancellationToken ct) => throw new NotSupportedException();

        public void AddResource(AuthorityResource resource) => throw new NotSupportedException();

        public Task<ShareResourceMetadata?> FindShareMetadataAsync(Guid org, Guid recordShareId, CancellationToken ct) => throw new NotSupportedException();

        public void AddShareMetadata(ShareResourceMetadata metadata) => throw new NotSupportedException();

        public Task<List<ShareResourceMetadata>> FindShareMetadataByParentAsync(Guid org, Guid parentRecordShareId, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorityResource>> GetActiveResourcesByParentAsync(Guid org, Guid parent, IReadOnlyCollection<string> types, CancellationToken ct) => Task.FromResult(new List<AuthorityResource>());

        public Task<OrganizationProtectionPolicy?> FindProtectionPolicyAsync(Guid org, CancellationToken ct) => Task.FromResult<OrganizationProtectionPolicy?>(null);

        public void AddProtectionPolicy(OrganizationProtectionPolicy policy) => throw new NotSupportedException();

        public Task<List<AuthorityRelationshipEdge>> GetActiveEdgesAsync(Guid org, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<ShareResourceMetadata>> GetActiveShareMetadataWithExpiryAsync(Guid org, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorityRelationshipEdge>> GetActiveShareEdgesAsync(Guid org, IReadOnlyCollection<Guid> recordShareIds, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorityRelationshipEdge>> GetActiveTeamMemberEdgesAsync(Guid org, IReadOnlyCollection<Guid> teamIds, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorityRelationshipEdge>> GetRelationshipEdgeHistoryAsync(Guid organizationId, string resourceTypeName, Guid resourceEntityId, string relationshipName, string subjectTypeName, Guid subjectEntityId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Dictionary<Guid, long?>> GetCommittedRevisionsAsync(Guid organizationId, IReadOnlyCollection<Guid> securityCommandIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddEdge(AuthorityRelationshipEdge edge) => throw new NotSupportedException();

        public Task<SecurityCommand?> FindCommandByIdempotencyKeyAsync(Guid org, string key, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<string>> GetCommandPayloadsAsync(Guid organizationId, IReadOnlyCollection<string> commandKinds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SecurityCommand?> FindCommandAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();

        public void AddCommand(SecurityCommand command) => throw new NotSupportedException();

        public void AddOutboxEvent(ProjectionOutboxEvent outboxEvent) => throw new NotSupportedException();

        public Task<ProjectionOutboxEvent?> FindOutboxEventAsync(Guid org, long revision, CancellationToken ct) => throw new NotSupportedException();

        public void AddJournalEntry(SecurityJournalEntry entry) => throw new NotSupportedException();

        public Task<SecurityJournalEntry?> FindContentCommitJournalEntryAsync(Guid org, Guid operation, CancellationToken ct) => throw new NotSupportedException();

        public Task<SecurityJournalEntry?> FindJournalEntryAsync(Guid org, string stream, long revision, CancellationToken ct) => throw new NotSupportedException();

        public Task<int> CountPendingArchiveAsync(Guid org, string stream, CancellationToken ct) => throw new NotSupportedException();

        public Task<RecordContentHead?> FindContentHeadAsync(Guid org, Guid recordId, bool lockForUpdate, CancellationToken ct) => throw new NotSupportedException();

        public void AddContentHead(RecordContentHead head) => throw new NotSupportedException();

        public Task<ContentChangeOperation?> FindOperationByIdempotencyKeyAsync(Guid org, string key, CancellationToken ct) => throw new NotSupportedException();

        public Task<ContentChangeOperation?> FindOperationAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();

        public void AddOperation(ContentChangeOperation operation) => throw new NotSupportedException();

        public void AddCandidateLeaves(IEnumerable<ContentCandidateLeaf> leaves) => throw new NotSupportedException();

        public Task<List<ContentCandidateLeaf>> GetCandidateLeavesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();

        public void AddManifestCommit(RecordManifestCommit commit) => throw new NotSupportedException();

        public void AddManifestLeaves(IEnumerable<RecordManifestLeaf> leaves) => throw new NotSupportedException();

        public Task<List<ContentItemIdentity>> FindItemIdentitiesAsync(IReadOnlyCollection<Guid> manifestItemIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddItemIdentities(IEnumerable<ContentItemIdentity> identities) => throw new NotSupportedException();

        public Task<List<Guid>> FindAcceptedItemIdsAsync(IReadOnlyCollection<Guid> manifestItemIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<List<RecordManifestLeaf>> GetManifestLeavesAsync(Guid commitId, CancellationToken ct) => throw new NotSupportedException();

        public Task<RecordManifestCommit?> FindManifestCommitByOperationAsync(Guid organizationId, Guid formRecordId, Guid committedOperationId, CancellationToken ct) => Task.FromResult<RecordManifestCommit?>(null);

        public Task<List<RecordManifestCommit>> GetManifestCommitsAsync(Guid organizationId, Guid formRecordId, long afterRevision, int limit, CancellationToken ct) => Task.FromResult(new List<RecordManifestCommit>());

        public Task<List<RecordAttachmentLeaf>> GetAttachmentLeavesUpToRevisionAsync(Guid organizationId, Guid formRecordId, long maximumRevision, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<ManifestRevisionSummary> GetManifestRevisionSummaryAsync(Guid organizationId, Guid formRecordId, long maximumRevision, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<ContentChangeOperation>> GetOperationsAsync(IReadOnlyCollection<Guid> contentChangeOperationIds, CancellationToken ct) => Task.FromResult(new List<ContentChangeOperation>());

        public Task<IdentityBinding?> FindIdentityBindingByIdAsync(Guid identityBindingId, CancellationToken ct) => Task.FromResult<IdentityBinding?>(null);

        public void AddContentCheckpoint(ContentIntegrityCheckpoint checkpoint) => throw new NotSupportedException();

        public Task<IntegrityKeyRegistration?> FindKeyRegistrationAsync(Guid org, string purpose, CancellationToken ct) => throw new NotSupportedException();

        public Task<IntegrityKeyRegistration?> FindKeyRegistrationForUpdateAsync(Guid org, string purpose, CancellationToken ct) => throw new NotSupportedException();

        public void AddKeyRegistration(IntegrityKeyRegistration registration) => throw new NotSupportedException();

        public Task<List<Guid>> GetActiveRecordIdsAsync(Guid org, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorityResource>> GetFormRecordResourcesAsync(Guid org, Guid form, IReadOnlyCollection<string> states, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorityResource>> GetResourcesAsync(Guid org, string type, IReadOnlyCollection<Guid> ids, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<RecordContentHead>> GetContentHeadsAsync(Guid org, IReadOnlyCollection<Guid> ids, CancellationToken ct) => throw new NotSupportedException();

        public void AddCatalogueSnapshot(SearchCatalogueSnapshot snapshot, IEnumerable<SearchCatalogueSnapshotEntry> entries) => throw new NotSupportedException();

        public Task<SearchCatalogueSnapshot?> FindCatalogueSnapshotAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<SearchCatalogueSnapshotEntry>> GetCatalogueSnapshotEntriesAsync(Guid id, int offset, int? limit, CancellationToken ct) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.Sessions.AuthenticatedSession?> FindSessionByDigestAsync(byte[] digest, CancellationToken ct) => throw new NotSupportedException();

        public void AddSession(AuthorizationAuthority.Domain.Features.Sessions.AuthenticatedSession session) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.FieldSearch.PublishedFormVersion?> FindLatestPublishedFormVersionAsync(Guid org, Guid form, CancellationToken ct) => Task.FromResult<AuthorizationAuthority.Domain.Features.FieldSearch.PublishedFormVersion?>(null);

        public void AddPublishedFormVersion(AuthorizationAuthority.Domain.Features.FieldSearch.PublishedFormVersion version) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.FieldSearch.PublishedFormVersion>> GetLatestPublishedFormVersionsAsync(Guid org, CancellationToken ct) => Task.FromResult(new List<AuthorizationAuthority.Domain.Features.FieldSearch.PublishedFormVersion>());

        public Task<List<AuthorizationAuthority.Domain.Features.FieldSearch.FieldSearchApproval>> GetFieldSearchApprovalsAsync(Guid org, Guid? form, CancellationToken ct) => Task.FromResult(new List<AuthorizationAuthority.Domain.Features.FieldSearch.FieldSearchApproval>());

        public void AddFieldSearchApproval(AuthorizationAuthority.Domain.Features.FieldSearch.FieldSearchApproval approval) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.FieldSearch.PublishedFormVersion>> GetPublishedFormVersionsAsync(Guid org, Guid form, CancellationToken ct) => Task.FromResult(new List<AuthorizationAuthority.Domain.Features.FieldSearch.PublishedFormVersion>());

        public Task<AuthorizationAuthority.Domain.Features.FieldSearch.FieldFormBinding?> FindFieldFormBindingAsync(Guid org, Guid field, CancellationToken ct) => Task.FromResult<AuthorizationAuthority.Domain.Features.FieldSearch.FieldFormBinding?>(null);

        public void AddFieldFormBinding(AuthorizationAuthority.Domain.Features.FieldSearch.FieldFormBinding binding) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.FieldSearch.FormVersionPublication?> FindPendingFormVersionPublicationAsync(Guid org, Guid form, CancellationToken ct) => Task.FromResult<AuthorizationAuthority.Domain.Features.FieldSearch.FormVersionPublication?>(null);

        public void AddFormVersionPublication(AuthorizationAuthority.Domain.Features.FieldSearch.FormVersionPublication publication) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.Catalogue.SearchCatalogueSnapshotEntry>> GetCatalogueSnapshotEntriesForRecordsAsync(Guid snapshot, IReadOnlyCollection<Guid> records, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorityResource>> GetResourcesByTypeAsync(Guid org, IReadOnlyCollection<string> types, IReadOnlyCollection<string> states, CancellationToken ct) => throw new NotSupportedException();

        public Task<Dictionary<Guid, int>> CountManifestCommitsAsync(Guid org, IReadOnlyCollection<Guid> records, CancellationToken ct) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.Catalogue.ProtectionCensusResult>> GetProtectionCensusResultsAsync(Guid org, Guid command, IReadOnlyCollection<Guid> records, CancellationToken ct) => throw new NotSupportedException();

        public void AddProtectionCensusResult(AuthorizationAuthority.Domain.Features.Catalogue.ProtectionCensusResult result) => throw new NotSupportedException();

        public Task<AuthorizationAuthority.Domain.Features.Catalogue.ProtectionCensusResult?> FindProtectionCensusResultAsync(Guid command, Guid record, Guid operation, CancellationToken ct) => throw new NotSupportedException();

        public void AddProtectionAttestation(AuthorizationAuthority.Domain.Features.Catalogue.ProtectionReconciliationAttestation attestation) => throw new NotSupportedException();

        public Task<List<AuthorizationAuthority.Domain.Features.Catalogue.ProtectionReconciliationAttestation>> GetLatestProtectionAttestationsAsync(Guid org, IReadOnlyCollection<Guid> commands, CancellationToken ct) => throw new NotSupportedException();
    }
}
