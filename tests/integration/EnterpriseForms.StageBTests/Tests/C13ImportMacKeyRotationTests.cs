using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §3.9; AC-C13-10 "MAC key rotation keeps detection"; C-221 residual, §18.5): the product has no rotation
/// operation (that stays a Phase C16 obligation, roadmap R14), so this class simulates an operator rotation on the real stack exactly as a
/// rotation would leave it: a new <c>import_duplicate_mac_keys</c> row, version 2, holding a fresh random 256-bit MAC key wrapped under the
/// organization's <c>import-duplicate-mac</c> purpose of the stack's business keyring, inserted by a privileged session (the table is
/// insert-only for the runtime role; an insert fires no guard trigger). It then shows that
/// <list type="bullet">
/// <item>a source key committed under version 1 is still detected by a later duplicate-detecting import whose dry run and approval happen
/// under version 2 — a Ledger collision that blocks the approval until an explicit, recorded choice is made (no silent merge);</item>
/// <item>that import stores its row MACs and its keyed source digest under version 2, computed with the inserted key itself (not version 1's
/// key under a new number);</item>
/// <item>a key committed under version 2 is detected by a further import.</item>
/// </list>
/// The wrapped version 2 is genuine: the stack's business key provider is the local development keyring (<c>compose.yaml</c>:
/// <c>Encryption__KeyProvider: LocalDevelopment</c>, root key <c>LOCAL_DEV_KEK_BASE64</c> from the test-only <c>.env</c>, no versioned
/// keyring table, so keyring version 1). <see cref="SectestKeyring"/> mirrors its published scheme, as
/// <c>C12VerificationFollowUpTests.SectestKeyring</c> does for the export purpose; the test first proves the mirror exact by unwrapping the
/// stack's own version 1 row (AES-GCM authentication over the organization/purpose/version AAD) and recomputing the ledger MACs the stack
/// wrote under it. Copying version 1's wrapped bytes would unwrap to the same key and test nothing, so the version 2 key is fresh and its
/// use is proven by recomputing the stored version 2 MACs. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportMacKeyRotationTests(StageBFixture fixture)
{
    private const string Header = "given_name,family_name,date_of_birth,case_status,source_key";

    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    /// <summary>An Accused CSV whose rows carry exactly the given source keys (the duplicate-ledger identity).</summary>
    private static byte[] Csv(params (string Given, string Key)[] rows) =>
        Encoding.UTF8.GetBytes(string.Join("\r\n", new[] { Header }.Concat(rows.Select((r, i) => $"{r.Given},Rotation,1990-02-0{i + 1},open,{r.Key}"))) + "\r\n");

    /// <summary>The published record-key MAC (<c>ImportDigests.RecordKeyMac</c>): HMAC-SHA-256(key, domain ‖ target form ‖ NFC source key).</summary>
    private static string RecordKeyMac(byte[] macKey, Guid formDefinitionId, string sourceRecordKey) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(macKey, Encoding.UTF8.GetBytes("DynamicForms/ImportRecordKey/v1\n" + formDefinitionId.ToString("D") + "\n" + sourceRecordKey.Normalize(NormalizationForm.FormC))));

    private static int LedgerHolding(C13ImportHarness h, int version, string mac) =>
        h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{h.Scenario.OrganizationId:D}' AND target_form_definition_id = '{h.Scenario.AccusedFormId:D}' AND duplicate_key_kind_name = 'RecordKey' AND duplicate_mac_key_version = {version} AND source_key_mac_hex = '{mac}';");

    private static int ResolvedEvents(C13ImportHarness h) =>
        h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{h.Scenario.OrganizationId:D}' AND event_action = 'IMPORT_DUPLICATES_RESOLVED';");

    /// <summary>
    /// A dry run that must report exactly one Ledger collision, on the job's first item (the colliding key is always the first row): the
    /// approval is refused until a choice is recorded; Exclude is recorded (audited, returned on the job) and the rest is approved.
    /// </summary>
    private static async Task<Guid> DetectedAndExcludedAsync(C13ImportHarness h, string session, byte[] source, string what)
    {
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, source, C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal("ReviewRequired", dryRun.Root.GetProperty("importJobState").GetString());
        var group = Assert.Single(dryRun.Root.GetProperty("collisionGroups").EnumerateArray());
        Assert.Equal("Ledger", group.GetProperty("collisionKind").GetString());
        var firstRow = int.Parse(h.BusinessScalar($"SELECT row_number FROM import_job_rows WHERE import_job_id = '{job:D}' ORDER BY item_ordinal LIMIT 1;"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(new[] { firstRow }, group.GetProperty("rowNumbers").EnumerateArray().Select(r => r.GetInt32()).ToArray());

        // No silent merge: without a recorded choice the approval is refused and nothing is bound at the Authority.
        Assert.Equal("IMPORT_DUPLICATES_UNRESOLVED", (await h.ApproveAsync(s.Clerk, session, job)).ErrorCode);
        Assert.Equal(string.Empty, h.AuthorizationId(job));

        var resolvedBefore = ResolvedEvents(h);
        var resolved = await h.SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/duplicates", s.Clerk, session,
            new { choices = new[] { new { collisionGroup = group.GetProperty("collisionGroup").GetInt32(), choice = "Exclude" } } });
        Assert.True(resolved.IsSuccess, resolved.Body);
        Assert.Equal("Exclude", Assert.Single(resolved.Root.GetProperty("collisionGroups").EnumerateArray()).GetProperty("choice").GetString());
        Assert.True(ResolvedEvents(h) > resolvedBefore, $"{what}: the choice is audited");
        var approved = await h.ApproveAsync(s.Clerk, session, job);
        Assert.True(approved.IsSuccess, approved.Body);
        Assert.Equal(1, h.AuthorityApproved(job)); // the colliding item is not approved
        return job;
    }

    [Fact]
    public async Task ASimulatedOperatorRotationKeepsVersionOneKeysDetectedStoresVersionTwoMacsAndDetectsVersionTwoKeys()
    {
        var (h, session) = await WorkspaceAsync("c13-mac-key-rotation");
        using var _ = h;
        var s = h.Scenario;
        var org = s.OrganizationId;
        var form = s.AccusedFormId;

        // Import A before the rotation: its approval creates MAC key version 1; R1 and R2 are committed and written to the ledger under it.
        var first = await h.ImportedAsync(s.Clerk, session, form, Csv(("RotationA1", "R1"), ("RotationA2", "R2")), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.Equal(1, h.MacKeyRows());
        Assert.Equal(2, h.AccusedRecordCount());
        Assert.Equal(2, h.LedgerEntries(first, "RecordKey"));

        // The mirror is exact: the stack's own version 1 row unwraps (AES-GCM authenticates organization, purpose and keyring version) and
        // the key reproduces the ledger MACs the stack wrote for R1 and R2.
        var v1 = h.BusinessScalar($"SELECT encode(wrapped_mac_key_bytes, 'hex') || '|' || mac_key_reference FROM import_duplicate_mac_keys WHERE tenant_id = '{org:D}' AND duplicate_mac_key_version = 1;").Split('|');
        Assert.Equal(SectestKeyring.Reference(org, "import-duplicate-mac"), v1[1]);
        var v1Key = SectestKeyring.Unwrap(org, "import-duplicate-mac", Convert.FromHexString(v1[0]));
        Assert.Equal(32, v1Key.Length);
        Assert.Equal(1, LedgerHolding(h, 1, RecordKeyMac(v1Key, form, "R1")));
        Assert.Equal(1, LedgerHolding(h, 1, RecordKeyMac(v1Key, form, "R2")));

        // The simulated operator rotation: a fresh random key, wrapped as the keyring wraps it, inserted as version 2 with the canonical
        // reference of the organization's import-duplicate-mac scope. A genuinely different key (not version 1's bytes renumbered).
        var v2Key = RandomNumberGenerator.GetBytes(32);
        Assert.False(v2Key.AsSpan().SequenceEqual(v1Key));
        var v2Wrapped = SectestKeyring.Wrap(org, "import-duplicate-mac", v2Key);
        Assert.Equal(v2Key, SectestKeyring.Unwrap(org, "import-duplicate-mac", v2Wrapped));
        h.Fixture.Stack.AttackerSqlStdin($"INSERT INTO import_duplicate_mac_keys (import_duplicate_mac_key_id, tenant_id, duplicate_mac_key_version, wrapped_mac_key_bytes, mac_key_reference, mac_key_created_on) VALUES ('{Guid.CreateVersion7():D}', '{org:D}', 2, decode('{Convert.ToHexStringLower(v2Wrapped)}', 'hex'), '{SectestKeyring.Reference(org, "import-duplicate-mac")}', now());");
        Assert.Equal(2, h.MacKeyRows());

        // (a) Import B after the rotation: R1 (committed under version 1 only) and R3 (new). R1 is in the ledger under version 1 and not under
        // version 2, so detecting it needs the retained version 1. The collision needs an explicit, recorded choice (Exclude).
        Assert.Equal(0, LedgerHolding(h, 2, RecordKeyMac(v2Key, form, "R1")));
        var second = await DetectedAndExcludedAsync(h, session, Csv(("RotationB1", "R1"), ("RotationB3", "R3")), "import B");

        // (b) B's approval stored its MACs under the current version 2 — the R3 row's MAC is the inserted key's MAC, not version 1's — and its
        // keyed source digest is under version 2; the excluded R1 row holds no MAC.
        Assert.Equal(1, h.RowsWithLedgerMac(second));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{second:D}' AND duplicate_mac_key_version IS DISTINCT FROM 2 AND source_key_mac_hex IS NOT NULL;"));
        Assert.Equal(RecordKeyMac(v2Key, form, "R3"), h.BusinessScalar($"SELECT source_key_mac_hex FROM import_job_rows WHERE import_job_id = '{second:D}' AND duplicate_mac_key_version = 2;"));
        Assert.NotEqual(RecordKeyMac(v1Key, form, "R3"), RecordKeyMac(v2Key, form, "R3"));
        Assert.Equal("2", h.BusinessScalar($"SELECT source_digest_mac_key_version FROM import_jobs WHERE import_job_id = '{second:D}';"));
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, second)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(3, h.AccusedRecordCount()); // R1 not imported a second time
        Assert.Equal(1, LedgerHolding(h, 2, RecordKeyMac(v2Key, form, "R3")));
        Assert.Equal(0, LedgerHolding(h, 1, RecordKeyMac(v1Key, form, "R3")));
        Assert.Equal("2", h.BusinessScalar($"SELECT duplicate_mac_key_version FROM import_duplicate_keys WHERE import_job_id = '{second:D}' AND duplicate_key_kind_name = 'SourceDigest';"));

        // (c) Import C: R3 (committed under version 2 only) is detected the same way; R4 is new.
        var third = await DetectedAndExcludedAsync(h, session, Csv(("RotationC3", "R3"), ("RotationC4", "R4")), "import C");
        Assert.Equal(RecordKeyMac(v2Key, form, "R4"), h.BusinessScalar($"SELECT source_key_mac_hex FROM import_job_rows WHERE import_job_id = '{third:D}' AND duplicate_mac_key_version = 2;"));
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, third)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(4, h.AccusedRecordCount()); // R3 not imported a second time

        // The rotation created nothing else and nothing looked like tampering.
        Assert.Equal(2, h.MacKeyRows());
        Assert.Equal(0, h.ImportIncidents());
        CryptographicOperations.ZeroMemory(v1Key);
        CryptographicOperations.ZeroMemory(v2Key);
    }

    /// <summary>
    /// The sectest business keyring (local development keyring, keyring version 1), mirrored from its published scheme: KEK =
    /// HKDF-SHA256-Expand(HKDF-Extract(root, "DynamicForms/LocalKeyring/Root/v1"), "DynamicForms/LocalKeyring/Kek/v1" ‖ organization ‖ purpose
    /// ‖ version); wrap = nonce ‖ AES-256-GCM(KEK, key, AAD "DynamicForms/LocalKeyring/DekWrap/v1" ‖ organization ‖ purpose ‖ version) ‖ tag.
    /// The same mirror as <c>C12VerificationFollowUpTests.SectestKeyring</c>; the test proves it exact against the stack's own version 1 row.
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
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset, 4), token.Length);
            offset += 4;
            token.CopyTo(bytes, offset);
            offset += token.Length;
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset, 4), version);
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
}
