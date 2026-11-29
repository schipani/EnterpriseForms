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
        builder.Property(e => e.PublicationSigningKeyName).HasMaxLength(128);
        builder.HasIndex(e => new { e.OrganizationId, e.ExportJobId }).IsUnique().HasDatabaseName("uq_export_authorization_job");
        builder.HasIndex(e => new { e.OrganizationId, e.RequestedByAuthorityUserId }).HasDatabaseName("ix_export_authorization_requester");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_export_authorization_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.RequestedByIdentityBindingId).HasConstraintName("fk_export_authorization_binding").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AuthenticatedSession>().WithMany().HasForeignKey(e => e.BoundAuthenticatedSessionId).HasConstraintName("fk_export_authorization_session").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_export_authorization_intent", "export_intent_name = 'AuthorizedProjection'");
            t.HasCheckConstraint("ck_export_authorization_format", "export_format_name IN ('JsonArchive','Csv')");
            t.HasCheckConstraint("ck_export_authorization_scope_kind", "(export_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL) AND export_scope_kind_name IN ('Form','RecordList')");
            t.HasCheckConstraint("ck_export_authorization_digests", "octet_length(scope_digest) = 32 AND octet_length(record_set_digest) = 32 AND octet_length(bound_session_digest) = 32 AND octet_length(readable_projection_digest) = 32");
            t.HasCheckConstraint("ck_export_authorization_records", "resolved_record_count BETWEEN 1 AND 500");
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
