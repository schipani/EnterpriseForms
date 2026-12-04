using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

// C17 organization offboarding (PB-13, OD-AI-17). At most one case per organization that is neither withdrawn nor cancelled; states only
// move forward and a completed case never changes again (trigger in the migration); approvals are single use per operator and stage.

public sealed class OrganizationOffboardingCaseConfiguration : IEntityTypeConfiguration<OrganizationOffboardingCase>
{
    public void Configure(EntityTypeBuilder<OrganizationOffboardingCase> builder)
    {
        builder.MapSnakeCase("organization_offboarding_cases");
        builder.HasKey(e => e.OrganizationOffboardingCaseId);
        builder.Property(e => e.OffboardingStateName).HasMaxLength(20);
        builder.Property(e => e.InterruptedStateName).HasMaxLength(20);
        builder.Property(e => e.OffboardingReasonText).HasMaxLength(500);
        builder.Property(e => e.RequestIdempotencyKey).HasMaxLength(128);
        builder.Property(e => e.LegalHoldDeterminationName).HasMaxLength(20);
        builder.Property(e => e.LegalHoldReferenceText).HasMaxLength(100);
        builder.Property(e => e.LegalHoldSnapshotDigestHex).HasMaxLength(64);
        builder.Property(e => e.CaseClosureReasonName).HasMaxLength(40);
        builder.Property(e => e.ClosureJustificationText).HasMaxLength(500);
        builder.Property(e => e.LastFailureCode).HasMaxLength(80);
        builder.HasIndex(e => e.OrganizationId).IsUnique().HasFilter("offboarding_state_name NOT IN ('Withdrawn','Cancelled')").HasDatabaseName("uq_offboarding_active_case");
        builder.HasIndex(e => new { e.OrganizationId, e.RequestIdempotencyKey }).IsUnique().HasDatabaseName("uq_offboarding_request_idempotency");
        builder.HasIndex(e => new { e.OffboardingRequestedOn, e.OrganizationOffboardingCaseId }).HasDatabaseName("ix_offboarding_cases_recent");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_offboarding_case_organization");
        builder.HasOne<PlatformOperator>().WithMany().HasForeignKey(e => e.ClosedByPlatformOperatorId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_offboarding_case_closer");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_offboarding_state", "offboarding_state_name IN ('Requested','Verified','Approved','Frozen','Exported','HoldsEvaluated','Revoked','Disposed','Retained','Completed','Paused','Failed','Withdrawn','Cancelled')");
            t.HasCheckConstraint("ck_offboarding_interrupted", "(offboarding_state_name IN ('Paused','Failed')) = (interrupted_state_name IS NOT NULL)");
            t.HasCheckConstraint("ck_offboarding_digests", "octet_length(request_digest_sha256) = 32 AND (export_manifest_sha256 IS NULL OR octet_length(export_manifest_sha256) = 32) AND (receipt_sha256 IS NULL OR octet_length(receipt_sha256) = 32)");
            t.HasCheckConstraint("ck_offboarding_closed", "(offboarding_state_name IN ('Withdrawn','Cancelled')) = (case_closed_on IS NOT NULL AND case_closure_reason_name IS NOT NULL)");
            t.HasCheckConstraint("ck_offboarding_completed", "(offboarding_state_name = 'Completed') = (offboarding_completed_on IS NOT NULL AND receipt_json IS NOT NULL AND receipt_sha256 IS NOT NULL)");
            t.HasCheckConstraint("ck_offboarding_never_reopened", "NOT (offboarding_state_name IN ('Withdrawn','Cancelled') AND access_revoked_on IS NOT NULL)");
            t.HasCheckConstraint("ck_offboarding_withdrawn_unfrozen", "offboarding_state_name <> 'Withdrawn' OR offboarding_frozen_on IS NULL");
            t.HasCheckConstraint("ck_offboarding_legal_hold", "legal_hold_determination_name IS NULL OR legal_hold_determination_name IN ('NoHoldsKnown','HoldsPresent')");
            t.HasCheckConstraint("ck_offboarding_counts", "revoked_session_count >= 0 AND revoked_unlock_count >= 0 AND revoked_export_authorization_count >= 0 AND removed_relationship_count >= 0 AND revoked_governance_grant_count >= 0 AND revoked_import_authorization_count >= 0 AND withdrawn_purge_proposal_count >= 0");
            t.HasCheckConstraint("ck_offboarding_revision", "case_row_revision > 0");
            t.HasCheckConstraint("ck_offboarding_hold_snapshot", "(legal_hold_snapshot_digest_hex IS NULL OR legal_hold_snapshot_digest_hex ~ '^[0-9a-f]{64}$') AND (legal_hold_snapshot_count IS NULL OR legal_hold_snapshot_count >= 0)");
        });
    }
}

public sealed class OrganizationOffboardingApprovalConfiguration : IEntityTypeConfiguration<OrganizationOffboardingApproval>
{
    public void Configure(EntityTypeBuilder<OrganizationOffboardingApproval> builder)
    {
        builder.MapSnakeCase("organization_offboarding_approvals");
        builder.HasKey(e => e.OrganizationOffboardingApprovalId);
        builder.Property(e => e.OffboardingStageName).HasMaxLength(30);
        builder.Property(e => e.ApprovalJustificationText).HasMaxLength(500);
        builder.Property(e => e.ApprovalEvidenceKindName).HasMaxLength(40);
        builder.Property(e => e.ApprovalEvidenceIdentifier).HasMaxLength(128);
        builder.Property(e => e.ApprovalStateName).HasMaxLength(20);
        builder.Property(e => e.ApprovalClosureReasonName).HasMaxLength(40);
        // One live approval per operator per stage: no operator supplies both approvals of a two-person stage. C17 re-review R-4: a hold
        // re-evaluation can recur, so only its open (Valid) approvals are unique.
        builder.HasIndex(e => new { e.OrganizationOffboardingCaseId, e.OffboardingStageName, e.PlatformOperatorId }).IsUnique().HasFilter("approval_state_name = 'Valid' OR (approval_state_name = 'Consumed' AND offboarding_stage_name <> 'ReevaluateHolds')").HasDatabaseName("uq_offboarding_approval_operator_stage");
        builder.HasIndex(e => e.ApprovalEvidenceSha256).IsUnique().HasDatabaseName("uq_offboarding_approval_evidence");
        builder.HasIndex(e => e.ApprovalEvidenceIdentifier).IsUnique().HasDatabaseName("uq_offboarding_approval_evidence_id");
        builder.HasOne<OrganizationOffboardingCase>().WithMany().HasForeignKey(e => e.OrganizationOffboardingCaseId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_offboarding_approval_case");
        builder.HasOne<PlatformOperator>().WithMany().HasForeignKey(e => e.PlatformOperatorId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_offboarding_approval_operator");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_offboarding_approval_stage", "offboarding_stage_name IN ('Verify','Approve','Freeze','Export','EvaluateHolds','Revoke','AuthorizeDisposition','Complete','Cancel','ReevaluateHolds')");
            t.HasCheckConstraint("ck_offboarding_approval_state", "approval_state_name IN ('Valid','Consumed','Withdrawn','Invalidated')");
            t.HasCheckConstraint("ck_offboarding_approval_digests", "octet_length(approval_statement_sha256) = 32 AND octet_length(approval_evidence_sha256) = 32");
            t.HasCheckConstraint("ck_offboarding_approval_closed", "(approval_state_name IN ('Withdrawn','Invalidated')) = (approval_closed_on IS NOT NULL AND approval_closure_reason_name IS NOT NULL)");
        });
    }
}
