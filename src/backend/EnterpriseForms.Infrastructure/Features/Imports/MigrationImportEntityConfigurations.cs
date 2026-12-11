using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.Imports;

/// <summary>
/// Phase C17 (OD-AI-15, OD-AI-16): migration import jobs, owned by Imports. Untrusted hints: identifiers, counts, codes and digests only —
/// never a value, label, claim text or file name. Runtime: SELECT, INSERT and column-level UPDATE only (no DELETE, G08).
/// </summary>
public sealed class MigrationImportJobConfiguration : IEntityTypeConfiguration<MigrationImportJob>
{
    public void Configure(EntityTypeBuilder<MigrationImportJob> builder)
    {
        builder.MapSnakeCase("migration_import_jobs");
        builder.HasKey(j => j.MigrationImportJobId);
        builder.Property(j => j.MigrationJobState).HasMaxLength(24);
        builder.Property(j => j.MigrationJobRevision).IsConcurrencyToken();
        builder.Property(j => j.IdempotencyKeyDigest).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.PackageIntentName).HasMaxLength(40);
        builder.Property(j => j.PackageManifestSha256).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.AcknowledgedPartialPackageManifestSha256Hex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.IdentityMappingJson).HasColumnType("jsonb");
        builder.Property(j => j.IdentityMappingDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.MigrationProgressJson).HasColumnType("jsonb");
        builder.Property(j => j.LastErrorCode).HasMaxLength(64);
        builder.HasIndex(j => new { j.TenantId, j.RequestedByUserId, j.IdempotencyKeyDigest }).IsUnique().HasDatabaseName("uq_migration_import_jobs_idempotency");
        builder.HasIndex(j => new { j.TenantId, j.RequestedByUserId, j.CreatedOn, j.MigrationImportJobId }).IsDescending(false, false, true, true).HasDatabaseName("ix_migration_import_jobs_requester");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(j => j.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_migration_import_jobs_tenant");
        builder.HasOne<User>().WithMany().HasForeignKey(j => j.RequestedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_migration_import_jobs_requester");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_migration_import_jobs_state", "migration_job_state IN ('Created','Verified','MappingApproved','Running','Completed','PartiallyCompleted','Failed','Cancelled')");
            t.HasCheckConstraint("ck_migration_import_jobs_intent", "package_intent_name IS NULL OR package_intent_name IN ('MigrationPackage','FullTenantAuthorized')");
            t.HasCheckConstraint("ck_migration_import_jobs_digests",
                "idempotency_key_digest ~ '^[0-9a-f]{64}$' AND (package_manifest_sha256 IS NULL OR package_manifest_sha256 ~ '^[0-9a-f]{64}$')"
                + " AND (identity_mapping_digest_hex IS NULL OR identity_mapping_digest_hex ~ '^[0-9a-f]{64}$')");
            t.HasCheckConstraint("ck_migration_import_jobs_counts",
                "migration_job_revision >= 1 AND package_byte_length >= 0 AND received_part_count >= 0 AND package_form_count >= 0 AND package_version_count >= 0"
                + " AND package_record_count >= 0 AND package_history_revision_count >= 0 AND package_document_count >= 0 AND identity_claim_count >= 0"
                + " AND imported_form_count >= 0 AND published_version_count >= 0 AND imported_record_count >= 0 AND imported_revision_count >= 0"
                + " AND applied_owner_count >= 0 AND ignored_claim_count >= 0 AND failed_item_count >= 0 AND skipped_document_count >= 0");
            // BL-DOCSEC-01 DS-2a review M1: a partial package's acknowledgement is its own manifest digest, and only a partial package has one.
            t.HasCheckConstraint("ck_migration_import_jobs_withheld",
                "withheld_document_count >= 0 AND (acknowledged_partial_package_manifest_sha256_hex IS NULL OR (withheld_document_count > 0 AND acknowledged_partial_package_manifest_sha256_hex = package_manifest_sha256))");
            t.HasCheckConstraint("ck_migration_import_jobs_code", "last_error_code IS NULL OR last_error_code ~ '^[A-Z0-9_]{1,64}$'");
            t.HasCheckConstraint("ck_migration_import_jobs_verified",
                "migration_job_state IN ('Created','Failed','Cancelled') OR (source_organization_id IS NOT NULL AND package_manifest_sha256 IS NOT NULL AND package_intent_name IS NOT NULL)");
            t.HasCheckConstraint("ck_migration_import_jobs_approval",
                "migration_job_state NOT IN ('MappingApproved','Running','Completed','PartiallyCompleted') OR (identity_mapping_approved_on IS NOT NULL AND identity_mapping_digest_hex IS NOT NULL)");
            t.HasCheckConstraint("ck_migration_import_jobs_terminal", "(migration_job_state IN ('Completed','PartiallyCompleted','Failed','Cancelled')) = (terminal_on IS NOT NULL)");
        });
    }
}

public sealed class MigrationImportJobPartConfiguration : IEntityTypeConfiguration<MigrationImportJobPart>
{
    public void Configure(EntityTypeBuilder<MigrationImportJobPart> builder)
    {
        builder.MapSnakeCase("migration_import_job_parts");
        builder.HasKey(p => p.MigrationImportJobPartId);
        builder.Property(p => p.StorageObjectKey).HasMaxLength(256);
        builder.Property(p => p.EncryptionKeyReference).HasMaxLength(128);
        builder.Property(p => p.CiphertextSha256Hex).HasMaxLength(64).IsFixedLength();
        builder.HasIndex(p => new { p.MigrationImportJobId, p.PartSequenceNumber, p.PartAttemptId }).IsUnique().HasDatabaseName("uq_migration_import_job_parts_attempt");
        builder.HasIndex(p => p.StorageObjectKey).IsUnique().HasDatabaseName("uq_migration_import_job_parts_object");
        builder.HasOne<MigrationImportJob>().WithMany().HasForeignKey(p => p.MigrationImportJobId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_migration_import_job_parts_job");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_migration_import_job_parts_tenant");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_migration_import_job_parts_sizes", "part_sequence_number >= 1 AND ciphertext_byte_length >= 0 AND plaintext_byte_length >= 0");
            t.HasCheckConstraint("ck_migration_import_job_parts_committed",
                "part_committed_on IS NULL OR (wrapped_data_key_bytes IS NOT NULL AND encryption_key_reference IS NOT NULL AND ciphertext_sha256_hex ~ '^[0-9a-f]{64}$')");
        });
    }
}

/// <summary>Insert-only provenance marker of an imported content revision (one per target record revision).</summary>
public sealed class ImportedRecordRevisionConfiguration : IEntityTypeConfiguration<ImportedRecordRevision>
{
    public void Configure(EntityTypeBuilder<ImportedRecordRevision> builder)
    {
        builder.MapSnakeCase("imported_record_revisions");
        builder.HasKey(r => r.ImportedRecordRevisionId);
        builder.Property(r => r.SourceActorKindName).HasMaxLength(24);
        builder.HasIndex(r => new { r.FormRecordId, r.ContentRevision }).IsUnique().HasDatabaseName("uq_imported_record_revisions_revision");
        builder.HasIndex(r => new { r.TenantId, r.MigrationImportJobId }).HasDatabaseName("ix_imported_record_revisions_job");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(r => r.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_imported_record_revisions_tenant");
        builder.HasOne<FormRecord>().WithMany().HasForeignKey(r => r.FormRecordId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_imported_record_revisions_record");
        builder.HasOne<MigrationImportJob>().WithMany().HasForeignKey(r => r.MigrationImportJobId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_imported_record_revisions_job");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_imported_record_revisions_actor_kind", "source_actor_kind_name IN ('User','ProtectionMigration','Unknown')");
            t.HasCheckConstraint("ck_imported_record_revisions_revisions", "content_revision >= 1 AND source_content_revision >= 1");
        });
    }
}
