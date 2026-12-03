using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §12, AC-C12-15; ADR-PB-013 item 4): a hostile BusinessDb writer cannot change what is exported or
/// released — record-list, form-id, operation, authorization-column, state and requester tampering are each refused or invalidated. The
/// writes go through the attacker SQL role (a business DBA), which bypasses the runtime role's grants and triggers. Release-testing only (C-131; executed under C-211).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportHostileDatabaseTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, Guid Job, string Session)> SubmittedAsync(string name, int records = 2)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C12ExportHarness(s);
        for (var i = 0; i < records; i++)
        {
            await s.CreateAccusedAsync(s.Clerk);
        }

        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.True(submitted.IsSuccess, submitted.Body);
        return (h, submitted.Root.GetProperty("exportJobId").GetGuid(), session);
    }

    [Theory]
    [InlineData("DELETE FROM export_job_records WHERE export_job_id = '{0}' AND record_sequence_number = 2;")]
    [InlineData("UPDATE export_job_records SET form_definition_id = gen_random_uuid() WHERE export_job_id = '{0}' AND record_sequence_number = 1;")]
    [InlineData("UPDATE export_job_records SET exported_committed_operation_id = gen_random_uuid() WHERE export_job_id = '{0}' AND record_sequence_number = 1;")]
    [InlineData("UPDATE export_job_records SET form_record_id = gen_random_uuid() WHERE export_job_id = '{0}' AND record_sequence_number = 2;")]
    public async Task TamperedRecordHintsInvalidateTheJob(string sql)
    {
        var (h, job, session) = await SubmittedAsync("c12-hostile-records");
        // A business DBA bypasses the business guard trigger; the Authority-held record-set digest is what refuses the tampered hints.
        h.HostileSql(string.Format(System.Globalization.CultureInfo.InvariantCulture, sql, job.ToString("D")), "export_job_records");
        var ran = await h.RunAsync(h.Scenario.Clerk, session, job);
        Assert.Equal("EXPORT_INVALIDATED", ran.ErrorCode);
        Assert.Equal("Invalidated", h.BusinessScalar($"SELECT export_job_state FROM export_jobs WHERE export_job_id = '{job:D}';"));
    }

    [Fact]
    public async Task ResettingStateAndSwappingTheRequesterReleaseNothing()
    {
        var (h, job, session) = await SubmittedAsync("c12-hostile-state", records: 1);
        Assert.Equal("Ready", (await h.RunAsync(h.Scenario.Clerk, session, job)).Root.GetProperty("exportJobState").GetString());
        var etag = "\"" + job.ToString("D") + ":" + h.BusinessScalar($"SELECT job_revision_number FROM export_jobs WHERE export_job_id = '{job:D}';") + "\"";
        Assert.True((await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/cancel", h.Scenario.Clerk, session, null, ifMatch: etag)).IsSuccess);
        h.Fixture.Stack.AttackerSqlStdin($"ALTER TABLE export_jobs DISABLE TRIGGER trg_export_jobs_guard; UPDATE export_jobs SET export_job_state = 'Ready', terminal_on = NULL WHERE export_job_id = '{job:D}'; ALTER TABLE export_jobs ENABLE TRIGGER trg_export_jobs_guard;");
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.False(authorization.IsSuccess); // the Authority revoked the authorization at cancel

        h.Fixture.Stack.AttackerSqlStdin($"ALTER TABLE export_jobs DISABLE TRIGGER trg_export_jobs_guard; UPDATE export_jobs SET requested_by_user_id = '{h.Scenario.Reader.AuthorityUserId:D}' WHERE export_job_id = '{job:D}'; ALTER TABLE export_jobs ENABLE TRIGGER trg_export_jobs_guard;", throwOnError: false);
        var readerSession = await h.SessionAsync(h.Scenario.Reader);
        var swapped = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Reader, readerSession, new { useDevelopmentStepUp = true });
        Assert.Equal(404, (int)swapped.Status);
    }

    [Fact]
    public async Task TheSchemaTriggerRefusesIdentityRewritesAndBackwardTransitionsUnlessDisabled()
    {
        var (h, job, _) = await SubmittedAsync("c12-hostile-trigger", records: 1);
        var identity = h.Fixture.Stack.AttackerSqlStdin($"UPDATE export_jobs SET requested_by_user_id = gen_random_uuid() WHERE export_job_id = '{job:D}';", throwOnError: false);
        Assert.Contains("EXPORT_JOB_IDENTITY_IMMUTABLE", identity, StringComparison.Ordinal);
        var backwards = h.Fixture.Stack.AttackerSqlStdin($"UPDATE export_jobs SET export_job_state = 'Ready', ready_on = now(), expires_on = now(), manifest_sha256_hex = repeat('0', 64) WHERE export_job_id = '{job:D}';", throwOnError: false);
        Assert.Contains("EXPORT_JOB_TRANSITION_REFUSED", backwards, StringComparison.Ordinal);

        // C12 review finding 14: the expiry hints are set once; extending the generation deadline or the scope expiry is refused.
        var deadline = h.Fixture.Stack.AttackerSqlStdin($"UPDATE export_jobs SET generation_deadline_on = generation_deadline_on + interval '30 days' WHERE export_job_id = '{job:D}';", throwOnError: false);
        Assert.Contains("EXPORT_JOB_EXPIRY_IMMUTABLE", deadline, StringComparison.Ordinal);
    }

    // ---- C-211 focused Stage B additions (AC-C12-15; ADR-PB-013 item 4; real database enforcement) ----

    private static void AssertNothingReleased(C12ExportHarness h, Guid job)
    {
        Assert.Contains(h.State(job), new[] { "Invalidated", "Failed" });
        Assert.Equal(string.Empty, h.Fixture.Stack.AuthorityObserverSql($"SELECT coalesce(published_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim());
    }

    [Fact]
    public async Task ARemappedParentHintIsRefusedByTheAuthorityAtPublication()
    {
        var s = new StageBScenario(fixture, "c12-hostile-parent");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C12ExportHarness(s);
        var parent = await s.CreateAccusedAsync(s.Clerk);
        var sibling = await s.CreateAccusedAsync(s.Clerk);
        var child = await s.CreateAddressAsync(s.Clerk, parent, "5 Hint Street");
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantExporterAsync(s.AddressFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, related: true, records: [parent, sibling]));
        Assert.True(submitted.IsSuccess, submitted.Body);
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        Assert.Equal(parent.ToString("D"), h.BusinessScalar($"SELECT parent_form_record_id FROM export_job_records WHERE export_job_id = '{job:D}' AND form_record_id = '{child:D}';"));
        // The child now claims the sibling as its parent (the record-set digest does not cover parents; the Authority's edges do).
        h.HostileSql($"UPDATE export_job_records SET parent_form_record_id = '{sibling:D}' WHERE export_job_id = '{job:D}' AND form_record_id = '{child:D}';", "export_job_records");
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("EXPORT_INVALIDATED", ran.ErrorCode);
        AssertNothingReleased(h, job);
    }

    [Fact]
    public async Task ABusinessDatabaseLinkToAnotherRecordsChildIsNotConsulted()
    {
        var s = new StageBScenario(fixture, "c12-hostile-link");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C12ExportHarness(s);
        var parent = await s.CreateAccusedAsync(s.Clerk);
        var own = await s.CreateAddressAsync(s.Clerk, parent, "6 Own Street");
        var elsewhere = await s.CreateAccusedAsync(s.Clerk);
        var foreignChild = await s.CreateAddressAsync(s.Clerk, elsewhere, "7 Foreign Street");
        h.HostileSql($"UPDATE form_record_relationships SET parent_form_record_id = '{parent:D}' WHERE child_form_record_id = '{foreignChild:D}';", "form_record_relationships");
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantExporterAsync(s.AddressFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, related: true, records: [parent]));
        Assert.True(submitted.IsSuccess, submitted.Body);
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_records WHERE export_job_id = '{job:D}' AND form_record_id = '{foreignChild:D}';"));
        var ran = await h.RunAsync(s.Clerk, session, job);
        if (ran.IsSuccess && ran.Root.GetProperty("exportJobState").GetString() == "Ready")
        {
            var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
            Assert.Equal([own], C12ExportHarness.JsonOf(entries[$"records/{parent:D}.json"]).GetProperty("childFormRecordIds").EnumerateArray().Select(c => c.GetGuid()).ToList());
            Assert.DoesNotContain(entries.Keys, k => k.Contains(foreignChild.ToString("D"), StringComparison.Ordinal));
        }
        else
        {
            AssertNothingReleased(h, job); // the tampered link failed the parent's verification: fail closed, nothing extra released
        }
    }

    [Theory]
    [InlineData("version-object")]
    [InlineData("version-number")]
    public async Task ATamperedDocumentVersionRowFailsTheExportClosed(string attack)
    {
        var s = new StageBScenario(fixture, "c12-hostile-docver-" + attack);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        var first = await h.UploadAsync(record, "c12-one.txt", System.Text.Encoding.UTF8.GetBytes("first c12 hostile document"), "text/plain");
        var second = await h.UploadAsync(record, "c12-two.txt", System.Text.Encoding.UTF8.GetBytes("second c12 hostile document"), "text/plain");
        h.HostileSql(attack == "version-object"
            ? $"UPDATE file_attachment_versions a SET storage_object_key = b.storage_object_key FROM file_attachment_versions b WHERE a.file_attachment_id = '{first:D}' AND b.file_attachment_id = '{second:D}';"
            : $"UPDATE file_attachment_versions SET version_number = version_number + 5 WHERE file_attachment_id = '{first:D}';", "file_attachment_versions");
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, documents: true, records: [record]));
        if (!submitted.IsSuccess)
        {
            Assert.InRange((int)submitted.Status, 400, 599); // refused already at submission (verification of the record's items)
            return;
        }

        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.False(ran.IsSuccess && ran.Root.GetProperty("exportJobState").GetString() == "Ready", "a tampered document version was exported: " + ran.Body);
        AssertNothingReleased(h, job);
    }

    [Fact]
    public async Task DeletingAValueRowCannotForgeACompleteExport()
    {
        var s = new StageBScenario(fixture, "c12-hostile-delete-value");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        // Free text is Confidential by default (ADR-PB-004): the family name lives in field_encrypted_values.
        var value = $"FROM field_encrypted_values WHERE form_record_id = '{record:D}' AND field_definition_id = '{s.AccusedFields["family_name"]:D}'";
        Assert.True(h.BusinessCount($"SELECT count(*) {value};") >= 1);
        h.HostileSql($"DELETE {value};", "field_encrypted_values");
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) {value};"));
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var submitted = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        if (!submitted.IsSuccess)
        {
            Assert.InRange((int)submitted.Status, 400, 599);
            return;
        }

        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", ran.ErrorCode);
        Assert.Equal("Failed", h.State(job));
        AssertNothingReleased(h, job);
        Assert.True(h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}';") >= 1);
    }

    [Fact]
    public async Task ResettingTheAuthorizationColumnOrTheManifestHintReleasesNothingExtra()
    {
        var (h, job, session) = await SubmittedAsync("c12-hostile-authcol", records: 1);
        Assert.Equal("Ready", (await h.RunAsync(h.Scenario.Clerk, session, job)).Root.GetProperty("exportJobState").GetString());
        var authorityDigest = h.Fixture.Stack.AuthorityObserverSql($"SELECT encode(published_manifest_sha256, 'hex') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim();

        // A forged manifest hint: the download is verified against the Authority-held digest, never the business column.
        h.HostileSql($"UPDATE export_jobs SET manifest_sha256_hex = repeat('a', 64) WHERE export_job_id = '{job:D}';", "export_jobs");
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Clerk, session, new { useDevelopmentStepUp = true });
        if (authorization.IsSuccess)
        {
            var download = await h.DownloadAsync(h.Scenario.Clerk, session, job, authorization.Root.GetProperty("downloadAuthorizationId").GetGuid());
            if (download.Status == 200)
            {
                var manifest = C12ExportHarness.Entries(download.Bytes)["manifest.json"];
                Assert.Equal(authorityDigest, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(manifest))); // the genuine artifact only
            }
        }

        // The authorization column reset to NULL: the job no longer exists for its requester (one 404), nothing is released.
        h.HostileSql($"UPDATE export_jobs SET authority_export_authorization_id = NULL WHERE export_job_id = '{job:D}';", "export_jobs");
        Assert.Equal((404, "EXPORT_NOT_FOUND"), ((int)(await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", h.Scenario.Clerk, session, null)).Status, (await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", h.Scenario.Clerk, session, null)).ErrorCode));
        var reset = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", h.Scenario.Clerk, session, new { useDevelopmentStepUp = true });
        Assert.Equal(404, (int)reset.Status);
    }

    private async Task<(C12ExportHarness H, Guid Job, string Session)> ReaderReadyAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C12ExportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        await h.ShareAsync(record, s.Reader, ["given_name"], expiresOn: DateTimeOffset.UtcNow.AddHours(3));
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        var session = await h.SessionAsync(s.Reader);
        var job = await h.ReadyExportAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        Assert.NotEqual(string.Empty, h.BusinessScalar($"SELECT coalesce(scope_expires_on::text, '') FROM export_jobs WHERE export_job_id = '{job:D}';"));
        Assert.NotEqual(string.Empty, h.Fixture.Stack.AuthorityObserverSql($"SELECT coalesce(scope_expires_on::text, '') FROM export_authorizations WHERE export_job_id = '{job:D}';").Trim());
        return (h, job, session);
    }

    [Fact]
    public async Task TheBusinessRuntimeRoleCannotDeleteRewriteOrMoveExportRowsBackwards()
    {
        var (h, job, session) = await ReaderReadyAsync("c12-runtime-business");
        var j = $"WHERE export_job_id = '{job:D}'";

        // No DELETE privilege on any export table.
        foreach (var table in new[] { "export_jobs", "export_job_records", "export_job_parts" })
        {
            Assert.Contains("permission denied", h.BusinessRuntimeSql($"DELETE FROM {table} {j};"), StringComparison.OrdinalIgnoreCase);
        }

        // Columns outside the column grants: permission denied before any trigger.
        Assert.Contains("permission denied", h.BusinessRuntimeSql($"UPDATE export_jobs SET requested_by_user_id = gen_random_uuid() {j};"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permission denied", h.BusinessRuntimeSql($"UPDATE export_job_records SET form_record_id = gen_random_uuid() {j};"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permission denied", h.BusinessRuntimeSql($"UPDATE export_job_parts SET ciphertext_sha256_hex = repeat('0', 64) {j};"), StringComparison.OrdinalIgnoreCase);

        // Granted columns are guarded by the real triggers.
        Assert.Contains("EXPORT_JOB_AUTHORIZATION_IMMUTABLE", h.BusinessRuntimeSql($"UPDATE export_jobs SET authority_export_authorization_id = gen_random_uuid() {j};"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_EXPIRY_IMMUTABLE", h.BusinessRuntimeSql($"UPDATE export_jobs SET expires_on = expires_on + interval '30 days' {j};"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_EXPIRY_IMMUTABLE", h.BusinessRuntimeSql($"UPDATE export_jobs SET scope_expires_on = scope_expires_on + interval '30 days' {j};"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_TRANSITION_REFUSED", h.BusinessRuntimeSql($"UPDATE export_jobs SET export_job_state = 'Generating' {j};"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_REVISION_LOWERED", h.BusinessRuntimeSql($"UPDATE export_jobs SET job_revision_number = job_revision_number - 1 {j};"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_PART_TRANSITION_REFUSED", h.BusinessRuntimeSql($"UPDATE export_job_parts SET part_committed_on = now() + interval '1 day' {j} AND part_committed_on IS NOT NULL;"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_PART_TRANSITION_REFUSED", h.BusinessRuntimeSql($"UPDATE export_job_parts SET wrapped_data_key_bytes = '\\x00'::bytea {j};"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_RECORD_IMMUTABLE", h.BusinessRuntimeSql($"UPDATE export_job_records SET export_job_part_id = gen_random_uuid() {j} AND export_job_part_id IS NOT NULL;"), StringComparison.Ordinal);

        // Cancel, then a terminal job stays terminal for the runtime role too.
        Assert.True((await h.CancelAsync(h.Scenario.Reader, session, job)).IsSuccess);
        Assert.Contains("EXPORT_JOB_TRANSITION_REFUSED", h.BusinessRuntimeSql($"UPDATE export_jobs SET export_job_state = 'Ready' {j};"), StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_TERMINAL", h.BusinessRuntimeSql($"UPDATE export_jobs SET terminal_on = now() + interval '1 day' {j};"), StringComparison.Ordinal);
        // The role really is the runtime role, not a superuser.
        Assert.Contains(C12ExportHarness.BusinessRuntimeRole + "|false", h.BusinessRuntimeSql("SELECT current_user || '|' || (SELECT rolsuper::text FROM pg_roles WHERE rolname = current_user);"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheAuthorityRuntimeRoleCannotDeleteOrRewriteRevocationPublicationOrConsumption()
    {
        var (h, job, session) = await ReaderReadyAsync("c12-runtime-authority");
        var consumed = await h.AuthorizeDownloadAsync(h.Scenario.Reader, session, job);
        Assert.Equal(200, (await h.DownloadAsync(h.Scenario.Reader, session, job, consumed)).Status);
        var a = $"WHERE export_job_id = '{job:D}'";
        Assert.Contains("permission denied", h.AuthorityRuntimeSql($"DELETE FROM export_authorizations {a};"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permission denied", h.AuthorityRuntimeSql($"DELETE FROM export_download_authorizations WHERE export_download_authorization_id = '{consumed:D}';"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bound once per job", h.AuthorityRuntimeSql($"UPDATE export_authorizations SET published_manifest_sha256 = '\\x00'::bytea {a};"), StringComparison.Ordinal);
        Assert.Contains("bound once per job", h.AuthorityRuntimeSql($"UPDATE export_authorizations SET artifact_expires_on = artifact_expires_on + interval '30 days' {a};"), StringComparison.Ordinal);
        Assert.Contains("scope is immutable", h.AuthorityRuntimeSql($"UPDATE export_authorizations SET record_set_digest = '\\x00'::bytea {a};"), StringComparison.Ordinal);
        Assert.Contains("can only move earlier", h.AuthorityRuntimeSql($"UPDATE export_authorizations SET scope_expires_on = scope_expires_on + interval '30 days' {a} AND scope_expires_on IS NOT NULL;")
            + h.AuthorityRuntimeSql($"UPDATE export_authorizations SET scope_expires_on = NULL {a} AND scope_expires_on IS NOT NULL;"), StringComparison.Ordinal);
        Assert.Contains("single-use and immutable", h.AuthorityRuntimeSql($"UPDATE export_download_authorizations SET download_authorization_consumed_on = NULL WHERE export_download_authorization_id = '{consumed:D}';"), StringComparison.Ordinal);

        Assert.True((await h.CancelAsync(h.Scenario.Reader, session, job)).IsSuccess);
        Assert.Contains("revoked export authorization is final", h.AuthorityRuntimeSql($"UPDATE export_authorizations SET authorization_revoked_on = NULL, authorization_revocation_reason_code = NULL {a};"), StringComparison.Ordinal);
        Assert.Contains(C12ExportHarness.AuthorityRuntimeRole + "|false", h.AuthorityRuntimeSql("SELECT current_user || '|' || (SELECT rolsuper::text FROM pg_roles WHERE rolname = current_user);"), StringComparison.Ordinal);
    }
}
