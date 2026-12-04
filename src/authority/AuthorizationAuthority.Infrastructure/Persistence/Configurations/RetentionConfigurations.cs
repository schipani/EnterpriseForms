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
        builder.Property(e => e.AuthorizedScopeKindName).HasMaxLength(20).HasDefaultValue(RetentionScopeKinds.Organization);
        builder.Property(e => e.AuthorizedCategoryNames).HasMaxLength(400).HasDefaultValue(string.Empty);
        builder.Property(e => e.AuthorizedCutoffsJson).HasColumnType("jsonb").HasDefaultValue("{}");
        builder.HasIndex(e => new { e.OrganizationId, e.AuthorizationStatusName }).HasDatabaseName("ix_retention_purge_authorization_org_status");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_retention_purge_authorization_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_retention_purge_authorization_status", "authorization_status_name IN ('Proposed','Approved','Rejected','Withdrawn')");
            t.HasCheckConstraint("ck_retention_purge_authorization_basis", "disposition_basis_name IN ('RetentionPolicy','OrganizationOffboarding')");
            t.HasCheckConstraint("ck_retention_purge_authorization_digest", "authorization_scope_digest_hex ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_retention_purge_authorization_scope",
                "(authorized_scope_kind_name = 'Organization' AND authorized_form_definition_id IS NULL) OR (authorized_scope_kind_name = 'Form' AND authorized_form_definition_id IS NOT NULL)");
            // Two-person rule, enforced by the database too: a decision is recorded by a different user than the proposer.
            // C17 re-review m10: an offboarding case's authorization records the deciding platform operator in its own column instead.
            t.HasCheckConstraint("ck_retention_purge_authorization_decision",
                "(authorization_status_name = 'Proposed' AND decided_by_authority_user_id IS NULL AND decided_by_platform_operator_id IS NULL AND authorization_decided_on IS NULL)"
                + " OR (authorization_status_name = 'Withdrawn' AND authorization_decided_on IS NOT NULL AND decided_by_platform_operator_id IS NULL)"
                + " OR (authorization_status_name IN ('Approved','Rejected') AND decided_by_authority_user_id IS NOT NULL AND authorization_decided_on IS NOT NULL"
                + " AND decided_by_authority_user_id <> proposed_by_authority_user_id AND decided_by_platform_operator_id IS NULL)"
                + " OR (authorization_status_name = 'Approved' AND disposition_basis_name = 'OrganizationOffboarding' AND decided_by_authority_user_id IS NULL"
                + " AND decided_by_platform_operator_id IS NOT NULL AND authorization_decided_on IS NOT NULL)");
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
        builder.HasIndex(e => new { e.RetentionPurgeAuthorizationId, e.FormRecordId, e.DispositionKindName, e.DisposedFieldDefinitionId, e.DisposedFileAttachmentId, e.DisposedAttachmentVersionNumber })
            .IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_record_content_disposition_item");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_record_content_disposition_org");
        builder.HasOne<RetentionPurgeAuthorization>().WithMany().HasForeignKey(e => e.RetentionPurgeAuthorizationId).HasConstraintName("fk_record_content_disposition_authorization").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_record_content_disposition_kind",
                "(disposition_kind_name = 'RecordPurged' AND disposed_field_definition_id IS NULL AND disposed_file_attachment_id IS NULL)"
                + " OR (disposition_kind_name = 'FieldHistoryDisposed' AND disposed_field_definition_id IS NOT NULL AND disposed_file_attachment_id IS NULL)"
                + " OR (disposition_kind_name = 'AttachmentVersionDisposed' AND disposed_field_definition_id IS NULL AND disposed_file_attachment_id IS NOT NULL AND disposed_attachment_version_number >= 1)");
            t.HasCheckConstraint("ck_record_content_disposition_revision", "disposed_before_content_revision >= 0");
        });
    }
}

/// <summary>Phase C16 (C16-AIR-01): Authority-held legal holds (runtime: insert and the release update only; never deleted).</summary>
public sealed class RetentionLegalHoldConfiguration : IEntityTypeConfiguration<RetentionLegalHold>
{
    public void Configure(EntityTypeBuilder<RetentionLegalHold> builder)
    {
        builder.MapSnakeCase("retention_legal_holds");
        builder.HasKey(e => e.RetentionLegalHoldId);
        builder.Property(e => e.HoldScopeName).HasMaxLength(20);
        builder.Property(e => e.HoldStatusName).HasMaxLength(20);
        builder.HasIndex(e => new { e.OrganizationId, e.HoldStatusName }).HasDatabaseName("ix_retention_legal_hold_org_status");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_retention_legal_hold_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_retention_legal_hold_scope",
                "(hold_scope_name = 'Organization' AND form_definition_id IS NULL AND form_record_id IS NULL)"
                + " OR (hold_scope_name = 'Form' AND form_definition_id IS NOT NULL AND form_record_id IS NULL)"
                + " OR (hold_scope_name = 'Record' AND form_definition_id IS NULL AND form_record_id IS NOT NULL)");
            // C17 re-review R-4: placed by exactly one of an organization user or (offboarding hold re-evaluation) a platform operator.
            t.HasCheckConstraint("ck_retention_legal_hold_placer", "(placed_by_authority_user_id IS NULL) <> (placed_by_platform_operator_id IS NULL)");
            t.HasCheckConstraint("ck_retention_legal_hold_status",
                "(hold_status_name = 'Active' AND hold_released_on IS NULL AND released_by_authority_user_id IS NULL)"
                + " OR (hold_status_name = 'Released' AND hold_released_on IS NOT NULL AND released_by_authority_user_id IS NOT NULL)");
        });
    }
}

/// <summary>C16-AIR-R02: the write-once first encryption upgrade of a field (insert-only; an update trigger refuses any change).</summary>
public sealed class FieldProtectionFirstUpgradeConfiguration : IEntityTypeConfiguration<FieldProtectionFirstUpgrade>
{
    public void Configure(EntityTypeBuilder<FieldProtectionFirstUpgrade> builder)
    {
        builder.MapSnakeCase("field_protection_first_upgrades");
        builder.HasKey(e => e.FieldProtectionFirstUpgradeId);
        builder.HasIndex(e => new { e.OrganizationId, e.FieldDefinitionId }).IsUnique().HasDatabaseName("uq_field_protection_first_upgrade_field");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_field_protection_first_upgrade_org");
    }
}
