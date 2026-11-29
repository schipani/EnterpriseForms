using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportAuditAndDuplicateTests; AC-C13-10, -18): every IMPORT_* event without values, importJobId
/// on RECORD_CREATED, notifications to the importer only, duplicate collisions with an explicit choice, re-upload flagging. Prepared, not
/// executed (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportAuditAndDuplicateTests(StageBFixture fixture)
{
    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    [Fact]
    public async Task EveryLifecycleEventIsAuditedWithoutValuesAndRecordCreationsCarryTheImportJob()
    {
        var (h, session) = await WorkspaceAsync("c13-audit-events");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Katherine", "Johnson", "open"), ("Dorothy", "Vaughan", "open")), C13ImportHarness.AccusedCsvMapping());
        var org = s.OrganizationId.ToString("D");
        foreach (var action in new[] { "IMPORT_SUBMITTED", "IMPORT_SOURCE_UPLOADED", "IMPORT_DRY_RUN_COMPLETED", "IMPORT_APPROVED", "IMPORT_COMPLETED" })
        {
            Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{org}' AND event_action = '{action}';") >= 1, action);
        }

        Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{org}' AND event_action = 'RECORD_CREATED' AND event_metadata_json->>'importJobId' = '{job:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{org}' AND event_action LIKE 'IMPORT_%' AND (event_metadata_json::text LIKE '%Katherine%' OR event_description LIKE '%Katherine%');"));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{org}' AND notification_kind_name = 'ImportCompleted' AND target_import_job_id = '{job:D}' AND recipient_user_id = '{s.Clerk.AuthorityUserId:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{org}' AND target_import_job_id IS NOT NULL AND recipient_user_id <> '{s.Clerk.AuthorityUserId:D}';"));
    }

    [Fact]
    public async Task DuplicatesNeedAnExplicitChoiceAndAReUploadIsFlagged()
    {
        var (h, session) = await WorkspaceAsync("c13-audit-duplicates");
        using var _ = h;
        var s = h.Scenario;
        var source = C13ImportHarness.AccusedCsv(("Mary", "Jackson", "open"), ("Mary", "Jackson", "open"));
        var csv = System.Text.Encoding.UTF8.GetString(source).Replace("K2", "K1", StringComparison.Ordinal);
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, System.Text.Encoding.UTF8.GetBytes(csv), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal("ReviewRequired", dryRun.Root.GetProperty("importJobState").GetString());
        Assert.Equal("IMPORT_DUPLICATES_UNRESOLVED", (await h.ApproveAsync(s.Clerk, session, job)).ErrorCode);
        var group = dryRun.Root.GetProperty("collisionGroups")[0].GetProperty("collisionGroup").GetInt32();
        var resolved = await h.SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/duplicates", s.Clerk, session, new { choices = new[] { new { collisionGroup = group, choice = "ImportAsNew" } } });
        Assert.True(resolved.IsSuccess, resolved.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_DUPLICATES_RESOLVED';") >= 1);

        var (_, reupload) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, System.Text.Encoding.UTF8.GetBytes(csv), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(reupload.IsSuccess, reupload.Body);
        Assert.Contains(reupload.Root.GetProperty("collisionGroups").EnumerateArray(), g => g.GetProperty("collisionKind").GetString() is "SourceReupload" or "Ledger");
    }
}
