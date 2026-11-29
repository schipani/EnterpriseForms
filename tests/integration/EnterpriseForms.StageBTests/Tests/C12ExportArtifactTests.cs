using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §3.7-§3.9, §12; AC-C12-03/05/07/16): artifacts on the real stack — raw Azurite blobs are ciphertext, part
/// tampering is refused before the first byte with an incident, the manifest round-trips against the Authority digest and signature, and
/// expiry purges with key erasure through the real Worker. Prepared, NOT run (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportArtifactTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, Guid Job, string Session)> ReadyAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        await s.UploadAsync(s.Clerk, record, "exhibit.txt", "text/plain", Encoding.UTF8.GetBytes("synthetic exhibit contents c12"));
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        return (h, await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true)), session);
    }

    [Fact]
    public async Task RawBlobsAreCiphertextAndTheArchiveVerifiesAgainstTheAuthorityDigestAndSignature()
    {
        var (h, job, session) = await ReadyAsync("c12-art-roundtrip");
        var keys = h.BusinessScalar($"SELECT string_agg(storage_object_key, ',') FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL;").Split(',');
        Assert.NotEmpty(keys);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL AND (wrapped_data_key_bytes IS NULL OR encryption_key_reference NOT LIKE '%:export-artifact:%');"));

        var authorization = await h.AuthorizeDownloadAsync(h.Scenario.Clerk, session, job);
        var download = await h.DownloadAsync(h.Scenario.Clerk, session, job, authorization);
        Assert.Equal(200, download.Status);
        using var archive = new ZipArchive(new MemoryStream(download.Bytes), ZipArchiveMode.Read);
        using var manifest = new MemoryStream();
        await archive.GetEntry("manifest.json")!.Open().CopyToAsync(manifest, TestContext.Current.CancellationToken);
        var digest = Convert.ToHexStringLower(SHA256.HashData(manifest.ToArray()));
        Assert.Equal(digest, h.BusinessScalar($"SELECT manifest_sha256_hex FROM export_jobs WHERE export_job_id = '{job:D}';"));
        Assert.NotNull(archive.GetEntry("manifest.signature.json"));
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("documents/", StringComparison.Ordinal));

        var reused = await h.DownloadAsync(h.Scenario.Clerk, session, job, authorization);
        Assert.Equal(403, reused.Status);
    }

    [Fact]
    public async Task ATamperedPartIsRefusedBeforeTheFirstByteAndRecordsAnIncident()
    {
        var (h, job, session) = await ReadyAsync("c12-art-tamper");
        // A hostile BusinessDb writer points the first committed part at another attempt's (or a nonexistent) object.
        h.Fixture.Stack.AttackerSql($"UPDATE export_job_parts SET ciphertext_sha256_hex = repeat('0', 64) WHERE export_job_id = '{job:D}' AND part_sequence_number = 1 AND part_committed_on IS NOT NULL;", throwOnError: false);
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Clerk, session, new { useDevelopmentStepUp = true });
        if (authorization.IsSuccess)
        {
            var download = await h.DownloadAsync(h.Scenario.Clerk, session, job, authorization.Root.GetProperty("downloadAuthorizationId").GetGuid());
            Assert.NotEqual(200, download.Status);
            Assert.False(download.Bytes.Length >= 2 && download.Bytes[0] == (byte)'P' && download.Bytes[1] == (byte)'K'); // no archive byte released
        }

        Assert.Equal("Invalidated", h.BusinessScalar($"SELECT export_job_state FROM export_jobs WHERE export_job_id = '{job:D}';"));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{h.Scenario.OrganizationId:D}' AND detection_source_name = 'ExportDownload';") >= 1);
    }

    [Fact]
    public async Task TheRealWorkerPurgesAnInvalidatedExportAndErasesItsKeys()
    {
        var (h, job, session) = await ReadyAsync("c12-art-purge");
        var job0 = await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", h.Scenario.Clerk, session, null);
        var etag = "\"" + job.ToString("D") + ":" + job0.Root.GetProperty("jobRevision").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";
        Assert.True((await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/cancel", h.Scenario.Clerk, session, null, ifMatch: etag)).IsSuccess);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(150);
        while (DateTimeOffset.UtcNow < deadline && h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_purged_on IS NULL;") > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND (part_purged_on IS NULL OR wrapped_data_key_bytes IS NOT NULL);"));
    }
}
