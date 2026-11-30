using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportAuditAndDuplicateTests; AC-C13-10, -11, -18, -20): every IMPORT_* event without values, importJobId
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

        // Owner decision 2026-11-29 item 4: both rows imported as new carry the same stored MAC (one key), the ledger is still empty.
        Assert.Equal(2, h.RowsWithLedgerMac(job));
        Assert.Equal(1, h.BusinessCount($"SELECT count(DISTINCT source_key_mac_hex) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}';"));
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(job));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_DUPLICATES_RESOLVED';") >= 1);

        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{s.OrganizationId:D}' AND notification_kind_name = 'ImportReviewRequired' AND target_import_job_id = '{job:D}' AND recipient_user_id = '{s.Clerk.AuthorityUserId:D}';"));
        Assert.Equal(2, h.AccusedRecordCount());
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = 'RecordKey';")); // one key, one entry (unique per MAC)
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = 'SourceDigest';"));

        // Re-uploading the same file is flagged (the keyed source digest and the ledger), never merged; excluding every collision leaves nothing.
        var (reuploadJob, reupload) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, System.Text.Encoding.UTF8.GetBytes(csv), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(reupload.IsSuccess, reupload.Body);
        Assert.Equal("ReviewRequired", reupload.Root.GetProperty("importJobState").GetString());
        var kinds = reupload.Root.GetProperty("collisionGroups").EnumerateArray().Select(g => g.GetProperty("collisionKind").GetString()).ToList();
        Assert.Contains(kinds, k => k is "SourceReupload" or "Ledger");
        var choices = reupload.Root.GetProperty("collisionGroups").EnumerateArray().Select(g => new { collisionGroup = g.GetProperty("collisionGroup").GetInt32(), choice = "Exclude" }).ToArray();
        var excluded = await h.SendAsync(HttpMethod.Post, $"/api/v1/imports/{reuploadJob:D}/duplicates", s.Clerk, session, new { choices });
        Assert.True(excluded.IsSuccess, excluded.Body);
        var approval = await h.ApproveAsync(s.Clerk, session, reuploadJob);
        Assert.False(approval.IsSuccess && h.AuthorityRegistered(reuploadJob) > 0, approval.Body);
        if (approval.IsSuccess)
        {
            await h.RunAsync(s.Clerk, session, reuploadJob);
        }

        Assert.Equal(2, h.AccusedRecordCount()); // no silent merge and no second copy
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_DUPLICATES_RESOLVED';") >= 2);
    }

    [Fact]
    public async Task TheExecutionReportIsAuthoritativePerRowAndReportsAreImporterOnlyRecheckedAndAudited()
    {
        var (h, session) = await WorkspaceAsync("c13-audit-reports");
        using var _ = h;
        var s = h.Scenario;
        var csv = System.Text.Encoding.UTF8.GetBytes(string.Join("\r\n", "given_name,family_name,date_of_birth,case_status,source_key", "Ada,Lovelace,1990-01-01,open,R1", "Alan,Turing,not-a-date,open,R2", "Grace,Hopper,1990-01-03,open,R3", string.Empty));
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, csv, C13ImportHarness.AccusedCsvMapping());

        // Each committed row names the record the Authority's evidence shows committed under this import; the invalid row is labelled as a
        // business validation result. The report carries codes, numbers, paths and ids only.
        var (status, cache, disposition, report) = await h.ReportAsync(s.Clerk, session, job, "Execution");
        Assert.Equal(200, status);
        Assert.Contains("no-store", cache ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("attachment", disposition ?? string.Empty, StringComparison.Ordinal);
        var rows = C13ImportHarness.CsvRows(report);
        int Column(string name) => Array.IndexOf(rows[0], name);
        var committed = rows.Skip(1).Where(r => r[Column("outcome")] == "Committed").ToList();
        var authorization = h.AuthorizationId(job);
        Assert.Equal(h.Authority($"SELECT string_agg(derived_form_record_id::text, ',' ORDER BY item_ordinal) FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND first_content_operation_id IS NOT NULL;"),
            string.Join(",", committed.Select(r => r[Column("form_record_id")])));
        Assert.All(committed, r => Assert.Equal("AuthorityEvidence", r[Column("outcome_source")]));
        var invalid = Assert.Single(rows.Skip(1), r => r[Column("outcome")] == "Invalid");
        Assert.Equal("BusinessValidation", invalid[Column("outcome_source")]);
        var text = System.Text.Encoding.UTF8.GetString(report);
        Assert.DoesNotContain("Lovelace", text, StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-date", text, StringComparison.Ordinal);
        Assert.DoesNotContain("given_name,family_name", text, StringComparison.Ordinal); // source headers by index only
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_REPORT_DOWNLOADED';") >= 1);

        // Importer only: another member gets one 404; after sign-out the importer's session is rechecked and nothing is released.
        var readerSession = await h.SessionAsync(s.Reader);
        Assert.Equal(404, (await h.ReportAsync(s.Reader, readerSession, job, "Execution")).Status);
        await h.Exports.RevokeSessionAsync(s.Clerk, session);
        var afterSignOut = await h.ReportAsync(s.Clerk, session, job, "Execution");
        Assert.Contains(afterSignOut.Status, new[] { 401, 403 });
        Assert.DoesNotContain("Committed", System.Text.Encoding.UTF8.GetString(afterSignOut.Bytes), StringComparison.Ordinal);

        // And after the import permission is revoked (CONS-23-style recheck): one 404.
        var fresh = await h.SessionAsync(s.Clerk);
        await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
        Assert.Equal(404, (await h.ReportAsync(s.Clerk, fresh, job, "Execution")).Status);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{s.OrganizationId:D}' AND target_import_job_id IS NOT NULL AND recipient_user_id <> '{s.Clerk.AuthorityUserId:D}';"));
    }
}
