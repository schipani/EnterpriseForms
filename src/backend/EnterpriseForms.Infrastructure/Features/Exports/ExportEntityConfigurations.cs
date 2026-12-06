using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.Exports;

/// <summary>
/// Phase C12 WP2 (WP-0 §5): export jobs, owned by Exports. Untrusted hints (the Authority holds scope, record set, binding, publication
/// and download authorizations). Runtime: SELECT, INSERT and column-level UPDATE only (no DELETE, G08); a schema-owned trigger keeps the
/// state machine forward-only and identity columns immutable. RLS is PRD-5.
/// </summary>
public sealed class ExportJobConfiguration : IEntityTypeConfiguration<ExportJob>
{
    public void Configure(EntityTypeBuilder<ExportJob> builder)
    {
        builder.MapSnakeCase("export_jobs");
        builder.HasKey(j => j.ExportJobId);
        builder.Property(j => j.ExportIntentName).HasMaxLength(40);
        builder.Property(j => j.ExportFormatName).HasMaxLength(20);
        builder.Property(j => j.ExportScopeKindName).HasMaxLength(20);
        builder.Property(j => j.SelectedFieldDefinitionIds).HasColumnType("jsonb");
        builder.Property(j => j.RequestedFormRecordIds).HasColumnType("jsonb");
        builder.Property(j => j.WithheldDocumentsJson).HasColumnType("jsonb");
        builder.Property(j => j.PresentationIanaTimeZoneId).HasMaxLength(64);
        builder.Property(j => j.ScopeDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.RecordSetDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.IdempotencyKeyText).HasMaxLength(100);
        builder.Property(j => j.RequestDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.ExportJobState).HasMaxLength(20);
        builder.Property(j => j.JobRevisionNumber).IsConcurrencyToken();
        builder.Property(j => j.JobLeaseOwnerText).HasMaxLength(64);
        builder.Property(j => j.ManifestSha256Hex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.LastErrorCode).HasMaxLength(64);
        builder.Property(j => j.InvalidationReasonCode).HasMaxLength(64);
        builder.Ignore(j => j.IsGovernance);
        builder.HasIndex(j => new { j.TenantId, j.RequestedByUserId, j.IdempotencyKeyText }).IsUnique().HasDatabaseName("uq_export_jobs_idempotency");
        builder.HasIndex(j => new { j.TenantId, j.RequestedByUserId, j.CreatedOn, j.ExportJobId }).HasDatabaseName("ix_export_jobs_requester");
        builder.HasIndex(j => new { j.ExportJobState, j.ExpiresOn }).HasDatabaseName("ix_export_jobs_state");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(j => j.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_export_jobs_tenant");
        builder.HasOne<User>().WithMany().HasForeignKey(j => j.RequestedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_export_jobs_requester");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_export_jobs_state", "export_job_state IN ('Admitted','Generating','Publishing','Ready','Cancelled','Failed','Invalidated','Expired')");
            // Phase C17: the governance intents carry their data-governance grant (and only they do).
            t.HasCheckConstraint("ck_export_jobs_intent", "export_intent_name IN ('AuthorizedProjection','FullTenantAuthorized','MigrationPackage') AND (export_intent_name = 'AuthorizedProjection') = (data_governance_grant_id IS NULL) AND (record_history_included = FALSE OR export_intent_name = 'MigrationPackage') AND excluded_challenged_record_count >= 0");
            t.HasCheckConstraint("ck_export_jobs_format", "export_format_name IN ('JsonArchive','Csv')");
            t.HasCheckConstraint("ck_export_jobs_scope_kind", "export_scope_kind_name IN ('Form','RecordList','Organization') AND (export_scope_kind_name <> 'Organization' OR data_governance_grant_id IS NOT NULL)");
            t.HasCheckConstraint("ck_export_jobs_scope", "(export_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL)");
            t.HasCheckConstraint("ck_export_jobs_digests", "(scope_digest_hex IS NULL OR scope_digest_hex ~ '^[0-9a-f]{64}$') AND (record_set_digest_hex IS NULL OR record_set_digest_hex ~ '^[0-9a-f]{64}$') AND request_digest_hex ~ '^[0-9a-f]{64}$' AND (manifest_sha256_hex IS NULL OR manifest_sha256_hex ~ '^[0-9a-f]{64}$')");
            t.HasCheckConstraint("ck_export_jobs_counts", "job_revision_number >= 1 AND total_record_count >= 0 AND processed_record_count BETWEEN 0 AND total_record_count AND publication_cursor_number BETWEEN 0 AND total_record_count AND committed_part_count >= 0 AND artifact_plaintext_bytes >= 0 AND exported_document_count >= 0 AND consecutive_failure_count >= 0");
            // BL-DOCSEC-01 DS-2a: the withheld-document hint is a count with its list, or neither.
            t.HasCheckConstraint("ck_export_jobs_withheld", "withheld_document_count >= 0 AND (withheld_document_count = 0) = (withheld_documents_json IS NULL)");
            t.HasCheckConstraint("ck_export_jobs_codes", "(last_error_code IS NULL OR last_error_code ~ '^[A-Z0-9_]{1,64}$') AND (invalidation_reason_code IS NULL OR invalidation_reason_code ~ '^[A-Z0-9_]{1,64}$')");
            t.HasCheckConstraint("ck_export_jobs_ready", "export_job_state <> 'Ready' OR (ready_on IS NOT NULL AND expires_on IS NOT NULL AND manifest_sha256_hex IS NOT NULL)");
            t.HasCheckConstraint("ck_export_jobs_terminal", "(export_job_state IN ('Cancelled','Failed','Invalidated','Expired')) = (terminal_on IS NOT NULL)");
        });
    }
}

public sealed class ExportJobRecordConfiguration : IEntityTypeConfiguration<ExportJobRecord>
{
    public void Configure(EntityTypeBuilder<ExportJobRecord> builder)
    {
        builder.MapSnakeCase("export_job_records");
        builder.HasKey(r => r.ExportJobRecordId);
        builder.HasIndex(r => new { r.ExportJobId, r.RecordSequenceNumber }).IsUnique().HasDatabaseName("uq_export_job_records_sequence");
        builder.HasIndex(r => new { r.ExportJobId, r.FormRecordId }).IsUnique().HasDatabaseName("uq_export_job_records_record");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(r => r.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_export_job_records_tenant");
        builder.HasOne<ExportJob>().WithMany().HasForeignKey(r => r.ExportJobId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_export_job_records_job");
        builder.HasOne<ExportJobPart>().WithMany().HasForeignKey(r => r.ExportJobPartId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_export_job_records_part");
        builder.ToTable(t => t.HasCheckConstraint("ck_export_job_records_sequence", "record_sequence_number >= 1 AND exported_content_revision >= 1"));
    }
}

public sealed class ExportJobPartConfiguration : IEntityTypeConfiguration<ExportJobPart>
{
    public void Configure(EntityTypeBuilder<ExportJobPart> builder)
    {
        builder.MapSnakeCase("export_job_parts");
        builder.HasKey(p => p.ExportJobPartId);
        builder.Property(p => p.PartContentKindName).HasMaxLength(20);
        builder.Property(p => p.StorageObjectKey).HasMaxLength(200);
        builder.Property(p => p.EncryptionKeyReference).HasMaxLength(128);
        builder.Property(p => p.PlaintextSha256Hex).HasMaxLength(64).IsFixedLength();
        builder.Property(p => p.CiphertextSha256Hex).HasMaxLength(64).IsFixedLength();
        // One committed attempt per sequence; uncommitted attempts of a crashed step share the sequence and are swept by their rows.
        builder.HasIndex(p => new { p.ExportJobId, p.PartSequenceNumber }).IsUnique().HasFilter("part_committed_on IS NOT NULL").HasDatabaseName("uq_export_job_parts_committed");
        builder.HasIndex(p => p.PartAttemptId).IsUnique().HasDatabaseName("uq_export_job_parts_attempt");
        builder.HasIndex(p => new { p.PartPurgedOn, p.PartCommittedOn, p.PartCreatedOn }).HasDatabaseName("ix_export_job_parts_sweep");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_export_job_parts_tenant");
        builder.HasOne<ExportJob>().WithMany().HasForeignKey(p => p.ExportJobId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_export_job_parts_job");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_export_job_parts_kind", "part_content_kind_name IN ('Entries','Index','Layouts','Manifest')");
            t.HasCheckConstraint("ck_export_job_parts_sequence", "part_sequence_number >= 1 AND ciphertext_byte_length >= 0 AND plaintext_byte_length >= 0");
            t.HasCheckConstraint("ck_export_job_parts_digests", "(plaintext_sha256_hex IS NULL OR plaintext_sha256_hex ~ '^[0-9a-f]{64}$') AND (ciphertext_sha256_hex IS NULL OR ciphertext_sha256_hex ~ '^[0-9a-f]{64}$')");
            t.HasCheckConstraint("ck_export_job_parts_committed", "part_committed_on IS NULL OR (ciphertext_sha256_hex IS NOT NULL AND encryption_key_reference IS NOT NULL AND (wrapped_data_key_bytes IS NOT NULL OR part_purged_on IS NOT NULL))");
            t.HasCheckConstraint("ck_export_job_parts_purged", "part_purged_on IS NULL OR wrapped_data_key_bytes IS NULL");
        });
    }
}
