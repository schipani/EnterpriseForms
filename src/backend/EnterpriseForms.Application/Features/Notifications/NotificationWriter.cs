using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Domain.Features.Notifications;

namespace EnterpriseForms.Application.Features.Notifications;

/// <summary>
/// C11 WP2 (WP-0 Sections 3.2, 3.4, 4.2): the Notifications feature's public port, used by Sharing, FormRecords and Documents. A producer calls it in
/// its own business scope, only after the outcome is known (an Effective command, a terminal upload state). It stores a kind and identifiers only
/// and makes no authorization decision: what a recipient may see is decided again when the notification is read (WP-0 Section 4.3).
/// Deduplication: a replay of the same command or upload adds nothing (explicit check, then an insert that skips a conflicting row, so a race
/// never fails the producer's commit).
/// </summary>
public static class NotificationWriter
{
    /// <summary>A record notification caused by an Effective Authority command (share granted, scope changed, share revoked, ownership received).</summary>
    public static async Task RecordForCommandAsync(IBusinessScope scope, Guid tenantId, Guid recipientUserId, Guid actingUserId, string kind, Guid formRecordId, Guid securityCommandId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!NotificationKinds.TargetsRecord(kind))
        {
            throw new ArgumentException("not a record notification kind", nameof(kind));
        }

        // A person is not notified of their own action.
        if (recipientUserId == actingUserId || await scope.NotificationExistsForCommandAsync(tenantId, recipientUserId, kind, securityCommandId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await scope.InsertNotificationIfAbsentAsync(new UserNotification
        {
            UserNotificationId = Guid.CreateVersion7(),
            TenantId = tenantId,
            RecipientUserId = recipientUserId,
            NotificationKindName = kind,
            NotificationCreatedOn = now,
            TargetFormRecordId = formRecordId,
            SourceSecurityCommandId = securityCommandId,
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The uploader's notification of a terminal processing outcome of their upload session.</summary>
    public static async Task RecordForUploadAsync(IBusinessScope scope, Guid tenantId, Guid uploaderUserId, string kind, Guid uploadSessionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (kind is not (NotificationKinds.UploadReady or NotificationKinds.UploadRejected or NotificationKinds.UploadFailed))
        {
            throw new ArgumentException("not an upload notification kind", nameof(kind));
        }

        if (await scope.NotificationExistsForUploadAsync(tenantId, uploaderUserId, kind, uploadSessionId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await scope.InsertNotificationIfAbsentAsync(new UserNotification
        {
            UserNotificationId = Guid.CreateVersion7(),
            TenantId = tenantId,
            RecipientUserId = uploaderUserId,
            NotificationKindName = kind,
            NotificationCreatedOn = now,
            TargetUploadSessionId = uploadSessionId,
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Phase C12 WP3 (I-4): the requester's notification that their export is ready or no longer available. Identifiers and the kind
    /// only (no scope, form, record or file names). One per kind and job.
    /// </summary>
    public static async Task RecordForExportAsync(IBusinessScope scope, Guid tenantId, Guid requesterUserId, string kind, Guid exportJobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!NotificationKinds.TargetsExportJob(kind))
        {
            throw new ArgumentException("not an export notification kind", nameof(kind));
        }

        await scope.InsertNotificationIfAbsentAsync(new UserNotification
        {
            UserNotificationId = Guid.CreateVersion7(),
            TenantId = tenantId,
            RecipientUserId = requesterUserId,
            NotificationKindName = kind,
            NotificationCreatedOn = now,
            TargetExportJobId = exportJobId,
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Phase C13 WP3 (WP-0 §3.12): the importer's own notification about their import job (review required, completed, failed). Identifiers
    /// and the kind only (no form, record, source or file names). One per kind and job.
    /// </summary>
    public static async Task RecordForImportAsync(IBusinessScope scope, Guid tenantId, Guid importerUserId, string kind, Guid importJobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!NotificationKinds.TargetsImportJob(kind))
        {
            throw new ArgumentException("not an import notification kind", nameof(kind));
        }

        await scope.InsertNotificationIfAbsentAsync(new UserNotification
        {
            UserNotificationId = Guid.CreateVersion7(),
            TenantId = tenantId,
            RecipientUserId = importerUserId,
            NotificationKindName = kind,
            NotificationCreatedOn = now,
            TargetImportJobId = importJobId,
        }, cancellationToken).ConfigureAwait(false);
    }
}
