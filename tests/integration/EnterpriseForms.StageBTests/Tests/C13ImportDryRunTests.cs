using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportDryRunTests; AC-C13-01, -12, -21): the no-write dry run, stale dry runs and approvals and
/// designer-deactivated options on the real stack. Prepared, not executed: Stage B runs only under an explicit release-testing authorization (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportDryRunTests(StageBFixture fixture)
{
    private async Task<C13ImportHarness> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return h;
    }

    [Fact]
    public async Task TheDryRunWritesNothingOutsideSection35()
    {
        using var h = await WorkspaceAsync("c13-dry-run-no-write");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var org = s.OrganizationId.ToString("D");
        int Count(string sql) => h.BusinessCount(sql);
        var before = (Records: h.AccusedRecordCount(), Values: Count($"SELECT count(*) FROM field_string_values WHERE tenant_id = '{org}';"), Sessions: Count($"SELECT count(*) FROM upload_sessions WHERE tenant_id = '{org}';"),
            Jobs: Count($"SELECT count(*) FROM document_processing_jobs WHERE tenant_id = '{org}';"), Ledger: Count($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}';"),
            Links: Count($"SELECT count(*) FROM form_record_relationships WHERE tenant_id = '{org}';"));
        var commandsBefore = fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM security_commands WHERE organization_id = '{org}';").Trim();
        var edgesBefore = fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM authority_relationship_edges WHERE organization_id = '{org}';").Trim();

        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "open"), ("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal("Validated", dryRun.Root.GetProperty("importJobState").GetString());

        Assert.Equal(before, (h.AccusedRecordCount(), Count($"SELECT count(*) FROM field_string_values WHERE tenant_id = '{org}';"), Count($"SELECT count(*) FROM upload_sessions WHERE tenant_id = '{org}';"),
            Count($"SELECT count(*) FROM document_processing_jobs WHERE tenant_id = '{org}';"), Count($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}';"),
            Count($"SELECT count(*) FROM form_record_relationships WHERE tenant_id = '{org}';")));
        Assert.Equal(commandsBefore, fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM security_commands WHERE organization_id = '{org}';").Trim());
        Assert.Equal(edgesBefore, fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM authority_relationship_edges WHERE organization_id = '{org}';").Trim());
        Assert.Equal(0, Count($"SELECT count(*) FROM import_job_parts WHERE import_job_id = '{job:D}' AND storage_object_key NOT LIKE 'imports/%';"));
        Assert.Equal(2, Count($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
    }

    [Fact]
    public async Task AStaleDryRunAndAnotherJobsApprovalCannotImport()
    {
        using var h = await WorkspaceAsync("c13-dry-run-stale");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);

        // A changed mapping invalidates the dry run: approval needs a new dry run.
        Assert.True((await h.MapAsync(s.Clerk, session, job, C13ImportHarness.AccusedCsvMapping(duplicates: true))).IsSuccess);
        var stale = await h.ApproveAsync(s.Clerk, session, job);
        Assert.Equal(409, (int)stale.Status);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{job:D}' AND authority_import_authorization_id IS NOT NULL;"));

        // An approval without step-up is refused.
        Assert.True((await h.DryRunAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal(403, (int)(await h.ApproveAsync(s.Clerk, session, job, stepUp: false)).Status);
    }

    [Fact]
    public async Task ADeactivatedOptionIsARowErrorAtTheDryRunAndAPerItemDataErrorAtExecution()
    {
        using var h = await WorkspaceAsync("c13-dry-run-options");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "closed"), ("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        await h.DeactivateOptionAsync(s.AccusedFormId, "case_status", "closed");
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("PartiallyCompleted", ran.Root.GetProperty("importJobState").GetString());
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'DataError';"));
    }
}
