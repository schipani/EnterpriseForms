using DocumentSecurityRegistrationRow = AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityRegistration;
using DocumentAccessUnlockRow = AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAccessUnlock;
using DocumentPinAttemptRow = AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentPinAttempt;
using AuthorizationAuthority.Domain.Features.Catalogue;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using AuthorizationAuthority.Domain.Features.Sharing;
using ImportIdentityMappingApproval = AuthorizationAuthority.Domain.Features.Imports.ImportIdentityMappingApproval;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Single-threaded in-memory Authority store for content-protocol unit tests (Phase C5). It reproduces the store's data
/// contract, not PostgreSQL concurrency: lock ordering between security commands and content commits is covered by the
/// Docker integration tests (revocation race) and the code inspection recorded for U5.
/// </summary>
internal sealed class InMemoryAuthorityStore : IAuthorityStore
{
    /// <summary>SEC-BL-01 WP-5b: when true, pending journal queries and the gate's archive count reflect the journal (default: nothing pending).</summary>
    public bool RealJournalDelivery { get; set; }

    /// <summary>
    /// SEC-BL-01 E-6/E-7: the receipt verifier of this store. Unset: with <see cref="RealJournalDelivery"/> the fail-closed verifier (a test must
    /// compose a real one); without it, the test double that treats Anchored rows as delivered (this store models no archive).
    /// </summary>
    public IJournalReceiptVerifier? ReceiptVerifier { get; set; }

    public List<OrganizationAuthorizationState> Organizations { get; } = [];
    public List<IdentityBinding> Bindings { get; } = [];
    public List<AuthorityResource> Resources { get; } = [];
    public List<ShareResourceMetadata> ShareMetadata { get; } = [];
    public List<AuthorityRelationshipEdge> Edges { get; } = [];
    public List<ContentChangeOperation> Operations { get; } = [];
    public List<ContentCandidateLeaf> CandidateLeaves { get; } = [];
    public List<RecordContentHead> Heads { get; } = [];
    public List<RecordManifestCommit> Commits { get; } = [];
    public List<RecordManifestLeaf> ManifestLeaves { get; } = [];

    /// <summary>BL-DOCSEC-01 DS-2a WP-D (review M3): how many attachment-leaf inventory queries ran (one per record is the contract).</summary>
    public int AttachmentLeafQueryCount { get; set; }

    /// <summary>WP-D round-2 minor 1: the revision-summary (contiguity) queries served.</summary>
    public int RevisionSummaryQueryCount { get; set; }

    /// <summary>WP-D test hook: rewrites the rows the attachment-leaf query returns (simulates a store returning a foreign or inconsistent row).</summary>
    public Func<List<RecordAttachmentLeaf>, List<RecordAttachmentLeaf>>? AttachmentLeafRowsHook { get; set; }

    /// <summary>WP-D: set while a scope holds the organization lock (cleared when it is disposed); lets a test assert that work ran outside the lock.</summary>
    public int OrganizationLocksHeld { get; set; }

    /// <summary>WP-D: runs when the locked publication re-counts the accepted attachment-version dispositions (under the organization lock).</summary>
    public Action? DispositionCountsHook { get; set; }

    public List<ContentItemIdentity> ItemIdentities { get; } = [];

    /// <summary>E3-M2e: the data-key ledger. Emulates the global unique identifier and the P-1 binding guard (the real behaviour is PostgreSQL-only, gate E3-M2e-1).</summary>
    public List<ContentDataKeyBinding> DataKeyBindings { get; } = [];

    /// <summary>E3-M2e L-13: when set, every <see cref="IAuthorityScope.RequireDataKeyLedgerAsync"/> refuses as a store whose ledger is not enforced.</summary>
    public bool DataKeyLedgerRefused { get; set; }

    /// <summary>E3-M2e L-13: number of ledger verifications requested by the services under test.</summary>
    public int DataKeyLedgerChecks { get; private set; }

    /// <summary>E3-M2f-2 AM-F1: number of organization binding-existence queries (proves the CAP-F3 short-circuit).</summary>
    public int DataKeyBindingExistenceQueries { get; private set; }

    /// <summary>E3-M2f-2 CAP-F5: when set, every binding-existence query throws this (a store failure).</summary>
    public Exception? DataKeyBindingExistenceFailure { get; set; }
    public List<SecurityJournalEntry> Journal { get; } = [];

    /// <summary>C10 WP8: committed share document bindings.</summary>
    public List<ShareDocumentBinding> DocumentBindings { get; } = [];

    /// <summary>E3-M2f-3b: whether the evidence index is reported usable (T2-8).</summary>
    public bool EvidenceIndexUsable { get; set; } = true;

    /// <summary>E3-M2f-3b: the emulated AuthorityDb clock_timestamp().</summary>
    public Func<DateTimeOffset> EvidenceDatabaseClock { get; set; } = () => DateTimeOffset.UtcNow;
    public List<ContentIntegrityCheckpoint> Checkpoints { get; } = [];
    public List<IntegrityKeyRegistration> Keys { get; } = [];
    public List<SearchCatalogueSnapshot> Snapshots { get; } = [];
    public List<SecurityCommand> Commands { get; } = [];

    public List<ProjectionOutboxEvent> Outbox { get; } = [];
    public List<SearchCatalogueSnapshotEntry> SnapshotEntries { get; } = [];

    public List<AuthenticatedSession> Sessions { get; } = [];

    /// <summary>C-133 PD-3 fault injection: the next commit throws this exception (once).</summary>
    public Exception? FailNextCommit { get; set; }

    /// <summary>C8 M4-2: the next N no-wait organization locks report busy (a lock held by a security command).</summary>
    public int NoWaitLockBusyCount { get; set; }

    /// <summary>C8 M4-2: runs before every no-wait organization lock (e.g. a revocation that commits between check and lock).</summary>
    public Action? BeforeNoWaitLock { get; set; }

    /// <summary>C8 M4-2: no-wait lock attempts made.</summary>
    public int NoWaitLockAttempts { get; private set; }

    /// <summary>C8 M4-2: statement and transaction timeouts applied to audit-access scopes.</summary>
    public List<(int Statement, int Transaction)> AppliedAuditAccessTimeouts { get; } = [];

    /// <summary>C8 M4-2: when false, scopes do not implement IAuditAccessScope (a store that cannot bound the transaction).</summary>
    public bool SupportsAuditAccess { get; set; } = true;

    /// <summary>C8 M4-3: timeline source reads (commands and audit entries) issued by the timeline service.</summary>
    public int TimelineReads { get; set; }
    public List<PublishedFormVersion> PublishedVersions { get; } = [];
    public List<FieldSearchApproval> Approvals { get; } = [];

    public List<FieldFormBinding> FieldFormBindings { get; } = [];

    /// <summary>C-188 BF-1: staged publications (the real table allows at most one Pending per form; enforced on add).</summary>
    public List<FormVersionPublication> Publications { get; } = [];

    /// <summary>C-188: adds a binding with the real table's primary key (organization, field) enforced.</summary>
    public void AddFieldFormBindingForTest(FieldFormBinding binding)
    {
        if (FieldFormBindings.Any(b => b.OrganizationId == binding.OrganizationId && b.FieldDefinitionId == binding.FieldDefinitionId))
        {
            throw new InvalidOperationException("duplicate key value violates unique constraint pk_field_form_bindings");
        }

        FieldFormBindings.Add(binding);
    }
    public List<OrganizationProtectionPolicy> Policies { get; } = [];
    public List<ProtectionCensusResult> CensusResults { get; } = [];
    public List<ProtectionReconciliationAttestation> Attestations { get; } = [];
    public List<OrganizationRoleChangeProposal> Proposals { get; } = [];
    public List<OrganizationMembershipRequest> MembershipRequests { get; } = [];
    public List<PlatformOperator> PlatformOperators { get; } = [];
    public List<PlatformOperatorChangeProposal> PlatformProposals { get; } = [];
    public List<PlatformOperatorApproval> PlatformApprovals { get; } = [];
    public List<PlatformOperatorEvidenceUse> PlatformEvidenceUses { get; } = [];
    public List<PlatformJournalEntry> PlatformJournal { get; } = [];
    public PlatformJournalHead? PlatformHead { get; set; }
    public List<OrganizationOnboardingRequest> OnboardingRequests { get; } = [];
    public List<OrganizationOnboardingOwner> OnboardingOwners { get; } = [];
    public List<OrganizationOnboardingApproval> OnboardingApprovals { get; } = [];
    public List<OrganizationOwnerRecoveryCase> RecoveryCases { get; } = [];
    public List<OrganizationOwnerRecoverySubject> RecoverySubjects { get; } = [];
    public List<OrganizationOwnerRecoveryApproval> RecoveryApprovals { get; } = [];
    public List<OrganizationRecoveredOwnerProbation> RecoveryProbations { get; } = [];
    public int ScopeCommitCount { get; private set; }

    /// <summary>IX-1: the in-memory search index shared by every scope of this store.</summary>
    public InMemorySearchIndexStore SearchIndex => searchIndex ??= new InMemorySearchIndexStore(this);

    private InMemorySearchIndexStore? searchIndex;

    public InMemorySearchAccessStore SearchAccess => searchAccess ??= new InMemorySearchAccessStore();

    /// <summary>Phase C12 WP1: export authorizations and their download authorizations (tracked by reference, like every list here).</summary>
    public List<ExportAuthorization> ExportAuthorizations { get; } = [];

    public List<ExportDownloadAuthorization> ExportDownloadAuthorizations { get; } = [];

    private InMemoryExportAuthorizationStore? exports;

    public IExportAuthorizationStore ExportStore => exports ??= new InMemoryExportAuthorizationStore(this);

    private sealed class InMemoryExportAuthorizationStore(InMemoryAuthorityStore owner) : IExportAuthorizationStore
    {
        public Task<ExportAuthorization?> FindAsync(Guid exportAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ExportAuthorizations.FirstOrDefault(a => a.ExportAuthorizationId == exportAuthorizationId));

        public Task<ExportAuthorization?> FindByJobAsync(Guid organizationId, Guid exportJobId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ExportAuthorizations.FirstOrDefault(a => a.OrganizationId == organizationId && a.ExportJobId == exportJobId));

        public void Add(ExportAuthorization authorization)
        {
            if (owner.ExportAuthorizations.Any(a => a.OrganizationId == authorization.OrganizationId && a.ExportJobId == authorization.ExportJobId))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_export_authorization_job");
            }

            owner.ExportAuthorizations.Add(authorization);
        }

        public Task<ExportDownloadAuthorization?> FindDownloadAuthorizationAsync(Guid exportDownloadAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ExportDownloadAuthorizations.FirstOrDefault(d => d.ExportDownloadAuthorizationId == exportDownloadAuthorizationId));

        public void AddDownloadAuthorization(ExportDownloadAuthorization downloadAuthorization) => owner.ExportDownloadAuthorizations.Add(downloadAuthorization);

        public Task<DataGovernanceGrant?> FindGrantAsync(Guid dataGovernanceGrantId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DataGovernanceGrants.FirstOrDefault(g => g.DataGovernanceGrantId == dataGovernanceGrantId));

        public Task<List<DataGovernanceGrant>> ListGrantsAsync(Guid organizationId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DataGovernanceGrants.Where(g => g.OrganizationId == organizationId || g.TargetOrganizationId == organizationId).OrderByDescending(g => g.GrantRequestedOn).Take(limit).ToList());

        public void AddGrant(DataGovernanceGrant grant) => owner.DataGovernanceGrants.Add(grant);

        public Task<PublishedExportDocumentInventory?> GetPublishedExportDocumentInventoryAsync(Guid organizationId, Guid exportAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(PublishedExportDocumentInventory.Of(owner.ExportAuthorizations.FirstOrDefault(a => a.ExportAuthorizationId == exportAuthorizationId), organizationId));
    }

    /// <summary>Phase C17: data-governance grants (tracked by reference).</summary>
    public List<DataGovernanceGrant> DataGovernanceGrants { get; } = [];

    /// <summary>Phase C15: record access challenges, unlocks and attempt counters (tracked by reference; unique keys enforced on add).</summary>
    public List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessChallenge> RecordChallenges { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessUnlock> RecordUnlocks { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeAttempt> RecordChallengeAttempts { get; } = [];

    /// <summary>Phase C16: retention purge authorizations and accepted content dispositions.</summary>
    public List<AuthorizationAuthority.Domain.Features.Retention.RetentionPurgeAuthorization> RetentionAuthorizations { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.Retention.RecordContentDisposition> RecordContentDispositions { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.Retention.RetentionLegalHold> RetentionLegalHolds { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.Retention.FieldProtectionFirstUpgrade> FieldProtectionFirstUpgrades { get; } = [];

    private InMemoryRetentionStore? retention;

    public IRetentionAuthorityStore RetentionStore => retention ??= new InMemoryRetentionStore(this);

    private sealed class InMemoryRetentionStore(InMemoryAuthorityStore owner) : IRetentionAuthorityStore
    {
        public Task<AuthorizationAuthority.Domain.Features.Retention.RetentionPurgeAuthorization?> FindAuthorizationAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RetentionAuthorizations.FirstOrDefault(a => a.OrganizationId == organizationId && a.RetentionPurgeAuthorizationId == retentionPurgeAuthorizationId));

        public void AddAuthorization(AuthorizationAuthority.Domain.Features.Retention.RetentionPurgeAuthorization authorization) => owner.RetentionAuthorizations.Add(authorization);

        public Task<List<AuthorizationAuthority.Domain.Features.Retention.RecordContentDisposition>> GetDispositionsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordContentDispositions.Where(d => d.OrganizationId == organizationId && d.FormRecordId == formRecordId).ToList());

        public void AddDisposition(AuthorizationAuthority.Domain.Features.Retention.RecordContentDisposition disposition) => owner.RecordContentDispositions.Add(disposition);

        public Task<Dictionary<Guid, int>> GetAttachmentDispositionCountsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken)
        {
            owner.DispositionCountsHook?.Invoke();
            return Task.FromResult(owner.RecordContentDispositions.Where(d => d.OrganizationId == organizationId && formRecordIds.Contains(d.FormRecordId)
                && d.DispositionKindName == AuthorizationAuthority.Domain.Features.Retention.RecordContentDispositionKinds.AttachmentVersionDisposed)
                .GroupBy(d => d.FormRecordId).ToDictionary(g => g.Key, g => g.Count()));
        }

        public Task<List<AuthorizationAuthority.Domain.Features.Retention.RecordContentDisposition>> GetOrganizationDispositionsAsync(Guid organizationId, string dispositionKindName, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordContentDispositions.Where(d => d.OrganizationId == organizationId && d.DispositionKindName == dispositionKindName).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.Retention.RetentionLegalHold>> GetLegalHoldsAsync(Guid organizationId, bool activeOnly, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RetentionLegalHolds.Where(h => h.OrganizationId == organizationId && (!activeOnly || h.HoldStatusName == AuthorizationAuthority.Domain.Features.Retention.RetentionLegalHoldStates.Active)).ToList());

        public void AddLegalHold(AuthorizationAuthority.Domain.Features.Retention.RetentionLegalHold hold) => owner.RetentionLegalHolds.Add(hold);

        public Task<AuthorizationAuthority.Domain.Features.Retention.FieldProtectionFirstUpgrade?> FindFirstProtectionUpgradeAsync(Guid organizationId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.FieldProtectionFirstUpgrades.FirstOrDefault(u => u.OrganizationId == organizationId && u.FieldDefinitionId == fieldDefinitionId));

        public void AddFirstProtectionUpgrade(AuthorizationAuthority.Domain.Features.Retention.FieldProtectionFirstUpgrade upgrade)
        {
            if (owner.FieldProtectionFirstUpgrades.Any(u => u.OrganizationId == upgrade.OrganizationId && u.FieldDefinitionId == upgrade.FieldDefinitionId))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_field_protection_first_upgrade_field");
            }

            owner.FieldProtectionFirstUpgrades.Add(upgrade);
        }
    }

    // BL-DOCSEC-01 DS-1: document security policy, intents, registrations and the legacy set (the same filters as the PostgreSQL store).
    public List<AuthorizationAuthority.Domain.Features.DocumentSecurity.OrganizationDocumentSecurityPolicy> DocumentSecurityPolicies { get; } = [];
    public List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent> DocumentIntents { get; } = [];
    public List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityRegistration> DocumentRegistrations { get; } = [];
    public List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityLegacyAttachment> DocumentLegacyAttachments { get; } = [];
    public List<DocumentAccessUnlockRow> DocumentUnlocks { get; } = [];
    public List<DocumentPinAttemptRow> DocumentPinAttempts { get; } = [];

    private InMemoryDocumentSecurityStore? documentSecurity;

    public IDocumentSecurityStore DocumentSecurityStore => documentSecurity ??= new InMemoryDocumentSecurityStore(this);

    private sealed class InMemoryDocumentSecurityStore(InMemoryAuthorityStore owner) : IDocumentSecurityStore
    {
        public Task<AuthorizationAuthority.Domain.Features.DocumentSecurity.OrganizationDocumentSecurityPolicy?> FindPolicyAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentSecurityPolicies.FirstOrDefault(p => p.OrganizationId == organizationId));

        public void AddPolicy(AuthorizationAuthority.Domain.Features.DocumentSecurity.OrganizationDocumentSecurityPolicy policy)
        {
            if (owner.DocumentSecurityPolicies.Any(p => p.OrganizationId == policy.OrganizationId))
            {
                throw new InvalidOperationException("uq_organization_document_security_policy_org");
            }

            owner.DocumentSecurityPolicies.Add(policy);
        }

        public Task<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent?> FindIntentAsync(Guid organizationId, Guid documentAttachmentIntentId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.FirstOrDefault(i => i.OrganizationId == organizationId && i.DocumentAttachmentIntentId == documentAttachmentIntentId));

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent>> GetOpenIntentsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.Where(i => i.OrganizationId == organizationId && i.IntentStateName == "Open" && fileAttachmentIds.Contains(i.FileAttachmentId))
                .OrderBy(i => i.DocumentAttachmentIntentId).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent>> GetConsumedIntentsForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.Where(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId && i.IntentStateName == "Consumed")
                .OrderBy(i => i.DocumentAttachmentIntentId).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent>> GetConsumedImportIntentsAsync(Guid organizationId, Guid importAuthorizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.Where(i => i.OrganizationId == organizationId && i.ImportAuthorizationId == importAuthorizationId && i.FormRecordId == formRecordId
                && i.IntentKindName == "Import" && i.IntentStateName == "Consumed").OrderBy(i => i.DocumentAttachmentIntentId).ToList());

        public Task<bool> AnyIntentForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.Any(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId));

        public Task<bool> NewAttachmentIntentExistsAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.Any(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId && i.ReplacedAttachmentVersionNumber == null));

        public void AddIntent(AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent intent)
        {
            if (intent.ReplacedAttachmentVersionNumber is null && owner.DocumentIntents.Any(i => i.OrganizationId == intent.OrganizationId && i.FileAttachmentId == intent.FileAttachmentId && i.ReplacedAttachmentVersionNumber == null))
            {
                throw new InvalidOperationException("uq_document_attachment_intent_new_attachment");
            }

            owner.DocumentIntents.Add(intent);
        }

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent>> GetOpenIntentsExpiredBeforeAsync(DateTimeOffset expiredBefore, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.Where(i => i.IntentStateName == "Open" && i.IntentExpiresOn < expiredBefore).OrderBy(i => i.IntentExpiresOn).ThenBy(i => i.DocumentAttachmentIntentId).Take(limit).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityRegistration>> GetRegistrationsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentRegistrations.Where(r => r.OrganizationId == organizationId && fileAttachmentIds.Contains(r.FileAttachmentId)).ToList());

        public void AddRegistration(AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityRegistration registration)
        {
            if (owner.DocumentRegistrations.Any(r => r.OrganizationId == registration.OrganizationId && r.FileAttachmentId == registration.FileAttachmentId))
            {
                throw new InvalidOperationException("uq_document_security_registration_attachment");
            }

            owner.DocumentRegistrations.Add(registration);
        }

        public Task<HashSet<Guid>> GetLegacyAttachmentIdsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentLegacyAttachments.Where(l => l.OrganizationId == organizationId && fileAttachmentIds.Contains(l.FileAttachmentId)).Select(l => l.FileAttachmentId).ToHashSet());

        public void AddLegacyAttachments(IEnumerable<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityLegacyAttachment> rows) => owner.DocumentLegacyAttachments.AddRange(rows);

        public Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetCurrentAttachmentLeavesAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult((from head in owner.Heads
                             join leaf in owner.ManifestLeaves on head.CurrentRecordManifestCommitId equals leaf.RecordManifestCommitId
                             where head.OrganizationId == organizationId && leaf.ManifestItemKindCode == (byte)AuthorizationAuthority.Contracts.V1.ManifestItemKind.Attachment
                             select (head.FormRecordId, leaf.ManifestItemId)).Distinct().ToList());

        public Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetAcceptedAttachmentLeavesPageAsync(Guid organizationId, (Guid FileAttachmentId, Guid FormRecordId)? after, int limit, CancellationToken cancellationToken) =>
            Task.FromResult((from commit in owner.Commits
                             join leaf in owner.ManifestLeaves on commit.RecordManifestCommitId equals leaf.RecordManifestCommitId
                             where commit.OrganizationId == organizationId && leaf.ManifestItemKindCode == (byte)AuthorizationAuthority.Contracts.V1.ManifestItemKind.Attachment
                             select (FormRecordId: commit.FormRecordId, FileAttachmentId: leaf.ManifestItemId))
                .Distinct()
                .Where(p => after is not { } last || p.FileAttachmentId.CompareTo(last.FileAttachmentId) > 0 || (p.FileAttachmentId == last.FileAttachmentId && p.FormRecordId.CompareTo(last.FormRecordId) > 0))
                .OrderBy(p => p.FileAttachmentId).ThenBy(p => p.FormRecordId).Take(limit).ToList());

        public Task<(int AttachmentCount, int RecordCount)> CountCurrentAttachmentsWithoutVersionEvidenceAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            var rows = (from head in owner.Heads
                        join leaf in owner.ManifestLeaves on head.CurrentRecordManifestCommitId equals leaf.RecordManifestCommitId
                        where head.OrganizationId == organizationId && head.ContentHeadPurgedOn == null && leaf.ManifestItemKindCode == (byte)AuthorizationAuthority.Contracts.V1.ManifestItemKind.Attachment && leaf.AttachmentVersionNumber == null
                        select (head.FormRecordId, leaf.ManifestItemId)).ToList();
            return Task.FromResult((rows.Select(r => r.ManifestItemId).Distinct().Count(), rows.Select(r => r.FormRecordId).Distinct().Count()));
        }

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityRegistration>> GetOrganizationRegistrationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentRegistrations.Where(r => r.OrganizationId == organizationId).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityLegacyAttachment>> GetOrganizationLegacyAttachmentsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentLegacyAttachments.Where(l => l.OrganizationId == organizationId).OrderBy(l => l.FileAttachmentId).ToList());

        // ---- BL-DOCSEC-01 DS-2a (the in-memory store has no transactions; counter updates are atomic under one lock) ----

        public Task<List<DocumentSecurityRegistrationRow>> GetRecordRegistrationsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentRegistrations.Where(r => r.OrganizationId == organizationId && r.FormRecordId == formRecordId).OrderBy(r => r.FileAttachmentId).ToList());

        public Task<List<DocumentSecurityRegistrationRow>> GetLineageRegistrationsAsync(Guid organizationId, Guid pinProtectionLineageId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentRegistrations.Where(r => r.OrganizationId == organizationId && r.PinProtectionLineageId == pinProtectionLineageId).OrderBy(r => r.FileAttachmentId).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent>> GetRecordOpenIntentsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DocumentIntents.Where(i => i.OrganizationId == organizationId && i.FormRecordId == formRecordId && i.IntentStateName == "Open").OrderBy(i => i.DocumentAttachmentIntentId).ToList());

        public void AddUnlock(DocumentAccessUnlockRow unlock)
        {
            lock (owner.DocumentUnlocks)
            {
                owner.DocumentUnlocks.Add(unlock);
            }
        }

        public Task<List<DocumentAccessUnlockRow>> GetUnrevokedUnlocksAsync(Guid organizationId, Guid fileAttachmentId, Guid authorityUserId, Guid authenticatedSessionId, CancellationToken cancellationToken)
        {
            lock (owner.DocumentUnlocks)
            {
                return Task.FromResult(owner.DocumentUnlocks.Where(u => u.OrganizationId == organizationId && u.FileAttachmentId == fileAttachmentId && u.AuthorityUserId == authorityUserId
                    && u.AuthenticatedSessionId == authenticatedSessionId && u.UnlockRevokedOn == null).OrderBy(u => u.DocumentAccessUnlockId).ToList());
            }
        }

        public Task<List<DocumentAccessUnlockRow>> GetUnrevokedUnlocksForAttachmentsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
        {
            lock (owner.DocumentUnlocks)
            {
                return Task.FromResult(owner.DocumentUnlocks.Where(u => u.OrganizationId == organizationId && fileAttachmentIds.Contains(u.FileAttachmentId) && u.UnlockRevokedOn == null)
                    .OrderBy(u => u.DocumentAccessUnlockId).ToList());
            }
        }

        public Task<List<DocumentAccessUnlockRow>> GetOrganizationUnrevokedUnlocksAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            lock (owner.DocumentUnlocks)
            {
                return Task.FromResult(owner.DocumentUnlocks.Where(u => u.OrganizationId == organizationId && u.UnlockRevokedOn == null).OrderBy(u => u.DocumentAccessUnlockId).ToList());
            }
        }

        private static DocumentPinAttemptRow Snapshot(DocumentPinAttemptRow a) => new()
        {
            DocumentPinAttemptId = a.DocumentPinAttemptId, OrganizationId = a.OrganizationId, AttemptScopeName = a.AttemptScopeName, AuthorityUserId = a.AuthorityUserId,
            PinProtectionLineageId = a.PinProtectionLineageId, AttemptWindowStartedOn = a.AttemptWindowStartedOn, AttemptFailureCount = a.AttemptFailureCount,
            AttemptLastFailureOn = a.AttemptLastFailureOn, AttemptLockoutUntil = a.AttemptLockoutUntil, UserDocumentBlockedOn = a.UserDocumentBlockedOn,
            AlertLastRaisedOn = a.AlertLastRaisedOn, AttemptLastReservationId = a.AttemptLastReservationId, AttemptRowModifiedOn = a.AttemptRowModifiedOn,
            AttemptPendingReservationCount = a.AttemptPendingReservationCount,
        };

        public Task<List<DocumentPinAttemptRow>> ReadAttemptsAsync(Guid organizationId, Guid authorityUserId, Guid pinProtectionLineageId, CancellationToken cancellationToken)
        {
            lock (owner.DocumentPinAttempts)
            {
                return Task.FromResult(owner.DocumentPinAttempts.Where(a => a.OrganizationId == organizationId && a.AuthorityUserId == authorityUserId
                    && (a.PinProtectionLineageId == pinProtectionLineageId || a.PinProtectionLineageId == Guid.Empty)).Select(Snapshot).ToList());
            }
        }

        public Task<List<DocumentPinAttemptRow>> ReadLineageAttemptsAsync(Guid organizationId, Guid pinProtectionLineageId, CancellationToken cancellationToken)
        {
            lock (owner.DocumentPinAttempts)
            {
                return Task.FromResult(owner.DocumentPinAttempts.Where(a => a.OrganizationId == organizationId && a.PinProtectionLineageId == pinProtectionLineageId).Select(Snapshot).ToList());
            }
        }

        public Task<DocumentPinAttemptRow> IncrementAttemptAsync(Guid organizationId, string attemptScopeName, Guid authorityUserId, Guid pinProtectionLineageId, DateTimeOffset now, TimeSpan? window, Guid reservationId,
            CancellationToken cancellationToken, TimeSpan? evaluationBound = null)
        {
            lock (owner.DocumentPinAttempts)
            {
                var row = owner.DocumentPinAttempts.FirstOrDefault(a => a.OrganizationId == organizationId && a.AttemptScopeName == attemptScopeName && a.AuthorityUserId == authorityUserId && a.PinProtectionLineageId == pinProtectionLineageId);
                if (row is null)
                {
                    row = new DocumentPinAttemptRow
                    {
                        DocumentPinAttemptId = Guid.CreateVersion7(), OrganizationId = organizationId, AttemptScopeName = attemptScopeName, AuthorityUserId = authorityUserId,
                        PinProtectionLineageId = pinProtectionLineageId, AttemptWindowStartedOn = now, AttemptFailureCount = 0,
                    };
                    owner.DocumentPinAttempts.Add(row);
                }
                else if (window is { } w && row.AttemptWindowStartedOn <= now - w)
                {
                    row.AttemptWindowStartedOn = now;
                    row.AttemptFailureCount = 0;
                }

                if (evaluationBound is { } bound)
                {
                    row.AttemptPendingReservationCount = row.AttemptLastFailureOn is not { } last || last <= now - bound ? 1 : row.AttemptPendingReservationCount + 1;
                }

                row.AttemptFailureCount++;
                row.AttemptLastFailureOn = now;
                row.AttemptLastReservationId = reservationId;
                row.AttemptRowModifiedOn = now;
                return Task.FromResult(Snapshot(row));
            }
        }

        public Task ChangeAttemptAsync(Guid organizationId, string attemptScopeName, Guid authorityUserId, Guid pinProtectionLineageId, AuthorizationAuthority.Application.Common.Ports.DocumentPinAttemptChange change, DateTimeOffset now, CancellationToken cancellationToken)
        {
            lock (owner.DocumentPinAttempts)
            {
                var row = owner.DocumentPinAttempts.FirstOrDefault(a => a.OrganizationId == organizationId && a.AttemptScopeName == attemptScopeName && a.AuthorityUserId == authorityUserId && a.PinProtectionLineageId == pinProtectionLineageId);
                if (row is not null)
                {
                    row.AttemptFailureCount = change.ResetFailureCount ? 0 : Math.Max(row.AttemptFailureCount + change.FailureCountDelta, 0);
                    row.AttemptWindowStartedOn = change.AlignWindowOn ?? row.AttemptWindowStartedOn;
                    row.AttemptLockoutUntil = change.ClearLockout ? null : change.SetLockoutUntil ?? row.AttemptLockoutUntil;
                    row.UserDocumentBlockedOn = change.ClearBlock ? null : row.UserDocumentBlockedOn ?? change.SetBlockedOn;
                    row.AlertLastRaisedOn = change.SetAlertRaisedOn ?? row.AlertLastRaisedOn;
                    row.AttemptPendingReservationCount = Math.Max(row.AttemptPendingReservationCount + change.PendingReservationDelta, 0);
                    row.AttemptRowModifiedOn = now;
                }
            }

            return Task.CompletedTask;
        }

        public Task ResetLineageCountersAsync(Guid organizationId, Guid pinProtectionLineageId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            lock (owner.DocumentPinAttempts)
            {
                foreach (var row in owner.DocumentPinAttempts.Where(a => a.OrganizationId == organizationId && a.PinProtectionLineageId == pinProtectionLineageId
                    && a.AttemptScopeName is "UserDocumentWindow" or "UserDocumentConsecutive"))
                {
                    row.AttemptFailureCount = 0;
                    row.AttemptLockoutUntil = null;
                    row.AttemptRowModifiedOn = now;
                }
            }

            return Task.CompletedTask;
        }

        public Task ClearLineageAttemptsAsync(Guid organizationId, Guid pinProtectionLineageId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            lock (owner.DocumentPinAttempts)
            {
                foreach (var row in owner.DocumentPinAttempts.Where(a => a.OrganizationId == organizationId && a.PinProtectionLineageId == pinProtectionLineageId
                    && a.AttemptScopeName is "UserDocumentWindow" or "UserDocumentConsecutive" or "DocumentAllUsersAlert"))
                {
                    row.AttemptFailureCount = 0;
                    row.AttemptLockoutUntil = null;
                    row.UserDocumentBlockedOn = null;
                    row.AttemptRowModifiedOn = now;
                }
            }

            return Task.CompletedTask;
        }
    }

    private InMemoryRecordChallengeStore? recordChallenges;

    public IRecordChallengeStore RecordChallengeStore => recordChallenges ??= new InMemoryRecordChallengeStore(this);

    private sealed class InMemoryRecordChallengeStore(InMemoryAuthorityStore owner) : IRecordChallengeStore
    {
        public Task<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessChallenge?> FindChallengeAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallenges.FirstOrDefault(c => c.OrganizationId == organizationId && c.FormRecordId == formRecordId));

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessChallenge>> GetEnabledChallengesAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallenges.Where(c => c.OrganizationId == organizationId && c.IsChallengeEnabled && formRecordIds.Contains(c.FormRecordId)).ToList());

        public Task<bool> OrganizationHasEnabledChallengesAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallenges.Any(c => c.OrganizationId == organizationId && c.IsChallengeEnabled));

        public void AddChallenge(AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessChallenge challenge)
        {
            if (owner.RecordChallenges.Any(c => c.OrganizationId == challenge.OrganizationId && c.FormRecordId == challenge.FormRecordId))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_record_access_challenge_record");
            }

            owner.RecordChallenges.Add(challenge);
        }

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessUnlock>> GetUnrevokedUnlocksAsync(Guid organizationId, Guid authorityUserId, Guid authenticatedSessionId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordUnlocks.Where(u => u.OrganizationId == organizationId && u.AuthorityUserId == authorityUserId && u.AuthenticatedSessionId == authenticatedSessionId
                && u.UnlockRevokedOn == null && formRecordIds.Contains(u.FormRecordId)).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessUnlock>> GetUnrevokedUnlocksOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordUnlocks.Where(u => u.OrganizationId == organizationId && u.FormRecordId == formRecordId && u.UnlockRevokedOn == null).ToList());

        public void AddUnlock(AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessUnlock unlock) => owner.RecordUnlocks.Add(unlock);

        public Task<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeAttempt?> FindAttemptAsync(Guid organizationId, Guid formRecordId, string attemptScopeName, Guid? authorityUserId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallengeAttempts.FirstOrDefault(a => a.OrganizationId == organizationId && a.FormRecordId == formRecordId && a.AttemptScopeName == attemptScopeName && a.AuthorityUserId == authorityUserId));

        public void AddAttempt(AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeAttempt attempt)
        {
            if (owner.RecordChallengeAttempts.Any(a => a.OrganizationId == attempt.OrganizationId && a.FormRecordId == attempt.FormRecordId && a.AttemptScopeName == attempt.AttemptScopeName && a.AuthorityUserId == attempt.AuthorityUserId))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_record_challenge_attempt_scope");
            }

            owner.RecordChallengeAttempts.Add(attempt);
        }

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeAttempt>> GetAttemptsOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallengeAttempts.Where(a => a.OrganizationId == organizationId && a.FormRecordId == formRecordId).ToList());

        public Task<List<(Guid ChildFormRecordId, Guid ParentFormRecordId)>> GetActiveParentEdgesAsync(Guid organizationId, IReadOnlyCollection<Guid> childFormRecordIds, CancellationToken cancellationToken)
        {
            owner.RecordChallengeParentEdgeQueries++;
            return Task.FromResult(owner.Edges.Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId is null && e.ResourceTypeName == ResourceTypeNames.FormRecord
                    && e.RelationshipName == "parent" && e.SubjectTypeName == ResourceTypeNames.FormRecord && childFormRecordIds.Contains(e.ResourceEntityId))
                .Select(e => (e.ResourceEntityId, e.SubjectEntityId)).ToList());
        }

        // ---- Phase C15 outstanding ----

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordSecurityPolicy>> GetSecurityPoliciesAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordSecurityPolicies.Where(p => p.OrganizationId == organizationId).ToList());

        public void AddSecurityPolicy(AuthorizationAuthority.Domain.Features.RecordChallenges.RecordSecurityPolicy policy)
        {
            if (owner.RecordSecurityPolicies.Any(p => p.OrganizationId == policy.OrganizationId && p.PolicyScopeName == policy.PolicyScopeName && p.FormDefinitionId == policy.FormDefinitionId))
            {
                throw new InvalidOperationException("unique (organization, scope, form) violated");
            }

            owner.RecordSecurityPolicies.Add(policy);
        }

        public Task<Dictionary<Guid, Guid>> GetRecordFormDefinitionsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.Resources.Where(r => r.OrganizationId == organizationId && r.ResourceTypeName == ResourceTypeNames.FormRecord && formRecordIds.Contains(r.ResourceEntityId) && r.ParentResourceEntityId is not null)
                .ToDictionary(r => r.ResourceEntityId, r => r.ParentResourceEntityId!.Value));

        public Task<List<(Guid FormRecordId, string SubjectTypeName, Guid SubjectEntityId)>> GetActiveOwnerEdgesAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.Edges.Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId is null && e.ResourceTypeName == ResourceTypeNames.FormRecord && e.RelationshipName == "owner"
                    && formRecordIds.Contains(e.ResourceEntityId))
                .Select(e => (e.ResourceEntityId, e.SubjectTypeName, e.SubjectEntityId)).ToList());

        public Task<HashSet<Guid>> GetActiveTeamsOfUserAsync(Guid organizationId, Guid authorityUserId, CancellationToken cancellationToken)
        {
            var teams = owner.Edges.Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId is null && e.ResourceTypeName == ResourceTypeNames.Team && e.RelationshipName == "member"
                    && e.SubjectTypeName == ResourceTypeNames.User && e.SubjectEntityId == authorityUserId).Select(e => e.ResourceEntityId).ToHashSet();
            return Task.FromResult(owner.Resources.Where(r => r.OrganizationId == organizationId && r.ResourceTypeName == ResourceTypeNames.Team && teams.Contains(r.ResourceEntityId)
                && r.ResourceLifecycleState == ResourceLifecycleStates.Active).Select(r => r.ResourceEntityId).ToHashSet());
        }

        public Task<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRequest?> FindRecoveryRequestAsync(Guid organizationId, Guid recordChallengeRecoveryRequestId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallengeRecoveryRequests.FirstOrDefault(r => r.OrganizationId == organizationId && r.RecordChallengeRecoveryRequestId == recordChallengeRecoveryRequestId));

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRequest>> GetRecoveryRequestsOfRecordAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallengeRecoveryRequests.Where(r => r.OrganizationId == organizationId && r.FormRecordId == formRecordId)
                .OrderByDescending(r => r.RecoveryRequestedOn).ThenByDescending(r => r.RecordChallengeRecoveryRequestId).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRequest>> GetRecoveryRequestsAsync(Guid organizationId, IReadOnlyCollection<string>? statuses, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordChallengeRecoveryRequests.Where(r => r.OrganizationId == organizationId && (statuses is null || statuses.Count == 0 || statuses.Contains(r.RecoveryStatusName)))
                .OrderByDescending(r => r.RecoveryRequestedOn).ThenByDescending(r => r.RecordChallengeRecoveryRequestId).Take(limit).ToList());

        public void AddRecoveryRequest(AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRequest request)
        {
            // uq_record_challenge_recovery_open: one open (Requested or Approved) request per record.
            if (AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRules.IsOpen(request.RecoveryStatusName)
                && owner.RecordChallengeRecoveryRequests.Any(r => r.OrganizationId == request.OrganizationId && r.FormRecordId == request.FormRecordId
                    && AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRules.IsOpen(r.RecoveryStatusName)))
            {
                throw new InvalidOperationException("uq_record_challenge_recovery_open violated");
            }

            owner.RecordChallengeRecoveryRequests.Add(request);
        }
    }

    /// <summary>Phase C15 outstanding: record security policies and recovery requests (tracked by reference).</summary>
    public List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordSecurityPolicy> RecordSecurityPolicies { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRequest> RecordChallengeRecoveryRequests { get; } = [];

    /// <summary>C17: organization offboarding cases and stage approvals (tracked by reference; the active-case unique key enforced on add).</summary>
    public List<OrganizationOffboardingCase> OffboardingCases { get; } = [];

    /// <summary>How many times a scope flushed pending changes without committing (C17 re-review R-1).</summary>
    public int FlushCount { get; set; }

    public List<OrganizationOffboardingApproval> OffboardingApprovals { get; } = [];

    private InMemoryOffboardingStore? offboarding;

    public IOrganizationOffboardingStore OffboardingStore => offboarding ??= new InMemoryOffboardingStore(this);

    private sealed class InMemoryOffboardingStore(InMemoryAuthorityStore owner) : IOrganizationOffboardingStore
    {
        private static bool Active(OrganizationOffboardingCase c) => c.OffboardingStateName is not (OffboardingStates.Withdrawn or OffboardingStates.Cancelled);

        public Task<OrganizationOffboardingCase?> FindCaseAsync(Guid organizationOffboardingCaseId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.OffboardingCases.FirstOrDefault(c => c.OrganizationOffboardingCaseId == organizationOffboardingCaseId));

        public Task<OrganizationOffboardingCase?> FindActiveCaseAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.OffboardingCases.FirstOrDefault(c => c.OrganizationId == organizationId && Active(c)));

        public Task<OrganizationOffboardingCase?> FindLatestCaseAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.OffboardingCases.Where(c => c.OrganizationId == organizationId).OrderByDescending(c => c.OffboardingRequestedOn).ThenByDescending(c => c.OrganizationOffboardingCaseId).FirstOrDefault());

        public Task<OrganizationOffboardingCase?> FindCaseByIdempotencyKeyAsync(Guid organizationId, string requestIdempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(owner.OffboardingCases.FirstOrDefault(c => c.OrganizationId == organizationId && c.RequestIdempotencyKey == requestIdempotencyKey));

        public Task<List<OrganizationOffboardingCase>> SearchCasesAsync(string? stateName, (DateTimeOffset RequestedOn, Guid CaseId)? after, int limit, CancellationToken cancellationToken)
        {
            var query = owner.OffboardingCases.Where(c => stateName is null || c.OffboardingStateName == stateName);
            if (after is { } position)
            {
                query = query.Where(c => c.OffboardingRequestedOn < position.RequestedOn || (c.OffboardingRequestedOn == position.RequestedOn && c.OrganizationOffboardingCaseId.CompareTo(position.CaseId) < 0));
            }

            return Task.FromResult(query.OrderByDescending(c => c.OffboardingRequestedOn).ThenByDescending(c => c.OrganizationOffboardingCaseId).Take(limit).ToList());
        }

        public Task<List<OrganizationOffboardingCase>> GetCasesAwaitingDispositionAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult(owner.OffboardingCases.Where(c => c.OffboardingStateName == OffboardingStates.Revoked && c.DispositionAuthorizedOn != null && c.DispositionReportJson == null
                && (c.DispositionEvidenceInvalidatedGeneration == null || c.DispositionEvidenceInvalidatedGeneration != c.DispositionEvidenceGeneration)).Take(limit).ToList());

        public void AddCase(OrganizationOffboardingCase offboardingCase)
        {
            if (Active(offboardingCase) && owner.OffboardingCases.Any(c => c.OrganizationId == offboardingCase.OrganizationId && Active(c)))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_offboarding_active_case");
            }

            owner.OffboardingCases.Add(offboardingCase);
        }

        public Task<List<OrganizationOffboardingApproval>> GetApprovalsAsync(Guid organizationOffboardingCaseId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.OffboardingApprovals.Where(a => a.OrganizationOffboardingCaseId == organizationOffboardingCaseId).OrderBy(a => a.ApprovalRecordedOn).ToList());

        public Task<OrganizationOffboardingApproval?> FindApprovalAsync(Guid organizationOffboardingApprovalId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.OffboardingApprovals.FirstOrDefault(a => a.OrganizationOffboardingApprovalId == organizationOffboardingApprovalId));

        public void AddApproval(OrganizationOffboardingApproval approval)
        {
            if (approval.ApprovalStateName is OnboardingApprovalStates.Valid or OnboardingApprovalStates.Consumed && owner.OffboardingApprovals.Any(a => a.OrganizationOffboardingCaseId == approval.OrganizationOffboardingCaseId
                    && a.OffboardingStageName == approval.OffboardingStageName && a.PlatformOperatorId == approval.PlatformOperatorId
                    && (a.ApprovalStateName == OnboardingApprovalStates.Valid || (a.ApprovalStateName == OnboardingApprovalStates.Consumed && a.OffboardingStageName is not (OffboardingStages.ReevaluateHolds or OffboardingStages.AuthorizeDisposition)))))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_offboarding_approval_operator_stage");
            }

            owner.OffboardingApprovals.Add(approval);
        }

        public Task<List<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessUnlock>> GetUnrevokedUnlocksOfOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RecordUnlocks.Where(u => u.OrganizationId == organizationId && u.UnlockRevokedOn == null).ToList());

        public Task<List<ExportAuthorization>> GetUnrevokedExportAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ExportAuthorizations.Where(a => a.OrganizationId == organizationId && a.AuthorizationRevokedOn == null).ToList());

        public Task<List<DataGovernanceGrant>> GetOpenDataGovernanceGrantsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.DataGovernanceGrants.Where(g => g.OrganizationId == organizationId && g.GrantStatusName is DataGovernanceGrantStatuses.Requested or DataGovernanceGrantStatuses.Approved or DataGovernanceGrantStatuses.Executed).ToList());

        public Task<List<ImportAuthorization>> GetUnrevokedImportAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportAuthorizations.Where(a => a.OrganizationId == organizationId && a.AuthorizationRevokedOn == null).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.Retention.RetentionPurgeAuthorization>> GetProposedPurgeAuthorizationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.RetentionAuthorizations.Where(a => a.OrganizationId == organizationId && a.AuthorizationStatusName == AuthorizationAuthority.Domain.Features.Retention.RetentionPurgeAuthorizationStates.Proposed).ToList());
    }

    /// <summary>Phase C15: how many parent-edge lookups the challenge gate made (the no-challenge fast path makes none).</summary>
    public int RecordChallengeParentEdgeQueries { get; set; }

    /// <summary>Phase C14b: organization catalogue heads, commands and head bodies (tracked by reference; unique keys enforced on add).</summary>
    public List<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHead> CatalogHeads { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogCommand> CatalogCommands { get; } = [];

    public List<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHeadRevision> CatalogRevisions { get; } = [];

    /// <summary>BL-LANG-01: organization language pack entitlements (no row = unrestricted).</summary>
    public List<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationLanguageEntitlementRow> LanguageEntitlements { get; } = [];

    private InMemoryOrganizationCatalogStore? catalogs;

    public IOrganizationCatalogStore CatalogStore => catalogs ??= new InMemoryOrganizationCatalogStore(this);

    private sealed class InMemoryOrganizationCatalogStore(InMemoryAuthorityStore owner) : IOrganizationCatalogStore
    {
        public Task<List<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHead>> GetHeadsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.CatalogHeads.Where(h => h.OrganizationId == organizationId).ToList());

        public void AddHead(AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHead head)
        {
            if (owner.CatalogHeads.Any(h => h.OrganizationId == head.OrganizationId && h.CatalogTypeKey == head.CatalogTypeKey))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_organization_catalog_head_key");
            }

            owner.CatalogHeads.Add(head);
        }

        public Task<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogCommand?> FindCommandAsync(Guid organizationCatalogCommandId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.CatalogCommands.FirstOrDefault(c => c.OrganizationCatalogCommandId == organizationCatalogCommandId));

        public Task<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogCommand?> FindCommandByIdempotencyKeyAsync(Guid organizationId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(owner.CatalogCommands.FirstOrDefault(c => c.OrganizationId == organizationId && c.CommandIdempotencyKey == idempotencyKey));

        public void AddCommand(AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogCommand command)
        {
            if (owner.CatalogCommands.Any(c => c.OrganizationCatalogCommandId == command.OrganizationCatalogCommandId))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint PK_organization_catalog_commands");
            }

            owner.CatalogCommands.Add(command);
        }

        public Task<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHeadRevision?> FindRevisionAsync(Guid organizationCatalogCommandId, string catalogTypeKey, CancellationToken cancellationToken) =>
            Task.FromResult(owner.CatalogRevisions.FirstOrDefault(r => r.OrganizationCatalogCommandId == organizationCatalogCommandId && r.CatalogTypeKey == catalogTypeKey));

        public Task<List<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHeadRevision>> GetRevisionsAsync(Guid organizationId, string catalogTypeKey, long headRevision, CancellationToken cancellationToken) =>
            Task.FromResult(owner.CatalogRevisions.Where(r => r.OrganizationId == organizationId && r.CatalogTypeKey == catalogTypeKey && r.HeadRevision == headRevision).ToList());

        public Task<List<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHeadRevision>> GetRevisionsOfCommandAsync(Guid organizationCatalogCommandId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.CatalogRevisions.Where(r => r.OrganizationCatalogCommandId == organizationCatalogCommandId).OrderBy(r => r.CatalogTypeKey, StringComparer.Ordinal).ToList());

        public Task<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationLanguageEntitlementRow?> GetLanguageEntitlementAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.LanguageEntitlements.FirstOrDefault(e => e.OrganizationId == organizationId));

        public void AddLanguageEntitlement(AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationLanguageEntitlementRow row)
        {
            if (owner.LanguageEntitlements.Any(e => e.OrganizationId == row.OrganizationId))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_organization_language_entitlement_org");
            }

            owner.LanguageEntitlements.Add(row);
        }

        public Task<List<string>> GetRegisteredFieldManifestsAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.Publications.Where(p => p.OrganizationId == organizationId && p.FormDefinitionId == formDefinitionId && p.PublicationStateName == AuthorizationAuthority.Domain.Features.FieldSearch.FormVersionPublicationStates.Registered)
                .Select(p => p.FieldManifestJson).ToList());

        public void AddRevision(AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHeadRevision revision)
        {
            if (owner.CatalogRevisions.Any(r => r.OrganizationCatalogCommandId == revision.OrganizationCatalogCommandId && r.CatalogTypeKey == revision.CatalogTypeKey))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_organization_catalog_head_revision_command_key");
            }

            owner.CatalogRevisions.Add(revision);
        }
    }

    /// <summary>Phase C13 WP1: import authorizations and their approved items (tracked by reference; unique keys enforced on add).</summary>
    public List<ImportAuthorization> ImportAuthorizations { get; } = [];

    public List<ImportAuthorizationItem> ImportItems { get; } = [];

    /// <summary>Phase C17 (review C17-M7): migration import identity mapping approvals (insert-only).</summary>
    public List<ImportIdentityMappingApproval> IdentityMappingApprovals { get; } = [];

    private InMemoryImportAuthorizationStore? imports;

    public IImportAuthorizationStore ImportStore => imports ??= new InMemoryImportAuthorizationStore(this);

    private sealed class InMemoryImportAuthorizationStore(InMemoryAuthorityStore owner) : IImportAuthorizationStore
    {
        public Task<ImportAuthorization?> FindAsync(Guid importAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportAuthorizations.FirstOrDefault(a => a.ImportAuthorizationId == importAuthorizationId));

        public Task<ImportAuthorization?> FindByJobAsync(Guid organizationId, Guid importJobId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportAuthorizations.FirstOrDefault(a => a.OrganizationId == organizationId && a.ImportJobId == importJobId));

        public void Add(ImportAuthorization authorization)
        {
            if (owner.ImportAuthorizations.Any(a => a.OrganizationId == authorization.OrganizationId && a.ImportJobId == authorization.ImportJobId))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_import_authorization_job");
            }

            owner.ImportAuthorizations.Add(authorization);
        }

        public void AddIdentityMappingApproval(ImportIdentityMappingApproval approval) => owner.IdentityMappingApprovals.Add(approval);

        public Task<List<ImportIdentityMappingApproval>> GetIdentityMappingApprovalsAsync(Guid organizationId, Guid migrationImportJobId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.IdentityMappingApprovals.Where(a => a.OrganizationId == organizationId && a.MigrationImportJobId == migrationImportJobId)
                .OrderByDescending(a => a.ApprovedOn).ThenByDescending(a => a.ImportIdentityMappingApprovalId).ToList());

        public Task<ImportIdentityMappingApproval?> FindLatestIdentityMappingApprovalAsync(Guid organizationId, Guid migrationImportJobId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.IdentityMappingApprovals.Where(a => a.OrganizationId == organizationId && a.MigrationImportJobId == migrationImportJobId)
                .OrderByDescending(a => a.ApprovedOn).ThenByDescending(a => a.ImportIdentityMappingApprovalId).FirstOrDefault());

        public void AddItems(IEnumerable<ImportAuthorizationItem> items)
        {
            foreach (var item in items)
            {
                if (owner.ImportItems.Any(i => i.OrganizationId == item.OrganizationId && i.DerivedFormRecordId == item.DerivedFormRecordId))
                {
                    throw new InvalidOperationException("duplicate key value violates unique constraint uq_import_authorization_item_record");
                }

                owner.ImportItems.Add(item);
            }
        }

        public Task<List<ImportAuthorizationItem>> GetItemsAsync(Guid importAuthorizationId, int offset, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportItems.Where(i => i.ImportAuthorizationId == importAuthorizationId).OrderBy(i => i.ItemOrdinal).Skip(offset).Take(limit).ToList());

        public Task<List<ImportAuthorizationItem>> FindItemsByPathAsync(Guid importAuthorizationId, IReadOnlyCollection<string> itemPaths, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportItems.Where(i => i.ImportAuthorizationId == importAuthorizationId && itemPaths.Contains(i.ItemPath)).ToList());

        public Task<List<ImportAuthorizationItem>> FindItemsByRecordAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportItems.Where(i => i.OrganizationId == organizationId && formRecordIds.Contains(i.DerivedFormRecordId)).ToList());

        public Task<int> CountRegisteredItemsAsync(Guid importAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportItems.Count(i => i.ImportAuthorizationId == importAuthorizationId && i.RegisteredBySecurityCommandId is not null));

        public Task<int> CountFirstContentItemsAsync(Guid importAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportItems.Count(i => i.ImportAuthorizationId == importAuthorizationId && i.FirstContentOperationId is not null));

        public Task<FormVersionPublication?> FindLatestRegisteredPublicationAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.Publications.Where(p => p.OrganizationId == organizationId && p.FormDefinitionId == formDefinitionId && p.PublicationStateName == FormVersionPublicationStates.Registered)
                .OrderByDescending(p => p.FormVersionNumber).FirstOrDefault());

        public Task<ImportOperatorApproval?> FindOperatorApprovalAsync(Guid importOperatorApprovalId, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportOperatorApprovals.FirstOrDefault(a => a.ImportOperatorApprovalId == importOperatorApprovalId));

        public Task<List<ImportOperatorApproval>> GetOperatorApprovalsAsync(Guid organizationId, bool openOnly, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(owner.ImportOperatorApprovals.Where(a => a.OrganizationId == organizationId && (!openOnly || ImportOperatorApprovalStates.IsOpen(a.ApprovalStatusName)))
                .OrderByDescending(a => a.ApprovalRequestedOn).Take(limit).ToList());

        public void AddOperatorApproval(ImportOperatorApproval approval)
        {
            if (owner.ImportOperatorApprovals.Any(a => a.OrganizationId == approval.OrganizationId && a.OperatorActionName == approval.OperatorActionName && a.ImportJobId == approval.ImportJobId
                                                       && ImportOperatorApprovalStates.IsOpen(a.ApprovalStatusName)))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_import_operator_approval_open");
            }

            owner.ImportOperatorApprovals.Add(approval);
        }
    }

    /// <summary>Phase C16: import operator approvals (tracked by reference; the open-approval unique key enforced on add).</summary>
    public List<ImportOperatorApproval> ImportOperatorApprovals { get; } = [];

    private InMemorySearchAccessStore? searchAccess;

    /// <summary>C-149: number of read-write scopes opened.</summary>
    public int ScopeCount { get; private set; }

    /// <summary>
    /// RB-CARV-1: when set, every <see cref="IAuthorityScope.RequireContentAcceptanceFloorAsync"/> refuses as a Release B instance
    /// whose floor is not enforced (the real verification is PostgreSQL-only and is covered by harness R). Null = Release A.
    /// </summary>
    public string? ContentAcceptanceFenceRefusal { get; set; }

    /// <summary>RB-CARV-1: number of content write fence checks requested by the services under test.</summary>
    public int ContentAcceptanceFenceChecks { get; private set; }

    public Task<IAuthorityScope> BeginScopeAsync(CancellationToken cancellationToken)
    {
        ScopeCount++;
        return Task.FromResult<IAuthorityScope>(SupportsAuditAccess ? new AuditAccessScope(this) : new Scope(this));
    }

    /// <summary>Phase C8 AC-9: number of read-only snapshot scopes opened; such a scope refuses to commit.</summary>
    public int ReadOnlyScopeCount { get; private set; }

    public Task<IAuthorityScope> BeginReadOnlySnapshotScopeAsync(CancellationToken cancellationToken)
    {
        ReadOnlyScopeCount++;
        return Task.FromResult<IAuthorityScope>(new Scope(this, readOnly: true));
    }

    public Task<IReadOnlyList<Guid>> GetOrganizationsWithPendingWorkAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<IReadOnlyList<Guid>> GetAllOrganizationIdsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>(Organizations.Select(o => o.OrganizationId).ToList());

    public int ChangeMarkerReadCount { get; private set; }

    public Task<IReadOnlyList<OrganizationChangeMarker>> GetOrganizationChangeMarkersAsync(CancellationToken cancellationToken)
    {
        ChangeMarkerReadCount++;
        return Task.FromResult<IReadOnlyList<OrganizationChangeMarker>>(Organizations.OrderBy(o => o.OrganizationId).Select(o => new OrganizationChangeMarker(o.OrganizationId, o.AuthorizationRevision, o.ContentIntegrityRevision, o.AuditJournalRevision)).ToList());
    }

    private sealed class AuditAccessScope(InMemoryAuthorityStore owner) : Scope(owner), IAuditAccessScope, ISecurityCommandTimelineScope
    {
        // C8 M4-3: the same filters, order and limits as the PostgreSQL store (AuthorityStore), over the in-memory lists.
        public Task<List<SecurityCommand>> GetTimelineCommandsAsync(Guid organizationId, TimelineRange range, IReadOnlyCollection<string> kinds, IReadOnlyCollection<string>? states, int limit, CancellationToken cancellationToken)
        {
            Store.TimelineReads++;
            var rows = Store.Commands.Where(c => c.OrganizationId == organizationId && kinds.Contains(c.CommandKindName)
                    && (states is null || states.Contains(c.CommandStateName))
                    && (range.From is null || c.CommandCreatedOn >= range.From) && (range.To is null || c.CommandCreatedOn < range.To)
                    && (range.After is not { } after || (after.IsCommand
                        ? c.CommandCreatedOn < after.OccurredOn || (c.CommandCreatedOn == after.OccurredOn && string.CompareOrdinal(c.SecurityCommandId.ToString("D"), after.CommandId.ToString("D")) < 0)
                        : c.CommandCreatedOn < after.OccurredOn)))
                .OrderByDescending(c => c.CommandCreatedOn).ThenByDescending(c => c.SecurityCommandId.ToString("D"), StringComparer.Ordinal).Take(limit).ToList();
            return Task.FromResult(rows);
        }

        public Task<List<SecurityJournalEntry>> GetTimelineAuditEntriesAsync(Guid organizationId, TimelineRange range, IReadOnlyCollection<string> kinds, int limit, CancellationToken cancellationToken)
        {
            Store.TimelineReads++;
            var rows = Store.Journal.Where(e => e.OrganizationId == organizationId && e.JournalStreamName == JournalStreamNames.Audit && kinds.Contains(e.JournalEventKind)
                    && (range.From is null || e.JournalCreatedOn >= range.From) && (range.To is null || e.JournalCreatedOn < range.To)
                    && (range.After is not { } after || (after.IsCommand
                        ? e.JournalCreatedOn <= after.OccurredOn
                        : e.JournalCreatedOn < after.OccurredOn || (e.JournalCreatedOn == after.OccurredOn && e.JournalStreamRevision < after.StreamRevision))))
                .OrderByDescending(e => e.JournalCreatedOn).ThenByDescending(e => e.JournalStreamRevision).Take(limit).ToList();
            return Task.FromResult(rows);
        }

        public Task<List<SecurityJournalEntry>> GetAuthorizationEntriesAsync(Guid organizationId, IReadOnlyCollection<long> streamRevisions, CancellationToken cancellationToken) =>
            Task.FromResult(Store.Journal.Where(e => e.OrganizationId == organizationId && e.JournalStreamName == JournalStreamNames.Authorization && streamRevisions.Contains(e.JournalStreamRevision)).ToList());

        public Task<List<SecurityJournalEntry>> GetRejectionEntriesAsync(Guid organizationId, IReadOnlyCollection<string> kinds, IReadOnlyCollection<Guid> commandIds, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken) =>
            Task.FromResult(Store.Journal.Where(e => e.OrganizationId == organizationId && e.JournalStreamName == JournalStreamNames.Audit && kinds.Contains(e.JournalEventKind)
                && e.JournalCreatedOn >= windowStart && e.JournalCreatedOn <= windowEnd
                && Application.Features.Audit.SecurityCommandTimelineCatalog.NamedCommandId(e.JournalEventBodyJson) is { } id && commandIds.Contains(id)).ToList());

        public Task ApplyAuditAccessTimeoutsAsync(int statementTimeoutMilliseconds, int transactionTimeoutMilliseconds, CancellationToken cancellationToken)
        {
            Store.AppliedAuditAccessTimeouts.Add((statementTimeoutMilliseconds, transactionTimeoutMilliseconds));
            return Task.CompletedTask;
        }

        public Task<OrganizationLockAttempt> TryLockOrganizationNoWaitAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            Store.NoWaitLockAttempts++;
            Store.BeforeNoWaitLock?.Invoke();
            if (Store.NoWaitLockBusyCount > 0)
            {
                Store.NoWaitLockBusyCount--;
                return Task.FromResult(OrganizationLockAttempt.LockBusy);
            }

            var state = Store.Organizations.FirstOrDefault(o => o.OrganizationId == organizationId);
            return Task.FromResult(state is null ? OrganizationLockAttempt.NotFound : OrganizationLockAttempt.Locked(state));
        }
    }

    private class Scope(InMemoryAuthorityStore s, bool readOnly = false) : IAuthorityScope, ISecurityOverviewScope, IIntegrityIncidentScope
    {
        private bool lockHeld;

        protected InMemoryAuthorityStore Store => s;

        // Phase C16 (SD-1, PG-057): the same filters, order and limits as the PostgreSQL store.
        public Task<List<SecurityJournalEntry>> GetJournalEntriesOfKindAsync(Guid organizationId, string streamName, string eventKind, long? beforeStreamRevision, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.Journal.Where(e => e.OrganizationId == organizationId && e.JournalStreamName == streamName && e.JournalEventKind == eventKind
                    && (beforeStreamRevision is null || e.JournalStreamRevision < beforeStreamRevision))
                .OrderByDescending(e => e.JournalStreamRevision).Take(limit).ToList());

        public Task<JournalKindTally> CountJournalEntriesOfKindAsync(Guid organizationId, string streamName, string eventKind, CancellationToken cancellationToken)
        {
            var rows = s.Journal.Where(e => e.OrganizationId == organizationId && e.JournalStreamName == streamName && e.JournalEventKind == eventKind).ToList();
            return Task.FromResult(new JournalKindTally(rows.Count, rows.Count == 0 ? null : rows.Max(e => e.JournalCreatedOn)));
        }

        public Task<List<SecurityJournalEntry>> GetIncidentDispositionEntriesAsync(Guid organizationId, string eventKind, Guid securityIncidentId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.Journal.Where(e => e.OrganizationId == organizationId && e.JournalStreamName == JournalStreamNames.Audit && e.JournalEventKind == eventKind
                    && e.JournalEventBodyJson.Contains(securityIncidentId.ToString("D"), StringComparison.Ordinal))
                .OrderByDescending(e => e.JournalStreamRevision).Take(limit).ToList());

        public Task<int> CountQuarantinedContentHeadsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Heads.Count(h => h.OrganizationId == organizationId && h.ContentHeadQuarantined));

        // C8 M4-4 (AC-8.4): the same aggregates as the PostgreSQL store, over the in-memory lists.
        public Task<List<CommandStateTally>> CountCommandsByStateAsync(Guid organizationId, IReadOnlyCollection<string> states, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commands.Where(c => c.OrganizationId == organizationId && states.Contains(c.CommandStateName)).GroupBy(c => c.CommandStateName)
                .Select(g => new CommandStateTally(g.Key, g.Count(), g.Min(c => c.CommandCreatedOn))).ToList());

        public Task<List<SecurityCommand>> GetOldestCommandsInStatesAsync(Guid organizationId, IReadOnlyCollection<string> states, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commands.Where(c => c.OrganizationId == organizationId && states.Contains(c.CommandStateName))
                .OrderBy(c => c.CommandCreatedOn).ThenBy(c => c.SecurityCommandId).Take(limit).ToList());

        public Task<List<ArchiveDeliveryTally>> CountJournalArchiveStatesAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Journal.Where(j => j.OrganizationId == organizationId).GroupBy(j => (j.JournalStreamName, j.ArchiveDeliveryState))
                .Select(g => new ArchiveDeliveryTally(g.Key.JournalStreamName, g.Key.ArchiveDeliveryState, g.Count(), g.Min(j => j.JournalCreatedOn), g.Max(j => j.JournalArchivedOn))).ToList());

        public ISearchIndexStore SearchIndex => s.SearchIndex;

        public ISearchAccessStore SearchAccess => s.SearchAccess;

        public IExportAuthorizationStore Exports => s.ExportStore;

        public IImportAuthorizationStore ImportAuthorizations => s.ImportStore;

        public IOrganizationCatalogStore OrganizationCatalogs => s.CatalogStore;

        public IRecordChallengeStore RecordChallenges => s.RecordChallengeStore;

        public IDocumentSecurityStore DocumentSecurity => s.DocumentSecurityStore;

        public IRetentionAuthorityStore Retention => s.RetentionStore;
        public IOrganizationOffboardingStore OrganizationOffboarding => s.OffboardingStore;

        public Task<OrganizationAuthorizationState?> LockOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            if (!lockHeld)
            {
                lockHeld = true;
                s.OrganizationLocksHeld++;
            }

            return Task.FromResult(s.Organizations.FirstOrDefault(o => o.OrganizationId == organizationId));
        }

        public Task RequireContentAcceptanceFloorAsync(CancellationToken cancellationToken)
        {
            s.ContentAcceptanceFenceChecks++;
            return s.ContentAcceptanceFenceRefusal is null ? Task.CompletedTask : throw AuthorizationAuthority.Application.Features.Content.ContentAcceptanceFloorFailures.Refusal();
        }

        public Task<OrganizationAuthorizationState?> ReadOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) => Task.FromResult(s.Organizations.FirstOrDefault(o => o.OrganizationId == organizationId));

        public void AddOrganization(OrganizationAuthorizationState state) => s.Organizations.Add(state);

        public Task<IdentityBinding?> FindIdentityBindingAsync(Guid organizationId, string issuerUri, string subjectIdentifier, CancellationToken cancellationToken) =>
            Task.FromResult(s.Bindings.FirstOrDefault(b => b.OrganizationId == organizationId && b.IdentityIssuerUri == issuerUri && b.IdentitySubjectIdentifier == subjectIdentifier));

        public Task<IdentityBinding?> FindIdentityBindingByUserAsync(Guid organizationId, Guid authorityUserId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Bindings.FirstOrDefault(b => b.OrganizationId == organizationId && b.AuthorityUserId == authorityUserId));

        public Task<List<IdentityBinding>> GetIdentityBindingsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Bindings.Where(b => b.OrganizationId == organizationId).ToList());

        public Task<IdentityBinding?> FindIdentityBindingByIdAsync(Guid identityBindingId, CancellationToken cancellationToken) => Task.FromResult(s.Bindings.FirstOrDefault(b => b.IdentityBindingId == identityBindingId));

        public void AddIdentityBinding(IdentityBinding binding) => s.Bindings.Add(binding);

        public Task<IdentityBinding?> FindIdentityBindingForUpdateAsync(Guid organizationId, Guid authorityUserId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Bindings.FirstOrDefault(b => b.OrganizationId == organizationId && b.AuthorityUserId == authorityUserId));

        public Task<List<AuthenticatedSession>> GetUnrevokedSessionsAsync(Guid identityBindingId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Sessions.Where(x => x.IdentityBindingId == identityBindingId && x.SessionRevokedOn == null).ToList());

        public Task<OrganizationRoleChangeProposal?> FindRoleChangeProposalAsync(Guid organizationId, Guid proposalId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Proposals.FirstOrDefault(p => p.OrganizationId == organizationId && p.OrganizationRoleChangeProposalId == proposalId));

        public Task<List<OrganizationRoleChangeProposal>> GetRoleChangeProposalsAsync(Guid organizationId, DateTimeOffset createdSince, CancellationToken cancellationToken) =>
            Task.FromResult(s.Proposals.Where(p => p.OrganizationId == organizationId && p.ProposalCreatedOn >= createdSince).OrderByDescending(p => p.ProposalCreatedOn).ToList());

        public void AddRoleChangeProposal(OrganizationRoleChangeProposal proposal) => s.Proposals.Add(proposal);

        public Task<OrganizationMembershipRequest?> FindMembershipRequestAsync(Guid organizationId, Guid requestId, CancellationToken cancellationToken) =>
            Task.FromResult(s.MembershipRequests.FirstOrDefault(r => r.OrganizationId == organizationId && r.OrganizationMembershipRequestId == requestId));

        public Task<List<OrganizationMembershipRequest>> GetMembershipRequestsAsync(Guid organizationId, DateTimeOffset createdSince, CancellationToken cancellationToken) =>
            Task.FromResult(s.MembershipRequests.Where(r => r.OrganizationId == organizationId && r.RequestCreatedOn >= createdSince).OrderByDescending(r => r.RequestCreatedOn).ToList());

        public void AddMembershipRequest(OrganizationMembershipRequest request) => s.MembershipRequests.Add(request);

        public Task<AuthorityResource?> FindResourceAsync(Guid organizationId, string resourceTypeName, Guid resourceEntityId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Resources.FirstOrDefault(r => r.OrganizationId == organizationId && r.ResourceTypeName == resourceTypeName && r.ResourceEntityId == resourceEntityId));

        public void AddResource(AuthorityResource resource) => s.Resources.Add(resource);

        public Task<ShareResourceMetadata?> FindShareMetadataAsync(Guid organizationId, Guid recordShareId, CancellationToken cancellationToken) =>
            Task.FromResult(s.ShareMetadata.SingleOrDefault(m => m.OrganizationId == organizationId && m.RecordShareId == recordShareId));

        public void AddShareMetadata(ShareResourceMetadata metadata) => s.ShareMetadata.Add(metadata);

        public Task<List<ShareResourceMetadata>> FindShareMetadataByParentAsync(Guid organizationId, Guid parentRecordShareId, CancellationToken cancellationToken) =>
            Task.FromResult(s.ShareMetadata.Where(m => m.OrganizationId == organizationId && m.ParentRecordShareId == parentRecordShareId).ToList());

        public Task<List<ShareResourceMetadata>> GetActiveShareMetadataWithExpiryAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.ShareMetadata.Where(m => m.OrganizationId == organizationId && m.ShareExpiresOn is not null &&
                s.Resources.Any(r => r.OrganizationId == organizationId && r.ResourceTypeName == ResourceTypeNames.RecordShare && r.ResourceEntityId == m.RecordShareId && r.ResourceLifecycleState == ResourceLifecycleStates.Active)).ToList());

        public Task<List<AuthorityRelationshipEdge>> GetActiveShareEdgesAsync(Guid organizationId, IReadOnlyCollection<Guid> recordShareIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Edges.Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId is null &&
                ((e.ResourceTypeName == ResourceTypeNames.RecordShare && recordShareIds.Contains(e.ResourceEntityId)) ||
                 (e.SubjectTypeName == ResourceTypeNames.RecordShare && recordShareIds.Contains(e.SubjectEntityId)))).ToList());

        public Task<List<ShareDocumentBinding>> GetShareDocumentBindingsAsync(Guid organizationId, IReadOnlyCollection<Guid> recordShareIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.DocumentBindings.Where(b => b.OrganizationId == organizationId && recordShareIds.Contains(b.RecordShareId)).ToList());

        public void AddShareDocumentBinding(ShareDocumentBinding binding) => s.DocumentBindings.Add(binding);

        public void RemoveShareDocumentBinding(ShareDocumentBinding binding) => s.DocumentBindings.Remove(binding);

        public Task<List<SecurityCommand>> GetRecordTargetedCommandsAsync(Guid organizationId, Guid formRecordId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commands.Where(c => c.OrganizationId == organizationId && c.TargetFormRecordId == formRecordId && c.CommandStateName != SecurityCommandStates.Rejected)
                .OrderByDescending(c => c.CommandCreatedOn).ThenByDescending(c => c.SecurityCommandId).Take(limit).ToList());

        public Task<HashSet<Guid>> GetAuthorizationJournalCommandIdsAsync(Guid organizationId, IReadOnlyCollection<Guid> securityCommandIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Journal.Where(e => e.OrganizationId == organizationId && e.JournalStreamName == JournalStreamNames.Authorization && e.SecurityCommandId is { } id && securityCommandIds.Contains(id))
                .Select(e => e.SecurityCommandId!.Value).ToHashSet());

        public Task<List<AuthorityRelationshipEdge>> GetRecordSecurityEdgeHistoryAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
        {
            var recordEdges = s.Edges.Where(e => e.OrganizationId == organizationId && e.ResourceTypeName == ResourceTypeNames.FormRecord && e.ResourceEntityId == formRecordId &&
                e.RelationshipName is "owner" or "shared_via").ToList();
            var shareIds = recordEdges.Where(e => e.RelationshipName == "shared_via" && e.SubjectTypeName == ResourceTypeNames.RecordShare).Select(e => e.SubjectEntityId).ToHashSet();
            return Task.FromResult(recordEdges.Concat(s.Edges.Where(e => e.OrganizationId == organizationId &&
                ((e.ResourceTypeName == ResourceTypeNames.RecordShare && shareIds.Contains(e.ResourceEntityId)) ||
                 (e.SubjectTypeName == ResourceTypeNames.RecordShare && shareIds.Contains(e.SubjectEntityId) && e.ResourceTypeName != ResourceTypeNames.FormRecord)))).ToList());
        }

        public Task<List<AuthorityRelationshipEdge>> GetActiveTeamMemberEdgesAsync(Guid organizationId, IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Edges.Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId is null && e.ResourceTypeName == ResourceTypeNames.Team &&
                e.RelationshipName == "member" && teamIds.Contains(e.ResourceEntityId)).ToList());

        public Task<List<AuthorityResource>> GetActiveResourcesByParentAsync(Guid organizationId, Guid parentResourceEntityId, IReadOnlyCollection<string> resourceTypeNames, CancellationToken cancellationToken) =>
            Task.FromResult(s.Resources.Where(r => r.OrganizationId == organizationId && r.ParentResourceEntityId == parentResourceEntityId && resourceTypeNames.Contains(r.ResourceTypeName) && r.ResourceLifecycleState == ResourceLifecycleStates.Active).ToList());

        public Task<OrganizationProtectionPolicy?> FindProtectionPolicyAsync(Guid organizationId, CancellationToken cancellationToken) => Task.FromResult(s.Policies.FirstOrDefault(p => p.OrganizationId == organizationId));

        public void AddProtectionPolicy(OrganizationProtectionPolicy policy) => s.Policies.Add(policy);

        public Task<List<AuthorityRelationshipEdge>> GetActiveEdgesAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Edges.Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId is null).ToList());

        public void AddEdge(AuthorityRelationshipEdge edge) => s.Edges.Add(edge);

        public Task<List<AuthorityRelationshipEdge>> GetRelationshipEdgeHistoryAsync(Guid organizationId, string resourceTypeName, Guid resourceEntityId, string relationshipName, string subjectTypeName, Guid subjectEntityId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Edges.Where(e => e.OrganizationId == organizationId && e.ResourceTypeName == resourceTypeName && e.ResourceEntityId == resourceEntityId && e.RelationshipName == relationshipName && e.SubjectTypeName == subjectTypeName && e.SubjectEntityId == subjectEntityId).ToList());

        public Task<Dictionary<Guid, long?>> GetCommittedRevisionsAsync(Guid organizationId, IReadOnlyCollection<Guid> securityCommandIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commands.Where(c => c.OrganizationId == organizationId && securityCommandIds.Contains(c.SecurityCommandId)).ToDictionary(c => c.SecurityCommandId, c => c.CommittedAuthorizationRevision));

        public Task<SecurityCommand?> FindCommandByIdempotencyKeyAsync(Guid organizationId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commands.FirstOrDefault(c => c.OrganizationId == organizationId && c.CommandIdempotencyKey == idempotencyKey));

        public Task<List<string>> GetCommandPayloadsAsync(Guid organizationId, IReadOnlyCollection<string> commandKinds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commands.Where(c => c.OrganizationId == organizationId && commandKinds.Contains(c.CommandKindName) && c.CommandStateName != SecurityCommandStates.Rejected).Select(c => c.CommandPayloadJson).ToList());

        public Task<SecurityCommand?> FindCommandAsync(Guid securityCommandId, CancellationToken cancellationToken) => Task.FromResult(s.Commands.FirstOrDefault(c => c.SecurityCommandId == securityCommandId));

        public void AddCommand(SecurityCommand command) => s.Commands.Add(command);

        public void AddOutboxEvent(ProjectionOutboxEvent outboxEvent) => s.Outbox.Add(outboxEvent);

        public Task<ProjectionOutboxEvent?> FindOutboxEventAsync(Guid organizationId, long targetAuthorizationRevision, CancellationToken cancellationToken) => Task.FromResult(s.Outbox.FirstOrDefault(o => o.OrganizationId == organizationId && o.TargetAuthorizationRevision == targetAuthorizationRevision));

        public void AddJournalEntry(SecurityJournalEntry entry) => s.Journal.Add(entry);

        public Task<SecurityJournalEntry?> FindContentCommitJournalEntryAsync(Guid organizationId, Guid contentChangeOperationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Journal.Where(j => j.OrganizationId == organizationId && j.JournalStreamName == JournalStreamNames.Content && j.ContentChangeOperationId == contentChangeOperationId && j.JournalEventKind == "ContentHeadCommitted")
                .OrderByDescending(j => j.JournalStreamRevision).FirstOrDefault());

        public Task<SecurityJournalEntry?> FindJournalEntryAsync(Guid organizationId, string streamName, long streamRevision, CancellationToken cancellationToken) =>
            Task.FromResult(s.Journal.FirstOrDefault(j => j.OrganizationId == organizationId && j.JournalStreamName == streamName && j.JournalStreamRevision == streamRevision));

        public Task<List<SecurityJournalEntry>> GetPendingJournalEntriesAsync(Guid organizationId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.RealJournalDelivery
                ? s.Journal.Where(j => j.OrganizationId == organizationId && j.ArchiveDeliveryState == ArchiveDeliveryStates.Pending)
                    .OrderBy(j => j.JournalStreamName, StringComparer.Ordinal).ThenBy(j => j.JournalStreamRevision).Take(limit).ToList()
                : new List<SecurityJournalEntry>());

        public Task<SecurityJournalEntry?> FindLatestJournalEntryAsync(Guid organizationId, string streamName, CancellationToken cancellationToken) =>
            Task.FromResult(s.Journal.Where(j => j.OrganizationId == organizationId && j.JournalStreamName == streamName).OrderByDescending(j => j.JournalStreamRevision).FirstOrDefault());

        public IJournalReceiptVerifier JournalReceipts => s.ReceiptVerifier ?? (s.RealJournalDelivery ? NotComposedJournalReceiptVerifier.Instance : AssumeDeliveredTestReceipts.Instance);

        public Task<int> CountPendingArchiveAsync(Guid organizationId, string streamName, CancellationToken cancellationToken) =>
            Task.FromResult(s.RealJournalDelivery ? s.Journal.Count(j => j.OrganizationId == organizationId && j.JournalStreamName == streamName && j.ArchiveDeliveryState != ArchiveDeliveryStates.Anchored) : 0);

        public Task<RecordContentHead?> FindContentHeadAsync(Guid organizationId, Guid formRecordId, bool lockForUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(s.Heads.FirstOrDefault(h => h.OrganizationId == organizationId && h.FormRecordId == formRecordId));

        public void AddContentHead(RecordContentHead head) => s.Heads.Add(head);

        public Task<ContentChangeOperation?> FindOperationByIdempotencyKeyAsync(Guid organizationId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(s.Operations.FirstOrDefault(o => o.OrganizationId == organizationId && o.OperationIdempotencyKey == idempotencyKey));

        public Task<ContentChangeOperation?> FindOperationAsync(Guid contentChangeOperationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Operations.FirstOrDefault(o => o.ContentChangeOperationId == contentChangeOperationId));

        public void AddOperation(ContentChangeOperation operation)
        {
            s.Operations.Add(operation);
            addedOperations.Add(operation);
        }

        public void AddCandidateLeaves(IEnumerable<ContentCandidateLeaf> leaves)
        {
            var list = leaves.ToList();
            s.CandidateLeaves.AddRange(list);
            addedLeaves.AddRange(list);
        }

        public Task<List<ContentCandidateLeaf>> GetCandidateLeavesAsync(Guid contentChangeOperationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.CandidateLeaves.Where(l => l.ContentChangeOperationId == contentChangeOperationId).ToList());

        public void AddManifestCommit(RecordManifestCommit commit) => s.Commits.Add(commit);

        public void AddManifestLeaves(IEnumerable<RecordManifestLeaf> leaves) => s.ManifestLeaves.AddRange(leaves);

        public Task<List<ContentItemIdentity>> FindItemIdentitiesAsync(IReadOnlyCollection<Guid> manifestItemIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.ItemIdentities.Where(i => manifestItemIds.Contains(i.ManifestItemId)).ToList());

        public void AddItemIdentities(IEnumerable<ContentItemIdentity> identities)
        {
            foreach (var identity in identities)
            {
                if (s.ItemIdentities.Any(i => i.ManifestItemId == identity.ManifestItemId))
                {
                    throw new InvalidOperationException("uq_content_item_identity_item");
                }

                s.ItemIdentities.Add(identity);
            }
        }

        public Task<List<ContentDataKeyBinding>> FindDataKeyBindingsAsync(IReadOnlyCollection<Guid> dataKeyIdentifiers, CancellationToken cancellationToken) =>
            Task.FromResult(s.DataKeyBindings.Where(b => dataKeyIdentifiers.Contains(b.DataKeyIdentifier)).ToList());

        public Task<List<ContentDataKeyBinding>> GetDataKeyBindingsForOperationAsync(Guid contentChangeOperationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.DataKeyBindings.Where(b => b.BindingContentChangeOperationId == contentChangeOperationId).ToList());

        /// <summary>Unique identifier and P-1 emulation; a refusal also removes the operation and leaves this scope added (the transaction rollback).</summary>
        public void AddDataKeyBindings(IEnumerable<ContentDataKeyBinding> bindings)
        {
            var list = bindings.ToList();
            foreach (var binding in list)
            {
                var operation = s.Operations.FirstOrDefault(o => o.ContentChangeOperationId == binding.BindingContentChangeOperationId);
                if (operation is null || operation.OperationStateName != ContentOperationStates.Prepared || operation.OrganizationId != binding.OrganizationId
                    || operation.FormRecordId != binding.FormRecordId || operation.PrepareAcceptanceRuleVersion is not >= 3)
                {
                    RollBackScopeAdds();
                    throw AuthorizationAuthority.Application.Features.Content.DataKeyLedgerFailures.InvariantViolated();
                }

                if (s.DataKeyBindings.Any(b => b.DataKeyIdentifier == binding.DataKeyIdentifier) || list.Count(b => b.DataKeyIdentifier == binding.DataKeyIdentifier) > 1)
                {
                    RollBackScopeAdds();
                    throw AuthorizationAuthority.Application.Features.Content.EnvelopeRules.Refused(AuthorizationAuthority.Application.Features.Content.EnvelopeV2Rules.Reasons.DataKeyIdentifierReused);
                }
            }

            s.DataKeyBindings.AddRange(list);
        }

        public Task<bool> OrganizationHasDataKeyBindingsAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            s.DataKeyBindingExistenceQueries++;
            return s.DataKeyBindingExistenceFailure is { } failure ? throw failure : Task.FromResult(s.DataKeyBindings.Any(b => b.OrganizationId == organizationId));
        }

        // E3-M2f-3b: the evidence port over the in-memory journal (no rollback: use CapabilityRefusalEvidenceWorld for T2 semantics).
        public Task SetCapabilityEvidenceLockTimeoutAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<DateTimeOffset> StartCapabilityEvidenceLookupAsync(CancellationToken cancellationToken) => Task.FromResult(s.EvidenceDatabaseClock());

        public Task<bool> IsCapabilityRefusalEvidenceIndexUsableAsync(CancellationToken cancellationToken) => Task.FromResult(s.EvidenceIndexUsable);

        public Task<IReadOnlyList<CapabilityRefusalEvidenceRow>> GetNewestCapabilityRefusalEvidenceAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CapabilityRefusalEvidenceRow>>(s.Journal
                .Where(e => e.OrganizationId == organizationId && e.JournalStreamName == CapabilityRefusalEvidence.StreamName && e.JournalEventKind == CapabilityRefusalEvidence.EventKind)
                .OrderByDescending(e => e.JournalStreamRevision).Take(CapabilityRefusalEvidence.LookupLimit)
                .Select(e => new CapabilityRefusalEvidenceRow(e.SecurityJournalEntryId, e.JournalStreamRevision, e.JournalEventBodyJson, e.JournalEventDigest)).ToList());

        public Task RequireDataKeyLedgerAsync(CancellationToken cancellationToken)
        {
            s.DataKeyLedgerChecks++;
            return s.DataKeyLedgerRefused ? throw AuthorizationAuthority.Application.Features.Content.DataKeyLedgerFailures.NotEnforced() : Task.CompletedTask;
        }

        private readonly List<ContentChangeOperation> addedOperations = [];
        private readonly List<ContentCandidateLeaf> addedLeaves = [];

        private void RollBackScopeAdds()
        {
            foreach (var operation in addedOperations)
            {
                s.Operations.Remove(operation);
            }

            foreach (var leaf in addedLeaves)
            {
                s.CandidateLeaves.Remove(leaf);
            }
        }

        public Task<List<Guid>> FindAcceptedItemIdsAsync(IReadOnlyCollection<Guid> manifestItemIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.ManifestLeaves.Where(l => manifestItemIds.Contains(l.ManifestItemId)).Select(l => l.ManifestItemId).Distinct().ToList());

        public Task<List<RecordManifestLeaf>> GetManifestLeavesAsync(Guid recordManifestCommitId, CancellationToken cancellationToken) =>
            Task.FromResult(s.ManifestLeaves.Where(l => l.RecordManifestCommitId == recordManifestCommitId).OrderBy(l => l.ManifestLeafPosition).ToList());

        public Task<RecordManifestCommit?> FindManifestCommitByOperationAsync(Guid organizationId, Guid formRecordId, Guid committedOperationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commits.FirstOrDefault(c => c.OrganizationId == organizationId && c.FormRecordId == formRecordId && c.CommittedOperationId == committedOperationId));

        public Task<List<RecordManifestCommit>> GetManifestCommitsAsync(Guid organizationId, Guid formRecordId, long afterRevision, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commits.Where(c => c.OrganizationId == organizationId && c.FormRecordId == formRecordId && c.CommittedContentRevision > afterRevision).OrderBy(c => c.CommittedContentRevision).Take(limit).ToList());

        public Task<List<RecordAttachmentLeaf>> GetAttachmentLeavesUpToRevisionAsync(Guid organizationId, Guid formRecordId, long maximumRevision, int limit, CancellationToken cancellationToken)
        {
            var rows = (from c in s.Commits
                        where c.OrganizationId == organizationId && c.FormRecordId == formRecordId && c.CommittedContentRevision <= maximumRevision
                        join l in s.ManifestLeaves on c.RecordManifestCommitId equals l.RecordManifestCommitId
                        where l.ManifestItemKindCode == 5
                        orderby c.CommittedContentRevision, l.ManifestItemId
                        select new RecordAttachmentLeaf(c.OrganizationId, c.FormRecordId, c.RecordManifestCommitId, c.CommittedContentRevision, c.CommittedOperationId, l.ManifestItemId, l.AttachmentVersionNumber))
                .Take(limit).ToList();
            s.AttachmentLeafQueryCount++;
            return Task.FromResult(s.AttachmentLeafRowsHook?.Invoke(rows) ?? rows);
        }

        public Task<ManifestRevisionSummary> GetManifestRevisionSummaryAsync(Guid organizationId, Guid formRecordId, long maximumRevision, CancellationToken cancellationToken)
        {
            var revisions = s.Commits.Where(c => c.OrganizationId == organizationId && c.FormRecordId == formRecordId && c.CommittedContentRevision <= maximumRevision)
                .Select(c => c.CommittedContentRevision).ToList();
            var summary = revisions.Count == 0 ? ManifestRevisionSummary.None : new ManifestRevisionSummary(revisions.Count, revisions.Min(), revisions.Max());
            s.RevisionSummaryQueryCount++;
            return Task.FromResult(summary);
        }

        public Task<List<ContentChangeOperation>> GetOperationsAsync(IReadOnlyCollection<Guid> contentChangeOperationIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Operations.Where(o => contentChangeOperationIds.Contains(o.ContentChangeOperationId)).ToList());

        public void AddContentCheckpoint(ContentIntegrityCheckpoint checkpoint) => s.Checkpoints.Add(checkpoint);

        public Task<IntegrityKeyRegistration?> FindKeyRegistrationAsync(Guid organizationId, string keyPurposeName, CancellationToken cancellationToken) =>
            Task.FromResult(s.Keys.FirstOrDefault(k => k.OrganizationId == organizationId && k.KeyPurposeName == keyPurposeName));

        public Task<IntegrityKeyRegistration?> FindKeyRegistrationForUpdateAsync(Guid organizationId, string keyPurposeName, CancellationToken cancellationToken) =>
            FindKeyRegistrationAsync(organizationId, keyPurposeName, cancellationToken);

        public void AddKeyRegistration(IntegrityKeyRegistration registration) => s.Keys.Add(registration);

        public Task<List<Guid>> GetActiveRecordIdsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Resources.Where(r => r.OrganizationId == organizationId && r.ResourceTypeName == ResourceTypeNames.FormRecord && r.ResourceLifecycleState == ResourceLifecycleStates.Active).Select(r => r.ResourceEntityId).ToList());

        public Task<List<AuthorityResource>> GetFormRecordResourcesAsync(Guid organizationId, Guid formDefinitionId, IReadOnlyCollection<string> lifecycleStates, CancellationToken cancellationToken) =>
            Task.FromResult(s.Resources.Where(r => r.OrganizationId == organizationId && r.ResourceTypeName == ResourceTypeNames.FormRecord && r.ParentResourceEntityId == formDefinitionId && lifecycleStates.Contains(r.ResourceLifecycleState)).OrderBy(r => r.ResourceEntityId).ToList());

        public Task<List<AuthorityResource>> GetResourcesAsync(Guid organizationId, string resourceTypeName, IReadOnlyCollection<Guid> resourceEntityIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Resources.Where(r => r.OrganizationId == organizationId && r.ResourceTypeName == resourceTypeName && resourceEntityIds.Contains(r.ResourceEntityId)).ToList());

        public Task<List<RecordContentHead>> GetContentHeadsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Heads.Where(h => h.OrganizationId == organizationId && formRecordIds.Contains(h.FormRecordId)).ToList());

        public void AddCatalogueSnapshot(SearchCatalogueSnapshot snapshot, IEnumerable<SearchCatalogueSnapshotEntry> entries)
        {
            s.Snapshots.Add(snapshot);
            s.SnapshotEntries.AddRange(entries);
        }

        public Task<SearchCatalogueSnapshot?> FindCatalogueSnapshotAsync(Guid searchCatalogueSnapshotId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Snapshots.FirstOrDefault(x => x.SearchCatalogueSnapshotId == searchCatalogueSnapshotId));

        public Task<List<SearchCatalogueSnapshotEntry>> GetCatalogueSnapshotEntriesAsync(Guid searchCatalogueSnapshotId, int offset, int? limit, CancellationToken cancellationToken)
        {
            var query = s.SnapshotEntries.Where(e => e.SearchCatalogueSnapshotId == searchCatalogueSnapshotId).OrderBy(e => e.CatalogueEntryPosition).Skip(offset);
            return Task.FromResult((limit is { } take ? query.Take(take) : query).ToList());
        }

        public Task<AuthenticatedSession?> FindSessionByDigestAsync(byte[] sessionSecretDigest, CancellationToken cancellationToken) =>
            Task.FromResult(s.Sessions.FirstOrDefault(x => x.SessionSecretDigest.AsSpan().SequenceEqual(sessionSecretDigest)));

        public void AddSession(AuthenticatedSession session) => s.Sessions.Add(session);

        public Task<PublishedFormVersion?> FindLatestPublishedFormVersionAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(s.PublishedVersions.Where(v => v.OrganizationId == organizationId && v.FormDefinitionId == formDefinitionId).OrderByDescending(v => v.FormVersionNumber).FirstOrDefault());

        public void AddPublishedFormVersion(PublishedFormVersion version) => s.PublishedVersions.Add(version);

        public Task<List<PublishedFormVersion>> GetLatestPublishedFormVersionsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.PublishedVersions.Where(v => v.OrganizationId == organizationId).GroupBy(v => v.FormDefinitionId).Select(g => g.MaxBy(v => v.FormVersionNumber)!).ToList());

        public Task<List<FieldSearchApproval>> GetFieldSearchApprovalsAsync(Guid organizationId, Guid? formDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Approvals.Where(a => a.OrganizationId == organizationId && (formDefinitionId == null || a.FormDefinitionId == formDefinitionId)).ToList());

        public void AddFieldSearchApproval(FieldSearchApproval approval) => s.Approvals.Add(approval);

        public Task<List<PublishedFormVersion>> GetPublishedFormVersionsAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(s.PublishedVersions.Where(v => v.OrganizationId == organizationId && v.FormDefinitionId == formDefinitionId).OrderByDescending(v => v.FormVersionNumber).ToList());

        public Task<FieldFormBinding?> FindFieldFormBindingAsync(Guid organizationId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(s.FieldFormBindings.FirstOrDefault(b => b.OrganizationId == organizationId && b.FieldDefinitionId == fieldDefinitionId));

        public void AddFieldFormBinding(FieldFormBinding binding) => s.AddFieldFormBindingForTest(binding);

        public Task<FormVersionPublication?> FindPendingFormVersionPublicationAsync(Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Publications.FirstOrDefault(p => p.OrganizationId == organizationId && p.FormDefinitionId == formDefinitionId && p.PublicationStateName == FormVersionPublicationStates.Pending));

        public void AddFormVersionPublication(FormVersionPublication publication)
        {
            if (publication.PublicationStateName == FormVersionPublicationStates.Pending
                && s.Publications.Any(p => p.OrganizationId == publication.OrganizationId && p.FormDefinitionId == publication.FormDefinitionId && p.PublicationStateName == FormVersionPublicationStates.Pending))
            {
                throw new InvalidOperationException("duplicate key value violates unique constraint uq_form_version_publication_pending");
            }

            s.Publications.Add(publication);
        }

        public Task<List<SearchCatalogueSnapshotEntry>> GetCatalogueSnapshotEntriesForRecordsAsync(Guid searchCatalogueSnapshotId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.SnapshotEntries.Where(e => e.SearchCatalogueSnapshotId == searchCatalogueSnapshotId && formRecordIds.Contains(e.FormRecordId)).ToList());

        public Task<List<AuthorityResource>> GetResourcesByTypeAsync(Guid organizationId, IReadOnlyCollection<string> resourceTypeNames, IReadOnlyCollection<string> lifecycleStates, CancellationToken cancellationToken) =>
            Task.FromResult(s.Resources.Where(r => r.OrganizationId == organizationId && resourceTypeNames.Contains(r.ResourceTypeName) && lifecycleStates.Contains(r.ResourceLifecycleState)).OrderBy(r => r.ResourceEntityId).ToList());

        public Task<Dictionary<Guid, int>> CountManifestCommitsAsync(Guid organizationId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Commits.Where(c => c.OrganizationId == organizationId && formRecordIds.Contains(c.FormRecordId)).GroupBy(c => c.FormRecordId).ToDictionary(g => g.Key, g => g.Count()));

        public Task<List<ProtectionCensusResult>> GetProtectionCensusResultsAsync(Guid organizationId, Guid scopingSecurityCommandId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.CensusResults.Where(r => r.OrganizationId == organizationId && r.ScopingSecurityCommandId == scopingSecurityCommandId && formRecordIds.Contains(r.FormRecordId)).ToList());

        public void AddProtectionCensusResult(ProtectionCensusResult result) => s.CensusResults.Add(result);

        public Task<ProtectionCensusResult?> FindProtectionCensusResultAsync(Guid scopingSecurityCommandId, Guid formRecordId, Guid committedOperationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.CensusResults.FirstOrDefault(r => r.ScopingSecurityCommandId == scopingSecurityCommandId && r.FormRecordId == formRecordId && r.CommittedOperationId == committedOperationId));

        public void AddProtectionAttestation(ProtectionReconciliationAttestation attestation) => s.Attestations.Add(attestation);

        public Task<List<ProtectionReconciliationAttestation>> GetLatestProtectionAttestationsAsync(Guid organizationId, IReadOnlyCollection<Guid> scopingSecurityCommandIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.Attestations.Where(a => a.OrganizationId == organizationId && scopingSecurityCommandIds.Contains(a.ScopingSecurityCommandId)).GroupBy(a => a.ScopingSecurityCommandId).Select(g => g.MaxBy(a => a.AttestedAuditJournalRevision)!).ToList());

        // ---- C8 M2 Stages 1-2: Platform Operators ----

        public Task<PlatformJournalHead?> LockPlatformJournalAsync(CancellationToken cancellationToken) => Task.FromResult(s.PlatformHead);

        public Task<PlatformJournalHead?> ReadPlatformJournalAsync(CancellationToken cancellationToken) => Task.FromResult(s.PlatformHead);

        public void AddPlatformJournalHead(PlatformJournalHead head) => s.PlatformHead = head;

        public void AddPlatformJournalEntry(PlatformJournalEntry entry) => s.PlatformJournal.Add(entry);

        public Task<List<PlatformJournalEntry>> GetLatestPlatformJournalEntriesAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformJournal.OrderByDescending(e => e.PlatformJournalRevision).Take(limit).ToList());

        public Task<List<PlatformJournalEntry>> GetPendingPlatformJournalEntriesAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformJournal.Where(e => e.ArchiveDeliveryState == ArchiveDeliveryStates.Pending).OrderBy(e => e.PlatformJournalRevision).Take(limit).ToList());

        public Task<int> CountPendingPlatformArchiveAsync(CancellationToken cancellationToken) => Task.FromResult(s.PlatformJournal.Count(e => e.ArchiveDeliveryState == ArchiveDeliveryStates.Pending));

        public Task<PlatformOperator?> FindPlatformOperatorAsync(Guid platformOperatorId, CancellationToken cancellationToken) => Task.FromResult(s.PlatformOperators.FirstOrDefault(o => o.PlatformOperatorId == platformOperatorId));

        public Task<PlatformOperator?> FindPlatformOperatorByIdentityAsync(string issuerUri, string subjectIdentifier, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformOperators.FirstOrDefault(o => o.OperatorIssuerUri == issuerUri && o.OperatorSubjectIdentifier == subjectIdentifier));

        public Task<List<PlatformOperator>> GetPlatformOperatorsAsync(CancellationToken cancellationToken) => Task.FromResult(s.PlatformOperators.OrderBy(o => o.OperatorProvisionedOn).ThenBy(o => o.PlatformOperatorId).ToList());

        public void AddPlatformOperator(PlatformOperator platformOperator)
        {
            if (s.PlatformOperators.Any(o => o.PlatformOperatorId == platformOperator.PlatformOperatorId || (o.OperatorIssuerUri == platformOperator.OperatorIssuerUri && o.OperatorSubjectIdentifier == platformOperator.OperatorSubjectIdentifier)))
            {
                throw new InvalidOperationException("uq_platform_operator_identity");
            }

            s.PlatformOperators.Add(platformOperator);
        }

        public Task<PlatformOperatorChangeProposal?> FindPlatformOperatorProposalAsync(Guid proposalId, CancellationToken cancellationToken) => Task.FromResult(s.PlatformProposals.FirstOrDefault(p => p.PlatformOperatorChangeProposalId == proposalId));

        public Task<List<PlatformOperatorChangeProposal>> GetPlatformOperatorProposalsAsync(DateTimeOffset createdSince, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformProposals.Where(p => p.ProposalCreatedOn >= createdSince).OrderBy(p => p.ProposalCreatedOn).ToList());

        public void AddPlatformOperatorProposal(PlatformOperatorChangeProposal proposal) => s.PlatformProposals.Add(proposal);

        public Task<PlatformOperatorApproval?> FindPlatformApprovalAsync(Guid platformOperatorApprovalId, CancellationToken cancellationToken) => Task.FromResult(s.PlatformApprovals.FirstOrDefault(a => a.PlatformOperatorApprovalId == platformOperatorApprovalId));

        public Task<List<PlatformOperatorApproval>> GetPlatformApprovalsForRequestAsync(Guid organizationMembershipRequestId, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformApprovals.Where(a => a.OrganizationMembershipRequestId == organizationMembershipRequestId).OrderBy(a => a.ApprovalRecordedOn).ToList());

        public Task<List<PlatformOperatorApproval>> GetPendingPlatformApprovalsForOperatorAsync(Guid platformOperatorId, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformApprovals.Where(a => a.PlatformOperatorId == platformOperatorId && a.ApprovalStateName == PlatformApprovalStates.Pending).ToList());

        public Task<List<PlatformOperatorApproval>> GetPlatformApprovalsForRequestsAsync(IReadOnlyCollection<Guid> organizationMembershipRequestIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformApprovals.Where(a => organizationMembershipRequestIds.Contains(a.OrganizationMembershipRequestId)).ToList());

        /// <summary>Mirrors <c>uq_platform_approval_pending_request</c> and <c>uq_platform_approval_evidence</c> at insert time.</summary>
        public void AddPlatformApproval(PlatformOperatorApproval approval)
        {
            if ((approval.ApprovalStateName == PlatformApprovalStates.Pending && s.PlatformApprovals.Any(a => a.OrganizationMembershipRequestId == approval.OrganizationMembershipRequestId && a.ApprovalStateName == PlatformApprovalStates.Pending))
                || s.PlatformApprovals.Any(a => a.ApprovalEvidenceSha256.AsSpan().SequenceEqual(approval.ApprovalEvidenceSha256)))
            {
                throw new InvalidOperationException("unique platform approval constraint violated");
            }

            s.PlatformApprovals.Add(approval);
        }

        public Task<bool> IsPlatformEvidenceUsedAsync(string evidenceUseIdentifier, byte[] evidenceUseSha256, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformEvidenceUses.Any(e => e.EvidenceUseIdentifier == evidenceUseIdentifier || e.EvidenceUseSha256.AsSpan().SequenceEqual(evidenceUseSha256)));

        public Task<PlatformOperatorEvidenceUse?> FindPlatformEvidenceUseAsync(Guid platformOperatorEvidenceUseId, CancellationToken cancellationToken) =>
            Task.FromResult(s.PlatformEvidenceUses.FirstOrDefault(e => e.PlatformOperatorEvidenceUseId == platformOperatorEvidenceUseId));

        public void AddPlatformEvidenceUse(PlatformOperatorEvidenceUse evidenceUse) => s.PlatformEvidenceUses.Add(evidenceUse);

        public Task<PlatformRequestStorePage> SearchMembershipRequestsAsync(PlatformMembershipRequestQuery query, CancellationToken cancellationToken)
        {
            var now = query.Now;
            bool Pending(OrganizationMembershipRequest r) => r.RequestStateName == MembershipRequestStates.Pending && r.RequestExpiresOn > now;
            bool HasApproval(OrganizationMembershipRequest r) => s.PlatformApprovals.Any(a => a.OrganizationMembershipRequestId == r.OrganizationMembershipRequestId && a.ApprovalStateName == PlatformApprovalStates.Pending && a.ApprovalValidUntil > now);
            var rows = s.MembershipRequests.Select(r => new PlatformRequestStoreRow(r, s.Organizations.Single(o => o.OrganizationId == r.OrganizationId).OrganizationDisplayName)).Where(x => query.Status switch
            {
                PlatformRequestFilters.NeedsDecision => Pending(x.Request),
                PlatformRequestFilters.AwaitingFirstApproval => Pending(x.Request) && !HasApproval(x.Request),
                PlatformRequestFilters.AwaitingSecondApproval => Pending(x.Request) && HasApproval(x.Request),
                PlatformRequestFilters.Approved => x.Request.RequestStateName == MembershipRequestStates.Approved,
                PlatformRequestFilters.Rejected => x.Request.RequestStateName == MembershipRequestStates.Rejected,
                PlatformRequestFilters.Expired => x.Request.RequestStateName == MembershipRequestStates.Expired || (x.Request.RequestStateName == MembershipRequestStates.Pending && x.Request.RequestExpiresOn <= now),
                PlatformRequestFilters.CancelledOrReplaced => x.Request.RequestStateName is MembershipRequestStates.Cancelled or MembershipRequestStates.Replaced,
                _ => true,
            });
            if (!string.IsNullOrWhiteSpace(query.Text))
            {
                rows = rows.Where(x => new[] { x.Request.RequestedDisplayNameHint, x.Request.RequestedSubjectIdentifier, x.Request.RequestedIssuerUri, x.OrganizationDisplayName, x.Request.OrganizationMembershipRequestId.ToString("D") }
                    .Any(v => v.Contains(query.Text, StringComparison.OrdinalIgnoreCase)));
            }

            var all = rows.ToList();
            var ordered = all.OrderByDescending(x => x.Request.RequestCreatedOn).ThenByDescending(x => x.Request.OrganizationMembershipRequestId).AsEnumerable();
            if (query.After is { } after)
            {
                ordered = ordered.Where(x => x.Request.RequestCreatedOn < after.CreatedOn || (x.Request.RequestCreatedOn == after.CreatedOn && x.Request.OrganizationMembershipRequestId.CompareTo(after.RequestId) < 0));
            }

            return Task.FromResult(new PlatformRequestStorePage(ordered.Take(query.Limit).ToList(), all.Count));
        }

        // ---- C8 onboarding ----

        public Task<OrganizationOnboardingRequest?> FindOnboardingRequestAsync(Guid organizationOnboardingRequestId, bool lockForUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingRequests.FirstOrDefault(r => r.OrganizationOnboardingRequestId == organizationOnboardingRequestId));

        public Task<OrganizationOnboardingRequest?> FindOnboardingRequestByIdempotencyKeyAsync(Guid platformOperatorId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingRequests.FirstOrDefault(r => r.CreatedByPlatformOperatorId == platformOperatorId && r.CreateIdempotencyKey == idempotencyKey));

        public Task<OrganizationOnboardingRequest?> FindOnboardingRequestByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingRequests.FirstOrDefault(r => r.ReservedOrganizationId == organizationId));

        public Task<List<OrganizationOnboardingRequest>> GetOpenOnboardingRequestsByNameAsync(string normalizedName, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingRequests.Where(r => r.OrganizationNormalizedName == normalizedName && OrganizationOnboardingStates.Open.Contains(r.OnboardingStateName)).ToList());

        public void AddOnboardingRequest(OrganizationOnboardingRequest request)
        {
            // The partial unique indexes of the real store: open name, reserved organization, idempotency key.
            if (s.OnboardingRequests.Any(r => r.ReservedOrganizationId == request.ReservedOrganizationId
                                               || (r.CreatedByPlatformOperatorId == request.CreatedByPlatformOperatorId && r.CreateIdempotencyKey == request.CreateIdempotencyKey)
                                               || (r.OrganizationNormalizedName == request.OrganizationNormalizedName && OrganizationOnboardingStates.Open.Contains(r.OnboardingStateName) && OrganizationOnboardingStates.Open.Contains(request.OnboardingStateName))))
            {
                throw new InvalidOperationException("unique index violation (onboarding request)");
            }

            s.OnboardingRequests.Add(request);
        }

        public Task<List<OrganizationOnboardingOwner>> GetOnboardingOwnersAsync(Guid organizationOnboardingRequestId, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingOwners.Where(o => o.OrganizationOnboardingRequestId == organizationOnboardingRequestId).OrderBy(o => o.OwnerOrdinalNumber).ToList());

        public Task<OrganizationOnboardingOwner?> FindOnboardingOwnerAsync(Guid organizationOnboardingOwnerId, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingOwners.FirstOrDefault(o => o.OrganizationOnboardingOwnerId == organizationOnboardingOwnerId));

        public void AddOnboardingOwner(OrganizationOnboardingOwner owner) => s.OnboardingOwners.Add(owner);

        public Task<List<OrganizationOnboardingApproval>> GetOnboardingApprovalsAsync(Guid organizationOnboardingRequestId, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingApprovals.Where(a => a.OrganizationOnboardingRequestId == organizationOnboardingRequestId).OrderBy(a => a.ApprovalRecordedOn).ThenBy(a => a.OrganizationOnboardingApprovalId).ToList());

        public Task<List<OrganizationOnboardingApproval>> GetOnboardingApprovalsForRequestsAsync(IReadOnlyCollection<Guid> organizationOnboardingRequestIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingApprovals.Where(a => organizationOnboardingRequestIds.Contains(a.OrganizationOnboardingRequestId)).ToList());

        public Task<OrganizationOnboardingApproval?> FindOnboardingApprovalAsync(Guid organizationOnboardingApprovalId, CancellationToken cancellationToken) =>
            Task.FromResult(s.OnboardingApprovals.FirstOrDefault(a => a.OrganizationOnboardingApprovalId == organizationOnboardingApprovalId));

        public void AddOnboardingApproval(OrganizationOnboardingApproval approval)
        {
            if (s.OnboardingApprovals.Any(a => a.ApprovalEvidenceSha256.AsSpan().SequenceEqual(approval.ApprovalEvidenceSha256) || a.ApprovalEvidenceIdentifier == approval.ApprovalEvidenceIdentifier
                                               || (a.OrganizationOnboardingRequestId == approval.OrganizationOnboardingRequestId && a.PlatformOperatorId == approval.PlatformOperatorId
                                                   && a.ApprovalStateName is OnboardingApprovalStates.Valid or OnboardingApprovalStates.Consumed)))
            {
                throw new InvalidOperationException("unique index violation (onboarding approval)");
            }

            s.OnboardingApprovals.Add(approval);
        }

        public Task<OnboardingRequestStorePage> SearchOnboardingRequestsAsync(OnboardingRequestQuery query, CancellationToken cancellationToken)
        {
            var now = query.Now;
            var all = s.OnboardingRequests.Where(r => query.Status switch
            {
                OrganizationOnboardingFilters.NeedsApproval => r.OnboardingStateName == OrganizationOnboardingStates.PendingApproval && r.RequestExpiresOn > now,
                OrganizationOnboardingFilters.AwaitingKeyCustody => r.OnboardingStateName == OrganizationOnboardingStates.AwaitingKeyCustody && r.KeyCustodyExpiresOn > now,
                OrganizationOnboardingFilters.Initialized => r.OnboardingStateName == OrganizationOnboardingStates.Initialized,
                OrganizationOnboardingFilters.Closed => OrganizationOnboardingStates.IsClosed(r.OnboardingStateName)
                                                        || (r.OnboardingStateName == OrganizationOnboardingStates.PendingApproval && r.RequestExpiresOn <= now)
                                                        || (r.OnboardingStateName == OrganizationOnboardingStates.AwaitingKeyCustody && r.KeyCustodyExpiresOn <= now),
                _ => true,
            }).Where(r => string.IsNullOrWhiteSpace(query.Text) || r.OrganizationDisplayName.Contains(query.Text, StringComparison.OrdinalIgnoreCase)).ToList();
            var ordered = all.OrderByDescending(r => r.RequestCreatedOn).ThenByDescending(r => r.OrganizationOnboardingRequestId).AsEnumerable();
            if (query.After is { } after)
            {
                ordered = ordered.Where(r => r.RequestCreatedOn < after.CreatedOn || (r.RequestCreatedOn == after.CreatedOn && r.OrganizationOnboardingRequestId.CompareTo(after.RequestId) < 0));
            }

            return Task.FromResult(new OnboardingRequestStorePage(ordered.Take(query.Limit).ToList(), all.Count));
        }

        public Task<List<OrganizationDirectoryRow>> GetOrganizationDirectoryRowsAsync(CancellationToken cancellationToken)
        {
            int Count(Guid org, string role) => s.Edges.Count(e => e.OrganizationId == org && e.ResourceTypeName == ResourceTypeNames.Organization && e.ResourceEntityId == org && e.RelationshipName == role
                                                                   && e.SubjectTypeName == ResourceTypeNames.User && e.RelationshipRemovedOn is null
                                                                   && s.Bindings.Any(b => b.OrganizationId == org && b.AuthorityUserId == e.SubjectEntityId && b.IdentityBindingEnabled));
            return Task.FromResult(s.Organizations.OrderBy(o => o.OrganizationDisplayName, StringComparer.Ordinal).Select(o => new OrganizationDirectoryRow(o, Count(o.OrganizationId, OrganizationRoleNames.OrganizationOwner),
                Count(o.OrganizationId, OrganizationRoleNames.SystemAdministrator), s.Bindings.Count(b => b.OrganizationId == o.OrganizationId && b.IdentityBindingEnabled))).ToList());
        }

        public Task<int> CountOrganizationsBindingIdentityAsync(string issuerUri, string subjectIdentifier, CancellationToken cancellationToken) =>
            Task.FromResult(s.Bindings.Where(b => b.IdentityIssuerUri == issuerUri && b.IdentitySubjectIdentifier == subjectIdentifier).Select(b => b.OrganizationId).Distinct().Count());

        // ---- C8 owner recovery ----

        public Task<OrganizationOwnerRecoveryCase?> FindOwnerRecoveryCaseAsync(Guid organizationOwnerRecoveryCaseId, bool lockForUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryCases.FirstOrDefault(c => c.OrganizationOwnerRecoveryCaseId == organizationOwnerRecoveryCaseId));

        public Task<OrganizationOwnerRecoveryCase?> FindOwnerRecoveryCaseByIdempotencyKeyAsync(Guid platformOperatorId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryCases.FirstOrDefault(c => c.OpenedByPlatformOperatorId == platformOperatorId && c.CreateIdempotencyKey == idempotencyKey));

        public Task<OrganizationOwnerRecoveryCase?> FindOpenOwnerRecoveryCaseAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryCases.FirstOrDefault(c => c.OrganizationId == organizationId && c.RecoveryStateName == OwnerRecoveryStates.Open));

        public void AddOwnerRecoveryCase(OrganizationOwnerRecoveryCase recoveryCase)
        {
            if (s.RecoveryCases.Any(c => (c.OrganizationId == recoveryCase.OrganizationId && c.RecoveryStateName == OwnerRecoveryStates.Open && recoveryCase.RecoveryStateName == OwnerRecoveryStates.Open)
                                         || (c.OpenedByPlatformOperatorId == recoveryCase.OpenedByPlatformOperatorId && c.CreateIdempotencyKey == recoveryCase.CreateIdempotencyKey)))
            {
                throw new InvalidOperationException("unique index violation (owner recovery case)");
            }

            s.RecoveryCases.Add(recoveryCase);
        }

        public Task<List<OrganizationOwnerRecoverySubject>> GetOwnerRecoverySubjectsAsync(Guid organizationOwnerRecoveryCaseId, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoverySubjects.Where(x => x.OrganizationOwnerRecoveryCaseId == organizationOwnerRecoveryCaseId).OrderBy(x => x.RecoverySubjectRoleName, StringComparer.Ordinal).ThenBy(x => x.SubjectOrdinalNumber).ToList());

        public Task<OrganizationOwnerRecoverySubject?> FindOwnerRecoverySubjectAsync(Guid organizationOwnerRecoverySubjectId, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoverySubjects.FirstOrDefault(x => x.OrganizationOwnerRecoverySubjectId == organizationOwnerRecoverySubjectId));

        public void AddOwnerRecoverySubject(OrganizationOwnerRecoverySubject subject) => s.RecoverySubjects.Add(subject);

        public Task<List<OrganizationOwnerRecoveryApproval>> GetOwnerRecoveryApprovalsAsync(Guid organizationOwnerRecoveryCaseId, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryApprovals.Where(a => a.OrganizationOwnerRecoveryCaseId == organizationOwnerRecoveryCaseId).OrderBy(a => a.ApprovalRecordedOn).ThenBy(a => a.OrganizationOwnerRecoveryApprovalId).ToList());

        public Task<List<OrganizationOwnerRecoveryApproval>> GetOwnerRecoveryApprovalsForCasesAsync(IReadOnlyCollection<Guid> organizationOwnerRecoveryCaseIds, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryApprovals.Where(a => organizationOwnerRecoveryCaseIds.Contains(a.OrganizationOwnerRecoveryCaseId)).ToList());

        public Task<OrganizationOwnerRecoveryApproval?> FindOwnerRecoveryApprovalAsync(Guid organizationOwnerRecoveryApprovalId, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryApprovals.FirstOrDefault(a => a.OrganizationOwnerRecoveryApprovalId == organizationOwnerRecoveryApprovalId));

        public void AddOwnerRecoveryApproval(OrganizationOwnerRecoveryApproval approval)
        {
            if (s.RecoveryApprovals.Any(a => a.ApprovalEvidenceSha256.AsSpan().SequenceEqual(approval.ApprovalEvidenceSha256) || a.ApprovalEvidenceIdentifier == approval.ApprovalEvidenceIdentifier
                                             || (a.OrganizationOwnerRecoveryCaseId == approval.OrganizationOwnerRecoveryCaseId && a.PlatformOperatorId == approval.PlatformOperatorId
                                                 && a.ApprovalStateName is OnboardingApprovalStates.Valid or OnboardingApprovalStates.Consumed)))
            {
                throw new InvalidOperationException("unique index violation (owner recovery approval)");
            }

            s.RecoveryApprovals.Add(approval);
        }

        public Task<OwnerRecoveryStorePage> SearchOwnerRecoveryCasesAsync(OwnerRecoveryQuery query, CancellationToken cancellationToken)
        {
            var now = query.Now;
            int Valid(OrganizationOwnerRecoveryCase c) => s.RecoveryApprovals.Count(a => a.OrganizationOwnerRecoveryCaseId == c.OrganizationOwnerRecoveryCaseId && a.ApprovalStateName == OnboardingApprovalStates.Valid);
            bool Open(OrganizationOwnerRecoveryCase c) => c.RecoveryStateName == OwnerRecoveryStates.Open && c.CaseExpiresOn > now;
            var all = s.RecoveryCases.Where(c => query.Status switch
            {
                OwnerRecoveryFilters.Open => Open(c),
                OwnerRecoveryFilters.AwaitingApprovals => Open(c) && Valid(c) < 3,
                OwnerRecoveryFilters.WaitingPeriod => Open(c) && Valid(c) >= 3 && c.WaitingPeriodEndsOn > now,
                OwnerRecoveryFilters.Ready => Open(c) && Valid(c) >= 3 && c.WaitingPeriodEndsOn <= now,
                OwnerRecoveryFilters.Objected => c.RecoveryStateName == OwnerRecoveryStates.Objected,
                OwnerRecoveryFilters.Recovered => c.RecoveryStateName == OwnerRecoveryStates.Recovered,
                OwnerRecoveryFilters.Closed => c.RecoveryStateName is OwnerRecoveryStates.Cancelled or OwnerRecoveryStates.Expired or OwnerRecoveryStates.Invalidated || (c.RecoveryStateName == OwnerRecoveryStates.Open && c.CaseExpiresOn <= now),
                _ => true,
            }).Select(c => new OwnerRecoveryStoreRow(c, s.Organizations.Single(o => o.OrganizationId == c.OrganizationId).OrganizationDisplayName, Valid(c)))
              .Where(r => string.IsNullOrWhiteSpace(query.Text) || r.OrganizationDisplayName.Contains(query.Text, StringComparison.OrdinalIgnoreCase) || r.Case.IncidentReferenceText.Contains(query.Text, StringComparison.OrdinalIgnoreCase)).ToList();
            var ordered = all.OrderByDescending(r => r.Case.CaseOpenedOn).ThenByDescending(r => r.Case.OrganizationOwnerRecoveryCaseId).AsEnumerable();
            if (query.After is { } after)
            {
                ordered = ordered.Where(r => r.Case.CaseOpenedOn < after.OpenedOn || (r.Case.CaseOpenedOn == after.OpenedOn && r.Case.OrganizationOwnerRecoveryCaseId.CompareTo(after.CaseId) < 0));
            }

            return Task.FromResult(new OwnerRecoveryStorePage(ordered.Take(query.Limit).ToList(), all.Count));
        }

        public Task<List<OrganizationRecoveredOwnerProbation>> GetActiveRecoveredOwnerProbationsAsync(Guid organizationId, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryProbations.Where(p => p.OrganizationId == organizationId && p.ProbationEndsOn > now).ToList());

        public Task<OrganizationRecoveredOwnerProbation?> FindRecoveredOwnerProbationAsync(Guid organizationRecoveredOwnerProbationId, CancellationToken cancellationToken) =>
            Task.FromResult(s.RecoveryProbations.FirstOrDefault(p => p.OrganizationRecoveredOwnerProbationId == organizationRecoveredOwnerProbationId));

        public void AddRecoveredOwnerProbation(OrganizationRecoveredOwnerProbation probation) => s.RecoveryProbations.Add(probation);

        public Task<int> CountSessionsCreatedSinceAsync(Guid identityBindingId, DateTimeOffset since, CancellationToken cancellationToken) =>
            Task.FromResult(s.Sessions.Count(x => x.IdentityBindingId == identityBindingId && x.SessionCreatedOn >= since));

        public Task FlushAsync(CancellationToken cancellationToken)
        {
            s.FlushCount++; // C17 re-review R-1: the replay writes each event before the next one
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            if (readOnly)
            {
                throw new InvalidOperationException("read-only snapshot scope cannot commit");
            }

            if (s.FailNextCommit is { } failure)
            {
                s.FailNextCommit = null;
                throw failure;
            }

            s.ScopeCommitCount++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (lockHeld)
            {
                lockHeld = false;
                s.OrganizationLocksHeld--;
            }

            return ValueTask.CompletedTask;
        }
    }
}
