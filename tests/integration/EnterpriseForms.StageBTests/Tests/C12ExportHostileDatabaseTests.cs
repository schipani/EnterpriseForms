using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §12, AC-C12-15; ADR-PB-013 item 4): a hostile BusinessDb writer cannot change what is exported or
/// released — record-list, form-id, operation, authorization-column, state and requester tampering are each refused or invalidated. The
/// writes go through the attacker SQL role (a business DBA), which bypasses the runtime role's grants and triggers. Prepared, NOT run (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportHostileDatabaseTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, Guid Job, string Session)> SubmittedAsync(string name, int records = 2)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C12ExportHarness(s);
        for (var i = 0; i < records; i++)
        {
            await s.CreateAccusedAsync(s.Clerk);
        }

        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.True(submitted.IsSuccess, submitted.Body);
        return (h, submitted.Root.GetProperty("exportJobId").GetGuid(), session);
    }

    [Theory]
    [InlineData("DELETE FROM export_job_records WHERE export_job_id = '{0}' AND record_sequence_number = 2;")]
    [InlineData("UPDATE export_job_records SET form_definition_id = gen_random_uuid() WHERE export_job_id = '{0}' AND record_sequence_number = 1;")]
    [InlineData("UPDATE export_job_records SET exported_committed_operation_id = gen_random_uuid() WHERE export_job_id = '{0}' AND record_sequence_number = 1;")]
    [InlineData("UPDATE export_job_records SET form_record_id = gen_random_uuid() WHERE export_job_id = '{0}' AND record_sequence_number = 2;")]
    public async Task TamperedRecordHintsInvalidateTheJob(string sql)
    {
        var (h, job, session) = await SubmittedAsync("c12-hostile-records");
        h.Fixture.Stack.AttackerSql(string.Format(System.Globalization.CultureInfo.InvariantCulture, sql, job.ToString("D")));
        var ran = await h.RunAsync(h.Scenario.Clerk, session, job);
        Assert.Equal("EXPORT_INVALIDATED", ran.ErrorCode);
        Assert.Equal("Invalidated", h.BusinessScalar($"SELECT export_job_state FROM export_jobs WHERE export_job_id = '{job:D}';"));
    }

    [Fact]
    public async Task ResettingStateAndSwappingTheRequesterReleaseNothing()
    {
        var (h, job, session) = await SubmittedAsync("c12-hostile-state", records: 1);
        Assert.Equal("Ready", (await h.RunAsync(h.Scenario.Clerk, session, job)).Root.GetProperty("exportJobState").GetString());
        var etag = "\"" + job.ToString("D") + ":" + h.BusinessScalar($"SELECT job_revision_number FROM export_jobs WHERE export_job_id = '{job:D}';") + "\"";
        Assert.True((await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/cancel", h.Scenario.Clerk, session, null, ifMatch: etag)).IsSuccess);
        h.Fixture.Stack.AttackerSql($"ALTER TABLE export_jobs DISABLE TRIGGER trg_export_jobs_guard; UPDATE export_jobs SET export_job_state = 'Ready', terminal_on = NULL WHERE export_job_id = '{job:D}'; ALTER TABLE export_jobs ENABLE TRIGGER trg_export_jobs_guard;");
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.False(authorization.IsSuccess); // the Authority revoked the authorization at cancel

        h.Fixture.Stack.AttackerSql($"ALTER TABLE export_jobs DISABLE TRIGGER trg_export_jobs_guard; UPDATE export_jobs SET requested_by_user_id = '{h.Scenario.Reader.AuthorityUserId:D}' WHERE export_job_id = '{job:D}'; ALTER TABLE export_jobs ENABLE TRIGGER trg_export_jobs_guard;", throwOnError: false);
        var readerSession = await h.SessionAsync(h.Scenario.Reader);
        var swapped = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Reader, readerSession, new { useDevelopmentStepUp = true });
        Assert.Equal(404, (int)swapped.Status);
    }

    [Fact]
    public async Task TheSchemaTriggerRefusesIdentityRewritesAndBackwardTransitionsUnlessDisabled()
    {
        var (h, job, _) = await SubmittedAsync("c12-hostile-trigger", records: 1);
        var identity = h.Fixture.Stack.AttackerSql($"UPDATE export_jobs SET requested_by_user_id = gen_random_uuid() WHERE export_job_id = '{job:D}';", throwOnError: false);
        Assert.Contains("EXPORT_JOB_IDENTITY_IMMUTABLE", identity, StringComparison.Ordinal);
        var backwards = h.Fixture.Stack.AttackerSql($"UPDATE export_jobs SET export_job_state = 'Ready', ready_on = now(), expires_on = now(), manifest_sha256_hex = repeat('0', 64) WHERE export_job_id = '{job:D}';", throwOnError: false);
        Assert.Contains("EXPORT_JOB_TRANSITION_REFUSED", backwards, StringComparison.Ordinal);

        // C12 review finding 14: the expiry hints are set once; extending the generation deadline or the scope expiry is refused.
        var deadline = h.Fixture.Stack.AttackerSql($"UPDATE export_jobs SET generation_deadline_on = generation_deadline_on + interval '30 days' WHERE export_job_id = '{job:D}';", throwOnError: false);
        Assert.Contains("EXPORT_JOB_EXPIRY_IMMUTABLE", deadline, StringComparison.Ordinal);
    }
}
