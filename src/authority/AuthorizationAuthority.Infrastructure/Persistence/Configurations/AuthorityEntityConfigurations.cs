using AuthorizationAuthority.Domain.Features.Catalogue;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

public sealed class OrganizationAuthorizationStateConfiguration : IEntityTypeConfiguration<OrganizationAuthorizationState>
{
    public void Configure(EntityTypeBuilder<OrganizationAuthorizationState> builder)
    {
        builder.MapSnakeCase("organization_authorization_states");
        builder.HasKey(e => e.OrganizationAuthorizationStateId);
        builder.HasIndex(e => e.OrganizationId).IsUnique();
        builder.Property(e => e.OrganizationDisplayName).HasMaxLength(200);
        builder.Property(e => e.CheckpointEnforcementModeName).HasMaxLength(30);
        builder.Property(e => e.IntegrityQuarantineReasonCode).HasMaxLength(100);
        builder.Property(e => e.ProjectionZedToken).HasColumnName("projection_snapshot_zed_token");
        builder.Property(e => e.LegacyProjectionZedToken).HasColumnName("projection_zed_token");
        builder.HasIndex(e => e.OrganizationOnboardingRequestId).IsUnique().HasFilter("organization_onboarding_request_id IS NOT NULL").HasDatabaseName("uq_organization_onboarding_request");
        builder.HasOne<OrganizationOnboardingRequest>().WithMany().HasForeignKey(e => e.OrganizationOnboardingRequestId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_organization_onboarding_request");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_projection_never_ahead", "projection_applied_revision <= authorization_revision");
            t.HasCheckConstraint("ck_authorization_revision_non_negative", "authorization_revision >= 0 AND projection_applied_revision >= 0 AND content_integrity_revision >= 0");
            t.HasCheckConstraint("ck_checkpoint_enforcement_mode", "checkpoint_enforcement_mode_name IN ('Asynchronous','RequiredBeforeEffective')");
            t.HasCheckConstraint("ck_legacy_projection_token_retired", "projection_zed_token IS NULL"); // C8 M4 S1 rollback fence
        });
    }
}

public sealed class IdentityBindingConfiguration : IEntityTypeConfiguration<IdentityBinding>
{
    public void Configure(EntityTypeBuilder<IdentityBinding> builder)
    {
        builder.MapSnakeCase("identity_bindings");
        builder.HasKey(e => e.IdentityBindingId);
        builder.Property(e => e.IdentityIssuerUri).HasMaxLength(512);
        builder.Property(e => e.IdentitySubjectIdentifier).HasMaxLength(512);
        builder.HasIndex(e => new { e.OrganizationId, e.IdentityIssuerUri, e.IdentitySubjectIdentifier }).IsUnique().HasDatabaseName("uq_identity_subject");
        builder.HasIndex(e => new { e.OrganizationId, e.AuthorityUserId }).IsUnique().HasDatabaseName("uq_authority_user_per_org");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_identity_org");
        builder.HasOne<OrganizationOnboardingRequest>().WithMany().HasForeignKey(e => e.OrganizationOnboardingRequestId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_identity_onboarding_request");
        builder.HasOne<OrganizationOwnerRecoveryCase>().WithMany().HasForeignKey(e => e.OrganizationOwnerRecoveryCaseId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_identity_owner_recovery_case");
        builder.ToTable(t =>
        {
            // AC-7.2: a disabled membership always records when it was disabled; an enabled one never carries that time.
            t.HasCheckConstraint("ck_identity_binding_disabled_state", "(identity_binding_enabled AND identity_disabled_on IS NULL) OR (NOT identity_binding_enabled AND identity_disabled_on IS NOT NULL)");
            // C8 onboarding: a binding has at most one provenance (membership request or onboarding request).
            t.HasCheckConstraint("ck_identity_binding_single_provenance", "num_nonnulls(organization_membership_request_id, organization_onboarding_request_id, organization_owner_recovery_case_id) <= 1");
        });
    }
}

/// <summary>C8 M2 (AC-7): two-owner proposals. Single use; at most one pending proposal per person and change.</summary>
public sealed class OrganizationRoleChangeProposalConfiguration : IEntityTypeConfiguration<OrganizationRoleChangeProposal>
{
    public void Configure(EntityTypeBuilder<OrganizationRoleChangeProposal> builder)
    {
        builder.MapSnakeCase("organization_role_change_proposals");
        builder.HasKey(e => e.OrganizationRoleChangeProposalId);
        builder.Property(e => e.ProposedChangeName).HasMaxLength(30);
        builder.Property(e => e.ProposalReasonText).HasMaxLength(500);
        builder.Property(e => e.ProposalStateName).HasMaxLength(20);
        builder.HasIndex(e => new { e.OrganizationId, e.ProposalCreatedOn }).HasDatabaseName("ix_role_change_proposals_recent");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_role_change_proposal_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.OrganizationRoleChangeProposalId).HasConstraintName("fk_role_change_proposal_command");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.ConsumedBySecurityCommandId).HasConstraintName("fk_role_change_proposal_consumer");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_role_change_proposal_change", "proposed_change_name IN ('GrantOwner','RevokeOwner','DisableOwner','EnableOwner')");
            t.HasCheckConstraint("ck_role_change_proposal_state", "(proposal_state_name = 'Pending' AND consumed_by_security_command_id IS NULL) OR (proposal_state_name = 'Consumed' AND consumed_by_security_command_id IS NOT NULL AND proposal_consumed_on IS NOT NULL)");
            t.HasCheckConstraint("ck_role_change_proposal_not_self", "proposed_by_authority_user_id <> target_authority_user_id");
            t.HasCheckConstraint("ck_role_change_proposal_expiry", "proposal_expires_on > proposal_created_on");
        });
    }
}

/// <summary>C8 M2 (AC-7.4): owner requests to add a person; only the operator plane decides them.</summary>
public sealed class OrganizationMembershipRequestConfiguration : IEntityTypeConfiguration<OrganizationMembershipRequest>
{
    public void Configure(EntityTypeBuilder<OrganizationMembershipRequest> builder)
    {
        builder.MapSnakeCase("organization_membership_requests");
        builder.HasKey(e => e.OrganizationMembershipRequestId);
        builder.Property(e => e.RequestedIssuerUri).HasMaxLength(512);
        builder.Property(e => e.RequestedSubjectIdentifier).HasMaxLength(512);
        builder.Property(e => e.RequestedDisplayNameHint).HasMaxLength(200);
        builder.Property(e => e.RequestedInitialRoleName).HasMaxLength(40);
        builder.Property(e => e.RequestReasonText).HasMaxLength(500);
        builder.Property(e => e.RequestStateName).HasMaxLength(20);
        builder.Property(e => e.RequestDecidedByOperatorName).HasMaxLength(128);
        builder.Property(e => e.RequestDecisionReasonText).HasMaxLength(500);
        builder.Property(e => e.RequestCancellationReasonText).HasMaxLength(500);
        builder.HasIndex(e => new { e.OrganizationId, e.RequestCreatedOn }).HasDatabaseName("ix_membership_requests_recent");
        builder.HasIndex(e => new { e.OrganizationId, e.RequestedIssuerUri, e.RequestedSubjectIdentifier }).IsUnique().HasFilter("request_state_name = 'Pending'").HasDatabaseName("uq_membership_request_pending_identity");
        builder.HasIndex(e => new { e.OrganizationId, e.RequestedAuthorityUserId }).IsUnique().HasDatabaseName("uq_membership_request_user");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_membership_request_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.OrganizationMembershipRequestId).HasConstraintName("fk_membership_request_command");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.DecidedBySecurityCommandId).HasConstraintName("fk_membership_request_decision");
        builder.HasOne<OrganizationMembershipRequest>().WithMany().HasForeignKey(e => e.ReplacesMembershipRequestId).HasConstraintName("fk_membership_request_replaces");
        builder.HasIndex(e => e.ReplacesMembershipRequestId).IsUnique().HasFilter("replaces_membership_request_id IS NOT NULL").HasDatabaseName("uq_membership_request_replaces");
        builder.HasOne<Domain.Features.PlatformOperators.PlatformOperator>().WithMany().HasForeignKey(e => e.RequestDecidedByPlatformOperatorId).HasConstraintName("fk_membership_request_platform_operator");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_membership_request_state", "request_state_name IN ('Pending','Approved','Rejected','Expired','Cancelled','Replaced')");
            t.HasCheckConstraint("ck_membership_request_cancellation", "(request_state_name IN ('Cancelled','Replaced')) = (request_cancelled_on IS NOT NULL AND request_cancelled_by_authority_user_id IS NOT NULL AND request_cancellation_reason_text IS NOT NULL AND decided_by_security_command_id IS NOT NULL)");
            t.HasCheckConstraint("ck_membership_request_lineage", "replaces_membership_request_id IS DISTINCT FROM organization_membership_request_id");
            t.HasCheckConstraint("ck_membership_request_role", "requested_initial_role_name IS NULL OR requested_initial_role_name = 'designer'");
            t.HasCheckConstraint("ck_membership_request_approved", "request_state_name <> 'Approved' OR decided_by_security_command_id IS NOT NULL");
            t.HasCheckConstraint("ck_membership_request_expiry", "request_expires_on > request_created_on");
        });
    }
}

public sealed class OrganizationProtectionPolicyConfiguration : IEntityTypeConfiguration<OrganizationProtectionPolicy>
{
    public void Configure(EntityTypeBuilder<OrganizationProtectionPolicy> builder)
    {
        builder.MapSnakeCase("organization_protection_policies");
        builder.HasKey(e => e.OrganizationProtectionPolicyId);
        builder.Property(e => e.MaximumDelegationDepth).HasDefaultValue(3);
        builder.Property(e => e.MinimumFieldClassification).HasMaxLength(20);
        builder.HasIndex(e => e.OrganizationId).IsUnique().HasDatabaseName("uq_protection_policy_org");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_protection_policy_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_protection_policy_classification", "minimum_field_classification IN ('Public','Internal','Confidential','Restricted')");

            // C10 M1-WP1: delegation depth must be within platform maximum (1-3).
            t.HasCheckConstraint("ck_protection_policy_max_depth", "maximum_delegation_depth BETWEEN 1 AND 3");
        });
    }
}

public sealed class AuthorityResourceConfiguration : IEntityTypeConfiguration<AuthorityResource>
{
    public void Configure(EntityTypeBuilder<AuthorityResource> builder)
    {
        builder.MapSnakeCase("authority_resources");
        builder.HasKey(e => e.AuthorityResourceId);
        builder.Property(e => e.ResourceTypeName).HasMaxLength(40);
        builder.Property(e => e.ResourceLifecycleState).HasMaxLength(20);
        builder.HasAlternateKey(e => new { e.OrganizationId, e.ResourceTypeName, e.ResourceEntityId }).HasName("uq_authority_resource");
        // Phase C7 AC-5: form-scoped catalogue enumeration without scanning the organization's registry.
        builder.HasIndex(e => new { e.OrganizationId, e.ResourceTypeName, e.ParentResourceEntityId, e.ResourceLifecycleState }).HasDatabaseName("ix_authority_resources_form_scope");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_resource_org");
        // C10 M1-WP1: add Expired and Invalidated terminal states for record_share resources. Phase C16: Archived for form_definition (OD-AI-7) and Abandoned for form_record (OD-AI-10).
        builder.ToTable(t => t.HasCheckConstraint("ck_resource_lifecycle_state", "resource_lifecycle_state IN ('Registered','Active','Revoked','Quarantined') OR (resource_type_name = 'record_share' AND resource_lifecycle_state IN ('Expired','Invalidated')) OR (resource_type_name = 'form_definition' AND resource_lifecycle_state = 'Archived') OR (resource_type_name = 'form_record' AND resource_lifecycle_state = 'Abandoned')"));
    }
}

public sealed class SecurityCommandConfiguration : IEntityTypeConfiguration<SecurityCommand>
{
    public void Configure(EntityTypeBuilder<SecurityCommand> builder)
    {
        builder.MapSnakeCase("security_commands");
        builder.HasKey(e => e.SecurityCommandId);
        builder.HasAlternateKey(e => new { e.OrganizationId, e.SecurityCommandId }).HasName("ak_security_command_organization_command");
        builder.Property(e => e.CommandKindName).HasMaxLength(60);
        builder.Property(e => e.CommandIdempotencyKey).HasMaxLength(128);
        builder.Property(e => e.CommandStateName).HasMaxLength(40);
        builder.Property(e => e.RejectionReasonCode).HasMaxLength(100);
        builder.Property(e => e.CommandReasonText).HasMaxLength(1000);
        builder.Property(e => e.CommandPayloadJson).HasColumnType("jsonb");
        builder.HasIndex(e => new { e.OrganizationId, e.CommandIdempotencyKey }).IsUnique().HasDatabaseName("uq_security_command_idempotency");
        builder.HasIndex(e => new { e.OrganizationId, e.CommittedAuthorizationRevision }).HasDatabaseName("ix_security_commands_org_revision");
        // C8 M4-3 (AC-8.2, C-165 R-4): the security-command timeline keyset (organization, time, id), read under the audit-access bounds.
        builder.HasIndex(e => new { e.OrganizationId, e.CommandCreatedOn, e.SecurityCommandId }).HasDatabaseName("ix_security_commands_org_created");
        // C10 D6: record-scoped sharing and ownership history (every committed command that targeted the record).
        builder.HasIndex(e => new { e.OrganizationId, e.TargetFormRecordId, e.CommandCreatedOn }).HasDatabaseName("ix_security_commands_target_record");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_security_command_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.ActorIdentityBindingId).HasConstraintName("fk_security_command_actor");
        builder.ToTable(t => t.HasCheckConstraint("ck_security_command_state", "command_state_name IN ('Pending','CommittedAwaitingProjection','Effective','Rejected','FailedReconciliation')"));
    }
}

public sealed class AuthorityRelationshipEdgeConfiguration : IEntityTypeConfiguration<AuthorityRelationshipEdge>
{
    public void Configure(EntityTypeBuilder<AuthorityRelationshipEdge> builder)
    {
        builder.MapSnakeCase("authority_relationship_edges");
        builder.HasKey(e => e.AuthorityRelationshipEdgeId);
        builder.Property(e => e.ResourceTypeName).HasMaxLength(40);
        builder.Property(e => e.RelationshipName).HasMaxLength(40);
        builder.Property(e => e.SubjectTypeName).HasMaxLength(40);
        builder.Property(e => e.SubjectRelationName).HasMaxLength(40);
        builder.HasIndex(e => new { e.OrganizationId, e.ResourceTypeName, e.ResourceEntityId, e.RelationshipName, e.SubjectTypeName, e.SubjectEntityId, e.SubjectRelationName })
            .IsUnique().HasFilter("removed_by_security_command_id IS NULL").HasDatabaseName("uq_authority_relationship_active");
        builder.HasIndex(e => new { e.OrganizationId, e.SubjectTypeName, e.SubjectEntityId, e.RelationshipName }).HasDatabaseName("ix_authority_edges_subject");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_authority_edge_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.CreatedBySecurityCommandId).HasConstraintName("fk_edge_command");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.RemovedBySecurityCommandId).HasConstraintName("fk_edge_removing_command");
    }
}

public sealed class ProjectionOutboxEventConfiguration : IEntityTypeConfiguration<ProjectionOutboxEvent>
{
    public void Configure(EntityTypeBuilder<ProjectionOutboxEvent> builder)
    {
        builder.MapSnakeCase("projection_outbox_events");
        builder.HasKey(e => e.ProjectionOutboxEventId);
        builder.Property(e => e.RelationshipDeltaJson).HasColumnType("jsonb");
        builder.Property(e => e.ProjectionDeliveryState).HasMaxLength(20);
        builder.Property(e => e.LastProjectionErrorCode).HasMaxLength(100);
        builder.HasIndex(e => e.SecurityCommandId).IsUnique().HasDatabaseName("uq_projection_command");
        builder.HasIndex(e => new { e.OrganizationId, e.TargetAuthorizationRevision }).IsUnique().HasDatabaseName("uq_projection_org_revision");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_projection_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.SecurityCommandId).HasConstraintName("fk_projection_command");
        builder.ToTable(t => t.HasCheckConstraint("ck_projection_delivery_state", "projection_delivery_state IN ('Pending','Delivered','Failed')"));
    }
}

public sealed class SecurityJournalEntryConfiguration : IEntityTypeConfiguration<SecurityJournalEntry>
{
    public void Configure(EntityTypeBuilder<SecurityJournalEntry> builder)
    {
        builder.MapSnakeCase("security_journal_entries");
        builder.HasKey(e => e.SecurityJournalEntryId);
        builder.Property(e => e.JournalStreamName).HasMaxLength(30);
        builder.Property(e => e.JournalEventKind).HasMaxLength(60);
        // text, NOT jsonb: PostgreSQL normalizes jsonb (key order, whitespace, numbers), which silently broke the
        // byte-exact body <-> JournalEventDigest binding that the archive and replay verification depend on (A-F12).
        builder.Property(e => e.JournalEventBodyJson).HasColumnType("text");
        builder.Property(e => e.ArchiveDeliveryState).HasMaxLength(30);
        builder.Property(e => e.ArchiveReceiptReference).HasMaxLength(512);
        builder.Property(e => e.LastArchiveErrorCode).HasMaxLength(100);
        builder.HasIndex(e => new { e.OrganizationId, e.JournalStreamName, e.JournalStreamRevision }).IsUnique().HasDatabaseName("uq_journal_stream_revision");
        builder.HasIndex(e => new { e.OrganizationId, e.ArchiveDeliveryState }).HasDatabaseName("ix_journal_pending_archive");
        // C10 D6: the journal entries of given commands (history items are journal-backed only when their entry exists).
        builder.HasIndex(e => new { e.OrganizationId, e.SecurityCommandId }).HasDatabaseName("ix_journal_security_command");
        // C8 M4-3 (AC-8.2, C-165 R-4): timeline audit-stream entries and bounded rejection-evidence lookups by (organization, time).
        builder.HasIndex(e => new { e.OrganizationId, e.JournalCreatedOn, e.JournalStreamName, e.JournalStreamRevision }).HasDatabaseName("ix_journal_org_created");
        // Phase C7 M1: a record's checkpoint entry is found by its operation in one indexed lookup (verification was O(content revisions) per record).
        builder.HasIndex(e => new { e.OrganizationId, e.JournalStreamName, e.ContentChangeOperationId }).HasDatabaseName("ix_journal_content_operation");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_journal_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_journal_digest_length", "octet_length(journal_event_digest) = 32");
            // DS-2a (M-2 owner-approved fix): a journal entry has a revision from 1; revision 0 is never genuine and would sit outside the verified 1..head range.
            t.HasCheckConstraint("ck_journal_revision_positive", "journal_stream_revision > 0");
            t.HasCheckConstraint("ck_journal_archive_state", "archive_delivery_state IN ('Pending','Anchored','VerificationFailed')");
        });
    }
}

public sealed class RecordContentHeadConfiguration : IEntityTypeConfiguration<RecordContentHead>
{
    public void Configure(EntityTypeBuilder<RecordContentHead> builder)
    {
        builder.MapSnakeCase("record_content_heads");
        builder.HasKey(e => e.RecordContentHeadId);
        builder.Property(e => e.QuarantineReasonCode).HasMaxLength(100);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId }).IsUnique().HasDatabaseName("uq_record_content_head");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_content_head_org");
        builder.HasOne<ContentChangeOperation>().WithMany().HasForeignKey(e => e.CommittedOperationId).HasConstraintName("fk_committed_content_operation");
        builder.HasOne<RecordManifestCommit>().WithMany().HasForeignKey(e => e.CurrentRecordManifestCommitId).HasConstraintName("fk_current_record_manifest_commit");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_committed_operation_identity", "(committed_content_revision = 0 AND committed_operation_id IS NULL AND current_record_manifest_commit_id IS NULL) OR (committed_content_revision > 0 AND committed_operation_id IS NOT NULL AND current_record_manifest_commit_id IS NOT NULL)");
            t.HasCheckConstraint("ck_content_head_root_length", "octet_length(committed_manifest_root) = 32");
        });
    }
}

public sealed class ContentChangeOperationConfiguration : IEntityTypeConfiguration<ContentChangeOperation>
{
    public void Configure(EntityTypeBuilder<ContentChangeOperation> builder)
    {
        builder.MapSnakeCase("content_change_operations");
        builder.HasKey(e => e.ContentChangeOperationId);
        builder.Property(e => e.OperationIdempotencyKey).HasMaxLength(128);
        builder.Property(e => e.OperationStateName).HasMaxLength(20);
        builder.Property(e => e.OperationQuarantineReasonCode).HasMaxLength(100);
        builder.Property(e => e.OperationIntentName).HasMaxLength(20); // Phase C16 AC-3
        builder.HasIndex(e => new { e.OrganizationId, e.OperationIdempotencyKey }).IsUnique().HasDatabaseName("uq_content_op_idempotency");
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId, e.OperationStateName, e.OperationCreatedOn }).HasDatabaseName("ix_content_ops_org_record_state");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_content_op_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.ActorIdentityBindingId).HasConstraintName("fk_content_op_actor");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_content_operation_state", "operation_state_name IN ('Prepared','Committed','Aborted','Quarantined')");

            // Phase C16 AC-3: a known intent or none; a restore source only with the Restore intent, and a Restore always names one.
            t.HasCheckConstraint("ck_content_operation_intent", "operation_intent_name IS NULL OR operation_intent_name IN ('Edit','Submit','Reopen','Archive','Unarchive','Restore')");
            t.HasCheckConstraint("ck_content_operation_restore_source", "(operation_intent_name IS NOT DISTINCT FROM 'Restore') = (restored_from_operation_id IS NOT NULL)");

            // E3-M2b-1 CARV (contract §19.5): the model mirrors migration AuthorityContentAcceptanceRuleVersion, which creates these
            // with hand-written SQL together with the state-guard trigger. Every comparison is preceded by IS NOT NULL: PostgreSQL
            // accepts a CHECK that evaluates to NULL (design-gate defect D-1).
            t.HasCheckConstraint(ContentAcceptanceRuleSql.PositiveCheckName, ContentAcceptanceRuleSql.PositiveCheckSql);
            t.HasCheckConstraint(ContentAcceptanceRuleSql.CommitCheckName, ContentAcceptanceRuleSql.CommitCheckSql);
        });
    }
}

public sealed class ContentCandidateLeafConfiguration : IEntityTypeConfiguration<ContentCandidateLeaf>
{
    public void Configure(EntityTypeBuilder<ContentCandidateLeaf> builder)
    {
        builder.MapSnakeCase("content_candidate_leaves");
        builder.HasKey(e => e.ContentCandidateLeafId);
        builder.Property(e => e.MutationKindName).HasMaxLength(20);
        builder.HasIndex(e => new { e.ContentChangeOperationId, e.ManifestItemKey }).IsUnique().HasDatabaseName("uq_candidate_leaf_key");
        builder.HasOne<ContentChangeOperation>().WithMany().HasForeignKey(e => e.ContentChangeOperationId).HasConstraintName("fk_candidate_leaf_operation");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_candidate_leaf_key_length", "octet_length(manifest_item_key) = 17");
            t.HasCheckConstraint("ck_candidate_leaf_digest_lengths", "octet_length(canonical_payload_digest) = 32 AND octet_length(row_signature) = 32 AND octet_length(leaf_digest) = 32");
            // C10 (review D-1): the accepted evidence Prepare observed, both or neither.
            t.HasCheckConstraint("ck_candidate_leaf_accepted_attachment_evidence", "(accepted_attachment_version_number IS NULL AND accepted_attachment_content_fingerprint IS NULL) OR (accepted_attachment_version_number > 0 AND octet_length(accepted_attachment_content_fingerprint) = 32)");
        });
    }
}

public sealed class RecordManifestCommitConfiguration : IEntityTypeConfiguration<RecordManifestCommit>
{
    public void Configure(EntityTypeBuilder<RecordManifestCommit> builder)
    {
        builder.MapSnakeCase("record_manifest_commits");
        builder.HasKey(e => e.RecordManifestCommitId);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId, e.CommittedContentRevision }).IsUnique().HasDatabaseName("uq_manifest_record_revision");
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId, e.CommittedOperationId }).IsUnique().HasDatabaseName("uq_manifest_committed_operation");
        builder.HasOne<ContentChangeOperation>().WithMany().HasForeignKey(e => e.CommittedOperationId).HasConstraintName("fk_manifest_content_op");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_manifest_root_lengths", "octet_length(manifest_root_digest) = 32 AND octet_length(manifest_leaf_index_digest) = 32");
            t.HasCheckConstraint("ck_manifest_leaf_count", "manifest_leaf_count >= 1");
        });
    }
}

/// <summary>R-53 (C-148): permanent item identity bindings; inserted at content commit, never updated or deleted.</summary>
public sealed class ContentItemIdentityConfiguration : IEntityTypeConfiguration<ContentItemIdentity>
{
    public void Configure(EntityTypeBuilder<ContentItemIdentity> builder)
    {
        builder.MapSnakeCase("content_item_identities");
        builder.HasKey(e => e.ContentItemIdentityId);
        builder.HasIndex(e => e.ManifestItemId).IsUnique().HasDatabaseName("uq_content_item_identity_item");
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId }).HasDatabaseName("ix_content_item_identities_record");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_content_item_identity_org").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_content_item_identity_kind", "manifest_item_kind_code BETWEEN 1 AND 6");
            t.HasCheckConstraint("ck_content_item_identity_anchor",
                "(manifest_item_kind_code IN (3, 4, 5)) = (bound_field_definition_id IS NOT NULL) AND (manifest_item_kind_code = 2) = (bound_group_definition_id IS NOT NULL) "
                + "AND (manifest_item_kind_code = 1) = (bound_form_definition_id IS NOT NULL) AND (bound_form_record_group_id IS NULL OR manifest_item_kind_code IN (3, 4))");
        });
    }
}

/// <summary>
/// E3-M2e (docs/security/E3_M2E_CONTRACT_CLOSURE.md §3.1): the data-key ledger. The relationship to the operation is modelled so EF
/// inserts the operation before its bindings in the Prepare transaction (L-5). The P-1 binding guard and P-2 immutability triggers
/// are created by the migration's SQL (<see cref="Persistence.ContentDataKeyLedgerSql"/>).
/// </summary>
public sealed class ContentDataKeyBindingConfiguration : IEntityTypeConfiguration<ContentDataKeyBinding>
{
    public void Configure(EntityTypeBuilder<ContentDataKeyBinding> builder)
    {
        builder.MapSnakeCase("content_data_key_bindings");
        builder.HasKey(e => e.ContentDataKeyBindingId);
        builder.HasIndex(e => e.DataKeyIdentifier).IsUnique().HasDatabaseName(Persistence.ContentDataKeyLedgerSql.UniqueIdentifierIndex);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId }).HasDatabaseName("ix_content_data_key_bindings_record");
        builder.HasIndex(e => e.BindingContentChangeOperationId).HasDatabaseName("ix_content_data_key_bindings_operation");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_content_data_key_binding_org").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ContentChangeOperation>().WithMany().HasForeignKey(e => e.BindingContentChangeOperationId).HasConstraintName("fk_content_data_key_binding_operation").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_content_data_key_binding_kind", "envelope_payload_kind_code IN (1, 2)");
            t.HasCheckConstraint("ck_content_data_key_binding_commitment", "octet_length(data_key_commitment_bytes) = 32");
            t.HasCheckConstraint("ck_content_data_key_binding_count", "binding_item_count >= 1 AND (envelope_payload_kind_code = 1 OR binding_item_count = 1)");
            t.HasCheckConstraint("ck_content_data_key_binding_identifier_v7",
                "substring(data_key_identifier::text FROM 15 FOR 1) = '7' AND substring(data_key_identifier::text FROM 20 FOR 1) IN ('8', '9', 'a', 'b')");
        });
    }
}

public sealed class RecordManifestLeafConfiguration : IEntityTypeConfiguration<RecordManifestLeaf>
{
    public void Configure(EntityTypeBuilder<RecordManifestLeaf> builder)
    {
        builder.MapSnakeCase("record_manifest_leaves");
        builder.HasKey(e => e.RecordManifestLeafId);
        builder.HasIndex(e => new { e.RecordManifestCommitId, e.ManifestItemKey }).IsUnique().HasDatabaseName("uq_manifest_leaf_key");
        builder.HasIndex(e => new { e.RecordManifestCommitId, e.ManifestLeafPosition }).IsUnique().HasDatabaseName("uq_manifest_leaf_position");
        builder.HasIndex(e => e.ManifestItemId).HasDatabaseName("ix_manifest_leaf_item"); // R-53: the "accepted before" reuse check
        // BL-DOCSEC-01 DS-2a WP-D (review M3): the retained-version inventory reads only the attachment leaves of a record's commits.
        builder.HasIndex(e => e.RecordManifestCommitId).HasFilter("manifest_item_kind_code = 5").HasDatabaseName("ix_manifest_leaf_attachment");
        builder.HasOne<RecordManifestCommit>().WithMany().HasForeignKey(e => e.RecordManifestCommitId).HasConstraintName("fk_manifest_leaf_commit");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_manifest_leaf_key_length", "octet_length(manifest_item_key) = 17");
            t.HasCheckConstraint("ck_manifest_leaf_digest_lengths", "octet_length(canonical_payload_digest) = 32 AND octet_length(row_signature) = 32 AND octet_length(manifest_leaf_digest) = 32");
            // C10 (review D-1): attachment content evidence is a 32-byte fingerprint when present.
            t.HasCheckConstraint("ck_manifest_leaf_attachment_fingerprint_length", "attachment_content_fingerprint IS NULL OR octet_length(attachment_content_fingerprint) = 32");
        });
    }
}

public sealed class ContentIntegrityCheckpointConfiguration : IEntityTypeConfiguration<ContentIntegrityCheckpoint>
{
    public void Configure(EntityTypeBuilder<ContentIntegrityCheckpoint> builder)
    {
        builder.MapSnakeCase("content_integrity_checkpoints");
        builder.HasKey(e => e.ContentIntegrityCheckpointId);
        builder.HasIndex(e => new { e.OrganizationId, e.ContentIntegrityRevision }).IsUnique().HasDatabaseName("uq_content_integrity_org_revision");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_content_integrity_org");
        builder.ToTable(t => t.HasCheckConstraint("ck_checkpoint_digest_lengths", "octet_length(manifest_root_digest) = 32 AND octet_length(checkpoint_event_digest) = 32"));
    }
}

public sealed class IntegrityKeyRegistrationConfiguration : IEntityTypeConfiguration<IntegrityKeyRegistration>
{
    public void Configure(EntityTypeBuilder<IntegrityKeyRegistration> builder)
    {
        builder.MapSnakeCase("integrity_key_registrations");
        builder.HasKey(e => e.IntegrityKeyRegistrationId);
        builder.Property(e => e.KeyPurposeName).HasMaxLength(60);
        builder.Property(e => e.ProviderName).HasMaxLength(40);
        builder.Property(e => e.ProviderKeyName).HasMaxLength(200);
        builder.Property(e => e.ProviderKeyVersionReference).HasMaxLength(200); // BL-DOCSEC-01 DS-2a (§5.9.4)
        builder.HasIndex(e => new { e.OrganizationId, e.KeyPurposeName }).IsUnique().HasDatabaseName("uq_integrity_key_org_purpose");
        // BL-DOCSEC-01 DS-2a AI review m-3: the key check of the proven key version (both or neither).
        builder.ToTable(t => t.HasCheckConstraint("ck_integrity_key_check",
            "(key_check_mac IS NULL AND key_check_key_version IS NULL) OR (octet_length(key_check_mac) = 32 AND key_check_key_version >= 1)"));
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_integrity_key_org");
    }
}

public sealed class SearchCatalogueSnapshotConfiguration : IEntityTypeConfiguration<SearchCatalogueSnapshot>
{
    public void Configure(EntityTypeBuilder<SearchCatalogueSnapshot> builder)
    {
        builder.MapSnakeCase("search_catalogue_snapshots");
        builder.HasKey(e => e.SearchCatalogueSnapshotId);
        builder.Property(e => e.SnapshotScopeKind).HasMaxLength(30);
        builder.Property(e => e.RequestingWorkloadName).HasMaxLength(100);
        builder.Property(e => e.SnapshotInvalidationReason).HasMaxLength(60);
        builder.HasIndex(e => new { e.OrganizationId, e.SnapshotExpiresOn }).HasDatabaseName("ix_search_catalogue_snapshots_expiry");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_search_catalogue_snapshot_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_search_catalogue_scope_kind", "snapshot_scope_kind IN ('UserSearch','MigrationVerification')");
            t.HasCheckConstraint("ck_search_catalogue_scope_actor",
                "(snapshot_scope_kind = 'UserSearch' AND requesting_authority_user_id IS NOT NULL AND scoping_security_command_id IS NULL) OR (snapshot_scope_kind = 'MigrationVerification' AND requesting_workload_name IS NOT NULL AND scoping_security_command_id IS NOT NULL AND requesting_authority_user_id IS NULL)");
            t.HasCheckConstraint("ck_search_catalogue_entry_count", "catalogue_entry_count >= 0 AND octet_length(catalogue_digest) = 32");
        });
    }
}

public sealed class SearchCatalogueSnapshotEntryConfiguration : IEntityTypeConfiguration<SearchCatalogueSnapshotEntry>
{
    public void Configure(EntityTypeBuilder<SearchCatalogueSnapshotEntry> builder)
    {
        builder.MapSnakeCase("search_catalogue_snapshot_entries");
        builder.HasKey(e => e.SearchCatalogueSnapshotEntryId);
        builder.Property(e => e.ResourceLifecycleState).HasMaxLength(20);
        builder.HasIndex(e => new { e.SearchCatalogueSnapshotId, e.CatalogueEntryPosition }).IsUnique().HasDatabaseName("uq_search_catalogue_entry_position");
        builder.HasIndex(e => new { e.SearchCatalogueSnapshotId, e.FormRecordId }).IsUnique().HasDatabaseName("uq_search_catalogue_entry_record");
        builder.HasOne<SearchCatalogueSnapshot>().WithMany().HasForeignKey(e => e.SearchCatalogueSnapshotId).HasConstraintName("fk_search_catalogue_entry_snapshot");
        builder.ToTable(t => t.HasCheckConstraint("ck_search_catalogue_entry_revision", "committed_content_revision >= 0 AND catalogue_entry_position >= 0"));
    }
}

public sealed class AuthenticatedSessionConfiguration : IEntityTypeConfiguration<AuthenticatedSession>
{
    public void Configure(EntityTypeBuilder<AuthenticatedSession> builder)
    {
        builder.MapSnakeCase("authenticated_sessions");
        builder.HasKey(e => e.AuthenticatedSessionId);
        builder.Property(e => e.SessionRevocationReason).HasMaxLength(40);
        builder.Property(e => e.CreatedByWorkloadName).HasMaxLength(100);
        builder.HasIndex(e => e.SessionSecretDigest).IsUnique().HasDatabaseName("uq_session_secret_digest");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_session_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.IdentityBindingId).HasConstraintName("fk_session_identity");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_session_digest_length", "octet_length(session_secret_digest) = 32");
            t.HasCheckConstraint("ck_session_expiry_order", "session_expires_on > session_created_on AND session_idle_timeout_seconds > 0");
            t.HasCheckConstraint("ck_session_revocation", "(session_revoked_on IS NULL AND session_revocation_reason IS NULL) OR (session_revoked_on IS NOT NULL AND session_revocation_reason IN ('LOGOUT','REPLACED_BY_NEW_SIGN_IN','MEMBERSHIP_DISABLED','ORGANIZATION_OFFBOARDED'))");
        });
    }
}

/// <summary>Phase C7 M2 (OD-3): immutable registered published form versions (append-only for the runtime).</summary>
public sealed class PublishedFormVersionConfiguration : IEntityTypeConfiguration<PublishedFormVersion>
{
    public void Configure(EntityTypeBuilder<PublishedFormVersion> builder)
    {
        builder.MapSnakeCase("published_form_versions");
        builder.HasKey(e => e.PublishedFormVersionId);
        builder.Property(e => e.LayoutDigestScheme).HasMaxLength(40);
        builder.Property(e => e.FieldManifestJson).HasColumnType("jsonb");
        builder.Property(e => e.FormTitleSnapshot).HasMaxLength(300);
        builder.HasIndex(e => new { e.OrganizationId, e.FormDefinitionId, e.FormVersionNumber }).IsUnique().HasDatabaseName("uq_published_form_version_number");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_published_form_version_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.RegisteredBySecurityCommandId).HasConstraintName("fk_published_form_version_command");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_published_form_version_number", "form_version_number >= 1");
            t.HasCheckConstraint("ck_published_form_version_digest", "octet_length(layout_digest) = 32");
        });
    }
}

/// <summary>Phase C7 M2 (AC-6): field search approvals; state changes only through security commands.</summary>
public sealed class FieldSearchApprovalConfiguration : IEntityTypeConfiguration<FieldSearchApproval>
{
    public void Configure(EntityTypeBuilder<FieldSearchApproval> builder)
    {
        builder.MapSnakeCase("field_search_approvals");
        builder.HasKey(e => e.FieldSearchApprovalId);
        builder.Property(e => e.ApprovedFieldDataType).HasMaxLength(20);
        builder.Property(e => e.ApprovedFieldClassification).HasMaxLength(20);
        builder.Property(e => e.ApprovedProtectionMode).HasMaxLength(30);
        builder.Property(e => e.ApprovedOperatorsJson).HasColumnType("jsonb");
        builder.Property(e => e.ApprovedFieldLabelSnapshot).HasMaxLength(300);
        builder.Property(e => e.ApprovedOptionSnapshotJson).HasColumnType("jsonb");
        builder.Property(e => e.ApprovalReferenceText).HasMaxLength(200);
        builder.Property(e => e.ApprovalStateName).HasMaxLength(20);
        builder.Property(e => e.InvalidationReasonCode).HasMaxLength(60);
        builder.Property(e => e.ApprovalScopeName).HasMaxLength(20).HasDefaultValue(FieldSearchApprovalScopes.CurrentVersion);
        builder.HasIndex(e => new { e.OrganizationId, e.FormDefinitionId, e.FieldDefinitionId }).HasDatabaseName("ix_field_search_approvals_field");
        builder.HasIndex(e => new { e.OrganizationId, e.FieldDefinitionId }).IsUnique().HasFilter("approval_state_name = 'Active'").HasDatabaseName("uq_field_search_approval_active");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_field_search_approval_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.ApprovedBySecurityCommandId).HasConstraintName("fk_field_search_approval_command");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_field_search_approval_state", "approval_state_name IN ('Active','Withdrawn','Invalidated')");
            t.HasCheckConstraint("ck_field_search_approval_classification", "approved_field_classification IN ('Public','Internal')");
            t.HasCheckConstraint("ck_field_search_approval_protection", "approved_protection_mode = 'Standard'");
            t.HasCheckConstraint("ck_field_search_approval_digest", "octet_length(approved_layout_digest) = 32");
            // C-188: the scope, and a source version exactly for retained approvals.
            t.HasCheckConstraint("ck_field_search_approval_scope", "approval_scope_name IN ('CurrentVersion','RetainedField')");
            t.HasCheckConstraint("ck_field_search_approval_source_version", "(approval_scope_name = 'RetainedField') = (source_form_version_number IS NOT NULL) AND (source_form_version_number IS NULL OR source_form_version_number >= 1)");
        });
    }
}

/// <summary>
/// C-188 BF-1: publications staged before the business commits. At most one Pending per form is enforced by a deferred constraint
/// trigger checked at commit (a supersede updates the old row and inserts the new one in the same transaction, in whatever order EF
/// sends them); terminal rows are immutable (trigger). Both triggers are created by the migration.
/// </summary>
public sealed class FormVersionPublicationConfiguration : IEntityTypeConfiguration<FormVersionPublication>
{
    public void Configure(EntityTypeBuilder<FormVersionPublication> builder)
    {
        builder.MapSnakeCase("form_version_publications");
        builder.HasKey(e => e.FormVersionPublicationId);
        builder.Property(e => e.FieldManifestJson).HasColumnType("jsonb");
        builder.Property(e => e.FormTitleSnapshot).HasMaxLength(300);
        builder.Property(e => e.PublicationStateName).HasMaxLength(20);
        builder.HasIndex(e => new { e.OrganizationId, e.FormDefinitionId }).HasFilter("publication_state_name = 'Pending'").HasDatabaseName("ix_form_version_publication_pending");
        builder.HasIndex(e => new { e.OrganizationId, e.BusinessFormVersionId }).IsUnique().HasDatabaseName("uq_form_version_publication_business_version");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_form_version_publication_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.PreparedBySecurityCommandId).HasConstraintName("fk_form_version_publication_prepared_command");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.ResolvedBySecurityCommandId).HasConstraintName("fk_form_version_publication_resolved_command");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_form_version_publication_state", "publication_state_name IN ('Pending','Registered','Abandoned')");
            t.HasCheckConstraint("ck_form_version_publication_number", "form_version_number >= 1");
            t.HasCheckConstraint("ck_form_version_publication_digest", "octet_length(layout_digest) = 32");
            t.HasCheckConstraint("ck_form_version_publication_resolution", "(publication_state_name = 'Pending') = (resolved_by_security_command_id IS NULL AND resolved_on IS NULL)");
            // BL-DOCSEC-01 DS-1 (§9.2): the loosening confirmation is a 32-byte manifest digest with its baseline version, or neither.
            t.HasCheckConstraint("ck_form_version_publication_document_security",
                "(document_security_confirmation_digest IS NULL AND document_security_baseline_version_number IS NULL)"
                + " OR (octet_length(document_security_confirmation_digest) = 32 AND document_security_baseline_version_number >= 0)");
        });
    }
}

/// <summary>C-188 (D-H7): one form per field definition per organization; written by commands (or the migration backfill) only.</summary>
public sealed class FieldFormBindingConfiguration : IEntityTypeConfiguration<FieldFormBinding>
{
    public void Configure(EntityTypeBuilder<FieldFormBinding> builder)
    {
        builder.MapSnakeCase("field_form_bindings");
        builder.HasKey(e => new { e.OrganizationId, e.FieldDefinitionId }).HasName("pk_field_form_bindings");
        builder.Property(e => e.BindingSourceName).HasMaxLength(30);
        builder.HasIndex(e => new { e.OrganizationId, e.FormDefinitionId }).HasDatabaseName("ix_field_form_bindings_form");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_field_form_binding_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.BoundBySecurityCommandId).HasConstraintName("fk_field_form_binding_command");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_field_form_binding_source", "binding_source_name IN ('Backfill','VersionRegistration','ProtectionCommand')");
            t.HasCheckConstraint("ck_field_form_binding_command", "binding_source_name = 'Backfill' OR bound_by_security_command_id IS NOT NULL");
        });
    }
}

/// <summary>Phase C7 M4 (G19): one census per (protection decision, record, accepted operation); immutable to the runtime (no DELETE).</summary>
public sealed class ProtectionCensusResultConfiguration : IEntityTypeConfiguration<ProtectionCensusResult>
{
    public void Configure(EntityTypeBuilder<ProtectionCensusResult> builder)
    {
        builder.MapSnakeCase("protection_census_results");
        builder.HasKey(e => e.ProtectionCensusResultId);
        builder.Property(e => e.CensusOutcomeName).HasMaxLength(40);
        builder.Property(e => e.VerifiedRecordStatus).HasMaxLength(20);
        builder.Property(e => e.RequestingWorkloadName).HasMaxLength(100);
        builder.HasIndex(e => new { e.ScopingSecurityCommandId, e.FormRecordId, e.CommittedOperationId }).IsUnique().HasDatabaseName("uq_protection_census_operation");
        builder.HasIndex(e => new { e.OrganizationId, e.ScopingSecurityCommandId }).HasDatabaseName("ix_protection_census_command");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_protection_census_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.ScopingSecurityCommandId).HasConstraintName("fk_protection_census_command");
        builder.ToTable(t => t.HasCheckConstraint("ck_protection_census_counts",
            "committed_content_revision > 0 AND field_occurrence_count >= 0 AND old_form_occurrence_count >= 0 AND old_form_occurrence_count <= field_occurrence_count AND envelope_issue_count >= 0"));
    }
}

/// <summary>Phase C7 M4 (G19): Authority-computed reconciliation reports; immutable to the runtime (no DELETE), also journaled on the audit stream.</summary>
public sealed class ProtectionReconciliationAttestationConfiguration : IEntityTypeConfiguration<ProtectionReconciliationAttestation>
{
    public void Configure(EntityTypeBuilder<ProtectionReconciliationAttestation> builder)
    {
        builder.MapSnakeCase("protection_reconciliation_attestations");
        builder.HasKey(e => e.ProtectionReconciliationAttestationId);
        builder.Property(e => e.ProtectionDirectionName).HasMaxLength(10);
        builder.Property(e => e.AttestationIncompleteReason).HasMaxLength(60);
        builder.Property(e => e.RequestingWorkloadName).HasMaxLength(100);
        builder.HasIndex(e => new { e.OrganizationId, e.ScopingSecurityCommandId, e.AttestedAuditJournalRevision }).HasDatabaseName("ix_protection_attestation_command");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_protection_attestation_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.ScopingSecurityCommandId).HasConstraintName("fk_protection_attestation_command");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_protection_attestation_direction", "protection_direction_name IN ('Encrypt','Decrypt')");
            t.HasCheckConstraint("ck_protection_attestation_digest", "octet_length(attestation_digest) = 32");
            // A complete attestation can never carry a remaining, quarantined, unverified or uncensused record (defence in depth for the service rule).
            t.HasCheckConstraint("ck_protection_attestation_complete",
                "NOT attestation_complete OR (attestation_incomplete_reason IS NULL AND old_form_remaining_record_count = 0 AND quarantined_record_count = 0 AND unverified_record_count = 0 AND not_yet_censused_record_count = 0 AND envelope_issue_record_count = 0 AND active_search_approval_count = 0)");
        });
    }
}
