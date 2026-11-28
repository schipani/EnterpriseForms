using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Notifications;

/// <summary>C11 WP2 (WP-0 Section 3.2, PG-009): the caller's own in-app notifications, owned by Notifications. Another user's id is 404.</summary>
public static class NotificationEndpoints
{
    public const string OwnerName = "Notifications";

    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/me/notifications").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        group.MapGet("/", static async Task<Ok<NotificationPageResponse>> (HttpContext http, NotificationHandlers handler, CancellationToken cancellationToken, string? cursor = null) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.ListAsync(BusinessAuthentication.RequireContext(http), cursor, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListMyNotifications")
            .WithSummary("The caller's notifications of the last 90 days, newest first (25 per page). An item whose record the caller can no longer reach reads as unavailable, with no detail.");

        group.MapGet("/unread-count", static async Task<Ok<NotificationUnreadCountResponse>> (HttpContext http, NotificationHandlers handler, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handler.CountUnreadAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("CountMyUnreadNotifications")
            .WithSummary("Unread notifications of the caller, counted up to the cap plus one (shown as 99+).");

        group.MapPost("/{userNotificationId:guid}/read", static async Task<NoContent> (Guid userNotificationId, HttpContext http, NotificationHandlers handler, CancellationToken cancellationToken) =>
            {
                await handler.MarkReadAsync(BusinessAuthentication.RequireContext(http), userNotificationId, cancellationToken).ConfigureAwait(false);
                return TypedResults.NoContent();
            })
            .WithName("MarkNotificationRead")
            .WithSummary("Marks one of the caller's notifications read (idempotent).");

        group.MapPost("/{userNotificationId:guid}/dismiss", static async Task<NoContent> (Guid userNotificationId, HttpContext http, NotificationHandlers handler, CancellationToken cancellationToken) =>
            {
                await handler.DismissAsync(BusinessAuthentication.RequireContext(http), userNotificationId, cancellationToken).ConfigureAwait(false);
                return TypedResults.NoContent();
            })
            .WithName("DismissNotification")
            .WithSummary("Dismisses one of the caller's notifications (idempotent); it is no longer listed.");

        return endpoints;
    }
}
