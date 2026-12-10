using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

/// <summary>Phase C12 WP1 (WP-0 §5 "Authority table"): one export authorization per business job; never a security command.</summary>
public sealed class ExportAuthorizationConfiguration : IEntityTypeConfiguration<ExportAuthorization>
{
    public void Configure(EntityTypeBuilder<ExportAuthorization> builder)
    {
        builder.MapSnakeCase("export_authorizations");
        builder.HasKey(e => e.ExportAuthorizationId);
        builder.Property(e => e.ExportIntentName).HasMaxLength(40);
        builder.Property(e => e.ExportFormatName).HasMaxLength(40);
        builder.Property(e => e.ExportScopeKindName).HasMaxLength(20);
        builder.Property(e => e.PresentationIanaTimeZoneId).HasMaxLength(64);
        builder.Property(e => e.SelectedFieldDefinitionIdsJson).HasColumnType("jsonb");
        builder.Property(e => e.ResolvedRecordsJson).HasColumnType("jsonb");
        builder.Property(e => e.ExportFormDefinitionIdsJson).HasColumnType("jsonb");
        builder.Property(e => e.AuthorizationRevocationReasonCode).HasMaxLength(64);
        builder.Property(e => e.AuthorizationRevokedByName).HasMaxLength(40);
        builder.Property(e => e.PublishedPartListJson).HasColumnType("jsonb");
        builder.Property(e => e.PublishedWithheldDocumentsJson).HasColumnType("jsonb");
        builder.Property(e => e.PublicationSigningKeyName).HasMaxLength(128);
        builder.HasIndex(e => new { e.OrganizationId, e.ExportJobId }).IsUnique().HasDatabaseName("uq_export_authorization_job");
        builder.HasIndex(e => new { e.OrganizationId, e.RequestedByAuthorityUserId }).HasDatabaseName("ix_export_authorization_requester");
        builder.HasIndex(e => e.DataGovernanceGrantId).IsUnique().HasFilter("data_governance_grant_id IS NOT NULL").HasDatabaseName("uq_export_authorization_governance_grant");
        builder.HasOne<DataGovernanceGrant>().WithMany().HasForeignKey(e => e.DataGovernanceGrantId).HasConstraintName("fk_export_authorization_governance_grant").OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(e => e.IsGovernance);
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_export_authorization_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.RequestedByIdentityBindingId).HasConstraintName("fk_export_authorization_binding").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AuthenticatedSession>().WithMany().HasForeignKey(e => e.BoundAuthenticatedSessionId).HasConstraintName("fk_export_authorization_session").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            // Phase C17: the governance intents need their executed data-governance grant (and only they carry one).
            t.HasCheckConstraint("ck_export_authorization_intent", "export_intent_name IN ('AuthorizedProjection','FullTenantAuthorized','MigrationPackage') AND (export_intent_name = 'AuthorizedProjection') = (data_governance_grant_id IS NULL) AND (record_history_included = FALSE OR export_intent_name = 'MigrationPackage') AND excluded_challenged_record_count >= 0");
            t.HasCheckConstraint("ck_export_authorization_format", "export_format_name IN ('JsonArchive','Csv')");
            t.HasCheckConstraint("ck_export_authorization_scope_kind", "(export_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL) AND export_scope_kind_name IN ('Form','RecordList','Organization') AND (export_scope_kind_name <> 'Organization' OR data_governance_grant_id IS NOT NULL)");
            t.HasCheckConstraint("ck_export_authorization_digests", "octet_length(scope_digest) = 32 AND octet_length(record_set_digest) = 32 AND octet_length(bound_session_digest) = 32 AND octet_length(readable_projection_digest) = 32");
            // Phase C17: a governance export may be empty (definitions only) and has its own bound.
            t.HasCheckConstraint("ck_export_authorization_records", "(export_intent_name = 'AuthorizedProjection' AND resolved_record_count BETWEEN 1 AND 500) OR (export_intent_name <> 'AuthorizedProjection' AND resolved_record_count BETWEEN 0 AND 10000)");
            // BL-DOCSEC-01 DS-2a: a withheld-document list only on a published authorization, with its count.
            t.HasCheckConstraint("ck_export_authorization_withheld", "published_withheld_document_count >= 0 AND (published_withheld_document_count = 0) = (published_withheld_documents_json IS NULL) AND (published_withheld_documents_json IS NULL OR published_on IS NOT NULL)");
            // BL-DOCSEC-01 DS-2a WP-D (C-255): the published document inventory only on a published authorization; its counts add up to the
            // published included and withheld document counts.
            t.HasCheckConstraint("ck_export_authorization_document_inventory",
                "published_included_current_document_count >= 0 AND published_included_retained_document_count >= 0 AND published_included_removed_document_count >= 0"
                + " AND published_withheld_current_document_count >= 0 AND published_withheld_retained_document_count >= 0 AND published_withheld_removed_document_count >= 0"
                + " AND (published_document_inventory_sha256 IS NULL OR (octet_length(published_document_inventory_sha256) = 32 AND published_on IS NOT NULL"
                + " AND published_included_current_document_count + published_included_retained_document_count + published_included_removed_document_count = published_document_count"
                + " AND published_withheld_current_document_count + published_withheld_retained_document_count + published_withheld_removed_document_count = published_withheld_document_count))"
                + " AND (published_document_inventory_sha256 IS NOT NULL OR (published_included_current_document_count = 0 AND published_included_retained_document_count = 0"
                + " AND published_included_removed_document_count = 0 AND published_withheld_current_document_count = 0 AND published_withheld_retained_document_count = 0"
                + " AND published_withheld_removed_document_count = 0))");
            t.HasCheckConstraint("ck_export_authorization_revocation", "(authorization_revoked_on IS NULL) = (authorization_revocation_reason_code IS NULL) AND (authorization_revoked_on IS NULL) = (authorization_revoked_by_name IS NULL)");
            t.HasCheckConstraint("ck_export_authorization_publication",
                "(published_on IS NULL) = (published_manifest_sha256 IS NULL) AND (published_on IS NULL) = (published_statement_bytes IS NULL) AND (published_on IS NULL) = (published_statement_signature IS NULL)"
                + " AND (published_on IS NULL) = (artifact_expires_on IS NULL) AND (published_on IS NULL) = (publication_request_digest IS NULL) AND (published_on IS NULL) = (published_parts_digest IS NULL)"
                + " AND (published_on IS NULL) = (publication_signing_key_name IS NULL) AND (published_on IS NULL) = (publication_signing_key_version IS NULL) AND (published_on IS NULL) = (published_part_list_json IS NULL)"
                + " AND (published_manifest_sha256 IS NULL OR octet_length(published_manifest_sha256) = 32) AND (published_parts_digest IS NULL OR octet_length(published_parts_digest) = 32)"
                + " AND (published_content_sha256 IS NULL OR octet_length(published_content_sha256) = 32) AND (published_statement_signature IS NULL OR octet_length(published_statement_signature) = 64)"
                + " AND ((export_format_name = 'Csv') = (published_content_sha256 IS NOT NULL) OR published_on IS NULL)");
        });
    }
}

/// <summary>Phase C12 WP1: single-use, session-bound download authorizations of an export authorization.</summary>
public sealed class ExportDownloadAuthorizationConfiguration : IEntityTypeConfiguration<ExportDownloadAuthorization>
{
    public void Configure(EntityTypeBuilder<ExportDownloadAuthorization> builder)
    {
        builder.MapSnakeCase("export_download_authorizations");
        builder.HasKey(e => e.ExportDownloadAuthorizationId);
        builder.HasIndex(e => e.ExportAuthorizationId).HasDatabaseName("ix_export_download_authorization_export");
        builder.HasOne<ExportAuthorization>().WithMany().HasForeignKey(e => e.ExportAuthorizationId).HasConstraintName("fk_export_download_authorization_export").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_export_download_authorization_org");
        builder.HasOne<AuthenticatedSession>().WithMany().HasForeignKey(e => e.DownloadAuthenticatedSessionId).HasConstraintName("fk_export_download_authorization_session").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_export_download_authorization_digest", "octet_length(download_session_digest) = 32");
            t.HasCheckConstraint("ck_export_download_authorization_lifetime", "download_authorization_expires_on > download_authorization_issued_on");
        });
    }
}

/// <summary>Phase C17 (OD-AI-15): data-governance grants of the governance export intents (evidence; never a security command).</summary>
public sealed class DataGovernanceGrantConfiguration : IEntityTypeConfiguration<DataGovernanceGrant>
{
    public void Configure(EntityTypeBuilder<DataGovernanceGrant> builder)
    {
        builder.MapSnakeCase("data_governance_grants");
        builder.HasKey(e => e.DataGovernanceGrantId);
        builder.Property(e => e.ExportIntentName).HasMaxLength(40);
        builder.Property(e => e.GrantScopeKindName).HasMaxLength(20);
        builder.Property(e => e.GrantRequestReason).HasMaxLength(500);
        builder.Property(e => e.GrantStatusName).HasMaxLength(20);
        builder.Property(e => e.GrantRevocationReasonCode).HasMaxLength(64);
        builder.Property(e => e.GrantRevision).IsConcurrencyToken();
        builder.HasIndex(e => new { e.OrganizationId, e.GrantRequestedOn }).HasDatabaseName("ix_data_governance_grant_org");
        builder.HasIndex(e => e.TargetOrganizationId).HasFilter("target_organization_id IS NOT NULL").HasDatabaseName("ix_data_governance_grant_target");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_data_governance_grant_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_data_governance_grant_intent", "export_intent_name IN ('FullTenantAuthorized','MigrationPackage') AND (target_organization_id IS NULL OR (export_intent_name = 'MigrationPackage' AND target_organization_id <> organization_id)) AND (record_history_included = FALSE OR export_intent_name = 'MigrationPackage')");
            t.HasCheckConstraint("ck_data_governance_grant_scope", "grant_scope_kind_name IN ('Organization','Form') AND (grant_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL)");
            t.HasCheckConstraint("ck_data_governance_grant_status", "grant_status_name IN ('Requested','Approved','Rejected','Withdrawn','Revoked','Executed')");
            t.HasCheckConstraint("ck_data_governance_grant_reason", "char_length(grant_request_reason) BETWEEN 10 AND 500 AND grant_expires_on > grant_requested_on");
            t.HasCheckConstraint("ck_data_governance_grant_decision", "(approved_by_user_id IS NULL OR approved_by_user_id <> requested_by_user_id) AND (grant_status_name IN ('Approved','Executed') <= (approved_by_user_id IS NOT NULL)) AND ((target_approved_by_user_id IS NULL) = (target_approved_on IS NULL))");
            t.HasCheckConstraint("ck_data_governance_grant_execution", "(executed_export_authorization_id IS NULL) = (grant_executed_on IS NULL) AND (executed_export_job_id IS NULL) = (grant_executed_on IS NULL)");
            t.HasCheckConstraint("ck_data_governance_grant_revocation", "(grant_revoked_on IS NULL) = (grant_revocation_reason_code IS NULL) AND (grant_status_name = 'Revoked') = (grant_revoked_on IS NOT NULL)");
        });
    }
}
