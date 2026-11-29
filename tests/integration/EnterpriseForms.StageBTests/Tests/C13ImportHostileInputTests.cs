using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportHostileInputTests; AC-C13-02, -08, -18): malformed and hostile sources, limits, spoofed
/// identifiers and formula payloads on the real stack (real scanner). Prepared, not executed (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportHostileInputTests(StageBFixture fixture)
{
    private const string Eicar = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";

    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    [Theory]
    [InlineData("given_name,family_name\r\nA\"da,Lovelace\r\n")]
    [InlineData("given_name,given_name\r\nAda,Lovelace\r\n")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"given_name\":\"a\",\"given_name\":\"b\"}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"gіven_name\":\"Ada\",\"family_name\":\"Lovelace\"}}]}")]
    public async Task MalformedOrSpoofedSourcesAreRefusedWholeAndCreateNoRow(string source)
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-malformed-" + Math.Abs(source.GetHashCode(StringComparison.Ordinal)));
        using var _ = h;
        var s = h.Scenario;
        var mapping = source.StartsWith('{')
            ? C13ImportHarness.KeyMapping()
            : (object)new
            {
                columns = new object[] { new { columnIndex = 0, target = "Field", fieldKey = "given_name" }, new { columnIndex = 1, target = "Field", fieldKey = "family_name" } },
                excludedSourceKeys = (string[]?)null, excludeFieldsNotInTargetVersion = false, presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
                ownerSubjectKind = "User", ownerTeamId = (Guid?)null, duplicateDetection = false,
            };
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Encoding.UTF8.GetBytes(source), mapping);
        Assert.False(dryRun.IsSuccess);
        Assert.Contains(dryRun.ErrorCode, new[] { "IMPORT_SOURCE_MALFORMED", "IMPORT_IDENTIFIER_SPOOFED" });
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
    }

    [Fact]
    public async Task AnInfectedSourceIsRejectedByTheRealScanner()
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-eicar");
        using var _ = h;
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Encoding.UTF8.GetBytes(Eicar), new
        {
            columns = new object[] { new { columnIndex = 0, target = "DoNotImport", fieldKey = (string?)null } },
            excludedSourceKeys = (string[]?)null, excludeFieldsNotInTargetVersion = false, presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
            ownerSubjectKind = "User", ownerTeamId = (Guid?)null, duplicateDetection = false,
        });
        Assert.False(dryRun.IsSuccess);
        Assert.Contains(dryRun.ErrorCode, new[] { "IMPORT_SOURCE_REJECTED", "IMPORT_SOURCE_MALFORMED" });
        Assert.Equal("Failed", h.State(job));
    }

    [Fact]
    public async Task FormulaPayloadsAreNeverEchoedAndReportCellsAreNeutralized()
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-formula");
        using var _ = h;
        var s = h.Scenario;
        var csv = Encoding.UTF8.GetBytes("given_name,family_name,date_of_birth,case_status,source_key\r\n=HYPERLINK(\"http://x\"),+SUM(1),not-a-date,open,K1\r\n");
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, csv, C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.DoesNotContain("HYPERLINK", dryRun.Body, StringComparison.Ordinal);
        var (status, _, _, report) = await h.ReportAsync(s.Clerk, session, job, "DryRun");
        Assert.Equal(200, status);
        var text = Encoding.UTF8.GetString(report);
        Assert.DoesNotContain("HYPERLINK", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SUM(1)", text, StringComparison.Ordinal);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND (event_metadata_json::text LIKE '%HYPERLINK%' OR event_description LIKE '%HYPERLINK%');"));
    }

    [Fact]
    public async Task ASourceOverTheItemLimitIsRefusedWhole()
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-limit");
        using var _ = h;
        var s = h.Scenario;
        var rows = Enumerable.Range(1, 2001).Select(i => ("G" + i, "F" + i, "open")).ToArray();
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(rows), C13ImportHarness.AccusedCsvMapping());
        Assert.Equal("IMPORT_LIMIT_EXCEEDED", dryRun.ErrorCode);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
    }
}
