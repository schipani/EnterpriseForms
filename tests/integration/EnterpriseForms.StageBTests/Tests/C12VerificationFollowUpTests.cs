using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// C12-VF1 (C12 WP-0 §18; owner authorization of 2026-11-29): the mandatory Stage B sub-cases the C-211 run left unexecuted.
/// R1, a crash after the Authority bound the publication and before the business <c>Ready</c> transition. R2, a part's data key re-wrapped
/// directly under another purpose's key of the sectest key infrastructure. R3, as far as the product allows it: the organization
/// switch itself does not exist yet (MO-2, "no switcher now"), so this class covers the cross-organization use of a download
/// authorization; the mid-stream switch remains open (§19). Test-only; no product code. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12VerificationFollowUpTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, string Session)> WorkspaceAsync(string name, int records, bool document = false)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C12ExportHarness(s);
        for (var i = 0; i < records; i++)
        {
            var record = await s.CreateAccusedAsync(s.Clerk);
            if (document && i == 0)
            {
                await s.UploadAsync(s.Clerk, record, "c12vf1.txt", "text/plain", Encoding.UTF8.GetBytes("synthetic exhibit contents c12-vf1"));
            }
        }

        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    private string Authority(string sql) => fixture.Stack.AuthorityObserverSql(sql).Trim();

    // ------------------------------------------------------------------ R1

    [Fact]
    public async Task R1ACrashAfterTheAuthorityBindAndBeforeReadyRecoversToTheOnePublicationWithoutASecondBindOrAConflict()
    {
        var (h, session) = await WorkspaceAsync("c12vf1-r1", records: 3);
        var s = h.Scenario;
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        Assert.Equal("Publishing", (await h.RunUntilAsync(s.Clerk, session, job, "Publishing")).Root.GetProperty("exportJobState").GetString());

        // Test-only crash point (no product seam): a superuser trigger holds this job's business Ready UPDATE, which runs only after the
        // Authority BindPublication call has returned, so the API can be killed with the bind committed and Ready not.
        fixture.Stack.AttackerSqlStdin(
            "CREATE OR REPLACE FUNCTION c12vf1_hold_ready() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN " +
            $"IF NEW.export_job_id = '{job:D}' AND NEW.export_job_state = 'Ready' AND OLD.export_job_state <> 'Ready' THEN PERFORM pg_sleep(300); END IF; RETURN NEW; END $$; " +
            "DROP TRIGGER IF EXISTS c12vf1_hold_ready ON export_jobs; CREATE TRIGGER c12vf1_hold_ready BEFORE UPDATE ON export_jobs FOR EACH ROW EXECUTE FUNCTION c12vf1_hold_ready();");
        string publishedOn, signature;
        try
        {
            // Publication can take more than one step (the manifest part is written and committed by one step, the bind runs in a later
            // one): keep advancing until the Authority has bound the publication; the trigger then holds the step that binds.
            var publish = h.AdvanceAsync(s.Clerk, session, job);
            var by = DateTimeOffset.UtcNow.AddSeconds(180);
            do
            {
                publishedOn = Authority($"SELECT coalesce(published_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';");
                if (publishedOn.Length > 0)
                {
                    break;
                }

                if (publish.IsCompleted)
                {
                    var step = await publish;
                    Assert.True(step.IsSuccess, step.Body);
                    Assert.Equal("Publishing", step.Root.GetProperty("exportJobState").GetString());
                    publish = h.AdvanceAsync(s.Clerk, session, job);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
            }
            while (DateTimeOffset.UtcNow < by);

            if (publishedOn.Length == 0)
            {
                var early = publish.IsCompleted ? (await publish).Status + " " + (await publish).Body : "advance still running";
                Assert.Fail("the Authority never bound the publication; advance: " + early + "; business state " + h.State(job)
                    + "; sleeping " + fixture.Stack.AttackerSqlStdin("SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep';").Trim()
                    + "; parts " + h.BusinessScalar($"SELECT count(*) || '/' || count(part_committed_on) FROM export_job_parts WHERE export_job_id = '{job:D}';"));
            }
            // The business transition is held in the trigger (pg_sleep), not committed.
            var held = DateTimeOffset.UtcNow.AddSeconds(30);
            while (fixture.Stack.AttackerSqlStdin("SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep';").Trim() == "0" && DateTimeOffset.UtcNow < held)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
            }

            Assert.Equal("Publishing", h.State(job));
            signature = Authority($"SELECT encode(sha256(published_statement_signature), 'hex') FROM export_authorizations WHERE export_job_id = '{job:D}';");
            h.Fixture.Stack.Compose("kill api", 60);
            try
            {
                await publish;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
            }
        }
        finally
        {
            // The killed API's backend is still asleep inside the uncommitted UPDATE (holding the row lock): end it, then remove the trigger.
            fixture.Stack.AttackerSqlStdin("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND pid <> pg_backend_pid();");
            fixture.Stack.AttackerSqlStdin("DROP TRIGGER IF EXISTS c12vf1_hold_ready ON export_jobs; DROP FUNCTION IF EXISTS c12vf1_hold_ready();");
        }

        Assert.Equal("Publishing", h.State(job)); // the crash lost the business Ready commit
        h.Fixture.Stack.Compose("up -d --no-deps --wait api", 180);

        var until = DateTimeOffset.UtcNow.AddSeconds(240);
        HttpResult last;
        do
        {
            last = await h.RunAsync(s.Clerk, session, job);
            if (last.ErrorCode != "EXPORT_STEP_IN_PROGRESS")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); // the dead step's lease expires first
        }
        while (DateTimeOffset.UtcNow < until);

        Assert.True(last.IsSuccess, last.Body);
        Assert.Equal("Ready", last.Root.GetProperty("exportJobState").GetString());
        // Exactly one publication: the Authority's bind was not repeated (same instant, same signature, one journal entry) and not revoked.
        Assert.Equal(publishedOn, Authority($"SELECT published_on::text FROM export_authorizations WHERE export_job_id = '{job:D}';"));
        Assert.Equal(signature, Authority($"SELECT encode(sha256(published_statement_signature), 'hex') FROM export_authorizations WHERE export_job_id = '{job:D}';"));
        Assert.Equal("", Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';"));
        Assert.Equal("1", Authority($"SELECT count(*) FROM security_journal_entries WHERE journal_event_kind = 'ExportPublished' AND journal_event_body_json LIKE '%{job:D}%';"));
        Assert.Equal("0", Authority($"SELECT count(*) FROM security_journal_entries WHERE journal_event_body_json LIKE '%{job:D}%' AND journal_event_body_json LIKE '%PUBLICATION_CONFLICT%';"));
        Assert.Equal("", h.BusinessScalar($"SELECT coalesce(invalidation_reason_code, '') FROM export_jobs WHERE export_job_id = '{job:D}';"));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_content_kind_name = 'Manifest' AND part_committed_on IS NOT NULL;"));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'EXPORT_GENERATED' AND target_entity_id = '{job:D}';"));

        // The manifest equals the Authority digest and the artifact downloads.
        var authorityDigest = Authority($"SELECT encode(published_manifest_sha256, 'hex') FROM export_authorizations WHERE export_job_id = '{job:D}';");
        Assert.Equal(authorityDigest, h.BusinessScalar($"SELECT manifest_sha256_hex FROM export_jobs WHERE export_job_id = '{job:D}';"));
        var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
        Assert.Equal(authorityDigest, Convert.ToHexStringLower(SHA256.HashData(entries["manifest.json"])));
    }

    // ------------------------------------------------------------------ R2

    /// <summary>
    /// The sectest business key infrastructure: the local development keyring (compose.yaml: <c>Encryption__KeyProvider: LocalDevelopment</c>,
    /// root key <c>LOCAL_DEV_KEK_BASE64</c> of the test-only .env, no versioned keyring table, so version 1). This mirrors its published
    /// scheme (HKDF-SHA256 per organization and purpose, AES-256-GCM wrap whose associated data names organization, purpose and version) as
    /// an attacker holding that key material would; the control case proves the mirror is exact.
    /// </summary>
    private static class SectestKeyring
    {
        private static readonly byte[] RootSalt = Encoding.ASCII.GetBytes("DynamicForms/LocalKeyring/Root/v1");
        private static readonly byte[] DerivationDomain = Encoding.ASCII.GetBytes("DynamicForms/LocalKeyring/Kek/v1");
        private static readonly byte[] WrapDomain = Encoding.ASCII.GetBytes("DynamicForms/LocalKeyring/DekWrap/v1");

        private static byte[] Context(byte[] domain, Guid organization, string purpose, int version)
        {
            var token = Encoding.ASCII.GetBytes(purpose);
            var bytes = new byte[domain.Length + 16 + 4 + token.Length + 4];
            domain.CopyTo(bytes, 0);
            var offset = domain.Length;
            organization.TryWriteBytes(bytes.AsSpan(offset, 16), bigEndian: true, out _);
            offset += 16;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset, 4), token.Length);
            offset += 4;
            token.CopyTo(bytes, offset);
            offset += token.Length;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset, 4), version);
            return bytes;
        }

        private static byte[] Kek(Guid organization, string purpose) =>
            HKDF.Expand(HashAlgorithmName.SHA256, HKDF.Extract(HashAlgorithmName.SHA256, Root(), RootSalt), 32, Context(DerivationDomain, organization, purpose, 1));

        private static byte[] Root()
        {
            var envFile = Path.Combine(ComposeStack.DockerDirectory, File.Exists(Path.Combine(ComposeStack.DockerDirectory, ".env")) ? ".env" : "env.example");
            var line = File.ReadAllLines(envFile).Select(l => l.Trim()).Last(l => l.StartsWith("LOCAL_DEV_KEK_BASE64=", StringComparison.Ordinal));
            return Convert.FromBase64String(line["LOCAL_DEV_KEK_BASE64=".Length..].Trim('"'));
        }

        public static byte[] Unwrap(Guid organization, string purpose, byte[] wrapped)
        {
            var plain = new byte[wrapped.Length - 28];
            using var aes = new AesGcm(Kek(organization, purpose), 16);
            aes.Decrypt(wrapped.AsSpan(0, 12), wrapped.AsSpan(12, plain.Length), wrapped.AsSpan(12 + plain.Length, 16), plain, Context(WrapDomain, organization, purpose, 1));
            return plain;
        }

        public static byte[] Wrap(Guid organization, string purpose, byte[] key)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[key.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(Kek(organization, purpose), 16);
            aes.Encrypt(nonce, key, cipher, tag, Context(WrapDomain, organization, purpose, 1));
            return [.. nonce, .. cipher, .. tag];
        }

        public static string Reference(Guid organization, string purpose) => "localdev:" + organization.ToString("D") + ":" + purpose + ":1";
    }

    [Theory]
    [InlineData("control-same-purpose")]
    [InlineData("document-key-and-reference")]
    [InlineData("document-key-export-reference")]
    [InlineData("field-value-key-and-reference")]
    public async Task R2APartKeyReWrappedUnderAnotherPurposesKeyIsRefusedBeforeTheFirstByteWhileAFreshSamePurposeWrapStillDownloads(string variant)
    {
        var (h, session) = await WorkspaceAsync("c12vf1-r2-" + variant, records: 1, document: true);
        var s = h.Scenario;
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true));
        var part = h.BusinessScalar($"SELECT export_job_part_id || '|' || encode(wrapped_data_key_bytes, 'hex') || '|' || encryption_key_reference FROM export_job_parts WHERE export_job_id = '{job:D}' AND part_committed_on IS NOT NULL ORDER BY part_sequence_number LIMIT 1;").Split('|');
        Assert.Equal(SectestKeyring.Reference(s.OrganizationId, "export-artifact"), part[2]);

        // The real data key, unwrapped with the export-artifact key (fails here if the mirror were inexact).
        var dataKey = SectestKeyring.Unwrap(s.OrganizationId, "export-artifact", Convert.FromHexString(part[1]));
        var (purpose, reference) = variant switch
        {
            "control-same-purpose" => ("export-artifact", SectestKeyring.Reference(s.OrganizationId, "export-artifact")),
            "document-key-and-reference" => ("document", SectestKeyring.Reference(s.OrganizationId, "document")),
            "document-key-export-reference" => ("document", SectestKeyring.Reference(s.OrganizationId, "export-artifact")),
            _ => ("field-value", SectestKeyring.Reference(s.OrganizationId, "field-value")),
        };
        var rewrapped = SectestKeyring.Wrap(s.OrganizationId, purpose, dataKey);
        CryptographicOperations.ZeroMemory(dataKey);
        h.HostileSql($"UPDATE export_job_parts SET wrapped_data_key_bytes = '\\x{Convert.ToHexStringLower(rewrapped)}'::bytea, encryption_key_reference = '{reference}' WHERE export_job_part_id = '{part[0]}';", "export_job_parts");
        Assert.NotEqual(part[1], h.BusinessScalar($"SELECT encode(wrapped_data_key_bytes, 'hex') FROM export_job_parts WHERE export_job_part_id = '{part[0]}';"));

        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", s.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.True(authorization.IsSuccess, authorization.Body);
        var download = await h.DownloadAsync(s.Clerk, session, job, authorization.Root.GetProperty("downloadAuthorizationId").GetGuid());
        if (variant == "control-same-purpose")
        {
            Assert.Equal(200, download.Status);
            Assert.NotEmpty(C12ExportHarness.Entries(download.Bytes)["manifest.json"]);
            Assert.Equal("Ready", h.State(job));
            return;
        }

        Assert.Equal(409, download.Status);
        Assert.False(download.Bytes.Length >= 2 && download.Bytes[0] == (byte)'P' && download.Bytes[1] == (byte)'K'); // nothing before the first byte
        Assert.Equal("Invalidated", h.State(job));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND detection_source_name = 'ExportDownload';") >= 1);
        Assert.NotEqual("", Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';"));
    }

    // ------------------------------------------------------------------ R3 (the part the product supports today)

    [Fact]
    public async Task R3ADownloadAuthorizationIsRefusedFromAnotherOrganizationsContextAndReleasesNoByte()
    {
        var (h, session) = await WorkspaceAsync("c12vf1-r3", records: 1);
        var s = h.Scenario;
        var other = new StageBScenario(fixture, "c12vf1-r3-other");
        await other.BootstrapAsync();
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var authorization = await h.AuthorizeDownloadAsync(s.Clerk, session, job);

        // The same person's assertion naming another organization (the context a future switch would produce; MO-2 is not built).
        using var http = new HttpClient { BaseAddress = new Uri(StageBFixture.ApiBaseAddress) };
        foreach (var path in new[] { $"/api/v1/exports/{job:D}/content?downloadAuthorizationId={authorization:D}", $"/api/v1/exports/{job:D}" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", StageBScenario.TokenFor(s.Clerk, other.OrganizationId));
            request.Headers.Add("X-Testing-Session-Digest", session);
            using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
            var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
            Assert.NotEqual(200, (int)response.StatusCode);
            Assert.False(body.Length >= 2 && body[0] == (byte)'P' && body[1] == (byte)'K');
        }

        // The job is untouched in its own organization: a new download authorization there still downloads.
        var download = await h.DownloadAsync(s.Clerk, session, job, await h.AuthorizeDownloadAsync(s.Clerk, session, job));
        Assert.Equal(200, download.Status);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{other.OrganizationId:D}' AND event_action LIKE 'EXPORT_%';"));
    }
}
