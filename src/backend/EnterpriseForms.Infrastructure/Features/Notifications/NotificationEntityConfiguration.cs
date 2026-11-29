using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.Notifications;

/// <summary>
/// C11 WP2 (WP-0 Section 3.2): per-user notifications, owned by Notifications. No text column by design. Target ids carry no foreign key,
/// so a notification survives its target (it then reads "An item is no longer available"). Runtime: insert, and update of the read and
/// dismissed times only (no DELETE, G08).
/// </summary>
public sealed class UserNotificationConfiguration : IEntityTypeConfiguration<UserNotification>
{
    public void Configure(EntityTypeBuilder<UserNotification> builder)
    {
        builder.MapSnakeCase("user_notifications");
        builder.HasKey(n => n.UserNotificationId);
        builder.Property(n => n.NotificationKindName).HasMaxLength(40);
        builder.HasIndex(n => new { n.TenantId, n.RecipientUserId, n.NotificationCreatedOn }).HasDatabaseName("ix_user_notifications_recipient");
        // Idempotent replays of the same Authority command add nothing (WP-0 Section 4.2).
        builder.HasIndex(n => new { n.TenantId, n.RecipientUserId, n.NotificationKindName, n.SourceSecurityCommandId }).IsUnique().HasFilter("source_security_command_id IS NOT NULL").HasDatabaseName("uq_user_notifications_command");
        // One notification per terminal upload outcome.
        builder.HasIndex(n => new { n.TenantId, n.RecipientUserId, n.NotificationKindName, n.TargetUploadSessionId }).IsUnique().HasFilter("target_upload_session_id IS NOT NULL").HasDatabaseName("uq_user_notifications_upload");
        // Phase C12 (I-4): one notification per kind and export job.
        builder.HasIndex(n => new { n.TenantId, n.RecipientUserId, n.NotificationKindName, n.TargetExportJobId }).IsUnique().HasFilter("target_export_job_id IS NOT NULL").HasDatabaseName("uq_user_notifications_export");
        // Phase C13 (WP-0 §3.12): one notification per kind and import job (the importer only). No foreign key, as for the other targets.
        builder.HasIndex(n => new { n.TenantId, n.RecipientUserId, n.NotificationKindName, n.TargetImportJobId }).IsUnique().HasFilter("target_import_job_id IS NOT NULL").HasDatabaseName("uq_user_notifications_import");
        // No foreign key to users on purpose (review C11-R2 #4): a share or transfer to an Authority user without a business user row must never
        // fail the C10 projection commit because of its notification. The recipient id is an opaque Authority user id here.
        builder.HasOne<Tenant>().WithMany().HasForeignKey(n => n.TenantId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_user_notifications_tenant");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_user_notifications_kind", "notification_kind_name IN ('ShareGranted','ShareScopeChanged','ShareRevoked','OwnershipReceived','UploadReady','UploadRejected','UploadFailed','ExportReady','ExportInvalidated','ImportReviewRequired','ImportCompleted','ImportFailed')");
            t.HasCheckConstraint("ck_user_notifications_single_target", "num_nonnulls(target_form_record_id, target_upload_session_id, target_export_job_id, target_import_job_id) = 1");
            t.HasCheckConstraint("ck_user_notifications_export_target", "(notification_kind_name IN ('ExportReady','ExportInvalidated')) = (target_export_job_id IS NOT NULL)");
            t.HasCheckConstraint("ck_user_notifications_import_target", "(notification_kind_name IN ('ImportReviewRequired','ImportCompleted','ImportFailed')) = (target_import_job_id IS NOT NULL)");
        });
    }
}
