using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C11 focused Stage B (WP-0 Section 12; C-204/C-205): access requests on the real stack (PostgreSQL ×2, SpiceDB, Vault Transit, scanner,
/// Authority, API, Worker). Runs only under an explicit release-testing authorization (C-131).
/// <list type="bullet">
/// <item>non-disclosure across the four target classes (undiscoverable, nonexistent, another organization, archived): one identical 404 body (apart
/// from correlation ids) and no row or audit event (AC-C11-02);</item>
/// <item>record-dependent validation only after discover (AC-C11-03); self-approval refused (R-2);</item>
/// <item>owner approval and Manager approval naming its parent share through the real C10 commands; step-up enforced (AC-C11-01, 06);</item>
/// <item>revocation of the approver's authority between submission and approval; idempotent approval replay; concurrent submissions and an approve
/// versus decline race leave exactly one consistent outcome (AC-C11-07);</item>
/// <item>requester history collapse after revocation and cross-organization request ids (AC-C11-04, 09).</item>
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

    private static string Key(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N");

    private static Task<HttpResult> SubmitAsync(StageBScenario s, TestUser user, Guid record, string? key = null, string role = "Reader") =>
        s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/access-requests", s.Token(user), new { requestedAccessRole = role, requestReasonCode = "AdditionalFieldsOrDocuments" }, key ?? Key("c11-submit"));

    private static Task<HttpResult> ApproveAsync(StageBScenario s, TestUser approver, Guid request, string[] fieldKeys, string? key = null, bool stepUp = true, Guid? parent = null) =>
        s.Fixture.Api.PostAsync($"/api/v1/access-requests/{request:D}/approve", s.Token(approver),
            new { recipientRole = "Reader", fieldKeys, useDevelopmentStepUp = stepUp, parentRecordShareId = parent }, key ?? Key("c11-approve"));

    private static Task<HttpResult> DeclineAsync(StageBScenario s, TestUser approver, Guid request, long revision) =>
        s.Fixture.Api.SendAsync(HttpMethod.Post, $"/api/v1/access-requests/{request:D}/decline", s.Token(approver), new { }, null, "\"" + request.ToString("D") + ":" + revision.ToString(CultureInfo.InvariantCulture) + "\"");

    private static async Task<Guid> ShareAsync(StageBScenario s, TestUser grantor, Guid record, TestUser recipient, string role, string[] fieldKeys, Guid? parent = null)
    {
        var created = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(grantor),
            new { useDevelopmentStepUp = true, recipientUserId = recipient.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = role, fieldKeys, parentRecordShareId = parent });
        Assert.True(created.IsSuccess, created.Body);
        await s.WaitGateReadyAsync(Settle);
        return created.Root.GetProperty("recordShareId").GetGuid();
    }

    private static async Task RevokeAsync(StageBScenario s, TestUser user, Guid record, Guid share)
    {
        var revoked = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares/{share:D}/revoke?useDevelopmentStepUp=true", s.Token(user), new { });
        Assert.True(revoked.IsSuccess, revoked.Body);
        await s.WaitGateReadyAsync(Settle);
    }

    private static string[] VisibleKeys(HttpResult projection) =>
        [.. projection.Root.GetProperty("record").GetProperty("values").EnumerateArray().Select(v => v.GetProperty("fieldKey").GetString()!).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>The Problem Details body without its per-request correlation and trace identifiers.</summary>
    private static string Comparable(HttpResult result)
    {
        var node = JsonNode.Parse(result.Body)!.AsObject();
        node.Remove("correlation_id");
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private int BusinessCount(string sql) => int.Parse(fixture.Stack.AttackerSqlStdin(sql).Trim(), CultureInfo.InvariantCulture);

    private string RequestStatus(Guid request) => fixture.Stack.AttackerSqlStdin($"SELECT request_status_name FROM record_access_requests WHERE record_access_request_id = '{request:D}';").Trim();

    private int ReaderShares(Guid record, TestUser reader) =>
        BusinessCount($"SELECT count(*) FROM record_shares WHERE form_record_id = '{record:D}' AND recipient_user_id = '{reader.AuthorityUserId:D}' AND share_status = 'Active';");

    // ---- non-disclosure and validation order ----

    [Fact]
    public async Task EveryUndiscoverableTargetClassIsOneIdenticalNotFoundAndLeavesNoTrace()
    {
        var (s, record) = await AccusedAsync("c11-nondisclosure");
        var archived = await s.CreateAccusedAsync(s.Clerk);
        var archive = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{archived:D}/archive", s.Token(s.Clerk),
            new { expectedContentRevision = AuthorityOracle.Head(fixture.Stack, archived).ContentRevision, expectedStatus = "Draft", reason = "C11 archived record in scope" });
        Assert.True(archive.IsSuccess, archive.Body);
        var (other, foreign) = await AccusedAsync("c11-nondisclosure-other");
        await s.WaitGateReadyAsync(Settle);

        // The Reader holds no share: the record exists but is not discoverable to them.
        var hidden = await SubmitAsync(s, s.Reader, record);
        var missing = await SubmitAsync(s, s.Reader, Guid.CreateVersion7());
        var otherOrganization = await SubmitAsync(s, s.Reader, foreign);
        var archivedRefusal = await SubmitAsync(s, s.Reader, archived);

        Assert.All(new[] { hidden, missing, otherOrganization, archivedRefusal }, r => Assert.Equal((HttpStatusCode.NotFound, "RECORD_NOT_FOUND"), (r.Status, r.ErrorCode)));
        Assert.Equal(Comparable(hidden), Comparable(missing));
        Assert.Equal(Comparable(hidden), Comparable(otherOrganization));
        Assert.Equal(Comparable(hidden), Comparable(archivedRefusal));
        Assert.Equal(0, BusinessCount($"SELECT count(*) FROM record_access_requests WHERE form_record_id IN ('{record:D}', '{archived:D}', '{foreign:D}');"));
        Assert.Equal(0, BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'ACCESS_REQUEST_SUBMITTED' AND form_record_id IN ('{record:D}', '{archived:D}', '{foreign:D}');"));
        Assert.Equal(0, BusinessCount($"SELECT count(*) FROM user_notifications WHERE recipient_user_id IN ('{s.Clerk.AuthorityUserId:D}', '{other.Clerk.AuthorityUserId:D}');"));
    }

    [Fact]
    public async Task RecordDependentChecksRunOnlyAfterDiscoverAndAnOwnerCannotApproveTheirOwnRequestPath()
    {
        var (s, record) = await AccusedAsync("c11-validation-order");
        // An invalid reason code is refused before the Authority, the same for any target.
        var invalid = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{Guid.CreateVersion7():D}/access-requests", s.Token(s.Reader), new { requestedAccessRole = "Reader", requestReasonCode = "Because" }, Key("c11-invalid"));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "REQUEST_REASON_CODE_INVALID"), (invalid.Status, invalid.ErrorCode));

        // The owner is told the request is not needed (record-dependent, after discover).
        var owner = await SubmitAsync(s, s.Clerk, record);
        Assert.Equal("ACCESS_REQUEST_NOT_NEEDED", owner.ErrorCode);

        await ShareAsync(s, s.Clerk, record, s.Reader, "Reader", ["given_name"]);
        var first = await SubmitAsync(s, s.Reader, record);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var duplicate = await SubmitAsync(s, s.Reader, record, role: "Contributor");
        Assert.Equal((HttpStatusCode.Conflict, "ACCESS_REQUEST_ALREADY_OPEN"), (duplicate.Status, duplicate.ErrorCode));

        // Self-approval (R-2): the requester cannot see their own request as an approver.
        var request = first.Root.GetProperty("recordAccessRequestId").GetGuid();
        var self = await ApproveAsync(s, s.Reader, request, ["family_name"]);
        Assert.Equal((HttpStatusCode.NotFound, "ACCESS_REQUEST_NOT_FOUND"), (self.Status, self.ErrorCode));
        var approvable = await s.Fixture.Api.GetAsync("/api/v1/access-requests/approvable", s.Token(s.Reader));
        Assert.Empty(approvable.Root.GetProperty("items").EnumerateArray());
    }

    // ---- approval through the C10 commands ----

    [Fact]
    public async Task AnOwnerApprovalGrantsThroughTheC10CommandUnderStepUpAndReplaysByKey()
    {
        var (s, record) = await AccusedAsync("c11-approve-owner");
        await ShareAsync(s, s.Clerk, record, s.Reader, "Reader", ["given_name"]);
        var submitted = await SubmitAsync(s, s.Reader, record);
        Assert.Equal(HttpStatusCode.Created, submitted.Status);
        var request = submitted.Root.GetProperty("recordAccessRequestId").GetGuid();

        // Without the step-up the C10 command is refused and nothing is granted (AC-C11-06).
        var refused = await ApproveAsync(s, s.Clerk, request, ["family_name"], stepUp: false);
        Assert.False(refused.IsSuccess, refused.Body);
        Assert.Equal("Submitted", RequestStatus(request));

        var key = Key("c11-approve");
        var approved = await ApproveAsync(s, s.Clerk, request, ["family_name"], key);
        Assert.True(approved.IsSuccess, approved.Body);
        Assert.Equal("Fulfilled", approved.Root.GetProperty("request").GetProperty("requestStatusName").GetString());
        var shareId = approved.Root.GetProperty("recordShareId").GetGuid();
        await s.WaitGateReadyAsync(Settle);

        var replay = await ApproveAsync(s, s.Clerk, request, ["family_name"], key);
        Assert.True(replay.IsSuccess, replay.Body);
        Assert.Equal(shareId, replay.Root.GetProperty("recordShareId").GetGuid());
        var otherKey = await ApproveAsync(s, s.Clerk, request, ["family_name"]);
        Assert.Equal("ACCESS_REQUEST_NOT_OPEN", otherKey.ErrorCode);

        var projection = await s.WaitProjectionAsync(s.Reader, record);
        Assert.Contains("family_name", VisibleKeys(projection));
        Assert.Equal(1, BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'ACCESS_REQUEST_FULFILLED' AND target_entity_id = '{request:D}';"));
        Assert.Equal(1, BusinessCount($"SELECT count(*) FROM record_shares WHERE record_share_id = '{shareId:D}' AND recipient_user_id = '{s.Reader.AuthorityUserId:D}';"));
    }

    [Fact]
    public async Task AManagerApprovesWithinItsParentShareAndLosesTheRequestWhenItsShareIsRevoked()
    {
        var (s, record) = await AccusedAsync("c11-approve-manager");
        var manager = s.DesignerOnly;
        var managerShare = await ShareAsync(s, s.Clerk, record, manager, "Manager", ["given_name", "family_name"]);
        await ShareAsync(s, s.Clerk, record, s.Reader, "Reader", ["given_name"]);

        var first = await SubmitAsync(s, s.Reader, record);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var request = first.Root.GetProperty("recordAccessRequestId").GetGuid();
        var listed = await s.Fixture.Api.GetAsync("/api/v1/access-requests/approvable", s.Token(manager));
        Assert.Contains(listed.Root.GetProperty("items").EnumerateArray(), i => i.GetProperty("recordAccessRequestId").GetGuid() == request);

        var approved = await ApproveAsync(s, manager, request, ["family_name"], parent: managerShare);
        Assert.True(approved.IsSuccess, approved.Body);
        await s.WaitGateReadyAsync(Settle);
        Assert.Contains("family_name", VisibleKeys(await s.WaitProjectionAsync(s.Reader, record)));

        // A second request; then the manager's own share is revoked before it decides: the request is no longer the manager's to see.
        var second = await s.CreateAccusedAsync(s.Clerk);
        var secondManager = await ShareAsync(s, s.Clerk, second, manager, "Manager", ["given_name"]);
        await ShareAsync(s, s.Clerk, second, s.Reader, "Reader", ["given_name"]);
        var pending = await SubmitAsync(s, s.Reader, second);
        Assert.Equal(HttpStatusCode.Created, pending.Status);
        await RevokeAsync(s, s.Clerk, second, secondManager);
        var afterRevoke = await ApproveAsync(s, manager, pending.Root.GetProperty("recordAccessRequestId").GetGuid(), ["given_name"], parent: secondManager);
        Assert.Equal((HttpStatusCode.NotFound, "ACCESS_REQUEST_NOT_FOUND"), (afterRevoke.Status, afterRevoke.ErrorCode));
    }

    // ---- races on PostgreSQL ----

    [Fact]
    public async Task ConcurrentSubmissionsLeaveOneOpenRequestAndAnApproveDeclineRaceOneConsistentOutcome()
    {
        var (s, record) = await AccusedAsync("c11-races");
        await ShareAsync(s, s.Clerk, record, s.Reader, "Reader", ["given_name"]);

        // Different keys at once: exactly one Created, the others ALREADY_OPEN (the one-open-request index), never a 5xx.
        var submissions = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SubmitAsync(s, s.Reader, record)));
        Assert.Single(submissions, r => r.Status == HttpStatusCode.Created);
        Assert.All(submissions.Where(r => r.Status != HttpStatusCode.Created), r => Assert.Equal((HttpStatusCode.Conflict, "ACCESS_REQUEST_ALREADY_OPEN"), (r.Status, r.ErrorCode)));
        Assert.Equal(1, BusinessCount($"SELECT count(*) FROM record_access_requests WHERE form_record_id = '{record:D}' AND request_status_name = 'Submitted';"));

        // The same key at once: one request, the same id for every caller.
        var second = await s.CreateAccusedAsync(s.Clerk);
        await ShareAsync(s, s.Clerk, second, s.Reader, "Reader", ["given_name"]);
        var key = Key("c11-same-key");
        var sameKey = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => SubmitAsync(s, s.Reader, second, key)));
        Assert.All(sameKey, r => Assert.True(r.IsSuccess, r.Body));
        Assert.Single(sameKey.Select(r => r.Root.GetProperty("recordAccessRequestId").GetGuid()).Distinct());

        // Approve and decline at once: one terminal state, and the share exists exactly when the request is Fulfilled.
        var request = submissions.Single(r => r.Status == HttpStatusCode.Created).Root.GetProperty("recordAccessRequestId").GetGuid();
        var sharesBefore = ReaderShares(record, s.Reader);
        var approve = ApproveAsync(s, s.Clerk, request, ["family_name"]);
        var decline = DeclineAsync(s, s.Clerk, request, 1);
        var outcomes = await Task.WhenAll(approve, decline);
        await s.WaitGateReadyAsync(Settle);
        var status = RequestStatus(request);
        Assert.Contains(status, new[] { "Fulfilled", "Declined" });
        Assert.Single(outcomes, r => r.IsSuccess);
        Assert.Equal(status == "Fulfilled" ? sharesBefore + 1 : sharesBefore, ReaderShares(record, s.Reader));
        Assert.Equal(status == "Fulfilled" ? 1 : 0, BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'ACCESS_REQUEST_FULFILLED' AND target_entity_id = '{request:D}';"));
    }

    [Fact]
    public async Task ConcurrentApprovalsWithTheSameOrDifferentKeysGrantExactlyOnce()
    {
        var (s, record) = await AccusedAsync("c11-concurrent-approvals");
        await ShareAsync(s, s.Clerk, record, s.Reader, "Reader", ["given_name"]);

        // The same key three times at once (a double submission): one grant, every caller sees the same share (review C11-R5, advisory lock).
        var first = await SubmitAsync(s, s.Reader, record);
        var request = first.Root.GetProperty("recordAccessRequestId").GetGuid();
        var key = Key("c11-double");
        var sameKey = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ApproveAsync(s, s.Clerk, request, ["family_name"], key)));
        Assert.All(sameKey, r => Assert.True(r.IsSuccess, r.Body));
        Assert.Single(sameKey.Select(r => r.Root.GetProperty("recordShareId").GetGuid()).Distinct());
        await s.WaitGateReadyAsync(Settle);
        Assert.Equal("Fulfilled", RequestStatus(request));
        Assert.Equal(1, BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'ACCESS_REQUEST_FULFILLED' AND target_entity_id = '{request:D}';"));

        // Different keys at once on a new request: exactly one grant; the others are refused without a share.
        var second = await SubmitAsync(s, s.Reader, record);
        Assert.Equal(HttpStatusCode.Created, second.Status);
        var secondRequest = second.Root.GetProperty("recordAccessRequestId").GetGuid();
        var before = ReaderShares(record, s.Reader);
        var differentKeys = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ApproveAsync(s, s.Clerk, secondRequest, ["family_name"])));
        await s.WaitGateReadyAsync(Settle);
        Assert.Single(differentKeys, r => r.IsSuccess);
        Assert.All(differentKeys.Where(r => !r.IsSuccess), r => Assert.Contains(r.ErrorCode, new[] { "ACCESS_REQUEST_NOT_OPEN", "ACCESS_REQUEST_APPROVAL_PENDING" }));
        Assert.Equal(before + 1, ReaderShares(record, s.Reader));
        Assert.Equal("Fulfilled", RequestStatus(secondRequest));
    }

    // ---- requester history and cross-organization ids ----

    [Fact]
    public async Task AfterRevocationTheRequestersHistoryIsCollapsedAndRequestIdsStayInTheirOrganization()
    {
        var (s, record) = await AccusedAsync("c11-collapse");
        var share = await ShareAsync(s, s.Clerk, record, s.Reader, "Reader", ["given_name"]);
        var submitted = await SubmitAsync(s, s.Reader, record);
        Assert.Equal(HttpStatusCode.Created, submitted.Status);
        var request = submitted.Root.GetProperty("recordAccessRequestId").GetGuid();

        var (other, _) = await AccusedAsync("c11-collapse-other");
        var crossDetail = await other.Fixture.Api.GetAsync($"/api/v1/access-requests/{request:D}", other.Token(other.Clerk));
        var crossDecline = await DeclineAsync(other, other.Clerk, request, 1);
        Assert.All(new[] { crossDetail, crossDecline }, r => Assert.Equal((HttpStatusCode.NotFound, "ACCESS_REQUEST_NOT_FOUND"), (r.Status, r.ErrorCode)));

        await RevokeAsync(s, s.Clerk, record, share);
        var mine = await s.Fixture.Api.GetAsync("/api/v1/me/access-requests", s.Token(s.Reader));
        Assert.True(mine.IsSuccess, mine.Body);
        var item = Assert.Single(mine.Root.GetProperty("items").EnumerateArray());
        Assert.False(item.GetProperty("targetAvailable").GetBoolean());
        Assert.Equal("Closed", item.GetProperty("requestStatusName").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("formRecordId").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("requestResolvedOn").ValueKind);
        var cancel = await s.Fixture.Api.SendAsync(HttpMethod.Post, $"/api/v1/access-requests/{request:D}/cancel", s.Token(s.Reader), new { }, null, "\"" + request.ToString("D") + ":1\"");
        Assert.Equal((HttpStatusCode.Conflict, "ACCESS_REQUEST_NOT_OPEN"), (cancel.Status, cancel.ErrorCode));
    }
}
