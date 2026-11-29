using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §3.7-§3.9, §12; AC-C12-03/05/07/16): artifacts on the real stack — raw Azurite blobs are ciphertext, part
/// tampering is refused before the first byte with an incident, the manifest round-trips against the Authority digest and signature, and
/// expiry purges with key erasure through the real Worker. Run only under an explicit release-testing authorization (C-131); first executed in the focused C12 Stage B of C-211.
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
        // (A business DBA bypasses the business guard trigger, which would otherwise refuse the write.)
        h.HostileSql($"UPDATE export_job_parts SET ciphertext_sha256_hex = repeat('0', 64) WHERE export_job_id = '{job:D}' AND part_sequence_number = 1 AND part_committed_on IS NOT NULL;", "export_job_parts");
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
        var keys = PartKeys(h, job);
        Assert.All(keys, k => Assert.Equal(200, new AzuriteProbe(h.Fixture.Stack).GetBlob(ExportsContainer, k).Status));
        var job0 = await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", h.Scenario.Clerk, session, null);
        var etag = "\"" + job.ToString("D") + ":" + job0.Root.GetProperty("jobRevision").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";
        Assert.True((await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/cancel", h.Scenario.Clerk, session, null, ifMatch: etag)).IsSuccess);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(150);
        while (DateTimeOffset.UtcNow < deadline && h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_purged_on IS NULL;") > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND (part_purged_on IS NULL OR wrapped_data_key_bytes IS NOT NULL);"));
        Assert.All(keys, k => Assert.Equal(404, new AzuriteProbe(h.Fixture.Stack).GetBlob(ExportsContainer, k).Status)); // blobs deleted by the real Worker
    }

    // ---- C-211 focused Stage B additions (WP-0 §3.7-§3.9, §12; AC-C12-05/06/07/10/16) ----

    private const string ExportsContainer = "exports";

    private static List<string> PartKeys(C12ExportHarness h, Guid job) =>
        [.. h.BusinessScalar($"SELECT string_agg(storage_object_key, ',' ORDER BY part_sequence_number) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL;").Split(',')];

    private static void AssertRefusedWithIncident((int Status, byte[] Bytes, string? Error) download, C12ExportHarness h, Guid job)
    {
        Assert.NotEqual(200, download.Status);
        Assert.False(download.Bytes.Length >= 2 && download.Bytes[0] == (byte)'P' && download.Bytes[1] == (byte)'K'); // no archive byte released
        Assert.Equal("Invalidated", h.State(job));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{h.Scenario.OrganizationId:D}' AND detection_source_name = 'ExportDownload';") >= 1);
    }

    [Fact]
    public async Task NoPlaintextValueFileNameOrDocumentByteReachesTheStoredBlobs()
    {
        var (h, job, _) = await ReadyAsync("c12-art-plaintext");
        var probe = new AzuriteProbe(h.Fixture.Stack);
        var needles = new[] { "Avery", "Synthetic", "exhibit.txt", "synthetic exhibit contents c12", "0199a2b3-c4d5-7e6f-8123-456789abcdef", "1990-02-28", h.Scenario.AccusedFields["given_name"].ToString("D") }
            .Select(Encoding.UTF8.GetBytes).ToList();
        var keys = PartKeys(h, job);
        Assert.True(keys.Count >= 3, "expected entry, index, layout and manifest parts");
        foreach (var key in keys)
        {
            var (status, body) = probe.GetBlob(ExportsContainer, key);
            Assert.Equal(200, status);
            Assert.True(body.Length > 64);
            Assert.All(needles, n => Assert.True(body.AsSpan().IndexOf(n) < 0, "plaintext found in blob " + key));
            Assert.False(body.Length >= 2 && body[0] == (byte)'P' && body[1] == (byte)'K');
        }
    }

    [Theory]
    [InlineData("reorder")]
    [InlineData("truncate")]
    [InlineData("manifest-substitution")]
    public async Task ABlobLevelReorderTruncationOrManifestSubstitutionIsRefusedBeforeTheFirstByteWithAnIncident(string attack)
    {
        var (h, job, session) = await ReadyAsync("c12-art-blob-" + attack);
        var probe = new AzuriteProbe(h.Fixture.Stack);
        var keys = PartKeys(h, job);
        switch (attack)
        {
            case "reorder":
                // Swap the first two committed parts' objects (a storage attacker reorders parts without touching any row).
                var scratch = keys[0] + "-scratch";
                Assert.Equal(201, probe.Rewrite(ExportsContainer, keys[0], scratch));
                Assert.Equal(201, probe.Rewrite(ExportsContainer, keys[1], keys[0]));
                Assert.Equal(201, probe.Rewrite(ExportsContainer, scratch, keys[1]));
                break;
            case "truncate":
                var length = probe.GetBlob(ExportsContainer, keys[0]).Body.Length;
                Assert.Equal(201, probe.Rewrite(ExportsContainer, keys[0], keys[0], truncateTo: length - 97));
                break;
            default:
                // Another export of the same user and organization: its committed manifest part's object replaces this job's manifest object.
                var other = await h.ReadyExportAsync(h.Scenario.Clerk, session, C12ExportHarness.Scope(h.Scenario.AccusedFormId));
                var otherManifest = h.BusinessScalar($"SELECT storage_object_key FROM export_job_parts WHERE export_job_id = '{other:D}' AND part_content_kind_name = 'Manifest' AND part_committed_on IS NOT NULL;");
                var manifest = h.BusinessScalar($"SELECT storage_object_key FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_content_kind_name = 'Manifest' AND part_committed_on IS NOT NULL;");
                Assert.Equal(201, probe.Rewrite(ExportsContainer, otherManifest, manifest));
                break;
        }

        var authorization = await h.AuthorizeDownloadAsync(h.Scenario.Clerk, session, job);
        AssertRefusedWithIncident(await h.DownloadAsync(h.Scenario.Clerk, session, job, authorization), h, job);
        var again = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.Equal((409, "EXPORT_INVALIDATED"), ((int)again.Status, again.ErrorCode)); // invalidated: no further download
    }

    [Theory]
    [InlineData("document-key")]
    [InlineData("other-job-key")]
    public async Task APartWrappedKeyOfAnotherPurposeOrJobIsRefusedWithAnIncident(string attack)
    {
        var (h, job, session) = await ReadyAsync("c12-art-key-" + attack);
        var first = h.BusinessScalar($"SELECT export_job_part_id FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_sequence_number = 1 AND part_committed_on IS NOT NULL;");
        if (attack == "document-key")
        {
            // The wrapped data key and key reference of a document version (purpose "documents") replace the export part's (purpose
            // "export-artifact"): the part must not decrypt under another purpose's key.
            var version = h.BusinessScalar($"SELECT file_attachment_version_id FROM file_attachment_versions WHERE tenant_id = '{h.Scenario.OrganizationId:D}' AND wrapped_data_key IS NOT NULL LIMIT 1;");
            Assert.NotEqual(string.Empty, version);
            h.HostileSql($"UPDATE export_job_parts p SET wrapped_data_key_bytes = v.wrapped_data_key, encryption_key_reference = v.encryption_key_reference FROM file_attachment_versions v WHERE v.file_attachment_version_id = '{version}' AND p.export_job_part_id = '{first}';", "export_job_parts");
            Assert.DoesNotContain(":export-artifact:", h.BusinessScalar($"SELECT encryption_key_reference FROM export_job_parts WHERE export_job_part_id = '{first}';"), StringComparison.Ordinal);
        }
        else
        {
            var other = await h.ReadyExportAsync(h.Scenario.Clerk, session, C12ExportHarness.Scope(h.Scenario.AccusedFormId));
            h.HostileSql($"UPDATE export_job_parts p SET wrapped_data_key_bytes = o.wrapped_data_key_bytes FROM export_job_parts o WHERE o.export_job_id = '{other:D}' AND o.part_sequence_number = 1 AND o.part_committed_on IS NOT NULL AND p.export_job_part_id = '{first}';", "export_job_parts");
        }

        var authorization = await h.AuthorizeDownloadAsync(h.Scenario.Clerk, session, job);
        AssertRefusedWithIncident(await h.DownloadAsync(h.Scenario.Clerk, session, job, authorization), h, job);
    }

    [Fact]
    public async Task AnotherJobsOrAnotherOrganizationsAuthorizationOnTheJobRowReleasesNothing()
    {
        var (h, job, session) = await ReadyAsync("c12-art-replay");
        var s = h.Scenario;
        var other = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var otherAuthorization = h.BusinessScalar($"SELECT authority_export_authorization_id FROM export_jobs WHERE export_job_id = '{other:D}';");

        // Cross-job: this job's row now names the other job's Authority authorization (a hostile DBA bypassing the guard trigger).
        h.HostileSql($"UPDATE export_jobs SET authority_export_authorization_id = '{otherAuthorization}' WHERE export_job_id = '{job:D}';", "export_jobs");
        var issued = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", s.Clerk, session, new { useDevelopmentStepUp = true });
        if (issued.IsSuccess)
        {
            var download = await h.DownloadAsync(s.Clerk, session, job, issued.Root.GetProperty("downloadAuthorizationId").GetGuid());
            Assert.NotEqual(200, download.Status);
            Assert.False(download.Bytes.Length >= 2 && download.Bytes[0] == (byte)'P' && download.Bytes[1] == (byte)'K');
        }

        // The other job's statement is never served as this job's (the Authority binds the statement to its own job id).
        var signature = await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}/manifest-signature", s.Clerk, session, null);
        Assert.False(signature.IsSuccess && signature.Root.GetProperty("statement").GetProperty("exportJobId").GetGuid() != job, "another job's statement was served for this job");

        // Cross-tenant: another organization's Authority authorization on this job's row: one not-found answer.
        var foreign = new StageBScenario(fixture, "c12-art-replay-foreign");
        await foreign.BootstrapAsync();
        await foreign.BuildAccusedWorkspaceAsync();
        using var fh = new C12ExportHarness(foreign);
        await foreign.CreateAccusedAsync(foreign.Clerk);
        await fh.GrantExporterAsync(foreign.AccusedFormId, foreign.Clerk);
        var foreignSession = await fh.SessionAsync(foreign.Clerk);
        var foreignJob = await fh.ReadyExportAsync(foreign.Clerk, foreignSession, C12ExportHarness.Scope(foreign.AccusedFormId));
        var foreignAuthorization = h.BusinessScalar($"SELECT authority_export_authorization_id FROM export_jobs WHERE export_job_id = '{foreignJob:D}';");
        var (h2, job2, session2) = await ReadyAsync("c12-art-replay-tenant");
        h2.HostileSql($"UPDATE export_jobs SET authority_export_authorization_id = '{foreignAuthorization}' WHERE export_job_id = '{job2:D}';", "export_jobs");
        var crossTenant = await h2.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job2:D}/download-authorizations", h2.Scenario.Clerk, session2, new { useDevelopmentStepUp = true });
        Assert.Equal((404, "EXPORT_NOT_FOUND"), ((int)crossTenant.Status, crossTenant.ErrorCode));
        Assert.Equal(404, (int)(await h2.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job2:D}/manifest-signature", h2.Scenario.Clerk, session2, null)).Status);
    }

    [Fact]
    public async Task ADownloadAuthorizationIsSingleUseAndBoundToItsSessionAndANotReadyJobIsRefused()
    {
        var (h, job, session) = await ReadyAsync("c12-art-session");
        var s = h.Scenario;
        var authorization = await h.AuthorizeDownloadAsync(s.Clerk, session, job);
        var otherSession = await h.SessionAsync(s.Clerk);
        var wrongSession = await h.DownloadAsync(s.Clerk, otherSession, job, authorization);
        Assert.Equal(403, wrongSession.Status);
        Assert.Equal(200, (await h.DownloadAsync(s.Clerk, session, job, authorization)).Status); // the refused attempt did not consume it
        Assert.Equal(403, (await h.DownloadAsync(s.Clerk, session, job, authorization)).Status); // second use
        Assert.Equal(403, (await h.DownloadAsync(s.Clerk, session, job, Guid.CreateVersion7())).Status); // never issued

        // A job that is not Ready (generation not run) has no download authorization and no content.
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var pending = submitted.Root.GetProperty("exportJobId").GetGuid();
        var notReady = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{pending:D}/download-authorizations", s.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.Equal((409, "EXPORT_NOT_READY"), ((int)notReady.Status, notReady.ErrorCode));
        Assert.NotEqual(200, (await h.DownloadAsync(s.Clerk, session, pending, authorization)).Status);
    }

    [Fact]
    public async Task AnExpiredJobIsGoneAndTheRealWorkerExpiresItRevokesItsAuthorizationAndPurgesIt()
    {
        var (h, job, session) = await ReadyAsync("c12-art-expired");
        var s = h.Scenario;
        var early = await h.AuthorizeDownloadAsync(s.Clerk, session, job);
        // Shortening the business expiry hint (a hostile write that can only deny) makes the job due; nothing can extend it.
        h.HostileSql($"UPDATE export_jobs SET expires_on = now() - interval '1 minute' WHERE export_job_id = '{job:D}';", "export_jobs");
        var gone = await h.DownloadAsync(s.Clerk, session, job, early);
        Assert.Equal(410, gone.Status);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(150);
        while (DateTimeOffset.UtcNow < deadline && h.State(job) != "Expired")
        {
            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.Equal("Expired", h.State(job));
        var refused = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", s.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.Equal((410, "EXPORT_EXPIRED"), ((int)refused.Status, refused.ErrorCode));
        Assert.Equal("EXPIRED", h.Fixture.Stack.AuthorityObserverSql($"SELECT coalesce(authorization_revocation_reason_code, '') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim());
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE event_action = 'EXPORT_EXPIRED' AND actor_type = 'Service' AND target_entity_id = '{job:D}';"));
    }

    [Fact]
    public async Task ARecipientVerifiesTheEs256StatementWithThePublishedPinsAndChecksItAgainstTheManifestAndEveryEntry()
    {
        var (h, job, session) = await ReadyAsync("c12-art-recipient");
        var s = h.Scenario;
        var keys = await h.SendAsync(HttpMethod.Get, "/api/v1/exports/signing-keys", s.Clerk, session, null);
        Assert.True(keys.IsSuccess, keys.Body);
        Assert.Equal("ES256", keys.Root.GetProperty("algorithm").GetString());
        var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
        var document = C12ExportHarness.JsonOf(entries["manifest.signature.json"]);
        var statementBytes = Convert.FromBase64String(document.GetProperty("statementBase64").GetString()!);
        var statement = C12ExportHarness.JsonOf(statementBytes);
        var keyName = statement.GetProperty("signingKeyName").GetString();
        var keyVersion = statement.GetProperty("signingKeyVersion").GetInt32();
        Assert.Equal((keyName, keyVersion), (document.GetProperty("signingKeyName").GetString(), document.GetProperty("signingKeyVersion").GetInt32()));
        var pin = keys.Root.GetProperty("keys").EnumerateArray().Single(k => k.GetProperty("keyName").GetString() == keyName && k.GetProperty("keyVersion").GetInt32() == keyVersion);
        var spki = Convert.FromBase64String(pin.GetProperty("subjectPublicKeyInfoBase64").GetString()!);
        // The fingerprint published with the stack documentation (docs/dynamic-forms/export-manifest-seal-format.md) and the API pin agree.
        Assert.Equal("307bb915216427f207a69568146914bfb54f907417b9d991835bfc857a1f8951", Convert.ToHexStringLower(SHA256.HashData(spki)));
        Assert.Equal(pin.GetProperty("sha256Fingerprint").GetString(), Convert.ToHexStringLower(SHA256.HashData(spki)));
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        var signature = Convert.FromBase64String(document.GetProperty("signatureBase64").GetString()!);
        Assert.True(key.VerifyData(statementBytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var publishedOn = statement.GetProperty("publishedOn").GetDateTimeOffset();
        Assert.True(pin.GetProperty("notBefore").ValueKind != System.Text.Json.JsonValueKind.String || pin.GetProperty("notBefore").GetDateTimeOffset() <= publishedOn);
        Assert.True(pin.GetProperty("notAfter").ValueKind != System.Text.Json.JsonValueKind.String || publishedOn < pin.GetProperty("notAfter").GetDateTimeOffset());

        // The statement against manifest.json: domain, organization, job, manifest digest, record-set digest recomputed, every entry hash.
        var manifestBytes = entries["manifest.json"];
        var manifest = C12ExportHarness.JsonOf(manifestBytes);
        Assert.Equal("EnterpriseForms/ExportManifestSeal/v1", statement.GetProperty("domain").GetString());
        Assert.Equal(s.OrganizationId, statement.GetProperty("organizationId").GetGuid());
        Assert.Equal(manifest.GetProperty("organizationId").GetGuid(), statement.GetProperty("organizationId").GetGuid());
        Assert.Equal(job, statement.GetProperty("exportJobId").GetGuid());
        Assert.Equal(manifest.GetProperty("exportJobId").GetGuid(), statement.GetProperty("exportJobId").GetGuid());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(manifestBytes)), statement.GetProperty("manifestSha256").GetString());
        var lines = manifest.GetProperty("records").EnumerateArray()
            .Select(r => $"{r.GetProperty("formRecordId").GetGuid():D}:{r.GetProperty("formDefinitionId").GetGuid():D}:{r.GetProperty("committedOperationId").GetGuid():D}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)))), statement.GetProperty("recordSetDigest").GetString());
        Assert.Equal(manifest.GetProperty("recordSetDigest").GetString(), statement.GetProperty("recordSetDigest").GetString());
        var listed = manifest.GetProperty("entries").EnumerateArray().ToList();
        Assert.NotEmpty(listed);
        foreach (var entry in listed)
        {
            var bytes = entries[entry.GetProperty("entryName").GetString()!];
            Assert.Equal(entry.GetProperty("byteLength").GetInt64(), bytes.LongLength);
            Assert.Equal(entry.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        Assert.Equal(entries.Keys.Where(k => k is not "manifest.json" and not "manifest.signature.json").Order(StringComparer.Ordinal), listed.Select(e => e.GetProperty("entryName").GetString()!).Order(StringComparer.Ordinal));

        // The same statement does not verify another job's manifest: a substituted manifest fails the digest and the job id.
        var other = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var otherEntries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, other));
        Assert.NotEqual(Convert.ToHexStringLower(SHA256.HashData(otherEntries["manifest.json"])), statement.GetProperty("manifestSha256").GetString());
        var otherStatement = C12ExportHarness.JsonOf(Convert.FromBase64String(C12ExportHarness.JsonOf(otherEntries["manifest.signature.json"]).GetProperty("statementBase64").GetString()!));
        Assert.NotEqual(job, otherStatement.GetProperty("exportJobId").GetGuid());
        var tampered = (byte[])statementBytes.Clone();
        tampered[^3] ^= 0x01;
        Assert.False(key.VerifyData(tampered, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public async Task ACrashBetweenUploadAndCommitLeavesAnAttemptTheRealWorkerPurgesAndTheRegeneratedPartUsesAFreshKey()
    {
        var s = new StageBScenario(fixture, "c12-art-crash");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        await h.UploadAsync(record, "c12-crash.bin", StageBScenario.SyntheticBytes(19 * 1024 * 1024, 7));
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, documents: true, records: [record]));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();

        // Kill the API while the step's pending attempt row exists (it is written before the upload, DR-10) and nothing is committed. Storage
        // is paused before the step starts and released only in short pulses, so the step cannot read the document and upload unseen.
        Task<HttpResult> step;
        h.Fixture.Stack.Compose("pause azurite", 60);
        try
        {
            step = h.AdvanceAsync(s.Clerk, session, job);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(150);
            while (DateTimeOffset.UtcNow < deadline && !step.IsCompleted && h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NULL;") == 0)
            {
                h.Fixture.Stack.Compose("unpause azurite", 60);
                h.Fixture.Stack.Compose("pause azurite", 60);
            }

            Assert.False(step.IsCompleted, "the step finished while storage was pulsed: " + h.State(job));
            h.Fixture.Stack.Compose("kill api", 60);
        }
        finally
        {
            h.Fixture.Stack.Compose("unpause azurite", 60, throwOnError: false);
        }

        try
        {
            await step;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
        }

        h.Fixture.Stack.Compose("up -d --no-deps --wait api", 180);
        var crashed = h.BusinessScalar($"SELECT coalesce(string_agg(export_job_part_id::text || '|' || part_attempt_id::text || '|' || encode(coalesce(wrapped_data_key_bytes, ''::bytea), 'hex') || '|' || storage_object_key, ',' ORDER BY part_sequence_number), '') FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NULL;");
        Assert.True(crashed.Length > 0, "the kill did not leave an uncommitted attempt (the step finished first); state " + h.State(job));
        var attempts = crashed.Split(',').Select(a => a.Split('|')).ToList();
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL;"));

        // The sweep age is not configurable on this stack (1 hour default): age the attempts as a superuser instead (documented in the report).
        h.HostileSql($"UPDATE export_job_parts SET part_created_on = part_created_on - interval '2 hours' WHERE export_job_id = '{job:D}' AND part_committed_on IS NULL;", "export_job_parts");
        var purgeBy = DateTimeOffset.UtcNow.AddSeconds(150);
        while (DateTimeOffset.UtcNow < purgeBy && h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NULL AND part_purged_on IS NULL;") > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NULL AND (part_purged_on IS NULL OR wrapped_data_key_bytes IS NOT NULL);"));
        var probe = new AzuriteProbe(h.Fixture.Stack);
        Assert.All(attempts, a => Assert.Equal(404, probe.GetBlob(ExportsContainer, a[3]).Status));

        // The job resumes once the dead step's lease lapses, regenerates the part under a fresh attempt and key, and verifies.
        var resumeBy = DateTimeOffset.UtcNow.AddSeconds(180);
        HttpResult last;
        do
        {
            last = await h.RunAsync(s.Clerk, session, job);
            if (last.ErrorCode != "EXPORT_STEP_IN_PROGRESS")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < resumeBy);
        Assert.Equal("Ready", last.Root.GetProperty("exportJobState").GetString());
        var committed = h.BusinessScalar($"SELECT string_agg(part_attempt_id::text || '|' || encode(wrapped_data_key_bytes, 'hex'), ',') FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL;").Split(',').Select(c => c.Split('|')).ToList();
        Assert.DoesNotContain(committed, c => attempts.Any(a => a[1] == c[0]));
        Assert.DoesNotContain(committed, c => attempts.Any(a => a[2].Length > 0 && a[2] == c[1]));
        Assert.Equal(committed.Count, committed.Select(c => c[1]).Distinct().Count());
        await h.DownloadReadyAsync(s.Clerk, session, job);
    }
}
