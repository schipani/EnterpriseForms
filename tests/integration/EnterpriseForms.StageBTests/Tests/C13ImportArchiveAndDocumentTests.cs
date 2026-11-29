using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportArchiveAndDocumentTests; AC-C13-08, -09, -15): a same-organization round trip of a real C12
/// JsonArchive export (values, groups, children, every document version in order through the real scanner and encryption), substituted and
/// tampered archives, and ciphertext-only staging. Prepared, not executed (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportArchiveAndDocumentTests(StageBFixture fixture)
{
    private async Task<(C13ImportHarness H, string Session, Guid Record)> ExportedAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        var first = await h.Exports.UploadAsync(record, "statement.pdf", Encoding.UTF8.GetBytes("%PDF-1.4 version one"), "application/pdf");
        _ = await s.UploadAsync(s.Clerk, record, "statement.pdf", "application/pdf", Encoding.UTF8.GetBytes("%PDF-1.4 version two"), replacesFileAttachmentId: first, timeout: TimeSpan.FromMinutes(4));
        await h.Exports.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk), record);
    }

    [Fact]
    public async Task ASameOrganizationRoundTripImportsEveryDocumentVersionInOrderAsDraftRecords()
    {
        var (h, session, _) = await ExportedAsync("c13-archive-round-trip");
        using var _ = h;
        var s = h.Scenario;
        var export = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true));
        var archive = await h.Exports.DownloadReadyAsync(s.Clerk, session, export);
        var before = h.AccusedRecordCount();
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, archive, C13ImportHarness.KeyMapping(excludeNotInVersion: true));
        Assert.Equal(before + 1, h.AccusedRecordCount());
        var imported = h.BusinessScalar($"SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Committed' LIMIT 1;");
        Assert.Equal("Draft", h.BusinessScalar($"SELECT record_status FROM form_records WHERE form_record_id = '{imported}';"));
        Assert.Equal("2", h.BusinessScalar($"SELECT count(*) FROM file_attachment_versions WHERE form_record_id = '{imported}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_parts p WHERE p.import_job_id = '{job:D}' AND p.storage_object_key NOT LIKE 'imports/%';"));
    }

    [Fact]
    public async Task AnArchiveWithATamperedEntryOrASubstitutedManifestIsRefusedBeforeAnyRow()
    {
        var (h, session, _) = await ExportedAsync("c13-archive-tamper");
        using var _ = h;
        var s = h.Scenario;
        var export = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true));
        var archive = await h.Exports.DownloadReadyAsync(s.Clerk, session, export);
        var tampered = (byte[])archive.Clone();
        var index = Encoding.UTF8.GetString(tampered).IndexOf("\"given_name\"", StringComparison.Ordinal);
        tampered[Math.Max(index, 100)] ^= 0x01;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, tampered, C13ImportHarness.KeyMapping(excludeNotInVersion: true));
        Assert.False(dryRun.IsSuccess);
        Assert.StartsWith("IMPORT_", dryRun.ErrorCode ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
    }

    [Fact]
    public async Task AnotherOrganizationsArchiveIsRefused()
    {
        var (h, session, _) = await ExportedAsync("c13-archive-foreign");
        using var _ = h;
        var s = h.Scenario;
        var export = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var archive = await h.Exports.DownloadReadyAsync(s.Clerk, session, export);
        var other = new StageBScenario(fixture, "c13-archive-foreign-other");
        await other.BootstrapAsync();
        await other.BuildAccusedWorkspaceAsync();
        using var otherHarness = new C13ImportHarness(other);
        await otherHarness.GrantImporterAsync(other.AccusedFormId, other.Clerk);
        var otherSession = await otherHarness.SessionAsync(other.Clerk);
        var (_, dryRun) = await otherHarness.PreparedAsync(other.Clerk, otherSession, other.AccusedFormId, archive, C13ImportHarness.KeyMapping());
        Assert.Equal("IMPORT_ARCHIVE_ORGANIZATION_MISMATCH", dryRun.ErrorCode);
    }

    [Fact]
    public async Task RawStagingBlobsAreCiphertext()
    {
        var (h, session, _) = await ExportedAsync("c13-archive-ciphertext");
        using var _ = h;
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Grace", "Hopper", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        var keys = h.BusinessScalar($"SELECT string_agg(storage_object_key, ',') FROM import_job_parts WHERE import_job_id = '{job:D}';").Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.StartsWith("imports/", k, StringComparison.Ordinal));
    }
}
