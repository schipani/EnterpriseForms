using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C11 focused Stage B (WP-0 Section 12; C-204), PREPARED, NOT RUN: Stage B executes only under a separate release-testing authorization
/// (C-131). On the real stack (PostgreSQL ×2, SpiceDB, Vault Transit, scanner, Authority, API):
/// <list type="bullet">
/// <item>non-disclosure: a submission for an undiscoverable record, a nonexistent id and an archived record is the same 404 body (apart from the
/// correlation id) and leaves no row, notification or audit event in BusinessDb (AC-C11-02);</item>
/// <item>owner approval through the real C10 CreateShare command: the requester then reads the granted field, the request is Fulfilled and the
/// requester has a ShareGranted notification with no text stored (AC-C11-01, 08);</item>
/// <item>approval without the development step-up is refused and grants nothing (AC-C11-06);</item>
/// <item>after revocation the requester's history collapses to "Closed" with no record id (AC-C11-04).</item>
/// </list>
/// Every human share command carries the development step-up (G27) unless a test asserts its absence.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C11AccessRequestTests(StageBFixture fixture)
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(40);

    private async Task<(StageBScenario S, Guid Record)> AccusedAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return (s, await s.CreateAccusedAsync(s.Clerk));
    }

    private static Task<HttpResult> SubmitAsync(StageBScenario s, TestUser user, Guid record, string key) =>
        s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/access-requests", s.Token(user), new { requestedAccessRole = "Reader", requestReasonCode = "AdditionalFieldsOrDocuments" }, key);

    private static async Task<Guid> ShareAsync(StageBScenario s, Guid record, TestUser recipient, string[] fieldKeys)
    {
        var created = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk),
            new { useDevelopmentStepUp = true, recipientUserId = recipient.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys });
        Assert.True(created.IsSuccess, created.Body);
        await s.WaitGateReadyAsync(Settle);
        return created.Root.GetProperty("recordShareId").GetGuid();
    }

    /// <summary>The Problem Details body without its per-request correlation and trace identifiers.</summary>
    private static string Comparable(HttpResult result)
    {
        var node = JsonNode.Parse(result.Body)!.AsObject();
        node.Remove("correlation_id");
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private int BusinessCount(string sql) => int.Parse(fixture.Stack.AttackerSql(sql).Trim(), CultureInfo.InvariantCulture);

    [Fact]
    public async Task ASubmissionForAnyUndiscoverableTargetIsOneIdenticalNotFoundAndLeavesNoTrace()
    {
        var (s, record) = await AccusedAsync("c11-nondisclosure");
        var archived = await s.CreateAccusedAsync(s.Clerk);
        var archive = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{archived:D}/archive", s.Token(s.Clerk), new { expectedContentRevision = AuthorityOracle.Head(fixture.Stack, archived).ContentRevision, expectedStatus = "Draft", reason = "C11 archived record in scope" });
        Assert.True(archive.IsSuccess, archive.Body);
        await s.WaitGateReadyAsync(Settle);

        // The Reader holds no share: the record exists but is not discoverable to them.
        var hidden = await SubmitAsync(s, s.Reader, record, "c11-hidden-" + Guid.NewGuid().ToString("N"));
        var missing = await SubmitAsync(s, s.Reader, Guid.CreateVersion7(), "c11-missing-" + Guid.NewGuid().ToString("N"));
        var archivedRefusal = await SubmitAsync(s, s.Reader, archived, "c11-archived-" + Guid.NewGuid().ToString("N"));

        Assert.All(new[] { hidden, missing, archivedRefusal }, r => Assert.Equal((HttpStatusCode.NotFound, "RECORD_NOT_FOUND"), (r.Status, r.ErrorCode)));
        Assert.Equal(Comparable(hidden), Comparable(missing));
        Assert.Equal(Comparable(hidden), Comparable(archivedRefusal));
        Assert.Equal(0, BusinessCount($"SELECT count(*) FROM record_access_requests WHERE form_record_id IN ('{record:D}', '{archived:D}');"));
        Assert.Equal(0, BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'ACCESS_REQUEST_SUBMITTED' AND form_record_id IN ('{record:D}', '{archived:D}');"));
    }

    [Fact]
    public async Task AnOwnerApprovalGrantsThroughTheC10CommandAndTheRequesterIsNotifiedWithoutText()
    {
        var (s, record) = await AccusedAsync("c11-approve");
        await ShareAsync(s, record, s.Reader, ["given_name"]);
        var submitted = await SubmitAsync(s, s.Reader, record, "c11-submit-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, submitted.Status);
        var requestId = submitted.Root.GetProperty("recordAccessRequestId").GetGuid();

        // Without the step-up the C10 command is refused and nothing is granted (AC-C11-06).
        var refused = await s.Fixture.Api.PostAsync($"/api/v1/access-requests/{requestId:D}/approve", s.Token(s.Clerk), new { recipientRole = "Reader", fieldKeys = new[] { "family_name" } });
        Assert.False(refused.IsSuccess, refused.Body);

        var approved = await s.Fixture.Api.PostAsync($"/api/v1/access-requests/{requestId:D}/approve", s.Token(s.Clerk), new { recipientRole = "Reader", fieldKeys = new[] { "family_name" }, useDevelopmentStepUp = true });
        Assert.True(approved.IsSuccess, approved.Body);
        Assert.Equal("Fulfilled", approved.Root.GetProperty("request").GetProperty("requestStatusName").GetString());
        await s.WaitGateReadyAsync(Settle);

        var projection = await s.Fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/projection", s.Token(s.Reader));
        Assert.True(projection.IsSuccess, projection.Body);
        Assert.Contains(projection.Root.GetProperty("record").GetProperty("values").EnumerateArray(), v => v.GetProperty("fieldKey").GetString() == "family_name");

        var notices = await s.Fixture.Api.GetAsync("/api/v1/me/notifications", s.Token(s.Reader));
        Assert.True(notices.IsSuccess, notices.Body);
        Assert.Contains(notices.Root.GetProperty("items").EnumerateArray(), n => n.GetProperty("notificationKindName").GetString() == "ShareGranted" && n.GetProperty("formRecordId").GetString() == record.ToString("D"));
        // The table has no text column apart from the bounded kind code (WP-0 Section 3.2, R-7).
        var textColumns = fixture.Stack.AttackerSql("SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_name = 'user_notifications' AND data_type IN ('text', 'character varying', 'character');").Trim();
        Assert.Equal("notification_kind_name", textColumns);
    }

    [Fact]
    public async Task AfterRevocationTheRequestersHistoryIsCollapsed()
    {
        var (s, record) = await AccusedAsync("c11-collapse");
        var share = await ShareAsync(s, record, s.Reader, ["given_name"]);
        var submitted = await SubmitAsync(s, s.Reader, record, "c11-submit-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, submitted.Status);

        var revoked = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares/{share:D}/revoke?useDevelopmentStepUp=true", s.Token(s.Clerk), new { });
        Assert.True(revoked.IsSuccess, revoked.Body);
        await s.WaitGateReadyAsync(Settle);

        var mine = await s.Fixture.Api.GetAsync("/api/v1/me/access-requests", s.Token(s.Reader));
        Assert.True(mine.IsSuccess, mine.Body);
        var item = Assert.Single(mine.Root.GetProperty("items").EnumerateArray());
        Assert.False(item.GetProperty("targetAvailable").GetBoolean());
        Assert.Equal("Closed", item.GetProperty("requestStatusName").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("formRecordId").ValueKind);
    }
}
