using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.FormDefinitions;

public sealed class FormDefinitionConfiguration : IEntityTypeConfiguration<FormDefinition>
{
    public void Configure(EntityTypeBuilder<FormDefinition> builder)
    {
        builder.MapSnakeCase("form_definitions");
        builder.HasKey(f => f.FormDefinitionId);
        builder.Property(f => f.FormDefinitionName).HasMaxLength(200);
        builder.Property(f => f.FormDefinitionDescription).HasMaxLength(2000);
        builder.Property(f => f.VersionBehavior).HasMaxLength(20);
        builder.Property(f => f.LifecycleStatus).HasMaxLength(20);
        builder.Property(f => f.FormDefinitionRevision).HasDefaultValue(1L);
        builder.Property(f => f.NameSourceLanguageCode).HasMaxLength(16).HasDefaultValue(FormLanguages.English);
        // Not an EF concurrency token (review M-1): the name-translation PUT compares it under a row lock, so publish, rename and
        // version-behaviour updates of form_definitions never carry a name_translations_revision predicate.
        builder.Property(f => f.NameTranslationsRevision).HasDefaultValue(1L);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(f => f.TenantId).HasConstraintName("fk_form_definitions_tenant");
        builder.HasIndex(f => new { f.TenantId, f.FormDefinitionName }).HasDatabaseName("ix_form_definitions_tenant_name");
        // Phase C14: the target of the tenant-safe composite foreign key of form_definition_translations.
        builder.HasAlternateKey(f => new { f.TenantId, f.FormDefinitionId }).HasName("uq_form_definitions_tenant_definition");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_form_definitions_version_behavior", "version_behavior IN ('Historical','Latest','Hybrid')");
            t.HasCheckConstraint("ck_form_definitions_lifecycle", "lifecycle_status IN ('Active','Archived','Deleted')");
            t.HasCheckConstraint("ck_form_definitions_name_source_language", FormLanguageSql.Constraint("name_source_language_code"));
            t.HasCheckConstraint("ck_form_definitions_name_translations_revision_positive", "name_translations_revision >= 1");
        });
    }
}

/// <summary>Phase C14 (WP-0 §3.5, §5): per-language translations of a form's catalog name and description (owned by FormDefinitions).</summary>
public sealed class FormDefinitionTranslationConfiguration : IEntityTypeConfiguration<FormDefinitionTranslation>
{
    public void Configure(EntityTypeBuilder<FormDefinitionTranslation> builder)
    {
        builder.MapSnakeCase("form_definition_translations");
        builder.HasKey(t => t.FormDefinitionTranslationId);
        builder.Property(t => t.LanguageCode).HasMaxLength(16);
        builder.Property(t => t.TranslatedFormDefinitionName).HasMaxLength(FormDefinitionNameRules.MaximumLength);
        builder.Property(t => t.TranslatedFormDefinitionDescription).HasMaxLength(2000);
        builder.Property(t => t.TranslationSourceDigest).HasColumnType("character(64)");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(t => t.TenantId).HasConstraintName("fk_form_definition_translations_tenant");
        // Tenant-safe: the translation's tenant must be the form's tenant.
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(t => new { t.TenantId, t.FormDefinitionId }).HasPrincipalKey(f => new { f.TenantId, f.FormDefinitionId })
            .HasConstraintName("fk_form_definition_translations_definition").OnDelete(DeleteBehavior.Restrict);
        // At most one active translation per form and language; soft-removed rows are kept beside it.
        builder.HasIndex(t => new { t.FormDefinitionId, t.LanguageCode }).IsUnique().HasFilter("translation_removed_on IS NULL").HasDatabaseName("uq_form_definition_translations_active_language");
        builder.HasIndex(t => new { t.TenantId, t.FormDefinitionId }).HasDatabaseName("ix_form_definition_translations_tenant_definition");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_form_definition_translations_language", FormLanguageSql.Constraint("language_code"));
            t.HasCheckConstraint("ck_form_definition_translations_name_present", "char_length(btrim(translated_form_definition_name)) > 0");
            t.HasCheckConstraint("ck_form_definition_translations_description_present", "translated_form_definition_description IS NULL OR char_length(btrim(translated_form_definition_description)) > 0");
            t.HasCheckConstraint("ck_form_definition_translations_source_digest", "translation_source_digest ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_form_definition_translations_removal", "(translation_removed_on IS NULL) = (translation_removed_by_user_id IS NULL)");
        });
    }
}

/// <summary>The SQL check over the ten form-language codes (kept equal to <see cref="FormLanguages.All"/>).</summary>
internal static class FormLanguageSql
{
    public static string Constraint(string column) => column + " IN (" + string.Join(",", FormLanguages.All.Select(c => "'" + c + "'")) + ")";
}

public sealed class FormVersionConfiguration : IEntityTypeConfiguration<FormVersion>
{
    public void Configure(EntityTypeBuilder<FormVersion> builder)
    {
        builder.MapSnakeCase("form_versions");
        builder.HasKey(v => v.FormVersionId);
        builder.Property(v => v.LayoutJson).HasColumnType("jsonb");
        builder.Property(v => v.ChangeReason).HasMaxLength(1000);
        builder.HasIndex(v => new { v.FormDefinitionId, v.VersionNumber }).IsUnique().HasDatabaseName("uq_form_versions_definition_number");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(v => v.FormDefinitionId).HasConstraintName("fk_form_versions_definition");
        builder.HasOne<FormVersion>().WithMany().HasForeignKey(v => v.RestoredFromFormVersionId).HasConstraintName("fk_form_versions_restored_from");
        builder.ToTable(t => t.HasCheckConstraint("ck_form_versions_number_positive", "version_number > 0 AND layout_schema_version > 0"));
    }
}

public sealed class FieldDefinitionConfiguration : IEntityTypeConfiguration<FieldDefinition>
{
    public void Configure(EntityTypeBuilder<FieldDefinition> builder)
    {
        builder.MapSnakeCase("field_definitions");
        builder.HasKey(f => f.FieldDefinitionId);
        builder.Property(f => f.FieldKey).HasMaxLength(64);
        builder.Property(f => f.FieldDisplayName).HasMaxLength(200);
        builder.Property(f => f.FieldDescription).HasMaxLength(2000);
        builder.Property(f => f.FieldDataType).HasMaxLength(20);
        builder.Property(f => f.FieldClassification).HasMaxLength(20);
        builder.Property(f => f.LifecycleStatus).HasMaxLength(20);
        builder.Property(f => f.FieldDefinitionRevision).HasDefaultValue(1L);
        builder.Property(f => f.FieldProtectionMode).HasMaxLength(24).HasDefaultValue("Standard");
        builder.Property(f => f.ProtectionPolicyRevision).HasDefaultValue(1L);
        builder.Property(f => f.OptionSelectionMode).HasMaxLength(10).HasDefaultValue("Single");
        builder.HasOne<OptionList>().WithMany().HasForeignKey(f => f.OptionListId).HasConstraintName("fk_field_definitions_option_list");
        builder.HasOne<GroupDefinition>().WithMany().HasForeignKey(f => f.GroupDefinitionId).HasConstraintName("fk_field_definitions_group");
        // Phase C16: optional concept mapping (search metadata only; confers nothing).
        builder.HasOne<FieldConcept>().WithMany().HasForeignKey(f => f.FieldConceptId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_field_definitions_field_concept");
        builder.HasIndex(f => f.FieldConceptId).HasFilter("field_concept_id IS NOT NULL").HasDatabaseName("ix_field_definitions_field_concept");
        builder.HasIndex(f => new { f.FormDefinitionId, f.FieldKey }).IsUnique().HasDatabaseName("uq_field_definitions_form_key");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(f => f.FormDefinitionId).HasConstraintName("fk_field_definitions_definition");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_field_definitions_data_type", "field_data_type IN ('String','Integer','Decimal','Date','DateTime','Boolean','Guid','Option','File')");
            t.HasCheckConstraint("ck_field_definitions_revision_positive", "field_definition_revision >= 1");
            t.HasCheckConstraint("ck_field_definitions_protection_mode", "field_protection_mode IN ('Standard','ApplicationEncrypted')");
            // Confidential/Restricted content is never stored as typed plaintext (ADR-PB-004).
            t.HasCheckConstraint("ck_field_definitions_protection_floor", "field_classification IN ('Public','Internal') OR field_protection_mode = 'ApplicationEncrypted'");
            t.HasCheckConstraint("ck_field_definitions_protection_revision_positive", "protection_policy_revision >= 1");
            t.HasCheckConstraint("ck_field_definitions_option_selection_mode", "option_selection_mode IN ('Single','Multiple')");
            t.HasCheckConstraint("ck_field_definitions_classification", "field_classification IN ('Public','Internal','Confidential','Restricted')");
        });
    }
}

public sealed class GroupDefinitionConfiguration : IEntityTypeConfiguration<GroupDefinition>
{
    public void Configure(EntityTypeBuilder<GroupDefinition> builder)
    {
        builder.MapSnakeCase("group_definitions");
        builder.HasKey(g => g.GroupDefinitionId);
        builder.Property(g => g.GroupKey).HasMaxLength(64);
        builder.Property(g => g.GroupDisplayName).HasMaxLength(200);
        builder.Property(g => g.LifecycleStatus).HasMaxLength(20);
        builder.HasIndex(g => new { g.FormDefinitionId, g.GroupKey }).IsUnique().HasDatabaseName("uq_group_definitions_form_key");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(g => g.FormDefinitionId).HasConstraintName("fk_group_definitions_definition");
        builder.HasIndex(g => g.ParentGroupDefinitionId).HasDatabaseName("ix_group_definitions_parent");
        builder.HasOne<GroupDefinition>().WithMany().HasForeignKey(g => g.ParentGroupDefinitionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_group_definitions_parent");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_group_definitions_lifecycle", "lifecycle_status IN ('Available','Deprecated','Retired')");
            t.HasCheckConstraint("ck_group_definitions_parent_not_self", "parent_group_definition_id IS NULL OR parent_group_definition_id <> group_definition_id");
        });
    }
}
