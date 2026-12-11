using AuthorizationAuthority.Domain.Features.Catalogue;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.SearchAccess;
using AuthorizationAuthority.Domain.Features.SearchIndex;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using AuthorizationAuthority.Domain.Features.Sharing;
using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>
/// Isolated authority store (schema <c>authorization</c>). Reference: trust_authority/authority-store.reference.sql,
/// consistency-schema-additions.reference.sql and record-manifest.reference.sql. All identifiers are multiword snake_case
/// with entity-based UUIDv7 primary keys; the runtime role has no DDL and no access from any business identity.
/// </summary>
public sealed class AuthorityDbContext(DbContextOptions<AuthorityDbContext> options) : DbContext(options)
{
    public const string SchemaName = "authority"; // "authorization" is a reserved word in PostgreSQL; reference SQL schema name adapted (see STAGE_A_STATUS.md)

    public DbSet<OrganizationAuthorizationState> OrganizationStates => Set<OrganizationAuthorizationState>();

    public DbSet<IdentityBinding> IdentityBindings => Set<IdentityBinding>();

    public DbSet<OrganizationRoleChangeProposal> RoleChangeProposals => Set<OrganizationRoleChangeProposal>();

    public DbSet<OrganizationMembershipRequest> MembershipRequests => Set<OrganizationMembershipRequest>();

    public DbSet<AuthorityResource> Resources => Set<AuthorityResource>();

    public DbSet<SecurityCommand> SecurityCommands => Set<SecurityCommand>();

    public DbSet<AuthorityRelationshipEdge> RelationshipEdges => Set<AuthorityRelationshipEdge>();

    public DbSet<ProjectionOutboxEvent> ProjectionOutbox => Set<ProjectionOutboxEvent>();

    public DbSet<SecurityJournalEntry> JournalEntries => Set<SecurityJournalEntry>();

    public DbSet<RecordContentHead> ContentHeads => Set<RecordContentHead>();

    public DbSet<ContentChangeOperation> ContentOperations => Set<ContentChangeOperation>();

    public DbSet<ContentCandidateLeaf> CandidateLeaves => Set<ContentCandidateLeaf>();

    public DbSet<RecordManifestCommit> ManifestCommits => Set<RecordManifestCommit>();

    public DbSet<RecordManifestLeaf> ManifestLeaves => Set<RecordManifestLeaf>();

    public DbSet<ContentItemIdentity> ContentItemIdentities => Set<ContentItemIdentity>();

    /// <summary>E3-M2e: the Authority-owned data-key ledger (insert-only to the runtime).</summary>
    public DbSet<ContentDataKeyBinding> ContentDataKeyBindings => Set<ContentDataKeyBinding>();

    public DbSet<ContentIntegrityCheckpoint> ContentCheckpoints => Set<ContentIntegrityCheckpoint>();

    public DbSet<IntegrityKeyRegistration> KeyRegistrations => Set<IntegrityKeyRegistration>();

    public DbSet<OrganizationProtectionPolicy> ProtectionPolicies => Set<OrganizationProtectionPolicy>();

    public DbSet<SearchCatalogueSnapshot> CatalogueSnapshots => Set<SearchCatalogueSnapshot>();

    public DbSet<SearchCatalogueSnapshotEntry> CatalogueSnapshotEntries => Set<SearchCatalogueSnapshotEntry>();

    public DbSet<AuthenticatedSession> Sessions => Set<AuthenticatedSession>();

    public DbSet<PublishedFormVersion> PublishedFormVersions => Set<PublishedFormVersion>();

    public DbSet<FieldSearchApproval> FieldSearchApprovals => Set<FieldSearchApproval>();

    public DbSet<FieldFormBinding> FieldFormBindings => Set<FieldFormBinding>();

    public DbSet<FormVersionPublication> FormVersionPublications => Set<FormVersionPublication>();

    public DbSet<ProtectionCensusResult> ProtectionCensusResults => Set<ProtectionCensusResult>();

    public DbSet<ProtectionReconciliationAttestation> ProtectionAttestations => Set<ProtectionReconciliationAttestation>();

    public DbSet<PlatformOperator> PlatformOperators => Set<PlatformOperator>();

    public DbSet<PlatformOperatorChangeProposal> PlatformOperatorProposals => Set<PlatformOperatorChangeProposal>();

    public DbSet<PlatformOperatorApproval> PlatformOperatorApprovals => Set<PlatformOperatorApproval>();

    public DbSet<PlatformOperatorEvidenceUse> PlatformEvidenceUses => Set<PlatformOperatorEvidenceUse>();

    public DbSet<PlatformJournalHead> PlatformJournalHeads => Set<PlatformJournalHead>();

    public DbSet<PlatformJournalEntry> PlatformJournalEntries => Set<PlatformJournalEntry>();

    public DbSet<OrganizationOnboardingRequest> OnboardingRequests => Set<OrganizationOnboardingRequest>();

    public DbSet<OrganizationOnboardingOwner> OnboardingOwners => Set<OrganizationOnboardingOwner>();

    public DbSet<OrganizationOnboardingApproval> OnboardingApprovals => Set<OrganizationOnboardingApproval>();

    public DbSet<OrganizationOwnerRecoveryCase> OwnerRecoveryCases => Set<OrganizationOwnerRecoveryCase>();

    public DbSet<OrganizationOwnerRecoverySubject> OwnerRecoverySubjects => Set<OrganizationOwnerRecoverySubject>();

    public DbSet<OrganizationOwnerRecoveryApproval> OwnerRecoveryApprovals => Set<OrganizationOwnerRecoveryApproval>();

    public DbSet<OrganizationRecoveredOwnerProbation> RecoveredOwnerProbations => Set<OrganizationRecoveredOwnerProbation>();

    // IX-1: Authority-owned search index (schema authority_search).
    public DbSet<SearchProjectionState> SearchProjectionStates => Set<SearchProjectionState>();

    public DbSet<SearchFieldCoverage> SearchFieldCoverages => Set<SearchFieldCoverage>();

    public DbSet<SearchRecordEntry> SearchRecordEntries => Set<SearchRecordEntry>();

    public DbSet<SearchStringPosting> SearchStringPostings => Set<SearchStringPosting>();

    public DbSet<SearchIntegerPosting> SearchIntegerPostings => Set<SearchIntegerPosting>();

    public DbSet<SearchDecimalPosting> SearchDecimalPostings => Set<SearchDecimalPosting>();

    public DbSet<SearchDatePosting> SearchDatePostings => Set<SearchDatePosting>();

    public DbSet<SearchDateTimePosting> SearchDateTimePostings => Set<SearchDateTimePosting>();

    public DbSet<SearchBooleanPosting> SearchBooleanPostings => Set<SearchBooleanPosting>();

    public DbSet<SearchOptionPosting> SearchOptionPostings => Set<SearchOptionPosting>();

    public DbSet<SearchRecordFieldAnomaly> SearchRecordFieldAnomalies => Set<SearchRecordFieldAnomaly>();

    public DbSet<SearchFormState> SearchFormStates => Set<SearchFormState>();

    public DbSet<SearchResultSnapshot> SearchResultSnapshots => Set<SearchResultSnapshot>();

    public DbSet<SearchResultSnapshotEntry> SearchResultSnapshotEntries => Set<SearchResultSnapshotEntry>();

    public DbSet<SearchAccessCheckpoint> SearchAccessCheckpoints => Set<SearchAccessCheckpoint>();

    public DbSet<SearchAccessEdge> SearchAccessEdges => Set<SearchAccessEdge>();

    public DbSet<SearchAccessRecordGrant> SearchAccessRecordGrants => Set<SearchAccessRecordGrant>();

    public DbSet<SearchAccessFieldItemGrant> SearchAccessFieldItemGrants => Set<SearchAccessFieldItemGrant>();

    public DbSet<SearchAccessValuePosting> SearchAccessValuePostings => Set<SearchAccessValuePosting>();

    public DbSet<SearchAccessVerificationState> SearchAccessVerificationStates => Set<SearchAccessVerificationState>();

    public DbSet<SearchAccessShadowSample> SearchAccessShadowSamples => Set<SearchAccessShadowSample>();

    // C10 M1-WP1: share-specific metadata stored alongside the generic AuthorityResource.
    public DbSet<ShareResourceMetadata> ShareResourceMetadatas => Set<ShareResourceMetadata>();

    /// <summary>C10 M1-WP8: document item version binding within a share.</summary>
    public DbSet<ShareDocumentBinding> ShareDocumentBindings => Set<ShareDocumentBinding>();

    /// <summary>Phase C12 WP1: Authority-held export authorizations (evidence, never security commands).</summary>
    public DbSet<ExportAuthorization> ExportAuthorizations => Set<ExportAuthorization>();

    public DbSet<ExportDownloadAuthorization> ExportDownloadAuthorizations => Set<ExportDownloadAuthorization>();

    public DbSet<DataGovernanceGrant> DataGovernanceGrants => Set<DataGovernanceGrant>();

    /// <summary>Phase C13 WP1: Authority-held import authorizations and their approved items (evidence, never security commands).</summary>
    public DbSet<ImportAuthorization> ImportAuthorizations => Set<ImportAuthorization>();

    /// <summary>Phase C16: two-person import operator approvals.</summary>
    public DbSet<ImportOperatorApproval> ImportOperatorApprovals => Set<ImportOperatorApproval>();

    public DbSet<ImportAuthorizationItem> ImportAuthorizationItems => Set<ImportAuthorizationItem>();

    public DbSet<ImportIdentityMappingApproval> ImportIdentityMappingApprovals => Set<ImportIdentityMappingApproval>();

    /// <summary>Phase C14b: organization catalogue heads, their commands and the journalled body of every head revision.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHead> OrganizationCatalogHeads => Set<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHead>();

    public DbSet<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogCommand> OrganizationCatalogCommands => Set<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogCommand>();

    public DbSet<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHeadRevision> OrganizationCatalogHeadRevisions => Set<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationCatalogHeadRevision>();

    /// <summary>BL-LANG-01 (C-245): the organization language pack entitlements (no row = unrestricted).</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationLanguageEntitlementRow> OrganizationLanguageEntitlements => Set<AuthorizationAuthority.Domain.Features.OrganizationCatalogs.OrganizationLanguageEntitlementRow>();

    /// <summary>Phase C15: Authority-held record access challenges, their unlocks and the durable attempt counters (evidence, never security commands).</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessChallenge> RecordAccessChallenges => Set<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessChallenge>();

    public DbSet<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessUnlock> RecordAccessUnlocks => Set<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordAccessUnlock>();

    public DbSet<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeAttempt> RecordChallengeAttempts => Set<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeAttempt>();

    /// <summary>Phase C16 (OD-AI-9): two-person retention purge authorizations.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.Retention.RetentionPurgeAuthorization> RetentionPurgeAuthorizations => Set<AuthorizationAuthority.Domain.Features.Retention.RetentionPurgeAuthorization>();

    /// <summary>Phase C16: accepted content dispositions (record purges and disposed field history).</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.Retention.RecordContentDisposition> RecordContentDispositions => Set<AuthorizationAuthority.Domain.Features.Retention.RecordContentDisposition>();

    /// <summary>Phase C16 (C16-AIR-01): Authority-held legal holds.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.Retention.RetentionLegalHold> RetentionLegalHolds => Set<AuthorizationAuthority.Domain.Features.Retention.RetentionLegalHold>();

    public DbSet<AuthorizationAuthority.Domain.Features.Retention.FieldProtectionFirstUpgrade> FieldProtectionFirstUpgrades => Set<AuthorizationAuthority.Domain.Features.Retention.FieldProtectionFirstUpgrade>();

    /// <summary>Phase C15 outstanding (OD-AI-1): organization and form record security minimums.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordSecurityPolicy> RecordSecurityPolicies => Set<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordSecurityPolicy>();

    /// <summary>BL-DOCSEC-01 DS-1: the organization document security policy and cut-over state (one row per organization; absent = default).</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.DocumentSecurity.OrganizationDocumentSecurityPolicy> OrganizationDocumentSecurityPolicies => Set<AuthorizationAuthority.Domain.Features.DocumentSecurity.OrganizationDocumentSecurityPolicy>();

    /// <summary>BL-DOCSEC-01 DS-1: Authority-allocated attachment intents.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent> DocumentAttachmentIntents => Set<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAttachmentIntent>();

    /// <summary>BL-DOCSEC-01 DS-1: explicit document security registrations.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityRegistration> DocumentSecurityRegistrations => Set<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityRegistration>();

    /// <summary>BL-DOCSEC-01 DS-1: the legacy set written by the Phase 2 activation.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityLegacyAttachment> DocumentSecurityLegacyAttachments => Set<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentSecurityLegacyAttachment>();

    /// <summary>BL-DOCSEC-01 DS-2a: session-bound document unlocks (§5.10).</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAccessUnlock> DocumentAccessUnlocks => Set<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentAccessUnlock>();

    /// <summary>BL-DOCSEC-01 DS-2a: durable PIN throttle counters (§5.4).</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentPinAttempt> DocumentPinAttempts => Set<AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentPinAttempt>();

    /// <summary>Phase C15 outstanding (OD-AI-5): dual-control lost-passphrase recovery requests.</summary>
    public DbSet<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRequest> RecordChallengeRecoveryRequests => Set<AuthorizationAuthority.Domain.Features.RecordChallenges.RecordChallengeRecoveryRequest>();

    /// <summary>C17: organization offboarding cases and their stage approvals (platform journal replayable).</summary>
    public DbSet<OrganizationOffboardingCase> OrganizationOffboardingCases => Set<OrganizationOffboardingCase>();

    public DbSet<OrganizationOffboardingApproval> OrganizationOffboardingApprovals => Set<OrganizationOffboardingApproval>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(SchemaName);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AuthorityDbContext).Assembly);
    }
}
