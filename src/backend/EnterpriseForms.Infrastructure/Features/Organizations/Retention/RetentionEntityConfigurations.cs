using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Organizations.Retention;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.Organizations.Retention;

// Phase C16 (OD-AI-9, PG-067): retention configuration, legal holds and the purge workflow, owned by the Organizations feature. Untrusted
// business state: the two-person rule is enforced again by the Authority purge authorization; holds and eligibility are business-held.

public sealed class RetentionPolicyConfiguration : IEntityTypeConfiguration<RetentionPolicy>
{
    public void Configure(EntityTypeBuilder<RetentionPolicy> builder)
    {
        builder.MapSnakeCase("retention_policies");
        builder.HasKey(p => p.RetentionPolicyId);
        builder.Property(p => p.RetentionCategoryName).HasMaxLength(60);
        builder.HasIndex(p => new { p.TenantId, p.RetentionCategoryName }).IsUnique().HasDatabaseName("uq_retention_policies_category");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_policies_tenant");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_retention_policies_category", "retention_category_name IN ('DeletedRecords','ArchivedRecords','SoftDeletedAttachmentVersions','ImportJobMetadata','ExportJobMetadata','ResolvedAccessRequests','PreEncryptionPlaintextHistory')");
            t.HasCheckConstraint("ck_retention_policies_period", "retention_period_days BETWEEN 1 AND 36500");
            t.HasCheckConstraint("ck_retention_policies_revision", "policy_revision >= 1");
        });
    }
}

public sealed class LegalHoldConfiguration : IEntityTypeConfiguration<LegalHold>
{
    public void Configure(EntityTypeBuilder<LegalHold> builder)
    {
        builder.MapSnakeCase("legal_holds");
        builder.HasKey(h => h.LegalHoldId);
        builder.Property(h => h.HoldScopeName).HasMaxLength(20);
        builder.Property(h => h.HoldStatusName).HasMaxLength(20);
        builder.Property(h => h.HoldReasonText).HasMaxLength(500);
        builder.Property(h => h.ReleaseReasonText).HasMaxLength(500);
        builder.HasIndex(h => new { h.TenantId, h.HoldStatusName }).HasDatabaseName("ix_legal_holds_status");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(h => h.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_legal_holds_tenant");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(h => h.FormDefinitionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_legal_holds_form");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_legal_holds_scope",
                "(hold_scope_name = 'Organization' AND form_definition_id IS NULL AND form_record_id IS NULL)"
                + " OR (hold_scope_name = 'Form' AND form_definition_id IS NOT NULL AND form_record_id IS NULL)"
                + " OR (hold_scope_name = 'Record' AND form_record_id IS NOT NULL)");
            t.HasCheckConstraint("ck_legal_holds_status", "hold_status_name IN ('Active','Released')");
            t.HasCheckConstraint("ck_legal_holds_release", "(hold_status_name = 'Active') = (released_on IS NULL) AND (released_on IS NULL) = (released_by_user_id IS NULL)");
            t.HasCheckConstraint("ck_legal_holds_reason", "char_length(hold_reason_text) BETWEEN 10 AND 500");
        });
    }
}

public sealed class RetentionPurgeProposalConfiguration : IEntityTypeConfiguration<RetentionPurgeProposal>
{
    public void Configure(EntityTypeBuilder<RetentionPurgeProposal> builder)
    {
        builder.MapSnakeCase("retention_purge_proposals");
        builder.HasKey(p => p.RetentionPurgeProposalId);
        builder.Property(p => p.DispositionBasisName).HasMaxLength(40);
        builder.Property(p => p.ProposalScopeName).HasMaxLength(20);
        builder.Property(p => p.ProposalStatusName).HasMaxLength(20);
        builder.Property(p => p.ProposalReasonText).HasMaxLength(500);
        builder.Property(p => p.ProposalScopeDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(p => p.ProposalCutoffsJson).HasColumnType("jsonb");
        builder.HasIndex(p => new { p.TenantId, p.ProposalStatusName }).HasDatabaseName("ix_retention_purge_proposals_status");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_purge_proposals_tenant");
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.ProposedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_purge_proposals_proposer");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_retention_purge_proposals_status", "proposal_status_name IN ('Proposed','Approved','Rejected','Withdrawn','Expired')");
            t.HasCheckConstraint("ck_retention_purge_proposals_scope", "(proposal_scope_name = 'Organization' AND form_definition_id IS NULL) OR (proposal_scope_name = 'Form' AND form_definition_id IS NOT NULL)");
            t.HasCheckConstraint("ck_retention_purge_proposals_digest", "proposal_scope_digest_hex ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_retention_purge_proposals_reason", "char_length(proposal_reason_text) BETWEEN 10 AND 500");
        });
    }
}

public sealed class RetentionPurgeApprovalConfiguration : IEntityTypeConfiguration<RetentionPurgeApproval>
{
    public void Configure(EntityTypeBuilder<RetentionPurgeApproval> builder)
    {
        builder.MapSnakeCase("retention_purge_approvals");
        builder.HasKey(a => a.RetentionPurgeApprovalId);
        builder.Property(a => a.ApprovalDecisionName).HasMaxLength(20);
        builder.Property(a => a.ApprovalReasonText).HasMaxLength(500);
        builder.HasIndex(a => a.RetentionPurgeProposalId).IsUnique().HasDatabaseName("uq_retention_purge_approvals_proposal");
        builder.HasOne<RetentionPurgeProposal>().WithMany().HasForeignKey(a => a.RetentionPurgeProposalId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_purge_approvals_proposal");
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ApproverUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_purge_approvals_approver");
        builder.ToTable(t => t.HasCheckConstraint("ck_retention_purge_approvals_decision", "approval_decision_name IN ('Approved','Rejected')"));
    }
}

public sealed class RetentionPurgeRunConfiguration : IEntityTypeConfiguration<RetentionPurgeRun>
{
    public void Configure(EntityTypeBuilder<RetentionPurgeRun> builder)
    {
        builder.MapSnakeCase("retention_purge_runs");
        builder.HasKey(r => r.RetentionPurgeRunId);
        builder.Property(r => r.DispositionBasisName).HasMaxLength(40);
        builder.Property(r => r.RunScopeName).HasMaxLength(20);
        builder.Property(r => r.RunStatusName).HasMaxLength(20);
        builder.Property(r => r.RunCategoryNamesJson).HasColumnType("jsonb");
        builder.Property(r => r.RunLeaseOwnerText).HasMaxLength(200);
        builder.Property(r => r.LastErrorCode).HasMaxLength(80);
        builder.HasIndex(r => r.DispositionOperationId).IsUnique().HasDatabaseName("uq_retention_purge_runs_operation");
        builder.HasIndex(r => new { r.RunStatusName, r.RunQueuedOn }).HasDatabaseName("ix_retention_purge_runs_due");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(r => r.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_purge_runs_tenant");
        builder.HasOne<RetentionPurgeProposal>().WithMany().HasForeignKey(r => r.RetentionPurgeProposalId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_purge_runs_proposal");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_retention_purge_runs_status", "run_status_name IN ('Queued','Running','Completed','Failed')");
            t.HasCheckConstraint("ck_retention_purge_runs_basis", "disposition_basis_name IN ('RetentionPolicy','OrganizationOffboarding')");
            t.HasCheckConstraint("ck_retention_purge_runs_attempts", "run_attempt_count >= 0");
        });
    }
}

public sealed class RetentionDispositionItemConfiguration : IEntityTypeConfiguration<RetentionDispositionItem>
{
    public void Configure(EntityTypeBuilder<RetentionDispositionItem> builder)
    {
        builder.MapSnakeCase("retention_disposition_items");
        builder.HasKey(i => i.RetentionDispositionItemId);
        builder.Property(i => i.RetentionCategoryName).HasMaxLength(60);
        builder.Property(i => i.DisposedEntityTypeName).HasMaxLength(60);
        builder.Property(i => i.DispositionOutcomeName).HasMaxLength(40);
        builder.Property(i => i.DispositionReasonCode).HasMaxLength(80);
        builder.HasIndex(i => new { i.RetentionPurgeRunId, i.RetentionCategoryName, i.DisposedEntityTypeName, i.DisposedEntityId }).IsUnique().HasDatabaseName("uq_retention_disposition_items_item");
        builder.HasIndex(i => new { i.TenantId, i.DisposedEntityTypeName, i.DisposedEntityId }).HasDatabaseName("ix_retention_disposition_items_entity");
        builder.HasOne<RetentionPurgeRun>().WithMany().HasForeignKey(i => i.RetentionPurgeRunId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_disposition_items_run");
        builder.ToTable(t => t.HasCheckConstraint("ck_retention_disposition_items_outcome",
            "disposition_outcome_name IN ('Deleted','RetainedByLegalHold','RetainedByImmutableAuditPolicy','ExceptionRequiresManualReview')"));
    }
}

public sealed class RetentionItemAttemptConfiguration : IEntityTypeConfiguration<RetentionItemAttempt>
{
    public void Configure(EntityTypeBuilder<RetentionItemAttempt> builder)
    {
        builder.MapSnakeCase("retention_item_attempts");
        builder.HasKey(a => a.RetentionItemAttemptId);
        builder.Property(a => a.RetentionCategoryName).HasMaxLength(60);
        builder.HasIndex(a => new { a.RetentionPurgeRunId, a.RetentionCategoryName, a.DisposedEntityId }).IsUnique().HasDatabaseName("uq_retention_item_attempts_item");
        builder.HasOne<RetentionPurgeRun>().WithMany().HasForeignKey(a => a.RetentionPurgeRunId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_retention_item_attempts_run");
        builder.ToTable(t => t.HasCheckConstraint("ck_retention_item_attempts_count", "failed_attempt_count >= 1"));
    }
}
