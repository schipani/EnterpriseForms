namespace EnterpriseForms.Contracts.Features;

/// <summary>
/// C11 WP1 (WP-0 Section 3.1, C-204): a request for more access to a record the caller can already discover. <c>RequestReasonCode</c> is one of
/// the fixed allowlisted codes (OD-C11-2 option B) or null; there is no free-text reason.
/// </summary>
public sealed record SubmitAccessRequestRequest(string RequestedAccessRole, DateTimeOffset? RequestedShareExpiresOn = null, string? RequestReasonCode = null);

/// <summary>
/// One access request as the caller may see it. When the target is no longer available to the requester (<c>TargetAvailable</c> false), the row
/// is collapsed: no record id, form name or resolution time, status <c>Closed</c> (WP-0 Section 5 item 6). The requester never sees who acted
/// (R-7); <c>RequesterUserId</c> and <c>RequesterDisplayName</c> are filled only for an approver.
/// </summary>
public sealed record AccessRequestResponse(
    Guid RecordAccessRequestId,
    bool TargetAvailable,
    Guid? FormRecordId,
    string? FormDefinitionName,
    string RequestedAccessRole,
    DateTimeOffset? RequestedShareExpiresOn,
    string? RequestReasonCode,
    string RequestStatusName,
    bool ApprovalPending,
    long RequestRevision,
    DateTimeOffset RequestSubmittedOn,
    DateTimeOffset? RequestResolvedOn,
    Guid? RequesterUserId,
    string? RequesterDisplayName,
    Guid? FulfillingRecordShareId,
    string? FormNameSourceLanguage = null, IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations = null);

/// <summary>A page of requests. <c>Incomplete</c>: the Authority's access enumeration was truncated, so the list may miss rows (R-8).</summary>
public sealed record AccessRequestPageResponse(IReadOnlyList<AccessRequestResponse> Items, string? NextCursor, bool Incomplete);

/// <summary>
/// C11 WP1 (R-1): approval scope. There is no recipient field: the recipient is always the requester. Without <c>ExistingRecordShareId</c> a new
/// share is created (C10 CreateShare); with it, the requester's existing share is updated (C10 UpdateShareScope, If-Match required, and exactly one
/// of <c>ShareExpiresOn</c> or <c>NoExpiry</c>). <c>UseDevelopmentStepUp</c> as for C10 (G27).
/// </summary>
public sealed record ApproveAccessRequestRequest(
    string RecipientRole,
    IReadOnlyList<string> FieldKeys,
    IReadOnlyList<ShareDocumentRequest>? Documents = null,
    DateTimeOffset? ShareExpiresOn = null,
    bool? NoExpiry = null,
    Guid? ParentRecordShareId = null,
    Guid? ExistingRecordShareId = null,
    bool? UseDevelopmentStepUp = null);

public sealed record ApproveAccessRequestResponse(AccessRequestResponse Request, Guid RecordShareId, CommandOutcome Command);

/// <summary>
/// C11 WP2 (WP-0 Sections 3.2, 4.3): one notification. <c>TargetAvailable</c> false renders "An item is no longer available" with no record,
/// form or kind detail (<c>NotificationKindName</c> is then <c>Unavailable</c>). No actor is ever returned (R-7).
/// </summary>
public sealed record NotificationResponse(
    Guid UserNotificationId,
    string NotificationKindName,
    bool TargetAvailable,
    Guid? FormRecordId,
    string? FormDefinitionName,
    Guid? UploadSessionId,
    DateTimeOffset NotificationCreatedOn,
    bool IsRead,
    Guid? ExportJobId = null,
    Guid? ImportJobId = null,
    string? FormNameSourceLanguage = null, IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations = null);

public sealed record NotificationPageResponse(IReadOnlyList<NotificationResponse> Items, string? NextCursor, bool Incomplete);

/// <summary>Unread notifications of the caller, counted up to <c>Cap</c> (the badge shows "99+" above it).</summary>
public sealed record NotificationUnreadCountResponse(int UnreadCount, int Cap);

/// <summary>C11 WP3 (PG-004): the first-use checklist state of the caller (presentation only).</summary>
public sealed record WelcomeStateResponse(bool ChecklistDismissed, DateTimeOffset? ChecklistDismissedOn, long PreferenceRevision);

public sealed record UpdateWelcomeStateRequest(bool ChecklistDismissed);
