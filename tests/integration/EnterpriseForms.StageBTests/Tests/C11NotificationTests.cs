using System.Globalization;
using System.Net;
using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C11 focused Stage B (WP-0 Section 12; C-205): notifications and the welcome state on the real stack. Runs only under an explicit
/// release-testing authorization (C-131).
/// <list type="bullet">
/// <item>a share notification is written once per Effective command; a replayed command adds no row (PostgreSQL <c>ON CONFLICT DO NOTHING</c>);</item>
/// <item>raw BusinessDb rows hold no value, label, filename or actor; the API returns no actor (R-7);</item>
/// <item>a revoked target reads as unavailable with no detail (WP-0 Section 4.3);</item>
/// <item>the real Worker writes UploadReady and UploadRejected for the uploader;</item>
/// <item>notification ids are per user and per organization (AC-C11-09);</item>
/// <item>zero-grant member: no notifications, no access entries, and the welcome state with If-Match (AC-C11-11).</item>
/// </list>
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C11NotificationTests(StageBFixture fixture)
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(40);

    private async Task<(StageBScenario S, Guid Record)> AccusedAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return (s, await s.CreateAccusedAsync(s.Clerk));
    }

    private int BusinessCount(string sql) => int.Parse(fixture.Stack.AttackerSqlStdin(sql).Trim(), CultureInfo.InvariantCulture);

    private static async Task<HttpResult> NoticesAsync(StageBScenario s, TestUser user)
    {
        var notices = await s.Fixture.Api.GetAsync("/api/v1/me/notifications", s.Token(user));
        Assert.True(notices.IsSuccess, notices.Body);
        return notices;
    }

    [Fact]
    public async Task AShareNotificationIsWrittenOncePerCommandAndHoldsNoTextOrActor()
    {
        var (s, record) = await AccusedAsync("c11-notice-share");
        var key = "c11-share-" + Guid.NewGuid().ToString("N");
        object Body() => new { useDevelopmentStepUp = true, recipientUserId = s.Reader.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys = new[] { "given_name" } };
        var created = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), Body(), key);
        Assert.True(created.IsSuccess, created.Body);
        await s.WaitGateReadyAsync(Settle);
        var replayed = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), Body(), key);
        Assert.True(replayed.IsSuccess, replayed.Body);

        Assert.Equal(1, BusinessCount($"SELECT count(*) FROM user_notifications WHERE recipient_user_id = '{s.Reader.AuthorityUserId:D}' AND notification_kind_name = 'ShareGranted' AND target_form_record_id = '{record:D}';"));
        Assert.Equal(0, BusinessCount($"SELECT count(*) FROM user_notifications WHERE recipient_user_id = '{s.Clerk.AuthorityUserId:D}';")); // never for one's own action
        var textColumns = fixture.Stack.AttackerSqlStdin("SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_name = 'user_notifications' AND data_type IN ('text', 'character varying', 'character');").Trim();
        Assert.Equal("notification_kind_name", textColumns);
        Assert.Equal(0, BusinessCount("SELECT count(*) FROM information_schema.columns WHERE table_name = 'user_notifications' AND column_name LIKE '%actor%';"));

        var notices = await NoticesAsync(s, s.Reader);
        var item = Assert.Single(notices.Root.GetProperty("items").EnumerateArray());
        Assert.Equal(("ShareGranted", true, record.ToString("D")), (item.GetProperty("notificationKindName").GetString(), item.GetProperty("targetAvailable").GetBoolean(), item.GetProperty("formRecordId").GetString()));
        Assert.DoesNotContain(item.EnumerateObject(), p => p.Name.Contains("actor", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("grantor", StringComparison.OrdinalIgnoreCase));
        var count = await s.Fixture.Api.GetAsync("/api/v1/me/notifications/unread-count", s.Token(s.Reader));
        Assert.Equal(1, count.Root.GetProperty("unreadCount").GetInt32());

        // Revoked: the target reads as unavailable with no record or form detail.
        var share = created.Root.GetProperty("recordShareId").GetGuid();
        var revoked = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares/{share:D}/revoke?useDevelopmentStepUp=true", s.Token(s.Clerk), new { });
        Assert.True(revoked.IsSuccess, revoked.Body);
        await s.WaitGateReadyAsync(Settle);
        var after = (await NoticesAsync(s, s.Reader)).Root.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, after.Count); // ShareGranted and ShareRevoked, both now about a record the reader cannot reach
        Assert.All(after, n =>
        {
            Assert.Equal("Unavailable", n.GetProperty("notificationKindName").GetString());
            Assert.False(n.GetProperty("targetAvailable").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, n.GetProperty("formRecordId").ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, n.GetProperty("formDefinitionName").ValueKind);
        });
    }

    [Fact]
    public async Task TheWorkerNotifiesTheUploaderOfReadyAndRejectedUploadsWithoutAFilename()
    {
        var (s, record) = await AccusedAsync("c11-notice-upload");
        var clean = await s.TransferAsync(s.Clerk, record, "c11-statement.txt", "text/plain", Encoding.UTF8.GetBytes("C11 notification test statement"));
        Assert.Equal("Processed", clean.GetProperty("sessionState").GetString());
        var infected = await s.TransferAsync(s.Clerk, record, "eicar.com.txt", "text/plain", StageBScenario.Eicar());
        Assert.Equal("Rejected", infected.GetProperty("sessionState").GetString());

        var cleanSession = clean.GetProperty("uploadSessionId").GetGuid();
        var infectedSession = infected.GetProperty("uploadSessionId").GetGuid();
        Assert.Equal(1, BusinessCount($"SELECT count(*) FROM user_notifications WHERE recipient_user_id = '{s.Clerk.AuthorityUserId:D}' AND notification_kind_name = 'UploadReady' AND target_upload_session_id = '{cleanSession:D}';"));
        Assert.Equal(1, BusinessCount($"SELECT count(*) FROM user_notifications WHERE recipient_user_id = '{s.Clerk.AuthorityUserId:D}' AND notification_kind_name = 'UploadRejected' AND target_upload_session_id = '{infectedSession:D}';"));

        var body = (await NoticesAsync(s, s.Clerk)).Body;
        Assert.DoesNotContain("c11-statement", body, StringComparison.Ordinal);
        Assert.DoesNotContain("eicar", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NotificationIdsArePerUserAndPerOrganization()
    {
        var (s, record) = await AccusedAsync("c11-notice-isolation");
        var created = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk),
            new { useDevelopmentStepUp = true, recipientUserId = s.Reader.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys = new[] { "given_name" } });
        Assert.True(created.IsSuccess, created.Body);
        await s.WaitGateReadyAsync(Settle);
        var id = (await NoticesAsync(s, s.Reader)).Root.GetProperty("items")[0].GetProperty("userNotificationId").GetGuid();

        var (other, _) = await AccusedAsync("c11-notice-isolation-other");
        var otherUser = await s.Fixture.Api.PostAsync($"/api/v1/me/notifications/{id:D}/read", s.Token(s.Clerk), new { });
        var otherOrganization = await other.Fixture.Api.PostAsync($"/api/v1/me/notifications/{id:D}/dismiss", other.Token(other.Reader), new { });
        Assert.All(new[] { otherUser, otherOrganization }, r => Assert.Equal((HttpStatusCode.NotFound, "NOTIFICATION_NOT_FOUND"), (r.Status, r.ErrorCode)));
        Assert.Equal(0, BusinessCount($"SELECT count(*) FROM user_notifications WHERE user_notification_id = '{id:D}' AND (notification_read_on IS NOT NULL OR notification_dismissed_on IS NOT NULL);"));

        var read = await s.Fixture.Api.PostAsync($"/api/v1/me/notifications/{id:D}/read", s.Token(s.Reader), new { });
        Assert.Equal(HttpStatusCode.NoContent, read.Status);
        Assert.Equal(0, (await s.Fixture.Api.GetAsync("/api/v1/me/notifications/unread-count", s.Token(s.Reader))).Root.GetProperty("unreadCount").GetInt32());
    }

    [Fact]
    public async Task AZeroGrantMemberHasNoNoticesOrAccessAndKeepsTheWelcomeStateUnderIfMatch()
    {
        var s = new StageBScenario(fixture, "c11-welcome");
        await s.BootstrapAsync();
        Assert.Empty((await NoticesAsync(s, s.Reader)).Root.GetProperty("items").EnumerateArray());
        var access = await s.Fixture.Api.GetAsync("/api/v1/me/access", s.Token(s.Reader));
        Assert.Empty(access.Root.GetProperty("entries").EnumerateArray());

        var state = await s.Fixture.Api.GetAsync("/api/v1/me/ui-preferences/welcome", s.Token(s.Reader));
        Assert.True(state.IsSuccess, state.Body);
        Assert.False(state.Root.GetProperty("checklistDismissed").GetBoolean());
        var revision = state.Root.GetProperty("preferenceRevision").GetInt64();

        var missing = await s.Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/ui-preferences/welcome", s.Token(s.Reader), new { checklistDismissed = true }, null);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.Status);
        var dismissed = await s.Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/ui-preferences/welcome", s.Token(s.Reader), new { checklistDismissed = true }, null, "\"" + revision.ToString(CultureInfo.InvariantCulture) + "\"");
        Assert.True(dismissed.IsSuccess, dismissed.Body);
        Assert.True(dismissed.Root.GetProperty("checklistDismissed").GetBoolean());
        var stale = await s.Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/ui-preferences/welcome", s.Token(s.Reader), new { checklistDismissed = false }, null, "\"" + revision.ToString(CultureInfo.InvariantCulture) + "\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.Status);
        var reread = await s.Fixture.Api.GetAsync("/api/v1/me/ui-preferences/welcome", s.Token(s.Reader));
        Assert.True(reread.Root.GetProperty("checklistDismissed").GetBoolean());
    }
}
