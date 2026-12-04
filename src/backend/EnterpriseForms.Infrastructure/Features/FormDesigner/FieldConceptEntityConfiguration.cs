using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.FormDesigner;

/// <summary>Phase C16: organization field concepts (CLAUDE.md §2.2), owned by FormDesigner; fields reference them through <c>field_definitions.field_concept_id</c>.</summary>
public sealed class FieldConceptConfiguration : IEntityTypeConfiguration<FieldConcept>
{
    public void Configure(EntityTypeBuilder<FieldConcept> builder)
    {
        builder.MapSnakeCase("field_concepts");
        builder.HasKey(c => c.FieldConceptId);
        builder.Property(c => c.ConceptKey).HasMaxLength(64);
        builder.Property(c => c.ConceptDisplayName).HasMaxLength(200);
        builder.Property(c => c.ConceptDescription).HasMaxLength(1000);
        builder.Property(c => c.ConceptDataType).HasMaxLength(20);
        builder.Property(c => c.ConceptLifecycleStatus).HasMaxLength(20);
        builder.Property(c => c.FieldConceptRevision).HasDefaultValue(1L);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_field_concepts_tenant");
        builder.HasIndex(c => new { c.TenantId, c.ConceptKey }).IsUnique().HasDatabaseName("uq_field_concepts_tenant_key");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_field_concepts_data_type", "concept_data_type IN ('String','Integer','Decimal','Date','DateTime','Boolean')");
            t.HasCheckConstraint("ck_field_concepts_lifecycle", "concept_lifecycle_status IN ('Active','Retired')");
            t.HasCheckConstraint("ck_field_concepts_key", "concept_key ~ '^[a-z][a-z0-9_]{0,63}$'");
            t.HasCheckConstraint("ck_field_concepts_revision_positive", "field_concept_revision >= 1");
        });
    }
}
