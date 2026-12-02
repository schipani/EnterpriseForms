using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.FormDesigner;

public sealed class FormDraftConfiguration : IEntityTypeConfiguration<FormDraft>
{
    public void Configure(EntityTypeBuilder<FormDraft> builder)
    {
        builder.MapSnakeCase("form_drafts");
        builder.HasKey(d => d.FormDraftId);
        builder.Property(d => d.LayoutJson).HasColumnType("jsonb");
        builder.HasIndex(d => d.FormDefinitionId).IsUnique().HasDatabaseName("uq_form_drafts_definition");
        builder.HasOne<FormDefinition>().WithMany().HasForeignKey(d => d.FormDefinitionId).HasConstraintName("fk_form_drafts_definition");
        builder.HasOne<FormVersion>().WithMany().HasForeignKey(d => d.BasedOnFormVersionId).HasConstraintName("fk_form_drafts_based_on_version");
        builder.ToTable(t => t.HasCheckConstraint("ck_form_drafts_revision_positive", "draft_revision >= 1 AND layout_schema_version > 0"));
    }
}

public sealed class FieldOptionConfiguration : IEntityTypeConfiguration<FieldOption>
{
    public void Configure(EntityTypeBuilder<FieldOption> builder)
    {
        builder.MapSnakeCase("field_options");
        builder.HasKey(o => o.FieldOptionId);
        builder.Property(o => o.OptionKey).HasMaxLength(64);
        builder.Property(o => o.OptionDisplayText).HasMaxLength(200);
        builder.HasIndex(o => new { o.FieldDefinitionId, o.OptionKey }).IsUnique().HasDatabaseName("uq_field_options_field_key");
        builder.HasOne<FieldDefinition>().WithMany().HasForeignKey(o => o.FieldDefinitionId).HasConstraintName("fk_field_options_field");
        builder.HasOne<OptionListItem>().WithMany().HasForeignKey(o => o.OptionListItemId).HasConstraintName("fk_field_options_list_item");
    }
}

public sealed class OptionListConfiguration : IEntityTypeConfiguration<OptionList>
{
    public void Configure(EntityTypeBuilder<OptionList> builder)
    {
        builder.MapSnakeCase("option_lists");
        builder.HasKey(l => l.OptionListId);
        builder.Property(l => l.OptionListName).HasMaxLength(200);
        builder.Property(l => l.OptionListDescription).HasMaxLength(1000);
        builder.Property(l => l.LifecycleStatus).HasMaxLength(20);
        builder.Property(l => l.OptionListRevision).HasDefaultValue(1L);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(l => l.TenantId).HasConstraintName("fk_option_lists_tenant");

        // Phase C14b (OD-C14b-2 A): global lists (null tenant, scope Global, stable key) beside the organization lists of C2. Global rows are
        // seeded from the reference catalogue and covered by the build-compiled reference-catalog/v1 digests; organizations never edit them.
        builder.Property(l => l.ListScopeName).HasMaxLength(20).HasDefaultValue(OptionListScopes.Organization);
        builder.Property(l => l.GlobalListKey).HasMaxLength(64);
        builder.HasIndex(l => new { l.TenantId, l.OptionListName }).IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_option_lists_tenant_name");
        builder.HasIndex(l => l.GlobalListKey).IsUnique().HasFilter("global_list_key IS NOT NULL").HasDatabaseName("uq_option_lists_global_key");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_option_lists_lifecycle", "lifecycle_status IN ('Active','Archived')");
            t.HasCheckConstraint("ck_option_lists_revision_positive", "option_list_revision >= 1");
            t.HasCheckConstraint("ck_option_lists_scope", "list_scope_name IN ('Organization','Global') AND (list_scope_name = 'Global') = (tenant_id IS NULL) AND (list_scope_name = 'Global') = (global_list_key IS NOT NULL)");
            t.HasCheckConstraint("ck_option_lists_global_key", "global_list_key IS NULL OR global_list_key ~ '^[a-z][a-z0-9_]{0,63}$'");
        });
        builder.HasData(ReferenceCatalogSeed.GlobalLists);
    }
}

public sealed class OptionListItemConfiguration : IEntityTypeConfiguration<OptionListItem>
{
    public void Configure(EntityTypeBuilder<OptionListItem> builder)
    {
        builder.MapSnakeCase("option_list_items");
        builder.HasKey(i => i.OptionListItemId);
        builder.Property(i => i.OptionKey).HasMaxLength(64);
        builder.Property(i => i.OptionDisplayText).HasMaxLength(200);
        builder.HasIndex(i => new { i.OptionListId, i.OptionKey }).IsUnique().HasDatabaseName("uq_option_list_items_list_key");
        builder.HasOne<OptionList>().WithMany().HasForeignKey(i => i.OptionListId).HasConstraintName("fk_option_list_items_list");

        // Phase C14b: an item of a global list stands for at most one geographic entity; (list, item) is a key so an organization list
        // configuration's default item is bound to its list by a composite foreign key.
        builder.HasAlternateKey(i => new { i.OptionListId, i.OptionListItemId }).HasName("uq_option_list_items_list_item");
        builder.HasOne<Country>().WithMany().HasForeignKey(i => i.CountryId).HasConstraintName("fk_option_list_items_country").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AdministrativeDivision>().WithMany().HasForeignKey(i => i.AdministrativeDivisionId).HasConstraintName("fk_option_list_items_division").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t => t.HasCheckConstraint("ck_option_list_items_geography", "num_nonnulls(country_id, administrative_division_id) <= 1"));
        builder.HasData(ReferenceCatalogSeed.GlobalListItems);
    }
}
