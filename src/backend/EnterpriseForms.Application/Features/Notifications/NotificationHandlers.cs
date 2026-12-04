using EnterpriseForms.Application.Features.FormRecords.Ports;
using System.Globalization;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Notifications;

namespace EnterpriseForms.Application.Features.Notifications;

/// <summary>
/// C11 WP2 (WP-0 Sections 3.2, 4.3): the caller's own notifications. Every page performs one Authority access enumeration; a record target shows its
/// form name only while the record is in that set, otherwise the item is "An item is no longer available" with no record, form or kind detail. Upload
/// notifications carry no filename. Another user's id answers 404. No actor is returned (R-7).
/// </summary>
public sealed class NotificationHandlers(IBusinessStore store, IShareDetailsAuthority shares, TimeProvider clock)
{
    public const string UnavailableKind = "Unavailable";
    public const int PageSize = 25;
    public const int UnreadCap = 99;
    public static readonly TimeSpan ListingWindow = TimeSpan.FromDays(90);

    public async Task<NotificationPageResponse> ListAsync(RequestContext context, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var offset = string.IsNullOrEmpty(cursor) ? 0
            : int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 0 and <= 100_000 ? parsed
            : throw new BusinessException("INVALID_CURSOR", 422, "cursor is not valid");
        List<UserNotification> rows;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            rows = await scope.GetNotificationsAsync(context.OrganizationId, context.LocalUserId, clock.GetUtcNow() - ListingWindow, offset, PageSize + 1, cancellationToken).ConfigureAwait(false);
        }

        var page = rows.Take(PageSize).ToList();
        var reachable = new HashSet<Guid>();
        var concealed = new HashSet<Guid>();
        var truncated = false;
        if (page.Any(n => n.TargetFormRecordId is not null))
        {
            var access = await shares.GetMyAccessAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false);
            reachable = access.Entries.Select(e => e.FormRecordId).ToHashSet();
            // Phase C15 outstanding (OD-AI-3): the caller's own notification keeps its link to a Concealed locked record (known-record
            // workflow: opening it shows the lock prompt), but never the record's form name.
            concealed = access.Entries.Where(e => e.IsConcealed).Select(e => e.FormRecordId).ToHashSet();
            truncated = access.Truncated;
        }

        Dictionary<Guid, RecordFormName?> names;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            // Only records the caller can still reach get a form name, with its language and translations (C14).
            names = await FormNameLocalization.ForRecordsAsync(scope, context.OrganizationId, page.Select(n => n.TargetFormRecordId).OfType<Guid>().Where(id => reachable.Contains(id) && !concealed.Contains(id)), cancellationToken).ConfigureAwait(false);
        }

        var items = page.Select(n =>
        {
            if (n.TargetFormRecordId is { } recordId && !reachable.Contains(recordId))
            {
                return new NotificationResponse(n.UserNotificationId, UnavailableKind, false, null, null, null, n.NotificationCreatedOn, n.NotificationReadOn is not null);
            }

            var formName = n.TargetFormRecordId is { } id ? names.GetValueOrDefault(id) : null;
            return new NotificationResponse(n.UserNotificationId, n.NotificationKindName, true, n.TargetFormRecordId, formName?.Name,
                n.TargetUploadSessionId, n.NotificationCreatedOn, n.NotificationReadOn is not null, n.TargetExportJobId, n.TargetImportJobId, formName?.SourceLanguage, formName?.Translations);
        }).ToList();
        return new NotificationPageResponse(items, rows.Count > PageSize ? (offset + PageSize).ToString(CultureInfo.InvariantCulture) : null, truncated);
    }

    public async Task<NotificationUnreadCountResponse> CountUnreadAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var count = await scope.CountUnreadNotificationsAsync(context.OrganizationId, context.LocalUserId, clock.GetUtcNow() - ListingWindow, UnreadCap + 1, cancellationToken).ConfigureAwait(false);
        return new NotificationUnreadCountResponse(count, UnreadCap);
    }

    /// <summary>Marks the caller's own notification read (idempotent).</summary>
    public Task MarkReadAsync(RequestContext context, Guid userNotificationId, CancellationToken cancellationToken) =>
        UpdateAsync(context, userNotificationId, (n, now) => n.NotificationReadOn ??= now, cancellationToken);

    /// <summary>Dismisses the caller's own notification (idempotent); a dismissed notification is no longer listed.</summary>
    public Task DismissAsync(RequestContext context, Guid userNotificationId, CancellationToken cancellationToken) =>
        UpdateAsync(context, userNotificationId, (n, now) =>
        {
            n.NotificationReadOn ??= now;
            n.NotificationDismissedOn ??= now;
        }, cancellationToken);

    private async Task UpdateAsync(RequestContext context, Guid userNotificationId, Action<UserNotification, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var notification = await scope.FindNotificationAsync(context.OrganizationId, context.LocalUserId, userNotificationId, cancellationToken).ConfigureAwait(false)
                           ?? throw new BusinessException("NOTIFICATION_NOT_FOUND", 404, "notification not found");
        change(notification, clock.GetUtcNow());
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
