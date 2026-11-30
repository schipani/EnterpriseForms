using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportHostileInputTests; §3.11; AC-C13-02, -08, -18): malformed and hostile CSV and JSON sources,
/// the §3.11 limits (items, JSON depth, CSV columns and line length, values per record, source size), duplicate identifiers, TR39 spoofing,
/// the real scanner (ClamAV) on the source and formula payloads that are never echoed. A refused source is refused whole: no row and no
/// partial dry run. Archive-specific hostile input (traversal, nesting, deflate, forged manifests) is in
/// <see cref="C13ImportArchiveAndDocumentTests"/>. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportHostileInputTests(StageBFixture fixture)
{
    private const string Eicar = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";

    private static readonly object TwoColumnMapping = new
    {
        columns = new object[] { new { columnIndex = 0, target = "Field", fieldKey = "given_name" }, new { columnIndex = 1, target = "Field", fieldKey = "family_name" } },
        excludedSourceKeys = (string[]?)null, excludeFieldsNotInTargetVersion = false, presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
        ownerSubjectKind = "User", ownerTeamId = (Guid?)null, duplicateDetection = false,
    };

    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    /// <summary>Uploads and maps a refused source; asserts the code, no row, no record and no approval. Returns the job.</summary>
    private static async Task<Guid> RefusedWholeAsync(C13ImportHarness h, string session, byte[] source, object mapping, params string[] codes)
    {
        var s = h.Scenario;
        var created = await h.CreateAsync(s.Clerk, session, s.AccusedFormId);
        Assert.True(created.IsSuccess, created.Body);
        var job = created.Root.GetProperty("importJobId").GetGuid();
        var completed = await h.UploadAsync(s.Clerk, session, job, source);
        HttpResult refusal = completed;
        if (completed.IsSuccess)
        {
            var mapped = await h.MapAsync(s.Clerk, session, job, mapping);
            refusal = mapped.IsSuccess ? await h.DryRunAsync(s.Clerk, session, job) : mapped;
        }

        Assert.False(refusal.IsSuccess, refusal.Body);
        Assert.True(codes.Contains(refusal.ErrorCode), $"expected one of {string.Join(",", codes)}; got {(int)refusal.Status} {refusal.ErrorCode}: {refusal.Body}");
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
        Assert.Equal(string.Empty, h.AuthorizationId(job));
        Assert.Equal(0, h.AccusedRecordCount());
        if (!C13ImportHarness.TerminalStates.Contains(h.State(job)))
        {
            Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess); // keep within the open-job limit
        }

        return job;
    }

    [Theory]
    [InlineData("given_name,family_name\r\nA\"da,Lovelace\r\n")]
    [InlineData("given_name,given_name\r\nAda,Lovelace\r\n")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"given_name\":\"a\",\"given_name\":\"b\"}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"gіven_name\":\"Ada\",\"family_name\":\"Lovelace\"}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"given_name\":\"\\uD800\"}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[]} {\"trailing\":true}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"given_name\":\"Ada\"},\"unknownProperty\":1}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v2\",\"records\":[]}")]
    public async Task MalformedOrSpoofedSourcesAreRefusedWholeAndCreateNoRow(string source)
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-malformed-" + Math.Abs(source.GetHashCode(StringComparison.Ordinal)));
        using var _ = h;
        await RefusedWholeAsync(h, session, Encoding.UTF8.GetBytes(source), source.StartsWith('{') ? C13ImportHarness.KeyMapping() : TwoColumnMapping,
            "IMPORT_SOURCE_MALFORMED", "IMPORT_IDENTIFIER_SPOOFED");
    }

    [Fact]
    public async Task InvalidUtf8AndUnsupportedFormatsAreRefusedWhole()
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-encoding");
        using var _ = h;
        // Invalid UTF-8 inside the 4 KiB head that identifies the format (§3.1 "identified from content"): the content is neither UTF-8 text
        // nor a ZIP, so it is refused whole at completion as an unidentified format (ImportSourceSniffer; contract C13ImportSourceReaderTests).
        await RefusedWholeAsync(h, session, [.. "given_name,family_name\r\n"u8.ToArray(), 0xC3, 0x28, (byte)',', (byte)'x', (byte)'\r', (byte)'\n'], TwoColumnMapping, "IMPORT_FORMAT_UNSUPPORTED");
        // Invalid UTF-8 after the head (the source is identified as CSV): the CSV reader refuses the whole source as malformed (§3.11).
        var validHead = "given_name,family_name\r\n" + string.Concat(Enumerable.Repeat("Ada,Lovelace\r\n", 400));
        Assert.True(Encoding.UTF8.GetByteCount(validHead) > 4096);
        await RefusedWholeAsync(h, session, [.. Encoding.UTF8.GetBytes(validHead), 0xC3, 0x28, (byte)',', (byte)'x', (byte)'\r', (byte)'\n'], TwoColumnMapping, "IMPORT_SOURCE_MALFORMED");
        await RefusedWholeAsync(h, session, [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x08, 0x00, 0x08, 0x00, 0, 0, 0, 0], C13ImportHarness.KeyMapping(), "IMPORT_ARCHIVE_INVALID", "IMPORT_FORMAT_UNSUPPORTED", "IMPORT_SOURCE_MALFORMED");
        await RefusedWholeAsync(h, session, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0], TwoColumnMapping, "IMPORT_FORMAT_UNSUPPORTED", "IMPORT_SOURCE_MALFORMED"); // a legacy Office container
    }

    [Fact]
    public async Task EverySection311LimitRefusesTheWholeSource()
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-limits");
        using var _ = h;
        var s = h.Scenario;

        // Items per job (2,000).
        await RefusedWholeAsync(h, session, C13ImportHarness.Rows(2001, "Limit"), C13ImportHarness.AccusedCsvMapping(), "IMPORT_LIMIT_EXCEEDED");

        // JSON nesting depth (32): twelve levels of nested children (three JSON levels each).
        string Nested(int depth) => depth == 0
            ? "{\"values\":{\"street_address\":\"1 Deep Way\"}}"
            : "{\"values\":{\"street_address\":\"1 Deep Way\"},\"children\":{\"accused_address_list\":[" + Nested(depth - 1) + "]}}";
        var deep = "{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"given_name\":\"Ada\",\"family_name\":\"Lovelace\"},\"children\":{\"accused_address_list\":[" + Nested(11) + "]}}]}";
        await RefusedWholeAsync(h, session, Encoding.UTF8.GetBytes(deep), C13ImportHarness.KeyMapping(), "IMPORT_LIMIT_EXCEEDED");

        // Values per record (250).
        var wide = "{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{" + string.Join(",", Enumerable.Range(1, 251).Select(i => $"\"key_{i}\":\"v\"")) + "}}]}";
        await RefusedWholeAsync(h, session, Encoding.UTF8.GetBytes(wide), C13ImportHarness.KeyMapping(), "IMPORT_LIMIT_EXCEEDED");

        // CSV columns (1,024) and line length (1 MiB).
        var columns = string.Join(",", Enumerable.Range(1, 1025).Select(i => "c" + i)) + "\r\n" + string.Join(",", Enumerable.Range(1, 1025).Select(_ => "x")) + "\r\n";
        await RefusedWholeAsync(h, session, Encoding.UTF8.GetBytes(columns), TwoColumnMapping, "IMPORT_LIMIT_EXCEEDED");
        var longLine = "given_name,family_name\r\n" + new string('a', (1024 * 1024) + 16) + ",Lovelace\r\n";
        await RefusedWholeAsync(h, session, Encoding.UTF8.GetBytes(longLine), TwoColumnMapping, "IMPORT_LIMIT_EXCEEDED");

        // Source size (100 MiB for CSV and JSON): refused at source completion, before scanning or parsing.
        var row = Encoding.UTF8.GetBytes(new string('z', 1000) + ",Lovelace\r\n");
        var big = new byte[(100 * 1024 * 1024) + (2 * row.Length) + 24];
        var header = "given_name,family_name\r\n"u8.ToArray();
        header.CopyTo(big, 0);
        for (var offset = header.Length; offset + row.Length <= big.Length; offset += row.Length)
        {
            row.CopyTo(big, offset);
        }

        await RefusedWholeAsync(h, session, big, TwoColumnMapping, "IMPORT_LIMIT_EXCEEDED");
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_SOURCE_REJECTED';") >= 1);
        Assert.Equal(0, h.ImportIncidents()); // hostile input is a refusal, not an integrity incident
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
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_SOURCE_REJECTED';") >= 1);
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{s.OrganizationId:D}' AND notification_kind_name = 'ImportFailed' AND target_import_job_id = '{job:D}' AND recipient_user_id = '{s.Clerk.AuthorityUserId:D}';"));
    }

    [Fact]
    public async Task FormulaPayloadsAreNeverEchoedAndReportCellsAreNeutralized()
    {
        var (h, session) = await WorkspaceAsync("c13-hostile-formula");
        using var _ = h;
        var s = h.Scenario;
        // RFC 4180: the field holding quotes is itself quoted (a bare quote would refuse the whole source).
        var csv = Encoding.UTF8.GetBytes("given_name,family_name,date_of_birth,case_status,source_key\r\n\"=HYPERLINK(\"\"http://x\"\")\",+SUM(1),not-a-date,open,K1\r\n@cmd,-2+3,1990-01-01,open,K2\r\n");
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, csv, C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.DoesNotContain("HYPERLINK", dryRun.Body, StringComparison.Ordinal);
        var (status, _, _, report) = await h.ReportAsync(s.Clerk, session, job, "DryRun");
        Assert.Equal(200, status);
        var text = Encoding.UTF8.GetString(report);
        Assert.DoesNotContain("HYPERLINK", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SUM(1)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("@cmd", text, StringComparison.Ordinal);
        Assert.All(C13ImportHarness.CsvRows(report).SelectMany(r => r), cell => Assert.False(cell.Length > 0 && "=+-@\t\r".Contains(cell[0], StringComparison.Ordinal), "a report cell starts with a formula character: " + cell));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND (event_metadata_json::text LIKE '%HYPERLINK%' OR event_description LIKE '%HYPERLINK%' OR event_metadata_json::text LIKE '%@cmd%');"));

        // Imported as a value (a String field), the formula text is stored as data, never evaluated, and never reaches the audit or report.
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal(1, ran.Root.GetProperty("committedItemCount").GetInt32()); // the not-a-date row is a data error
        var (_, _, _, execution) = await h.ReportAsync(s.Clerk, session, job, "Execution");
        Assert.DoesNotContain("@cmd", Encoding.UTF8.GetString(execution), StringComparison.Ordinal);
    }
}
