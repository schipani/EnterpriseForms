using System.Text.RegularExpressions;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.Sharing;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// C11 fitness functions (WP-0 Sections 3.1.1, 3.2; C-204 R-7, R-10, R-12; G08):
/// <list type="bullet">
/// <item>the request-reason allowlist is the same in the database CHECK, the server constants and the frontend constant;</item>
/// <item><c>user_notifications</c> has no free-text or actor column (only the bounded kind code is a string), and only known kinds;</item>
/// <item><c>record_access_requests</c> stores no free-text reason;</item>
/// <item>the runtime role may update only the state columns of both tables and delete nothing.</item>
/// </list>
/// </summary>
public sealed class C11CollaborationSchemaTests
{
    private static readonly Microsoft.EntityFrameworkCore.Metadata.IModel Model = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(new BusinessDesignTimeFactory().CreateDbContext([])).Model;

    private static IEnumerable<string> QuotedCodes(string text) => Regex.Matches(text, "'([A-Za-z]+)'").Select(m => m.Groups[1].Value);

    [Fact]
    public void TheReasonAllowlistIsIdenticalInTheDatabaseTheServerAndTheFrontend()
    {
        var entity = Model.FindEntityType(typeof(RecordAccessRequest))!;
        var check = entity.GetCheckConstraints().Single(c => c.Name == "ck_record_access_requests_reason");
        var database = QuotedCodes(check.Sql).ToList();

        var client = File.ReadAllText(RepositoryPaths.Combine("src", "frontend", "packages", "api-client", "src", "index.ts"));
        var block = Regex.Match(client, @"export const ACCESS_REQUEST_REASONS = \[(?<body>.*?)\] as const;", RegexOptions.Singleline);
        Assert.True(block.Success, "ACCESS_REQUEST_REASONS not found in the API client");
        var frontend = Regex.Matches(block.Groups["body"].Value, "code: \"([A-Za-z]+)\"").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(AccessRequestReasonCodes.All, database);
        Assert.Equal(AccessRequestReasonCodes.All, frontend);
    }

    [Fact]
    public void NotificationsHoldNoTextOrActorAndRequestsHoldNoFreeTextReason()
    {
        var notification = Model.FindEntityType(typeof(UserNotification))!;
        var strings = notification.GetProperties().Where(p => p.ClrType == typeof(string)).Select(p => p.GetColumnName()).ToList();
        Assert.Equal(["notification_kind_name"], strings);
        Assert.DoesNotContain(notification.GetProperties(), p => p.GetColumnName().Contains("actor", StringComparison.Ordinal));
        var kinds = QuotedCodes(notification.GetCheckConstraints().Single(c => c.Name == "ck_user_notifications_kind").Sql).ToList();
        Assert.Equal(NotificationKinds.All, kinds);
        Assert.DoesNotContain(kinds, k => k.StartsWith("AccessRequest", StringComparison.Ordinal)); // R-10

        var request = Model.FindEntityType(typeof(RecordAccessRequest))!;
        var requestStrings = request.GetProperties().Where(p => p.ClrType == typeof(string)).Select(p => p.GetColumnName()).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["approval_digest_hex", "request_reason_code", "request_status_name", "requested_access_role", "submission_digest_hex"], requestStrings);
        Assert.All(request.GetProperties().Where(p => p.ClrType == typeof(string)), p => Assert.NotNull(p.GetMaxLength()));
    }

    [Fact]
    public void TheRuntimeRoleUpdatesOnlyStateColumnsAndDeletesNothing()
    {
        var source = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "BusinessRuntimeGrants.cs"));
        Assert.Contains("\"record_access_requests\", \"user_notifications\",", source, StringComparison.Ordinal);
        Assert.Contains("[\"user_notifications\"] = [\"notification_read_on\", \"notification_dismissed_on\"]", source, StringComparison.Ordinal);
        Assert.Contains("[\"record_access_requests\"] = [\"request_status_name\", \"request_revision\", \"request_resolved_on\", \"resolved_by_user_id\", \"fulfilling_record_share_id\", \"fulfilling_security_command_id\", \"approval_updates_existing_share\", \"approval_linked_on\", \"approval_digest_hex\"]", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"GRANT[^
""]*DELETE", source);
    }
}
