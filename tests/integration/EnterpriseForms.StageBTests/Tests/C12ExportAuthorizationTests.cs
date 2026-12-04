using System.Net;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §12, AC-C12-01/02/06/08/09/14/17): export authorization on the real stack. Runs only under an explicit
/// release-testing authorization (C-131); first executed in the focused C12 Stage B of C-211.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportAuthorizationTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, Guid Record)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return (new C12ExportHarness(s), await s.CreateAccusedAsync(s.Clerk));
    }

    [Fact]
    public async Task WithoutExportRecordsTheRequestIsRefusedAndAnUnavailableIntentIsRefused()
    {
        var (h, _) = await WorkspaceAsync("c12-auth-permission");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var refused = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.Equal(403, (int)refused.Status);
        Assert.Equal("EXPORT_PERMISSION_REQUIRED", refused.ErrorCode);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_jobs WHERE tenant_id = '{s.OrganizationId:D}' AND authority_export_authorization_id IS NOT NULL;"));

        var intent = await h.SendAsync(HttpMethod.Post, "/api/v1/exports/preview", s.Clerk, session,
            new { exportIntent = "FullTenantAuthorized", exportFormat = "JsonArchive", scopeKind = "Form", formDefinitionId = s.AccusedFormId, documentsIncluded = false, relatedRecordsIncluded = false, presentationIanaTimeZoneId = "Etc/UTC" });
        // Phase C17 (OD-AI-15, PB13-12): a governance intent without a data-governance grant is refused.
        Assert.Equal("DATA_GOVERNANCE_GRANT_REQUIRED", intent.ErrorCode);
    }

    [Fact]
    public async Task AnOrganizationOwnerWithoutReadGetsNothingAndAnExplicitListWithOneInaccessibleIdIsOneAnswer()
    {
        var (h, record) = await WorkspaceAsync("c12-auth-owner");
        var s = h.Scenario;
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk, s.Reader);
        var readerSession = await h.SessionAsync(s.Reader);
        var answers = new List<(int, string?)>();
        foreach (var ids in new[] { new[] { record }, new[] { Guid.CreateVersion7() } })
        {
            var refused = await h.SubmitAsync(s.Reader, readerSession, C12ExportHarness.Scope(Guid.Empty, records: ids));
            answers.Add(((int)refused.Status, refused.ErrorCode));
        }

        Assert.All(answers, a => Assert.Equal((404, "EXPORT_SCOPE_NOT_AVAILABLE"), a));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'EXPORT_REFUSED';") >= 2);
    }

    [Fact]
    public async Task APartialShareExportsExactlyTheSharedFieldsAndAnotherOrganizationsJobIsNotFound()
    {
        var (h, record) = await WorkspaceAsync("c12-auth-partial");
        var s = h.Scenario;
        var shared = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), new { useDevelopmentStepUp = true, recipientUserId = s.Reader.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys = new[] { "given_name" } });
        Assert.True(shared.IsSuccess, shared.Body);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        var session = await h.SessionAsync(s.Reader);
        var preview = await h.SendAsync(HttpMethod.Post, "/api/v1/exports/preview", s.Reader, session,
            new { exportIntent = "AuthorizedProjection", exportFormat = "JsonArchive", scopeKind = "RecordList", formRecordIds = new[] { record }, documentsIncluded = false, relatedRecordsIncluded = false, presentationIanaTimeZoneId = "Etc/UTC" });
        Assert.True(preview.IsSuccess, preview.Body);
        var fields = preview.Root.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("fieldDefinitionId").GetGuid()).ToList();
        Assert.Equal([s.AccusedFields["given_name"]], fields);

        var job = await h.ReadyExportAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var other = new StageBScenario(fixture, "c12-auth-other-org");
        await other.BootstrapAsync();
        var foreign = await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", other.Clerk, null, null);
        Assert.Equal(404, (int)foreign.Status);
    }

    [Fact]
    public async Task SubmissionAndDownloadAuthorizationNeedStepUpAndExportDoesNotAdvanceTheAuthorizationRevision()
    {
        var (h, _) = await WorkspaceAsync("c12-auth-stepup");
        var s = h.Scenario;
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var gate = await s.WaitGateReadyAsync();
        var before = gate.GetProperty("authorization_revision").GetInt64();
        var session = await h.SessionAsync(s.Clerk);
        var noStepUp = await h.SendAsync(HttpMethod.Post, "/api/v1/exports", s.Clerk, session,
            new { exportIntent = "AuthorizedProjection", exportFormat = "JsonArchive", scopeKind = "Form", formDefinitionId = s.AccusedFormId, documentsIncluded = false, relatedRecordsIncluded = false, presentationIanaTimeZoneId = "Etc/UTC", useDevelopmentStepUp = false }, "c12-" + Guid.NewGuid().ToString("N"));
        Assert.Equal("STEP_UP_REQUIRED", noStepUp.ErrorCode);
        await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.Equal(before, (await s.WaitGateReadyAsync()).GetProperty("authorization_revision").GetInt64());
    }

    // ---- C-211 focused Stage B additions (WP-0 §3.3, §3.4, §12; AC-C12-01/02/03/06/17) ----

    private static HashSet<Guid> Children(JsonElement record) => [.. record.GetProperty("childFormRecordIds").EnumerateArray().Select(c => c.GetGuid())];

    private static List<Guid> RecordIds(JsonElement manifest) => [.. manifest.GetProperty("records").EnumerateArray().Select(r => r.GetProperty("formRecordId").GetGuid())];

    [Fact]
    public async Task ChildrenComeOnlyFromAuthorityParentEdgesAndAChildTheCallerCannotDiscoverIsAbsent()
    {
        var (h, parent) = await WorkspaceAsync("c12-auth-children");
        var s = h.Scenario;
        var first = await s.CreateAddressAsync(s.Clerk, parent, "1 Export Way");
        var second = await s.CreateAddressAsync(s.Clerk, parent, "2 Export Way");
        var unrelated = await s.CreateAccusedAsync(s.Clerk);
        var unrelatedChild = await s.CreateAddressAsync(s.Clerk, unrelated, "9 Elsewhere");

        // A full reader with export_records on both forms: the archive holds the parent and exactly its two Authority children.
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantExporterAsync(s.AddressFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, related: true, records: [parent]));
        var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
        Assert.Equal(new HashSet<Guid> { first, second }, Children(C12ExportHarness.JsonOf(entries[$"records/{parent:D}.json"])));
        Assert.True(entries.ContainsKey($"records/{first:D}.json") && entries.ContainsKey($"records/{second:D}.json"));
        Assert.False(entries.ContainsKey($"records/{unrelatedChild:D}.json"));
        Assert.False(entries.ContainsKey($"records/{unrelated:D}.json"));
        var manifest = C12ExportHarness.JsonOf(entries["manifest.json"]);
        Assert.Equal(new HashSet<Guid> { parent, first, second }, RecordIds(manifest).ToHashSet());
        Assert.Equal(new HashSet<Guid> { first, second }, Children(manifest.GetProperty("records").EnumerateArray().Single(r => r.GetProperty("formRecordId").GetGuid() == parent)));

        // A share of the parent confers nothing on its children (§2.3A): the Reader's archive has the parent and no child, and no child link.
        await h.ShareAsync(parent, s.Reader, ["given_name"]);
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        await h.GrantExporterAsync(s.AddressFormId, s.Reader);
        var readerSession = await h.SessionAsync(s.Reader);
        var readerJob = await h.ReadyExportAsync(s.Reader, readerSession, C12ExportHarness.Scope(Guid.Empty, related: true, records: [parent]));
        var readerEntries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Reader, readerSession, readerJob));
        Assert.Empty(Children(C12ExportHarness.JsonOf(readerEntries[$"records/{parent:D}.json"])));
        Assert.DoesNotContain(readerEntries.Keys, k => k.Contains(first.ToString("D"), StringComparison.Ordinal) || k.Contains(second.ToString("D"), StringComparison.Ordinal));
        Assert.Equal([parent], RecordIds(C12ExportHarness.JsonOf(readerEntries["manifest.json"])));
    }

    [Fact]
    public async Task AChildFormWithoutExportRecordsRefusesTheRelatedExport()
    {
        var (h, parent) = await WorkspaceAsync("c12-auth-childform");
        var s = h.Scenario;
        await s.CreateAddressAsync(s.Clerk, parent, "3 Export Way");
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk); // not on AccusedAddress
        var session = await h.SessionAsync(s.Clerk);
        var related = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, related: true, records: [parent]));
        Assert.Equal((403, "EXPORT_PERMISSION_REQUIRED"), ((int)related.Status, related.ErrorCode));
        var preview = await h.SendAsync(HttpMethod.Post, "/api/v1/exports/preview", s.Clerk, session,
            new { exportIntent = "AuthorizedProjection", exportFormat = "JsonArchive", scopeKind = "RecordList", formRecordIds = new[] { parent }, documentsIncluded = false, relatedRecordsIncluded = true, presentationIanaTimeZoneId = "Etc/UTC" });
        Assert.Equal("EXPORT_PERMISSION_REQUIRED", preview.ErrorCode);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_jobs WHERE tenant_id = '{s.OrganizationId:D}' AND authority_export_authorization_id IS NOT NULL;"));

        // Without related records the same caller may export the parent alone.
        await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [parent]));
    }

    [Fact]
    public async Task SelfGrantIsRefusedATeamSubjectIsRejectedAndTeamMembershipConfersNoExport()
    {
        var (h, record) = await WorkspaceAsync("c12-auth-selfgrant");
        var s = h.Scenario;
        var self = await s.Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{s.AccusedFormId:D}/record-exporters", s.Token(s.Administrator),
            new { grantUserIds = new[] { s.Administrator.AuthorityUserId }, revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.Equal((HttpStatusCode.Forbidden, "EXPORT_SELF_GRANT_REFUSED"), (self.Status, self.ErrorCode));

        // C12 grants users only (OD-C12-3 A): a team id is not a user subject.
        var team = await h.CreateTeamAsync(s.Reader);
        var teamGrant = await s.Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{s.AccusedFormId:D}/record-exporters", s.Token(s.Administrator),
            new { grantUserIds = new[] { team }, revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.False(teamGrant.IsSuccess, teamGrant.Body);
        Assert.InRange((int)teamGrant.Status, 400, 499);
        var listed = await s.Fixture.Api.GetAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}/record-exporters", s.Token(s.Administrator));
        Assert.True(listed.IsSuccess, listed.Body);
        Assert.DoesNotContain(team.ToString("D"), listed.Body, StringComparison.OrdinalIgnoreCase);

        // An Organization Owner adding a member to a team changes nothing about export: the team member who can read still cannot export.
        await h.ShareAsync(record, s.Reader, ["given_name"], team: team);
        var readerSession = await h.SessionAsync(s.Reader);
        var refused = await h.SubmitAsync(s.Reader, readerSession, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        Assert.Equal((403, "EXPORT_PERMISSION_REQUIRED"), ((int)refused.Status, refused.ErrorCode));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'EXPORT_REFUSED';") >= 1);
    }

    [Fact]
    public async Task ReadingARecordConfersNoExport()
    {
        var (h, record) = await WorkspaceAsync("c12-auth-readonly");
        var s = h.Scenario;
        await h.ShareAsync(record, s.Reader, ["given_name", "family_name"]);
        Assert.True((await s.WaitProjectionAsync(s.Reader, record)).IsSuccess);
        var session = await h.SessionAsync(s.Reader);
        var preview = await h.SendAsync(HttpMethod.Post, "/api/v1/exports/preview", s.Reader, session,
            new { exportIntent = "AuthorizedProjection", exportFormat = "JsonArchive", scopeKind = "RecordList", formRecordIds = new[] { record }, documentsIncluded = false, relatedRecordsIncluded = false, presentationIanaTimeZoneId = "Etc/UTC" });
        Assert.Equal((403, "EXPORT_PERMISSION_REQUIRED"), ((int)preview.Status, preview.ErrorCode));
        foreach (var format in new[] { "JsonArchive", "Csv" })
        {
            var refused = await h.SubmitAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, format: format, records: [record]));
            Assert.Equal((403, "EXPORT_PERMISSION_REQUIRED"), ((int)refused.Status, refused.ErrorCode));
        }

        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_jobs WHERE tenant_id = '{s.OrganizationId:D}' AND authority_export_authorization_id IS NOT NULL;"));
    }

    [Fact]
    public async Task AnotherOrganizationsUserAndAnotherUserOfTheSameOrganizationGetOneNotFoundForEveryOperation()
    {
        var (h, _) = await WorkspaceAsync("c12-auth-foreign");
        var s = h.Scenario;
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var authorization = await h.AuthorizeDownloadAsync(s.Clerk, session, job);

        var other = new StageBScenario(fixture, "c12-auth-foreign-other");
        await other.BootstrapAsync();
        using var oh = new C12ExportHarness(other);
        var callers = new (C12ExportHarness Harness, TestUser User, string Session)[]
        {
            (oh, other.Clerk, await oh.SessionAsync(other.Clerk)),
            (h, s.Designer, await h.SessionAsync(s.Designer)),
            (h, s.Reader, await h.SessionAsync(s.Reader)),
        };
        var stale = "\"" + job.ToString("D") + ":1\"";
        foreach (var (harness, user, callerSession) in callers)
        {
            var answers = new List<(int, string?)>
            {
                Answer(await harness.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", user, callerSession, null)),
                Answer(await harness.AdvanceAsync(user, callerSession, job)),
                Answer(await harness.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/cancel", user, callerSession, null, ifMatch: stale)),
                Answer(await harness.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/retry", user, callerSession, null, ifMatch: stale)),
                Answer(await harness.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", user, callerSession, new { useDevelopmentStepUp = true })),
                Answer(await harness.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}/manifest-signature", user, callerSession, null)),
            };
            var content = await harness.DownloadAsync(user, callerSession, job, authorization);
            Assert.All(answers, a => Assert.Equal((404, "EXPORT_NOT_FOUND"), a));
            Assert.Equal(404, content.Status);
            var mine = await harness.SendAsync(HttpMethod.Get, "/api/v1/me/export-jobs", user, callerSession, null);
            Assert.True(mine.IsSuccess, mine.Body);
            Assert.DoesNotContain(job.ToString("D"), mine.Body, StringComparison.OrdinalIgnoreCase);
        }

        // The requester's authorization is still usable: the foreign attempts consumed nothing.
        Assert.Equal(200, (await h.DownloadAsync(s.Clerk, session, job, authorization)).Status);
    }

    private static (int, string?) Answer(HttpResult result) => ((int)result.Status, result.ErrorCode);

    [Fact]
    public async Task AFullReadersArchiveHoldsEveryReadableValueOfTheVerifiedReadNothingSilentlyOmitted()
    {
        var (h, record) = await WorkspaceAsync("c12-auth-complete");
        var s = h.Scenario;
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
        var exported = C12ExportHarness.JsonOf(entries[$"records/{record:D}.json"]);
        Assert.Equal("Complete", exported.GetProperty("projection").GetString());

        var read = (await s.WaitProjectionAsync(s.Clerk, record)).Root.GetProperty("record").GetProperty("values").EnumerateArray().ToList();
        var values = exported.GetProperty("values").EnumerateArray().ToList();
        Assert.Equal(read.Select(v => v.GetProperty("fieldDefinitionId").GetGuid()).Order().ToList(), values.Select(v => v.GetProperty("fieldDefinitionId").GetGuid()).Order().ToList());
        Assert.Equal(read.Select(v => v.GetProperty("fieldValueItemId").GetGuid()).Order().ToList(), values.Select(v => v.GetProperty("itemId").GetGuid()).Order().ToList());
        foreach (var key in new[] { "given_name", "family_name" })
        {
            var field = s.AccusedFields[key];
            Assert.Equal(read.Single(v => v.GetProperty("fieldDefinitionId").GetGuid() == field).GetProperty("stringValue").GetString(),
                values.Single(v => v.GetProperty("fieldDefinitionId").GetGuid() == field).GetProperty("value").GetString());
        }

        // The manifest lists exactly the same item identities, with the accepted Merkle root and leaf count of the complete projection.
        var listed = C12ExportHarness.JsonOf(entries["manifest.json"]).GetProperty("records").EnumerateArray().Single();
        Assert.Equal(values.Select(v => v.GetProperty("itemId").GetGuid()).Order().ToList(), listed.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("itemId").GetGuid()).Order().ToList());
        Assert.Equal(JsonValueKind.String, listed.GetProperty("merkleRoot").ValueKind);
        Assert.True(listed.GetProperty("leafCount").GetInt64() >= values.Count);
    }
}
