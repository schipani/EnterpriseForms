using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportHostileDatabaseTests; AC-C13-16, -23): hostile BusinessDb rewrites after approval (mapping,
/// owner, digests, a re-pointed authorization id, row outcomes) stop the job and create nothing extra; the runtime role and the guard
/// triggers refuse the same writes. Prepared, not executed (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportHostileDatabaseTests(StageBFixture fixture)
{
    private async Task<(C13ImportHarness H, string Session, Guid Job)> ApprovedAsync(string name, int rows = 3)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(Enumerable.Range(1, rows).Select(i => ("G" + i, "F" + i, "open")).ToArray()), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        return (h, session, job);
    }

    [Theory]
    [InlineData("UPDATE import_jobs SET mapping_configuration_json = replace(mapping_configuration_json::text, 'DoNotImport', 'Field')::jsonb WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET mapping_configuration_json = replace(mapping_configuration_json::text, 'Invariant', 'de-DE')::jsonb WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET dry_run_digest_hex = repeat('a', 64) WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET owner_subject_kind = 'Team', owner_team_id = gen_random_uuid() WHERE import_job_id = '{0}';")]
    public async Task ARewriteAfterApprovalStopsTheJobBeforeAnyRegistration(string rewrite)
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-" + Math.Abs(rewrite.GetHashCode(StringComparison.Ordinal)));
        using var _ = h;
        var s = h.Scenario;
        h.HostileSql(string.Format(System.Globalization.CultureInfo.InvariantCulture, rewrite, job), "import_jobs");
        var step = await h.AdvanceAsync(s.Clerk, session, job);
        Assert.False(step.IsSuccess);
        Assert.Equal("Failed", h.State(job));
        Assert.Equal("0", fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM security_commands WHERE organization_id = '{s.OrganizationId:D}' AND command_kind_name = 'RegisterImportedRecords';").Trim());
    }

    [Fact]
    public async Task ARePointedAuthorizationIdIsDetectedAndRewrittenOutcomesDoNotChangeTheEvidence()
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-repoint");
        using var _ = h;
        var s = h.Scenario;
        var (second, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("X", "Y", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        h.HostileSql($"UPDATE import_jobs SET authority_import_authorization_id = (SELECT authority_import_authorization_id FROM import_jobs WHERE import_job_id = '{job:D}'), import_job_state = 'Approved', approved_on = now() WHERE import_job_id = '{second:D}';", "import_jobs");
        Assert.False((await h.AdvanceAsync(s.Clerk, session, second)).IsSuccess);
        Assert.Equal("Failed", h.State(second));

        h.HostileSql($"UPDATE import_job_rows SET row_outcome_code = 'Committed' WHERE import_job_id = '{job:D}';", "import_job_rows");
        var cancelled = await h.CancelAsync(s.Clerk, session, job);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal(0, cancelled.Root.GetProperty("committedItemCount").GetInt32());
    }

    [Fact]
    public async Task TheRuntimeRoleAndTheGuardTriggersRefuseTheSameWrites()
    {
        var (h, _, job) = await ApprovedAsync("c13-hostile-db-runtime");
        using var __ = h;
        var deleted = h.Exports.BusinessRuntimeSql($"DELETE FROM import_jobs WHERE import_job_id = '{job:D}';");
        Assert.Contains("permission denied", deleted, StringComparison.OrdinalIgnoreCase);
        var rebound = h.Exports.BusinessRuntimeSql($"UPDATE import_jobs SET authority_import_authorization_id = gen_random_uuid(), import_job_revision = import_job_revision + 1 WHERE import_job_id = '{job:D}';");
        Assert.Contains("IMPORT_JOB_AUTHORIZATION_IMMUTABLE", rebound, StringComparison.Ordinal);
        var unfrozen = h.Exports.BusinessRuntimeSql($"UPDATE import_jobs SET dry_run_digest_hex = repeat('b', 64), import_job_revision = import_job_revision + 1 WHERE import_job_id = '{job:D}';");
        Assert.Contains("IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE", unfrozen, StringComparison.Ordinal);
        var ledger = h.Exports.BusinessRuntimeSql("UPDATE import_duplicate_keys SET source_key_mac_hex = repeat('c', 64);");
        Assert.True(ledger.Contains("permission denied", StringComparison.OrdinalIgnoreCase) || ledger.Contains("UPDATE 0", StringComparison.Ordinal), ledger);
        var authority = h.Exports.AuthorityRuntimeSql("DELETE FROM import_authorizations;");
        Assert.Contains("permission denied", authority, StringComparison.OrdinalIgnoreCase);
    }
}
