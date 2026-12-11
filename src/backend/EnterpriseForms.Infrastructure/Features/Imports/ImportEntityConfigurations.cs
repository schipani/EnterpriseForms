using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.Imports;

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.12, §5): import jobs, owned by Imports. Untrusted hints (the Authority holds the approved item set, the
/// bound digests, the session binding and the evidence). Identifiers, counts, codes and keyed digests only — never source values, labels,
/// headers or file names. Runtime: SELECT, INSERT and column-level UPDATE only (no DELETE, G08); a schema-owned trigger keeps the state
/// machine forward-only, identity columns immutable, the Authority authorization id write-once and the bound digests frozen once
/// approved. RLS is PRD-5.
/// </summary>
public sealed class ImportJobConfiguration : IEntityTypeConfiguration<ImportJob>
{
    public void Configure(EntityTypeBuilder<ImportJob> builder)
    {
        builder.MapSnakeCase("import_jobs");
        builder.HasKey(j => j.ImportJobId);
        builder.Property(j => j.ImportSourceFormat).HasMaxLength(20);
        builder.Property(j => j.ImportJobState).HasMaxLength(20);
        builder.Property(j => j.ImportJobRevision).IsConcurrencyToken();
        builder.Property(j => j.IdempotencyKeyDigest).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.RequestDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.SourceKeyedDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.PartsDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.MappingConfigurationJson).HasColumnType("jsonb");
        builder.Property(j => j.DryRunDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.JobSeedKeyReference).HasMaxLength(128);
        builder.Property(j => j.JobSeedDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.OwnerSubjectKind).HasMaxLength(20);
        builder.Property(j => j.DuplicateResolutionJson).HasColumnType("jsonb");
        builder.Property(j => j.JobLeaseOwnerText).HasMaxLength(64);
        builder.Property(j => j.LastErrorCode).HasMaxLength(64);
        builder.Property(j => j.StateReasonCode).HasMaxLength(64);
        builder.Property(j => j.SourceManifestSha256Hex).HasMaxLength(64).IsFixedLength();
        builder.HasIndex(j => new { j.TenantId, j.RequestedByUserId, j.IdempotencyKeyDigest }).IsUnique().HasDatabaseName("uq_import_jobs_idempotency");
        builder.HasIndex(j => new { j.TenantId, j.RequestedByUserId, j.CreatedOn, j.ImportJobId }).IsDescending(false, false, true, true).HasDatabaseName("ix_import_jobs_requester");
        builder.HasIndex(j => new { j.ImportJobState, j.ExpiresOn }).HasDatabaseName("ix_import_jobs_state");
        builder.HasIndex(j => j.TerminalOn).HasFilter("terminal_on IS NOT NULL AND artifacts_erased_on IS NULL").HasDatabaseName("ix_import_jobs_erasure");
        // Duplicate-ledger review M3 and the late outcome reconciliation (WP-0 §3.14): the sweeper's evidence reconciliation queue (approved
        // terminal jobs whose outcomes are still provisional or whose duplicate ledger is not reconciled, least recently attempted first; a job whose
        // reconciliation stopped on an integrity failure is not retried, third AI review minor 4).
        builder.HasIndex(j => new { j.EvidenceReconciliationAttemptedOn, j.TerminalOn, j.ImportJobId })
            .HasFilter("terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL AND evidence_reconciliation_stopped_on IS NULL AND (outcome_evidence_read_on IS NULL OR (duplicate_detection_enabled AND ledger_reconciled_on IS NULL))")
            .HasDatabaseName("ix_import_jobs_evidence_reconciliation");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(j => j.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_jobs_tenant");
        builder.HasOne<User>().WithMany().HasForeignKey(j => j.RequestedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_jobs_requester");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(j => j.TargetFormDefinitionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_jobs_form");
        builder.HasOne<FormVersion>().WithMany().HasForeignKey(j => j.TargetFormVersionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_jobs_form_version");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_jobs_state", "import_job_state IN ('Created','Uploaded','ScanPending','Validated','ReviewRequired','Approved','Processing','Paused','Completed','PartiallyCompleted','Failed','Cancelled','Quarantined','Stale')");
            t.HasCheckConstraint("ck_import_jobs_format", "import_source_format IS NULL OR import_source_format IN ('Csv','Json','JsonArchive')");
            t.HasCheckConstraint("ck_import_jobs_owner", "(owner_subject_kind = 'User' AND owner_team_id IS NULL) OR (owner_subject_kind = 'Team' AND owner_team_id IS NOT NULL)");
            t.HasCheckConstraint("ck_import_jobs_digests",
                "idempotency_key_digest ~ '^[0-9a-f]{64}$' AND request_digest_hex ~ '^[0-9a-f]{64}$'"
                + " AND (source_keyed_digest_hex IS NULL OR source_keyed_digest_hex ~ '^[0-9a-f]{64}$') AND (parts_digest_hex IS NULL OR parts_digest_hex ~ '^[0-9a-f]{64}$')"
                + " AND (dry_run_digest_hex IS NULL OR dry_run_digest_hex ~ '^[0-9a-f]{64}$') AND (job_seed_digest_hex IS NULL OR job_seed_digest_hex ~ '^[0-9a-f]{64}$')");
            t.HasCheckConstraint("ck_import_jobs_source_digest", "(source_keyed_digest_hex IS NULL) = (source_digest_mac_key_version IS NULL) AND (source_digest_mac_key_version IS NULL OR source_digest_mac_key_version >= 1)");
            t.HasCheckConstraint("ck_import_jobs_seed", "(sealed_job_seed_bytes IS NULL) = (job_seed_wrapped_key_bytes IS NULL) AND (sealed_job_seed_bytes IS NULL OR job_seed_key_reference IS NOT NULL)");
            t.HasCheckConstraint("ck_import_jobs_counts",
                "import_job_revision >= 1 AND source_byte_length >= 0 AND received_part_count >= 0 AND validator_rule_set_version >= 0 AND registration_attempt_number >= 0"
                + " AND item_count >= 0 AND valid_item_count >= 0 AND error_item_count >= 0 AND excluded_item_count >= 0 AND document_entry_count >= 0"
                + " AND committed_item_count >= 0 AND registered_only_item_count >= 0 AND not_started_item_count >= 0 AND rejected_document_count >= 0"
                + " AND committed_document_version_count >= 0 AND consecutive_failure_count >= 0");
            // BL-DOCSEC-01 DS-2a review M1: the archive source hints (withheld count and manifest digest; decisions use the verified archive and the Authority).
            t.HasCheckConstraint("ck_import_jobs_source_withheld",
                "source_withheld_document_count >= 0 AND (source_manifest_sha256_hex IS NULL OR source_manifest_sha256_hex ~ '^[0-9a-f]{64}$') AND (source_withheld_document_count = 0 OR source_manifest_sha256_hex IS NOT NULL)");
            t.HasCheckConstraint("ck_import_jobs_codes", "(last_error_code IS NULL OR last_error_code ~ '^[A-Z0-9_]{1,64}$') AND (state_reason_code IS NULL OR state_reason_code ~ '^[A-Z0-9_]{1,64}$')");
            // The Authority approval binds the dry-run, parts and seed digests, the mapping and the form version (WP-0 §3.4); the executable
            // and completed states exist only under an approval.
            t.HasCheckConstraint("ck_import_jobs_approval",
                "(authority_import_authorization_id IS NULL OR (dry_run_digest_hex IS NOT NULL AND parts_digest_hex IS NOT NULL AND mapping_configuration_json IS NOT NULL AND job_seed_digest_hex IS NOT NULL AND target_form_version_id IS NOT NULL AND approved_on IS NOT NULL))"
                + " AND (import_job_state NOT IN ('Approved','Processing','Paused','Completed','PartiallyCompleted') OR authority_import_authorization_id IS NOT NULL)");
            t.HasCheckConstraint("ck_import_jobs_terminal", "(import_job_state IN ('Completed','PartiallyCompleted','Failed','Cancelled','Quarantined','Stale')) = (terminal_on IS NOT NULL)");
            t.HasCheckConstraint("ck_import_jobs_erased", "artifacts_erased_on IS NULL OR (terminal_on IS NOT NULL AND sealed_job_seed_bytes IS NULL)");
            t.HasCheckConstraint("ck_import_jobs_ledger_reconciled", "ledger_reconciled_on IS NULL OR terminal_on IS NOT NULL");
            t.HasCheckConstraint("ck_import_jobs_outcome_evidence", "outcome_evidence_read_on IS NULL OR (terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL)");
            t.HasCheckConstraint("ck_import_jobs_evidence_attempts",
                "evidence_reconciliation_attempt_count >= 0 AND (evidence_reconciliation_attempted_on IS NULL) = (evidence_reconciliation_attempt_count = 0)"
                + " AND (evidence_reconciliation_attempted_on IS NULL OR terminal_on IS NOT NULL) AND (approved_keyed_item_count IS NULL OR approved_keyed_item_count >= 0)"
                + " AND (evidence_reconciliation_stopped_on IS NULL OR (terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL))");
        });
    }
}

/// <summary>Phase C13: one encrypted source part or report attempt (ciphertext only, <c>import-staging</c> purpose; purged by the sweeper).</summary>
public sealed class ImportJobPartConfiguration : IEntityTypeConfiguration<ImportJobPart>
{
    public void Configure(EntityTypeBuilder<ImportJobPart> builder)
    {
        builder.MapSnakeCase("import_job_parts");
        builder.HasKey(p => p.ImportJobPartId);
        builder.Property(p => p.PartContentKindName).HasMaxLength(20);
        builder.Property(p => p.ReportKindName).HasMaxLength(20);
        builder.Property(p => p.StorageObjectKey).HasMaxLength(200);
        builder.Property(p => p.EncryptionKeyReference).HasMaxLength(128);
        builder.Property(p => p.CiphertextSha256Hex).HasMaxLength(64).IsFixedLength();
        // One committed attempt per source sequence (a resent chunk is another attempt of the same sequence). Reports are not unique per
        // kind: a repeated dry run of the same job writes a new report attempt; the job's current report is chosen by the caller.
        builder.HasIndex(p => new { p.ImportJobId, p.PartSequenceNumber }).IsUnique().HasFilter("part_content_kind_name = 'SourcePart' AND part_committed_on IS NOT NULL").HasDatabaseName("uq_import_job_parts_committed_source");
        builder.HasIndex(p => p.PartAttemptId).IsUnique().HasDatabaseName("uq_import_job_parts_attempt");
        builder.HasIndex(p => new { p.ImportJobId, p.PartContentKindName, p.PartSequenceNumber, p.PartCreatedOn }).HasDatabaseName("ix_import_job_parts_job");
        builder.HasIndex(p => new { p.PartPurgedOn, p.PartCommittedOn, p.PartCreatedOn }).HasDatabaseName("ix_import_job_parts_sweep");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_job_parts_tenant");
        builder.HasOne<ImportJob>().WithMany().HasForeignKey(p => p.ImportJobId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_job_parts_job");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_job_parts_kind", "part_content_kind_name IN ('SourcePart','Report')");
            t.HasCheckConstraint("ck_import_job_parts_report_kind", "(part_content_kind_name = 'Report') = (report_kind_name IS NOT NULL) AND (report_kind_name IS NULL OR report_kind_name IN ('DryRun','Execution'))");
            t.HasCheckConstraint("ck_import_job_parts_sequence", "part_sequence_number >= 1 AND ciphertext_byte_length >= 0 AND plaintext_byte_length >= 0");
            t.HasCheckConstraint("ck_import_job_parts_digests", "ciphertext_sha256_hex IS NULL OR ciphertext_sha256_hex ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_import_job_parts_committed", "part_committed_on IS NULL OR (ciphertext_sha256_hex IS NOT NULL AND encryption_key_reference IS NOT NULL AND (wrapped_data_key_bytes IS NOT NULL OR part_purged_on IS NOT NULL))");
            t.HasCheckConstraint("ck_import_job_parts_purged", "part_purged_on IS NULL OR wrapped_data_key_bytes IS NULL");
        });
    }
}

/// <summary>Phase C13: one dry-run item (a root or a child): structural identity, codes and the evidence-derived outcome (display hints).</summary>
public sealed class ImportJobRowConfiguration : IEntityTypeConfiguration<ImportJobRow>
{
    public void Configure(EntityTypeBuilder<ImportJobRow> builder)
    {
        builder.MapSnakeCase("import_job_rows");
        builder.HasKey(r => r.ImportJobRowId);
        builder.Property(r => r.ItemPath).HasMaxLength(256);
        builder.Property(r => r.ParentItemPath).HasMaxLength(256);
        builder.Property(r => r.RowOutcomeCode).HasMaxLength(40);
        builder.Property(r => r.RowIssueCodesJson).HasColumnType("jsonb");
        builder.Property(r => r.ItemCandidateDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(r => r.SourceKeyMacHex).HasMaxLength(64).IsFixedLength();
        builder.HasIndex(r => new { r.ImportJobId, r.ItemOrdinal }).IsUnique().HasDatabaseName("uq_import_job_rows_ordinal");
        builder.HasIndex(r => new { r.ImportJobId, r.ItemPath }).IsUnique().HasDatabaseName("uq_import_job_rows_path");
        // Duplicate-ledger review M2 (a): another open import's stored source-key MAC for the same form, looked up at commit (the
        // MAC leads: it is selective, and leading with tenant_id or the form would make EF drop their foreign-key indexes).
        builder.HasIndex(r => new { r.SourceKeyMacHex, r.ItemFormDefinitionId }).HasFilter("source_key_mac_hex IS NOT NULL").HasDatabaseName("ix_import_job_rows_ledger_mac");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(r => r.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_job_rows_tenant");
        builder.HasOne<ImportJob>().WithMany().HasForeignKey(r => r.ImportJobId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_job_rows_job");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(r => r.ItemFormDefinitionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_job_rows_form");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_job_rows_outcome", "row_outcome_code IN ('Valid','Invalid','Excluded','Committed','RegisteredNotCommitted','NotStarted','DataError','ChangedOutsideImport')");
            t.HasCheckConstraint("ck_import_job_rows_numbers", "item_ordinal >= 0 AND row_number >= 1 AND document_entry_count >= 0 AND committed_document_version_count >= 0");
            t.HasCheckConstraint("ck_import_job_rows_parent", "parent_item_path IS DISTINCT FROM item_path");
            t.HasCheckConstraint("ck_import_job_rows_digest", "item_candidate_digest_hex IS NULL OR item_candidate_digest_hex ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_import_job_rows_committed", "row_outcome_code <> 'Committed' OR created_form_record_id IS NOT NULL");
            t.HasCheckConstraint("ck_import_job_rows_ledger_mac", "(source_key_mac_hex IS NULL) = (duplicate_mac_key_version IS NULL) AND (source_key_mac_hex IS NULL OR (source_key_mac_hex ~ '^[0-9a-f]{64}$' AND duplicate_mac_key_version >= 1))");
        });
    }
}

/// <summary>Phase C13 (WP-0 §3.9): the duplicate ledger. Insert-only for the runtime role; retained under C16.</summary>
public sealed class ImportDuplicateKeyConfiguration : IEntityTypeConfiguration<ImportDuplicateKey>
{
    public void Configure(EntityTypeBuilder<ImportDuplicateKey> builder)
    {
        builder.MapSnakeCase("import_duplicate_keys");
        builder.HasKey(k => k.ImportDuplicateKeyId);
        builder.Property(k => k.DuplicateKeyKindName).HasMaxLength(20);
        builder.Property(k => k.SourceKeyMacHex).HasMaxLength(64).IsFixedLength();
        builder.HasIndex(k => new { k.TenantId, k.TargetFormDefinitionId, k.DuplicateKeyKindName, k.DuplicateMacKeyVersion, k.SourceKeyMacHex }).IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_import_duplicate_keys_mac");
        builder.HasIndex(k => k.ImportJobId).HasDatabaseName("ix_import_duplicate_keys_job");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(k => k.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_duplicate_keys_tenant");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(k => k.TargetFormDefinitionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_duplicate_keys_form");
        builder.HasOne<ImportJob>().WithMany().HasForeignKey(k => k.ImportJobId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_duplicate_keys_job");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_import_duplicate_keys_kind", "duplicate_key_kind_name IN ('RecordKey','SourceDigest')");
            t.HasCheckConstraint("ck_import_duplicate_keys_record", "(duplicate_key_kind_name = 'RecordKey') = (form_record_id IS NOT NULL)");
            t.HasCheckConstraint("ck_import_duplicate_keys_mac", "duplicate_mac_key_version >= 1 AND source_key_mac_hex ~ '^[0-9a-f]{64}$'");
        });
    }
}

/// <summary>Phase C13 (WP-0 §3.9, §5): sealed versions of an organization's duplicate-ledger MAC key. Insert-only for the runtime role.</summary>
public sealed class ImportDuplicateMacKeyConfiguration : IEntityTypeConfiguration<ImportDuplicateMacKey>
{
    public void Configure(EntityTypeBuilder<ImportDuplicateMacKey> builder)
    {
        builder.MapSnakeCase("import_duplicate_mac_keys");
        builder.HasKey(k => k.ImportDuplicateMacKeyId);
        builder.Property(k => k.MacKeyReference).HasMaxLength(128);
        builder.HasIndex(k => new { k.TenantId, k.DuplicateMacKeyVersion }).IsUnique().HasDatabaseName("uq_import_duplicate_mac_keys_version");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(k => k.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_import_duplicate_mac_keys_tenant");
        builder.ToTable(t => t.HasCheckConstraint("ck_import_duplicate_mac_keys_version", "duplicate_mac_key_version >= 1 AND octet_length(wrapped_mac_key_bytes) > 0"));
    }
}

/// <summary>
/// Phase C16 (OD-AI-10): the Worker's bookkeeping of record ids nominated to the Authority's AbandonRecordRegistration transition (an
/// untrusted hint; one row per tenant and record). Runtime: SELECT, INSERT and the column-level UPDATE of the answer columns (no DELETE).
/// </summary>
public sealed class RecordRegistrationAbandonmentCheckConfiguration : IEntityTypeConfiguration<RecordRegistrationAbandonmentCheck>
{
    public void Configure(EntityTypeBuilder<RecordRegistrationAbandonmentCheck> builder)
    {
        builder.MapSnakeCase("record_registration_abandonment_checks");
        builder.HasKey(c => c.RecordRegistrationAbandonmentCheckId);
        builder.Property(c => c.AbandonmentOutcomeName).HasMaxLength(20);
        builder.Property(c => c.AbandonmentReasonCode).HasMaxLength(64);
        builder.HasIndex(c => new { c.TenantId, c.FormRecordId }).IsUnique().HasDatabaseName("uq_record_registration_abandonment_checks_record");
        builder.HasIndex(c => new { c.AbandonmentOutcomeName, c.AbandonmentCheckedOn }).HasDatabaseName("ix_record_registration_abandonment_checks_outcome");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_record_registration_abandonment_checks_tenant");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_record_registration_abandonment_checks_outcome", "abandonment_outcome_name IN ('Abandoned','AlreadyAbandoned','NotEligible') AND abandonment_check_count >= 1");
            t.HasCheckConstraint("ck_record_registration_abandonment_checks_cleanup", "business_cleanup_completed_on IS NULL OR abandonment_outcome_name IN ('Abandoned','AlreadyAbandoned')");
        });
    }
}
