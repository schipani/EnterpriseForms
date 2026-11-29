namespace EnterpriseForms.Domain.Features.Notifications;

/// <summary>
/// C11 WP2 (WP-0 Section 3.2): one in-app notification for one user. It holds identifiers and a kind only — no text column — so no value,
/// label, filename or actor can be stored (WP-0 R-7). There is no request-outcome notification (R-10). Labels are resolved when read, through the caller's current Authority access (WP-0 Section 4.3).
/// Untrusted business state: a notification confers nothing and is never evidence.
/// </summary>
public sealed class UserNotification
{
    public Guid UserNotificationId { get; set; }

    public Guid TenantId { get; set; }

    public Guid RecipientUserId { get; set; }

    /// <summary>One of <see cref="NotificationKinds.All"/>.</summary>
    public string NotificationKindName { get; set; } = string.Empty;

    public DateTimeOffset NotificationCreatedOn { get; set; }

    public Guid? TargetFormRecordId { get; set; }

    public Guid? TargetUploadSessionId { get; set; }

    /// <summary>Phase C12 WP3 (I-4): the export job of an <see cref="NotificationKinds.ExportReady"/> or <see cref="NotificationKinds.ExportInvalidated"/> notification.</summary>
    public Guid? TargetExportJobId { get; set; }

    /// <summary>Phase C13 WP3 (WP-0 §3.12): the import job of an <see cref="NotificationKinds.ImportReviewRequired"/>, <see cref="NotificationKinds.ImportCompleted"/> or <see cref="NotificationKinds.ImportFailed"/> notification (the importer only).</summary>
    public Guid? TargetImportJobId { get; set; }

    /// <summary>The Authority command whose Effective outcome produced the notification (deduplication of idempotent replays).</summary>
    public Guid? SourceSecurityCommandId { get; set; }

    public DateTimeOffset? NotificationReadOn { get; set; }

    public DateTimeOffset? NotificationDismissedOn { get; set; }
}

public static class NotificationKinds
{
    public const string ShareGranted = "ShareGranted";
    public const string ShareScopeChanged = "ShareScopeChanged";
    public const string ShareRevoked = "ShareRevoked";
    public const string OwnershipReceived = "OwnershipReceived";
    public const string UploadReady = "UploadReady";
    public const string UploadRejected = "UploadRejected";
    public const string UploadFailed = "UploadFailed";

    /// <summary>Phase C12 WP3 (I-4): the requester's export is ready (no scope, form or record names are stored).</summary>
    public const string ExportReady = "ExportReady";

    /// <summary>Phase C12 WP3 (I-4): the requester's export is no longer available (invalidated).</summary>
    public const string ExportInvalidated = "ExportInvalidated";

    /// <summary>Phase C13 WP3 (WP-0 §3.12): the importer's dry run found duplicate collisions that need an explicit choice.</summary>
    public const string ImportReviewRequired = "ImportReviewRequired";

    /// <summary>Phase C13 WP3: the importer's job ended Completed or PartiallyCompleted (counts come from Authority evidence).</summary>
    public const string ImportCompleted = "ImportCompleted";

    /// <summary>Phase C13 WP3: the importer's job ended Failed, Quarantined or Stale.</summary>
    public const string ImportFailed = "ImportFailed";

    public static readonly IReadOnlyList<string> All =
        [ShareGranted, ShareScopeChanged, ShareRevoked, OwnershipReceived, UploadReady, UploadRejected, UploadFailed, ExportReady, ExportInvalidated, ImportReviewRequired, ImportCompleted, ImportFailed];

    /// <summary>Kinds whose target is an import job of the recipient.</summary>
    public static bool TargetsImportJob(string kind) => kind is ImportReviewRequired or ImportCompleted or ImportFailed;

    /// <summary>Kinds whose target is an export job of the recipient.</summary>
    public static bool TargetsExportJob(string kind) => kind is ExportReady or ExportInvalidated;

    /// <summary>Kinds whose target is a record (shown with a label only while the record is in the caller's current access).</summary>
    public static bool TargetsRecord(string kind) => kind is ShareGranted or ShareScopeChanged or ShareRevoked or OwnershipReceived;
}
