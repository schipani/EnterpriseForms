using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Retention;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

/// <summary>Phase C16 (OD-AI-9): the two-person retention purge authorizations (Authority-held; never a security command).</summary>
public sealed class RetentionPurgeAuthorizationConfiguration : IEntityTypeConfiguration<RetentionPurgeAuthorization>
{
    public void Configure(EntityTypeBuilder<RetentionPurgeAuthorization> builder)
    {
        builder.MapSnakeCase("retention_purge_authorizations");
        builder.HasKey(e => e.RetentionPurgeAuthorizationId);
        builder.Property(e => e.DispositionBasisName).HasMaxLength(40);
        builder.Property(e => e.AuthorizationStatusName).HasMaxLength(20);
        builder.Property(e => e.AuthorizationScopeDigestHex).HasMaxLength(64);
        builder.HasIndex(e => new { e.OrganizationId, e.AuthorizationStatusName }).HasDatabaseName("ix_retention_purge_authorization_org_status");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_retention_purge_authorization_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_retention_purge_authorization_status", "authorization_status_name IN ('Proposed','Approved','Rejected','Withdrawn')");
            t.HasCheckConstraint("ck_retention_purge_authorization_basis", "disposition_basis_name IN ('RetentionPolicy','OrganizationOffboarding')");
            t.HasCheckConstraint("ck_retention_purge_authorization_digest", "authorization_scope_digest_hex ~ '^[0-9a-f]{64}$'");
            // Two-person rule, enforced by the database too: a decision is recorded by a different user than the proposer.
            t.HasCheckConstraint("ck_retention_purge_authorization_decision",
                "(authorization_status_name = 'Proposed' AND decided_by_authority_user_id IS NULL AND authorization_decided_on IS NULL)"
                + " OR (authorization_status_name = 'Withdrawn' AND authorization_decided_on IS NOT NULL)"
                + " OR (authorization_status_name IN ('Approved','Rejected') AND decided_by_authority_user_id IS NOT NULL AND authorization_decided_on IS NOT NULL"
                + " AND decided_by_authority_user_id <> proposed_by_authority_user_id)");
        });
    }
}

/// <summary>Phase C16: accepted content dispositions (insert-only for the runtime role).</summary>
public sealed class RecordContentDispositionConfiguration : IEntityTypeConfiguration<RecordContentDisposition>
{
    public void Configure(EntityTypeBuilder<RecordContentDisposition> builder)
    {
        builder.MapSnakeCase("record_content_dispositions");
        builder.HasKey(e => e.RecordContentDispositionId);
        builder.Property(e => e.DispositionKindName).HasMaxLength(40);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId }).HasDatabaseName("ix_record_content_disposition_record");
        builder.HasIndex(e => new { e.RetentionPurgeAuthorizationId, e.FormRecordId, e.DispositionKindName, e.DisposedFieldDefinitionId })
            .IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_record_content_disposition_item");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_record_content_disposition_org");
        builder.HasOne<RetentionPurgeAuthorization>().WithMany().HasForeignKey(e => e.RetentionPurgeAuthorizationId).HasConstraintName("fk_record_content_disposition_authorization").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_record_content_disposition_kind",
                "(disposition_kind_name = 'RecordPurged' AND disposed_field_definition_id IS NULL)"
                + " OR (disposition_kind_name = 'FieldHistoryDisposed' AND disposed_field_definition_id IS NOT NULL)");
            t.HasCheckConstraint("ck_record_content_disposition_revision", "disposed_before_content_revision >= 0");
        });
    }
}
