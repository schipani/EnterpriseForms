using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

/// <summary>Phase C13 WP1 (WP-0 §5 "AuthorityDb"): one import authorization per business import job; never a security command.</summary>
public sealed class ImportAuthorizationConfiguration : IEntityTypeConfiguration<ImportAuthorization>
{
    public void Configure(EntityTypeBuilder<ImportAuthorization> builder)
    {
        builder.MapSnakeCase("import_authorizations");
        builder.HasKey(e => e.ImportAuthorizationId);
        builder.Property(e => e.OwnerSubjectKindName).HasMaxLength(20);
        builder.Property(e => e.ApprovedFormVersionsJson).HasColumnType("jsonb");
        builder.Property(e => e.AuthorizationRevocationReasonCode).HasMaxLength(64);
        builder.Property(e => e.AuthorizationRevokedByName).HasMaxLength(40);
        builder.HasIndex(e => new { e.OrganizationId, e.ImportJobId }).IsUnique().HasDatabaseName("uq_import_authorization_job");
        builder.HasIndex(e => new { e.OrganizationId, e.RequestedByAuthorityUserId }).HasDatabaseName("ix_import_authorization_requester");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_import_authorization_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.RequestedByIdentityBindingId).HasConstraintName("fk_import_authorization_binding").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AuthenticatedSession>().WithMany().HasForeignKey(e => e.BoundAuthenticatedSessionId).HasConstraintName("fk_import_authorization_session").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_authorization_digests",
                "octet_length(bound_session_digest) = 32 AND octet_length(approval_request_digest) = 32 AND octet_length(dry_run_digest) = 32 AND octet_length(parts_digest) = 32"
                + " AND octet_length(job_seed_digest) = 32 AND octet_length(approved_item_set_digest) = 32");
            t.HasCheckConstraint("ck_import_authorization_owner", "(owner_subject_kind_name = 'User' AND owner_team_id IS NULL) OR (owner_subject_kind_name = 'Team' AND owner_team_id IS NOT NULL)");
            t.HasCheckConstraint("ck_import_authorization_counts", "approved_item_count BETWEEN 1 AND 2000 AND approved_document_entry_count BETWEEN 0 AND 10000 AND session_rebind_count >= 0");
            t.HasCheckConstraint("ck_import_authorization_expiry",
                "original_expires_on > approved_on AND authorization_expires_on >= original_expires_on AND authorization_expires_on <= original_expires_on + interval '24 hours'"
                + " AND (expiry_extended_on IS NULL) = (authorization_expires_on = original_expires_on)");
            t.HasCheckConstraint("ck_import_authorization_revocation", "(authorization_revoked_on IS NULL) = (authorization_revocation_reason_code IS NULL) AND (authorization_revoked_on IS NULL) = (authorization_revoked_by_name IS NULL)");
            // BL-DOCSEC-01 DS-2a (review M1): an archive source names its export authorization and manifest digest together; a partial source
            // (withheld documents) carries the acknowledgement of exactly that digest, and only a partial source does.
            t.HasCheckConstraint("ck_import_authorization_source",
                "(source_export_authorization_id IS NULL) = (source_manifest_sha256 IS NULL) AND (source_manifest_sha256 IS NULL OR octet_length(source_manifest_sha256) = 32)"
                + " AND source_withheld_document_count >= 0 AND source_excluded_challenged_record_count >= 0"
                + " AND ((source_withheld_document_count = 0 AND source_excluded_challenged_record_count = 0) OR source_export_authorization_id IS NOT NULL)"
                + " AND (source_withheld_document_count > 0 OR source_excluded_challenged_record_count > 0) = (acknowledged_partial_source_manifest_sha256 IS NOT NULL)"
                + " AND (acknowledged_partial_source_manifest_sha256 IS NULL OR acknowledged_partial_source_manifest_sha256 = source_manifest_sha256)");
        });
    }
}

/// <summary>
/// Phase C17 (review C17-M7): a migration import's identity mapping approval (insert-only; a changed mapping is a new row). The per-claim
/// mapping is canonical JSON of identifiers only (no names or claim texts).
/// </summary>
public sealed class ImportIdentityMappingApprovalConfiguration : IEntityTypeConfiguration<ImportIdentityMappingApproval>
{
    public void Configure(EntityTypeBuilder<ImportIdentityMappingApproval> builder)
    {
        builder.MapSnakeCase("import_identity_mapping_approvals");
        builder.HasKey(e => e.ImportIdentityMappingApprovalId);
        builder.Property(e => e.ApprovedMappingJson).HasColumnType("jsonb");
        builder.Property(e => e.SourceRecordOwnersJson).HasColumnType("jsonb").HasDefaultValue("{}");
        builder.HasIndex(e => new { e.OrganizationId, e.MigrationImportJobId, e.ApprovedOn }).HasDatabaseName("ix_import_identity_mapping_approval_job");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_import_identity_mapping_approval_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.ApprovedByIdentityBindingId).HasConstraintName("fk_import_identity_mapping_approval_binding").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_identity_mapping_approval_digests", "octet_length(mapping_digest) = 32 AND octet_length(package_manifest_sha256) = 32");
            t.HasCheckConstraint("ck_import_identity_mapping_approval_counts", "mapped_target_count >= 0 AND owner_mapping_count >= 0");
            t.HasCheckConstraint("ck_import_identity_mapping_approval_expiry", "approval_expires_on > approved_on");
            // BL-DOCSEC-01 DS-2a (review M1): a partial package carries the acknowledgement of exactly its manifest digest, and only a partial one does.
            t.HasCheckConstraint("ck_import_identity_mapping_approval_partial",
                "source_withheld_document_count >= 0 AND source_excluded_challenged_record_count >= 0"
                + " AND (source_withheld_document_count > 0 OR source_excluded_challenged_record_count > 0) = (acknowledged_partial_package_manifest_sha256 IS NOT NULL)"
                + " AND (acknowledged_partial_package_manifest_sha256 IS NULL OR acknowledged_partial_package_manifest_sha256 = package_manifest_sha256)");
        });
    }
}

/// <summary>Phase C13 WP1: the approved items of an import authorization; a derived record id is reserved by at most one item per organization.</summary>
public sealed class ImportAuthorizationItemConfiguration : IEntityTypeConfiguration<ImportAuthorizationItem>
{
    public void Configure(EntityTypeBuilder<ImportAuthorizationItem> builder)
    {
        builder.MapSnakeCase("import_authorization_items");
        builder.HasKey(e => e.ImportAuthorizationItemId);
        builder.Property(e => e.ItemPath).HasMaxLength(256);
        builder.Property(e => e.ParentItemPath).HasMaxLength(256);
        builder.Property(e => e.DocumentEntriesJson).HasColumnType("jsonb");
        builder.HasIndex(e => new { e.ImportAuthorizationId, e.ItemOrdinal }).IsUnique().HasDatabaseName("uq_import_authorization_item_ordinal");
        builder.HasIndex(e => new { e.ImportAuthorizationId, e.ItemPath }).IsUnique().HasDatabaseName("uq_import_authorization_item_path");
        builder.HasIndex(e => new { e.OrganizationId, e.DerivedFormRecordId }).IsUnique().HasDatabaseName("uq_import_authorization_item_record");
        builder.HasOne<ImportAuthorization>().WithMany().HasForeignKey(e => e.ImportAuthorizationId).HasConstraintName("fk_import_authorization_item_authorization").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_import_authorization_item_org");
        builder.HasOne<SecurityCommand>().WithMany().HasForeignKey(e => e.RegisteredBySecurityCommandId).HasConstraintName("fk_import_authorization_item_registered_command").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_authorization_item_digest", "octet_length(item_candidate_digest) = 32");
            t.HasCheckConstraint("ck_import_authorization_item_numbers", "item_ordinal >= 0 AND source_row_number >= 1 AND document_entry_count >= 0");
            t.HasCheckConstraint("ck_import_authorization_item_parent",
                "(parent_item_path IS NULL) = (parent_form_record_id IS NULL) AND (parent_item_path IS NULL) = (form_relationship_definition_id IS NULL) AND parent_form_record_id IS DISTINCT FROM derived_form_record_id");
            t.HasCheckConstraint("ck_import_authorization_item_registration", "(registered_by_security_command_id IS NULL) = (record_registered_on IS NULL)");
            t.HasCheckConstraint("ck_import_authorization_item_first_content",
                "(first_content_operation_id IS NULL) = (first_content_committed_on IS NULL) AND (first_content_operation_id IS NULL OR registered_by_security_command_id IS NOT NULL)");
        });
    }
}

/// <summary>
/// Phase C16 (C13 WP-0 §18 R4, R14): two-person import operator approvals. One open (Requested or Approved) approval per organization, action
/// and job (NULLS NOT DISTINCT: the rotation has no job); the decider differs from the requester; a completion needs an approval.
/// </summary>
public sealed class ImportOperatorApprovalConfiguration : IEntityTypeConfiguration<ImportOperatorApproval>
{
    public void Configure(EntityTypeBuilder<ImportOperatorApproval> builder)
    {
        builder.MapSnakeCase("import_operator_approvals");
        builder.HasKey(e => e.ImportOperatorApprovalId);
        builder.Property(e => e.OperatorActionName).HasMaxLength(40);
        builder.Property(e => e.ApprovalRequestReason).HasMaxLength(500);
        builder.Property(e => e.ApprovalStatusName).HasMaxLength(20);
        builder.HasIndex(e => new { e.OrganizationId, e.OperatorActionName, e.ImportJobId }).IsUnique().AreNullsDistinct(false)
            .HasFilter("approval_status_name IN ('Requested','Approved')").HasDatabaseName("uq_import_operator_approval_open");
        builder.HasIndex(e => new { e.OrganizationId, e.ApprovalRequestedOn }).HasDatabaseName("ix_import_operator_approval_org");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_import_operator_approval_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_operator_approval_action",
                "(operator_action_name = 'ReleaseImportSourceKeys' AND import_job_id IS NOT NULL AND expected_mac_key_version IS NULL AND completed_mac_key_version IS NULL)"
                + " OR (operator_action_name = 'RotateImportDuplicateMacKey' AND import_job_id IS NULL AND expected_mac_key_version >= 0 AND released_ledger_entry_count IS NULL)");
            t.HasCheckConstraint("ck_import_operator_approval_status", "approval_status_name IN ('Requested','Approved','Rejected','Withdrawn','Completed','Expired')");
            t.HasCheckConstraint("ck_import_operator_approval_reason", "char_length(approval_request_reason) BETWEEN 10 AND 500 AND approval_expires_on > approval_requested_on");
            t.HasCheckConstraint("ck_import_operator_approval_decision",
                "decided_by_authority_user_id IS DISTINCT FROM requested_by_authority_user_id"
                + " AND (approval_status_name NOT IN ('Approved','Rejected','Completed') OR (decided_by_authority_user_id IS NOT NULL AND approval_decided_on IS NOT NULL))"
                + " AND (approval_completed_on IS NULL) = (approval_status_name <> 'Completed')");
        });
    }
}
