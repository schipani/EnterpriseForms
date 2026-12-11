using System.Globalization;
using System.Net;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// DOC-MO1 focused Stage B (C12 WP-0 §18 R7; G14 CLAUDE.md §4R item 3) on the real Azurite, Authority and PostgreSQL services: a committed
/// document or export part that storage confirms missing is refused as an integrity failure (no bytes, no substitute version, one
/// deduplicated incident), while a transient storage outage stays a retryable 503 without an incident. Regressions: existing document
/// downloads, a C10 shared document and C12 export document reads. Release-testing only under the owner's DOC-MO1 authorization (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class DocMo1MissingObjectStageBTests(StageBFixture fixture)
{
    private AzuriteProbe Probe => new(fixture.Stack);

    private string ObjectKey(Guid attachment) => fixture.Stack.AttackerSql(
        $"SELECT storage_object_key FROM file_attachment_versions WHERE file_attachment_id = '{attachment:D}' AND content_change_operation_id <> '00000000-0000-0000-0000-000000000000' ORDER BY version_number DESC LIMIT 1;").Trim();

    private int Count(string sql) => int.Parse(fixture.Stack.AttackerSql(sql).Trim(), CultureInfo.InvariantCulture);

    private async Task<(HttpStatusCode Status, byte[] Body)> DownloadAsync(StageBScenario s, TestUser user, Guid record, Guid attachment, bool untilOk = false)
    {
        var path = $"/api/v1/form-records/{record:D}/documents/{attachment:D}/download";
        for (var attempt = 0; ; attempt++)
        {
            var result = await fixture.DownloadAsync(path, s.Token(user), await StageBFixture.TestingSessionAsync(s, user));
            if (!untilOk || result.Status == HttpStatusCode.OK || attempt >= 30)
            {
                return (result.Status, result.Body);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken); // the archive receipt gates the first read
        }
    }

    private static string ErrorCode(byte[] body) => System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("title").GetString() ?? string.Empty;

    [Fact]
    public async Task AMissingCommittedDocumentIsRefusedAsAnIntegrityFailureWithOneDeduplicatedIncidentAndOtherDocumentsStillDownload()
    {
        var s = new StageBScenario(fixture, "docmo1-missing");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var damaged = await s.CreateAccusedAsync(s.Clerk);
        var healthy = await s.CreateAccusedAsync(s.Clerk);
        var lostBytes = StageBScenario.SyntheticBytes(40_000, 71);
        var keptBytes = StageBScenario.SyntheticBytes(30_000, 72);
        var lost = (await s.UploadAsync(s.Clerk, damaged, "lost.bin", "application/octet-stream", lostBytes)).GetProperty("fileAttachmentId").GetGuid();
        var kept = (await s.UploadAsync(s.Clerk, healthy, "kept.bin", "application/octet-stream", keptBytes)).GetProperty("fileAttachmentId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await DownloadAsync(s, s.Clerk, damaged, lost, untilOk: true)).Status);
        Assert.Equal(HttpStatusCode.OK, (await DownloadAsync(s, s.Clerk, healthy, kept, untilOk: true)).Status);

        // A storage-level writer deletes the accepted version's ciphertext.
        Assert.Equal(202, Probe.DeleteBlob("documents", ObjectKey(lost)));
        Assert.Equal(404, Probe.GetBlob("documents", ObjectKey(lost)).Status);

        var first = await DownloadAsync(s, s.Clerk, damaged, lost);
        Assert.Equal(HttpStatusCode.Locked, first.Status);
        Assert.Equal("DOCUMENT_CONTENT_MISSING", ErrorCode(first.Body));
        Assert.Equal(-1, first.Body.AsSpan().IndexOf(lostBytes.AsSpan(0, 64)));
        var second = await DownloadAsync(s, s.Clerk, damaged, lost);
        Assert.Equal((HttpStatusCode.Locked, "DOCUMENT_CONTENT_MISSING"), (second.Status, ErrorCode(second.Body)));

        // One incident for the record (deduplicated), counted twice, of the existing integrity type; no other incident type was raised.
        var incident = fixture.Stack.AttackerSql(
            $"SELECT count(*) || '|' || max(occurrence_count) || '|' || max(incident_type_name) || '|' || max(verification_error_code) || '|' || max(detection_source_name) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND form_record_id = '{damaged:D}';").Trim().Split('|');
        Assert.Equal(new[] { "1", "2", "ConfirmedIntegrityMismatch", "DOCUMENT_CONTENT_MISSING", "DocumentVersionDownload" }, incident);
        Assert.Equal(0, Count($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND form_record_id = '{healthy:D}';"));
        Assert.Equal(2, Count($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'DOCUMENT_DOWNLOAD_FAILED' AND event_outcome = 'Failed' AND event_metadata_json->>'reasonCode' = 'DOCUMENT_CONTENT_MISSING';"));

        // Regression: the other record's document still downloads intact.
        var other = await DownloadAsync(s, s.Clerk, healthy, kept);
        Assert.Equal(HttpStatusCode.OK, other.Status);
        Assert.Equal(StageBScenario.Sha256Hex(keptBytes), StageBScenario.Sha256Hex(other.Body));
    }

    [Fact]
    public async Task ATransientStorageOutageIsARetryable503WithoutAnIncidentAndTheDownloadSucceedsAfterRecovery()
    {
        var s = new StageBScenario(fixture, "docmo1-outage");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var record = await s.CreateAccusedAsync(s.Clerk);
        var bytes = StageBScenario.SyntheticBytes(20_000, 73);
        var attachment = (await s.UploadAsync(s.Clerk, record, "outage.bin", "application/octet-stream", bytes)).GetProperty("fileAttachmentId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await DownloadAsync(s, s.Clerk, record, attachment, untilOk: true)).Status);

        fixture.Stack.Compose("stop azurite", 120);
        try
        {
            var during = await DownloadAsync(s, s.Clerk, record, attachment);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, during.Status);
            Assert.Equal("STORAGE_UNAVAILABLE", ErrorCode(during.Body));
        }
        finally
        {
            fixture.Stack.Compose("start azurite", 120);
        }

        Assert.Equal(0, Count($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND incident_type_name = 'ConfirmedIntegrityMismatch';"));
        var after = await DownloadAsync(s, s.Clerk, record, attachment, untilOk: true);
        Assert.Equal(HttpStatusCode.OK, after.Status);
        Assert.Equal(StageBScenario.Sha256Hex(bytes), StageBScenario.Sha256Hex(after.Body));
    }

    [Fact]
    public async Task ASharedDocumentDownloadsForItsRecipientAndIsRefusedAsMissingOnceItsBytesAreDeleted()
    {
        var s = new StageBScenario(fixture, "docmo1-shared");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        var bytes = StageBScenario.SyntheticBytes(25_000, 74);
        var attachment = await h.UploadAsync(record, "shared.bin", bytes);
        await h.ShareAsync(record, s.Reader, ["given_name"], [C12ExportHarness.Document(attachment)]);

        var shared = await DownloadAsync(s, s.Reader, record, attachment, untilOk: true);
        Assert.Equal(HttpStatusCode.OK, shared.Status); // C10 shared-document regression
        Assert.Equal(StageBScenario.Sha256Hex(bytes), StageBScenario.Sha256Hex(shared.Body));

        Assert.Equal(202, Probe.DeleteBlob("documents", ObjectKey(attachment)));
        var refused = await DownloadAsync(s, s.Reader, record, attachment);
        Assert.Equal((HttpStatusCode.Locked, "DOCUMENT_CONTENT_MISSING"), (refused.Status, ErrorCode(refused.Body)));
        Assert.Equal(1, Count($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND form_record_id = '{record:D}' AND verification_error_code = 'DOCUMENT_CONTENT_MISSING';"));
    }

    [Fact]
    public async Task AnExportWhoseDocumentBytesAreMissingFailsAsAnIntegrityFailureAndAMissingPublishedPartInvalidatesTheExport()
    {
        var s = new StageBScenario(fixture, "docmo1-export");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        var attachment = await h.UploadAsync(record, "exported.bin", StageBScenario.SyntheticBytes(30_000, 75));
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);

        // C12 export document read regression: an export with the document is Ready and downloads.
        var healthyJob = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true, records: [record]));
        Assert.NotEmpty(await h.DownloadReadyAsync(s.Clerk, session, healthyJob));

        // A published part deleted from storage: the next download is refused before any byte and the export is invalidated.
        var partKey = h.BusinessScalar($"SELECT storage_object_key FROM export_job_parts WHERE export_job_id = '{healthyJob:D}' AND part_committed_on IS NOT NULL ORDER BY part_sequence_number LIMIT 1;");
        Assert.Equal(202, Probe.DeleteBlob("exports", partKey));
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{healthyJob:D}/download-authorizations", s.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.True(authorization.IsSuccess, authorization.Body);
        var download = await h.DownloadAsync(s.Clerk, session, healthyJob, authorization.Root.GetProperty("downloadAuthorizationId").GetGuid());
        Assert.Equal(409, download.Status);

        Assert.Equal("Invalidated", h.State(healthyJob));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND verification_error_code = 'EXPORT_PART_OBJECT_MISSING';") >= 1);

        // The document's own ciphertext deleted: a new export fails as an integrity failure, not the transient storage pause.
        Assert.Equal(202, Probe.DeleteBlob("documents", ObjectKey(attachment)));
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true, records: [record]));
        Assert.True(submitted.IsSuccess, submitted.Body);
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        var failed = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal("Failed", h.State(job));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND form_record_id = '{record:D}' AND verification_error_code = 'EXPORT_DOCUMENT_CONTENT_MISSING';"));
    }
}
