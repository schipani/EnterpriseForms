using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Sharing;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.Sharing;

/// <summary>
/// C11 WP1 (WP-0 Section 3.1): access requests, owned by Sharing. Untrusted business state; approval goes through the C10 share commands.
/// The reason is an allowlisted code (C-204), never free text. The runtime role may insert and update the state columns only (no DELETE, G08).
/// </summary>
public sealed class RecordAccessRequestConfiguration : IEntityTypeConfiguration<RecordAccessRequest>
{
    public void Configure(EntityTypeBuilder<RecordAccessRequest> builder)
    {
        builder.MapSnakeCase("record_access_requests");
        builder.HasKey(r => r.RecordAccessRequestId);
        builder.Property(r => r.RequestedAccessRole).HasMaxLength(20);
        builder.Property(r => r.RequestReasonCode).HasMaxLength(40);
        builder.Property(r => r.RequestStatusName).HasMaxLength(20);
        builder.Property(r => r.SubmissionDigestHex).HasMaxLength(64).IsFixedLength();
        builder.Property(r => r.ApprovalDigestHex).HasMaxLength(64).IsFixedLength();
        // One open request per requester and record (WP-0 Section 3.1).
        builder.HasIndex(r => new { r.TenantId, r.RequesterUserId, r.FormRecordId }).IsUnique().HasFilter("request_status_name = 'Submitted'").HasDatabaseName("uq_record_access_requests_open");
        builder.HasIndex(r => new { r.TenantId, r.RequesterUserId, r.RequestSubmittedOn }).HasDatabaseName("ix_record_access_requests_requester");
        builder.HasIndex(r => new { r.TenantId, r.FormRecordId, r.RequestStatusName }).HasDatabaseName("ix_record_access_requests_record");
        // History rows: never cascade-deleted (physical purge is Phase C16 work).
        builder.HasOne<Tenant>().WithMany().HasForeignKey(r => r.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_record_access_requests_tenant");
        builder.HasOne<FormRecord>().WithMany().HasForeignKey(r => r.FormRecordId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_record_access_requests_record");
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.RequesterUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_record_access_requests_requester");
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.ResolvedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_record_access_requests_resolver");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_record_access_requests_role", "requested_access_role IN ('Reader','Contributor','Manager')");
            t.HasCheckConstraint("ck_record_access_requests_status", "request_status_name IN ('Submitted','Fulfilled','Declined','Cancelled','Closed')");
            t.HasCheckConstraint("ck_record_access_requests_reason", "request_reason_code IS NULL OR request_reason_code IN ('AdditionalFieldsOrDocuments','EditingRequired','SharingRequired','AccessExpiring','DirectAccessRequired','OtherBusinessNeed')");
            t.HasCheckConstraint("ck_record_access_requests_revision", "request_revision >= 1");
            t.HasCheckConstraint("ck_record_access_requests_digest", "submission_digest_hex ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_record_access_requests_resolution", "(request_status_name = 'Submitted') = (request_resolved_on IS NULL)");
            t.HasCheckConstraint("ck_record_access_requests_link", "((fulfilling_record_share_id IS NULL) = (approval_linked_on IS NULL) AND (fulfilling_record_share_id IS NULL) = (approval_digest_hex IS NULL)) OR request_status_name <> 'Submitted'");
            t.HasCheckConstraint("ck_record_access_requests_approval_digest", "approval_digest_hex IS NULL OR approval_digest_hex ~ '^[0-9a-f]{64}$'");
        });
    }
}
