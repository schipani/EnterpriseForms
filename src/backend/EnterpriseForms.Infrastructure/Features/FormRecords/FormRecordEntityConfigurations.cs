using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.FormRecords;

public sealed class FormRecordConfiguration : IEntityTypeConfiguration<FormRecord>
{
    public void Configure(EntityTypeBuilder<FormRecord> builder)
    {
        builder.MapSnakeCase("form_records");
        builder.HasKey(r => r.FormRecordId);
        builder.Property(r => r.RecordStatus).HasMaxLength(20);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(r => r.TenantId).HasConstraintName("fk_form_records_tenant");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(r => r.FormDefinitionId).HasConstraintName("fk_form_records_definition");
        builder.HasOne<FormVersion>().WithMany().HasForeignKey(r => r.CreatedFormVersionId).HasConstraintName("fk_form_records_created_version");
        builder.HasOne<FormVersion>().WithMany().HasForeignKey(r => r.LastEditedFormVersionId).HasConstraintName("fk_form_records_last_edited_version");
        builder.HasOne<FormRecord>().WithMany().HasForeignKey(r => r.ParentFormRecordId).HasConstraintName("fk_form_records_parent_record");
        builder.HasIndex(r => new { r.TenantId, r.FormDefinitionId }).HasDatabaseName("ix_form_records_tenant_definition");
        builder.HasIndex(r => new { r.ParentFormRecordId, r.FormRelationshipDefinitionId }).HasDatabaseName("ix_form_records_parent_relationship");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_form_records_status", "record_status IN ('Draft','Submitted','Archived','Deleted')");
            // Exactly-one-owner projection invariant (CLAUDE.md §4B) for top-level records; child records derive ownership from the parent (B-04).
            t.HasCheckConstraint("ck_form_records_single_owner", "(parent_form_record_id IS NOT NULL) OR (owner_user_id IS NOT NULL AND owner_team_id IS NULL) OR (owner_user_id IS NULL AND owner_team_id IS NOT NULL)");
            // Phase C6 M0: revision 0 (with no projected operation) records that the Authority reported no accepted content for the record.
            t.HasCheckConstraint("ck_form_records_revision_projection", "record_revision >= 1 OR (record_revision = 0 AND accepted_content_change_operation_id IS NULL)");
            t.HasCheckConstraint("ck_form_records_parent_pair", "(parent_form_record_id IS NULL) = (form_relationship_definition_id IS NULL)");
        });
    }
}

/// <summary>F-C7-01 creation fingerprints. No FK to form_records: the attempt is recorded before the record exists.</summary>
public sealed class FormRecordCreationAttemptConfiguration : IEntityTypeConfiguration<FormRecordCreationAttempt>
{
    public void Configure(EntityTypeBuilder<FormRecordCreationAttempt> builder)
    {
        builder.MapSnakeCase("form_record_creation_attempts");
        builder.HasKey(a => a.FormRecordCreationAttemptId);
        builder.Property(a => a.FingerprintKeyEnvelopeJson).HasMaxLength(4000);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(a => a.TenantId).HasConstraintName("fk_form_record_creation_attempts_tenant");
        builder.HasIndex(a => new { a.TenantId, a.FormRecordId }).IsUnique().HasDatabaseName("uq_form_record_creation_attempts_record");
        builder.ToTable(t => t.HasCheckConstraint("ck_form_record_creation_attempts_fingerprint", "octet_length(creation_request_fingerprint) = 32"));
    }
}

public sealed class FormRecordRevisionConfiguration : IEntityTypeConfiguration<FormRecordRevision>
{
    public void Configure(EntityTypeBuilder<FormRecordRevision> builder)
    {
        builder.MapSnakeCase("form_record_revisions");
        builder.HasKey(r => r.FormRecordRevisionId);
        builder.Ignore(r => r.EntityKind).Ignore(r => r.ItemKindCode).Ignore(r => r.ItemId).Ignore(r => r.RowPrimaryKey);
        builder.Property(r => r.RecordStatus).HasMaxLength(20);
        builder.Property(r => r.CandidateState).HasMaxLength(20);
        builder.HasIndex(r => new { r.FormRecordId, r.ContentChangeOperationId }).IsUnique().HasDatabaseName("uq_form_record_revisions_operation");
        builder.HasOne<FormRecord>().WithMany().HasForeignKey(r => r.FormRecordId).HasConstraintName("fk_form_record_revisions_record");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(r => r.TenantId).HasConstraintName("fk_form_record_revisions_tenant");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_form_record_revisions_signature_length", "octet_length(row_signature) = 32");
            t.HasCheckConstraint("ck_form_record_revisions_versions_positive", "row_revision >= 1 AND row_signature_key_version >= 1 AND row_signature_schema_version >= 1 AND content_revision >= 1");
            t.HasCheckConstraint("ck_form_record_revisions_candidate_state", "candidate_state IN ('Staged','Committed','Aborted')");
            t.HasCheckConstraint("ck_form_record_revisions_parent_pair", "(parent_form_record_id IS NULL) = (form_relationship_definition_id IS NULL)");
        });
    }
}

/// <summary>Shared mapping of the typed value tables: signed envelope, occurrence uniqueness per operation, tenant/record/field keys.</summary>
internal static class FieldValueConfiguration
{
    /// <param name="occurrencePerItem">Option and encrypted rows: a multi-select field stores one row per selected option, so the occurrence key includes the stable item id (single-select / scalar uniqueness is enforced by the write path; option membership uniqueness by a separate index).</param>
    public static void ConfigureValueRow<TRow>(EntityTypeBuilder<TRow> builder, string table, string prefix, bool occurrencePerItem = false)
        where TRow : FieldValueRowBase
    {
        builder.MapSnakeCase(table);
        builder.Ignore(v => v.EntityKind).Ignore(v => v.ItemKindCode).Ignore(v => v.ItemId).Ignore(v => v.RowPrimaryKey);
        // One occurrence per (operation, record, field, group) — NULLS NOT DISTINCT so top-level duplicates are rejected (CLAUDE.md §2.4).
        if (occurrencePerItem)
        {
            builder.HasIndex(v => new { v.ContentChangeOperationId, v.FormRecordId, v.FieldDefinitionId, v.FormRecordGroupId, v.FieldValueItemId }).IsUnique().AreNullsDistinct(false).HasDatabaseName($"uq_{prefix}_occurrence");
        }
        else
        {
            builder.HasIndex(v => new { v.ContentChangeOperationId, v.FormRecordId, v.FieldDefinitionId, v.FormRecordGroupId }).IsUnique().AreNullsDistinct(false).HasDatabaseName($"uq_{prefix}_occurrence");
        }

        builder.HasIndex(v => new { v.FormRecordId, v.ContentChangeOperationId }).HasDatabaseName($"ix_{prefix}_record_operation");
        builder.HasOne<FormRecord>().WithMany().HasForeignKey(v => v.FormRecordId).HasConstraintName($"fk_{prefix}_record");
        builder.HasOne<FieldDefinition>().WithMany().HasForeignKey(v => v.FieldDefinitionId).HasConstraintName($"fk_{prefix}_field");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(v => v.TenantId).HasConstraintName($"fk_{prefix}_tenant");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint($"ck_{prefix}_signature_length", "octet_length(row_signature) = 32");
            t.HasCheckConstraint($"ck_{prefix}_versions_positive", "row_revision >= 1 AND row_signature_key_version >= 1 AND row_signature_schema_version >= 1 AND content_revision >= 1");
        });
    }
}

public sealed class FieldStringValueConfiguration : IEntityTypeConfiguration<FieldStringValue>
{
    public void Configure(EntityTypeBuilder<FieldStringValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_string_values", "field_string_values");
        builder.HasKey(v => v.FieldStringValueId);
        builder.HasIndex(v => new { v.FieldDefinitionId, v.StringValue, v.FormRecordId }).HasDatabaseName("ix_field_string_values_lookup");
    }
}

public sealed class FieldIntegerValueConfiguration : IEntityTypeConfiguration<FieldIntegerValue>
{
    public void Configure(EntityTypeBuilder<FieldIntegerValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_integer_values", "field_integer_values");
        builder.HasKey(v => v.FieldIntegerValueId);
        builder.HasIndex(v => new { v.FieldDefinitionId, v.IntegerValue, v.FormRecordId }).HasDatabaseName("ix_field_integer_values_lookup");
    }
}

public sealed class FieldDecimalValueConfiguration : IEntityTypeConfiguration<FieldDecimalValue>
{
    public void Configure(EntityTypeBuilder<FieldDecimalValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_decimal_values", "field_decimal_values");
        builder.HasKey(v => v.FieldDecimalValueId);
        builder.Property(v => v.DecimalValue).HasColumnType("numeric(19,4)");
        builder.HasIndex(v => new { v.FieldDefinitionId, v.DecimalValue, v.FormRecordId }).HasDatabaseName("ix_field_decimal_values_lookup");
    }
}

public sealed class FieldDateValueConfiguration : IEntityTypeConfiguration<FieldDateValue>
{
    public void Configure(EntityTypeBuilder<FieldDateValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_date_values", "field_date_values");
        builder.HasKey(v => v.FieldDateValueId);
        builder.Property(v => v.DateValue).HasColumnType("date");
        builder.HasIndex(v => new { v.FieldDefinitionId, v.DateValue, v.FormRecordId }).HasDatabaseName("ix_field_date_values_lookup");
    }
}

public sealed class FieldDateTimeValueConfiguration : IEntityTypeConfiguration<FieldDateTimeValue>
{
    public void Configure(EntityTypeBuilder<FieldDateTimeValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_date_time_values", "field_date_time_values");
        builder.HasKey(v => v.FieldDateTimeValueId);
        builder.Property(v => v.DateTimeValue).HasColumnType("timestamptz");
        builder.HasIndex(v => new { v.FieldDefinitionId, v.DateTimeValue, v.FormRecordId }).HasDatabaseName("ix_field_date_time_values_lookup");
    }
}

public sealed class FieldGuidValueConfiguration : IEntityTypeConfiguration<FieldGuidValue>
{
    public void Configure(EntityTypeBuilder<FieldGuidValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_guid_values", "field_guid_values");
        builder.HasKey(v => v.FieldGuidValueId);
        builder.HasIndex(v => new { v.FieldDefinitionId, v.GuidValue, v.FormRecordId }).HasDatabaseName("ix_field_guid_values_lookup");
    }
}

public sealed class FieldEncryptedValueConfiguration : IEntityTypeConfiguration<FieldEncryptedValue>
{
    public void Configure(EntityTypeBuilder<FieldEncryptedValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_encrypted_values", "field_encrypted_values", occurrencePerItem: true);
        builder.HasKey(v => v.FieldEncryptedValueId);
        builder.Property(v => v.EncryptionAlgorithmName).HasMaxLength(32);
        builder.Property(v => v.EncryptionKeyReference).HasMaxLength(200);
        builder.Property(v => v.EncryptedLogicalType).HasMaxLength(20);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_field_encrypted_values_nonce_length", "octet_length(encryption_nonce_bytes) = 12");
            t.HasCheckConstraint("ck_field_encrypted_values_tag_length", "octet_length(encryption_auth_tag_bytes) = 16");
            // E3-M2b-2 (§9.3, D-1): closed envelope versions, the schema/envelope tie (S-11) and the v2 metadata rule.
            t.HasCheckConstraint(EnvelopeMetadataConstraints.FieldEnvelopeVersionName, EnvelopeMetadataConstraints.EnvelopeVersionSql);
            t.HasCheckConstraint(EnvelopeMetadataConstraints.FieldSchemaEnvelopeTieName, EnvelopeMetadataConstraints.SchemaEnvelopeTieSql);
            t.HasCheckConstraint(EnvelopeMetadataConstraints.FieldMetadataName, EnvelopeMetadataConstraints.MetadataSql);
            t.HasCheckConstraint("ck_field_encrypted_values_logical_type", "encrypted_logical_type IN ('String','Integer','Decimal','Date','DateTime','Boolean','Guid','Option')");
        });
        // No lookup index on the ciphertext: encrypted values are never searched (ADR-PB-004).
    }
}

public sealed class FieldBooleanValueConfiguration : IEntityTypeConfiguration<FieldBooleanValue>
{
    public void Configure(EntityTypeBuilder<FieldBooleanValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_boolean_values", "field_boolean_values");
        builder.HasKey(v => v.FieldBooleanValueId);
        builder.HasIndex(v => new { v.FieldDefinitionId, v.BooleanValue, v.FormRecordId }).HasDatabaseName("ix_field_boolean_values_lookup");
    }
}

public sealed class FieldOptionValueConfiguration : IEntityTypeConfiguration<FieldOptionValue>
{
    public void Configure(EntityTypeBuilder<FieldOptionValue> builder)
    {
        FieldValueConfiguration.ConfigureValueRow(builder, "field_option_values", "field_option_values", occurrencePerItem: true);
        builder.HasKey(v => v.FieldOptionValueId);
        // A selected option appears once per field occurrence and operation (multi-select membership).
        builder.HasIndex(v => new { v.ContentChangeOperationId, v.FormRecordId, v.FieldDefinitionId, v.FormRecordGroupId, v.FieldOptionId }).IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_field_option_values_option");
        builder.HasOne<FieldOption>().WithMany().HasForeignKey(v => v.FieldOptionId).HasConstraintName("fk_field_option_values_option");
        builder.HasIndex(v => new { v.FieldDefinitionId, v.FieldOptionId, v.FormRecordId }).HasDatabaseName("ix_field_option_values_lookup");
    }
}

public sealed class FormRecordGroupRevisionConfiguration : IEntityTypeConfiguration<FormRecordGroupRevision>
{
    public void Configure(EntityTypeBuilder<FormRecordGroupRevision> builder)
    {
        builder.MapSnakeCase("form_record_group_revisions");
        builder.HasKey(g => g.FormRecordGroupRevisionId);
        builder.Ignore(g => g.EntityKind).Ignore(g => g.ItemKindCode).Ignore(g => g.ItemId).Ignore(g => g.RowPrimaryKey);
        // One copy of an occurrence per operation; one position per group, parent entry (C16 nesting; NULL = record level) and operation.
        builder.HasIndex(g => new { g.ContentChangeOperationId, g.FormRecordId, g.FormRecordGroupId }).IsUnique().HasDatabaseName("uq_form_record_group_revisions_occurrence");
        builder.HasIndex(g => new { g.ContentChangeOperationId, g.FormRecordId, g.GroupDefinitionId, g.ParentFormRecordGroupId, g.GroupSortOrder }).IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_form_record_group_revisions_position");
        builder.HasIndex(g => new { g.FormRecordId, g.ContentChangeOperationId }).HasDatabaseName("ix_form_record_group_revisions_record_operation");
        builder.HasOne<FormRecord>().WithMany().HasForeignKey(g => g.FormRecordId).HasConstraintName("fk_form_record_group_revisions_record");
        builder.HasOne<GroupDefinition>().WithMany().HasForeignKey(g => g.GroupDefinitionId).HasConstraintName("fk_form_record_group_revisions_group");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(g => g.TenantId).HasConstraintName("fk_form_record_group_revisions_tenant");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_form_record_group_revisions_signature_length", "octet_length(row_signature) = 32");
            t.HasCheckConstraint("ck_form_record_group_revisions_versions_positive", "row_revision >= 1 AND row_signature_key_version >= 1 AND row_signature_schema_version >= 1 AND content_revision >= 1");
            t.HasCheckConstraint("ck_form_record_group_revisions_sort_order", "group_sort_order >= 0");
            // Phase C16: nested entries name their parent entry (never themselves); the builder and the Authority check the chain.
            t.HasCheckConstraint("ck_form_record_group_revisions_parent_not_self", "parent_form_record_group_id IS NULL OR parent_form_record_group_id <> form_record_group_id");
        });
    }
}
