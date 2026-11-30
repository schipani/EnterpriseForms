using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §3.4, §3.6 "Evidence-derived results", §16.2 first review B1, PR #99 CodeQL fix; AC-C13-11, -12, -16):
/// fidelity to the REAL Authority's private import contract, which a lenient test fake once masked. The original defective evidence request
/// shape (both <c>import_authorization_id</c> and <c>import_job_id</c>) is sent raw to the real internal endpoint exactly as the business
/// sends it (business workload credential plus the user's delegated assertion); whatever the Authority's JSON binding does with the extra
/// member, it must not select another authorization. The corrected shape serves the job; registration, execution, cancellation and the
/// sweeper's cleanup then run on the real stack and every final count is compared with the Authority's own tables. The registration
/// command is exercised directly on the ordinary security-command route: approved items only, at most once, idempotent replay of a
/// different composition. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportAuthorityContractTests(StageBFixture fixture)
{
    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    [Fact]
    public async Task TheOriginalEvidenceShapeCannotSelectAnotherAuthorizationAndTheCorrectedShapeDrivesTheJobToAuthorityDerivedResults()
    {
        var (h, session) = await WorkspaceAsync("c13-contract-evidence");
        using var _ = h;
        var s = h.Scenario;
        var org = s.OrganizationId;
        var jobA = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(3, "Alpha"), C13ImportHarness.AccusedCsvMapping());
        var jobB = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Beta"), C13ImportHarness.AccusedCsvMapping());
        var authA = h.AuthorizationId(jobA);
        var authB = h.AuthorizationId(jobB);
        Assert.NotEqual(string.Empty, authA);
        Assert.NotEqual(authA, authB);

        // The original defective shape, raw, with job A and B's authorization (and the reverse). The real Authority's JSON options decide whether
        // the unknown member is refused or ignored; either way it must never answer with another job's authorization.
        foreach (var (job, otherAuthorization, ownAuthorization, items) in new[] { (jobA, authB, authA, 3), (jobB, authA, authB, 2) })
        {
            var defective = await h.RawEvidenceAsync(new { organization_id = org, import_authorization_id = Guid.Parse(otherAuthorization), import_job_id = job, offset = 0, limit = 250 }, s.Clerk);
            C13ImportHarness.Note($"defective evidence shape (both ids) on the real Authority: {(int)defective.Status} {defective.ErrorCode ?? "(no error code)"}");
            if (defective.IsSuccess)
            {
                Assert.Equal(ownAuthorization, defective.Root.GetProperty("import_authorization_id").GetString());
                Assert.Equal(job, defective.Root.GetProperty("import_job_id").GetGuid());
                Assert.Equal(items, defective.Root.GetProperty("approved_item_count").GetInt32());
                Assert.NotEqual(otherAuthorization, defective.Root.GetProperty("import_authorization_id").GetString());
            }
            else
            {
                Assert.InRange((int)defective.Status, 400, 499);
            }
        }

        // The authorization id alone cannot select anything (the job id is the only lookup).
        var byAuthorization = await h.RawEvidenceAsync(new { organization_id = org, import_authorization_id = Guid.Parse(authA), offset = 0, limit = 250 }, s.Clerk);
        Assert.False(byAuthorization.IsSuccess, byAuthorization.Body);

        // The corrected shape (what the business sends since the CodeQL fix): the job's own authorization and its approved items, unregistered.
        var corrected = await h.RawEvidenceAsync(new { organization_id = org, import_job_id = jobA, offset = 0, limit = 250 }, s.Clerk);
        Assert.True(corrected.IsSuccess, corrected.Body);
        Assert.Equal(authA, corrected.Root.GetProperty("import_authorization_id").GetString());
        Assert.Equal(3, corrected.Root.GetProperty("items").GetArrayLength());
        Assert.All(corrected.Root.GetProperty("items").EnumerateArray(), i => Assert.False(i.GetProperty("registered").GetBoolean()));
        Assert.True((await h.RawEvidenceAsync(new { organization_id = org, import_job_id = jobA, offset = 0, limit = 250 }, null)).IsSuccess); // the sweeper's workload-only read
        Assert.False((await h.RawEvidenceAsync(new { organization_id = org, import_job_id = jobA, offset = 0, limit = 250 }, s.Reader)).IsSuccess); // another member: one 404
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await h.RawEvidenceAsync(new { organization_id = org, import_job_id = jobA, offset = -1, limit = 250 }, s.Clerk)).Status);

        // Revoke keeps the "exactly one identifier" rule: the two-identifier shape is refused and revokes nothing.
        var bothRevoke = await fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/import-authorizations/revoke", TestIdentity.WorkloadToken(),
            new { organization_id = org, import_authorization_id = Guid.Parse(authB), import_job_id = jobA, reason_code = "CANCELLED" }, s.Token(s.Clerk));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bothRevoke.Status);
        Assert.Equal("0", h.Authority($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{org:D}' AND authorization_revoked_on IS NOT NULL;"));

        // Check from another session of the same user is a resume refusal, never a pass.
        var otherSession = await h.SessionAsync(s.Clerk);
        var check = await fixture.Authority.SendAsync(HttpMethod.Post, $"/internal/v1/import-authorizations/{authA}/check", TestIdentity.WorkloadToken(),
            new { organization_id = org, session_digest_base64 = otherSession, item_paths = (string[]?)null }, s.Token(s.Clerk));
        Assert.Equal("IMPORT_RESUME_REQUIRED", check.ErrorCode);

        // Registration and execution proceed with the corrected contract; the terminal counts are the Authority's.
        var ranA = await h.RunAsync(s.Clerk, session, jobA);
        Assert.Equal("Completed", ranA.Root.GetProperty("importJobState").GetString());
        Assert.Equal(h.AuthorityCommitted(jobA), ranA.Root.GetProperty("committedItemCount").GetInt32());
        Assert.Equal(3, h.AuthorityCommitted(jobA));
        Assert.Equal("COMPLETED", h.Authority($"SELECT authorization_revocation_reason_code FROM import_authorizations WHERE import_job_id = '{jobA:D}';"));
        var (status, _, _, report) = await h.ReportAsync(s.Clerk, session, jobA, "Execution");
        Assert.Equal(200, status);
        var rows = C13ImportHarness.CsvRows(report);
        var idColumn = Array.IndexOf(rows[0], "form_record_id");
        var sourceColumn = Array.IndexOf(rows[0], "outcome_source");
        var authorityIds = h.Authority($"SELECT string_agg(derived_form_record_id::text, ',' ORDER BY item_ordinal) FROM import_authorization_items WHERE import_authorization_id = '{authA}' AND first_content_operation_id IS NOT NULL;").Split(',');
        Assert.Equal(authorityIds, rows.Skip(1).Select(r => r[idColumn]).ToArray());
        Assert.All(rows.Skip(1), r => Assert.Equal("AuthorityEvidence", r[sourceColumn]));

        // Cancellation reaches Cancelled with the Authority's (empty) evidence: nothing was registered, nothing is claimed.
        var cancelled = await h.CancelAsync(s.Clerk, session, jobB);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal("Cancelled", cancelled.Root.GetProperty("importJobState").GetString());
        Assert.Equal(0, cancelled.Root.GetProperty("committedItemCount").GetInt32());
        Assert.Equal(2, cancelled.Root.GetProperty("notStartedItemCount").GetInt32());
        Assert.Equal(0, h.AuthorityRegistered(jobB));
        Assert.Equal("CANCELLED|Requester", h.Authority($"SELECT authorization_revocation_reason_code || '|' || authorization_revoked_by_name FROM import_authorizations WHERE import_job_id = '{jobB:D}';"));

        // Cleanup: the real Worker's sweeper erases both jobs' artifacts once they are 7 days terminal (time moved by the DBA; triggers off for it).
        var parts = h.Parts(jobA).Concat(h.Parts(jobB)).ToList();
        Assert.NotEmpty(parts);
        var probe = new AzuriteProbe(fixture.Stack);
        Assert.All(parts, p => Assert.Equal(200, probe.GetBlob(C13ImportHarness.StagingContainer, p.Key).Status));
        h.HostileSql($"UPDATE import_jobs SET terminal_on = terminal_on - interval '8 days' WHERE import_job_id IN ('{jobA:D}', '{jobB:D}');", "import_jobs");
        await C13ImportHarness.WaitSweeperAsync(() => h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id IN ('{jobA:D}', '{jobB:D}') AND artifacts_erased_on IS NOT NULL;") == 2,
            TimeSpan.FromMinutes(4), "erase both jobs' artifacts");
        Assert.All(parts, p => Assert.Equal(404, probe.GetBlob(C13ImportHarness.StagingContainer, p.Key).Status));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_parts WHERE import_job_id IN ('{jobA:D}', '{jobB:D}') AND (wrapped_data_key_bytes IS NOT NULL OR part_purged_on IS NULL);"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id IN ('{jobA:D}', '{jobB:D}') AND (sealed_job_seed_bytes IS NOT NULL OR job_seed_wrapped_key_bytes IS NOT NULL);"));
        Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{org:D}' AND event_action = 'IMPORT_ARTIFACTS_ERASED';"));
        Assert.Equal(409, (await h.ReportAsync(s.Clerk, session, jobA, "Execution")).Status); // the erased report is gone
        Assert.Equal(3, h.AuthorityCommitted(jobA)); // job metadata and the evidence stay
        Assert.Equal(0, h.ImportIncidents());
    }

    [Fact]
    public async Task TheRegistrationCommandAcceptsOnlyApprovedItemsAtMostOnceAndReplaysADifferentCompositionIdempotently()
    {
        var (h, session) = await WorkspaceAsync("c13-contract-register");
        using var _ = h;
        var s = h.Scenario;
        var org = s.OrganizationId;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(60, "Batch"), C13ImportHarness.AccusedCsvMapping());
        var authorization = h.AuthorizationId(job);
        await h.RunUntilAsync(s.Clerk, session, job, () => h.AuthorityCommitted(job) >= 25);
        Assert.InRange(h.AuthorityCommitted(job), 25, 59);
        var registeredBefore = h.AuthorityRegistered(job);
        var registrationsBefore = h.Authority($"SELECT string_agg(item_path || '=' || registered_by_security_command_id::text, ',' ORDER BY item_ordinal) FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND registered_by_security_command_id IS NOT NULL;");

        object Item(int ordinal, int? digestOf = null, Guid? recordId = null)
        {
            var row = h.Authority($"SELECT item_path || '|' || derived_form_record_id || '|' || form_definition_id || '|' || form_version_id FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND item_ordinal = {ordinal};").Split('|');
            var digest = h.Authority($"SELECT encode(item_candidate_digest, 'hex') FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND item_ordinal = {digestOf ?? ordinal};");
            return new { item_path = row[0], form_record_id = recordId ?? Guid.Parse(row[1]), form_definition_id = Guid.Parse(row[2]), form_version_id = Guid.Parse(row[3]), item_candidate_digest_hex = digest, parent_form_record_id = (Guid?)null, form_relationship_definition_id = (Guid?)null, owner_team_id = (Guid?)null };
        }

        async Task<(string? Status, string? Code, string Body)> RegisterAsync(object[] items, string sessionDigest)
        {
            var gate = await fixture.Authority.GateAsync(org);
            var submitted = await fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/security-commands", TestIdentity.WorkloadToken(), new
            {
                organization_id = org,
                command_kind = "RegisterImportedRecords",
                resource = new { resource_kind = "Organization", resource_id = org },
                expected_authorization_revision = gate.GetProperty("authorization_revision").GetInt64(),
                command_payload = new { import_authorization_id = Guid.Parse(authorization), attempt_number = 1, session_digest_base64 = sessionDigest, items },
                change_reason = "harness: direct import registration",
            }, s.Token(s.Clerk), "c13-direct-" + Guid.NewGuid().ToString("N"));
            if (!submitted.IsSuccess)
            {
                return (null, submitted.ErrorCode, submitted.Body);
            }

            var id = submitted.Root.GetProperty("command_id").GetGuid();
            var status = submitted.Root.GetProperty("command_status").GetString();
            var until = DateTimeOffset.UtcNow.AddSeconds(40);
            while (status is not ("Effective" or "Rejected" or "FailedReconciliation") && DateTimeOffset.UtcNow < until)
            {
                await Task.Delay(500, TestContext.Current.CancellationToken);
                var polled = await fixture.Authority.SendAsync(HttpMethod.Get, $"/internal/v1/security-commands/{id:D}", TestIdentity.WorkloadToken(), null, s.Token(s.Clerk));
                status = polled.IsSuccess ? polled.Root.GetProperty("command_status").GetString() : status;
            }

            var reason = h.Authority($"SELECT coalesce(rejection_reason_code, '') FROM security_commands WHERE security_command_id = '{id:D}';");
            return (status, reason, submitted.Body);
        }

        // A replay of two already-registered items in another composition (reversed order, a subset of the original batch) succeeds
        // idempotently: no new registration, the original registering command stays.
        var replay = await RegisterAsync([Item(2), Item(0)], session);
        Assert.True(replay.Status == "Effective", $"replay: {replay.Status} {replay.Code} {replay.Body}");
        Assert.Equal(registeredBefore, h.AuthorityRegistered(job));
        Assert.Equal(registrationsBefore, h.Authority($"SELECT string_agg(item_path || '=' || registered_by_security_command_id::text, ',' ORDER BY item_ordinal) FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND registered_by_security_command_id IS NOT NULL;"));

        // Forgeries: an item path outside the approved set, an approved item with another item's candidate digest, an approved path with an
        // expanded (new) record id, and the right items from another session. None is registered.
        var outsider = new { item_path = "r9999", form_record_id = Guid.CreateVersion7(), form_definition_id = s.AccusedFormId, form_version_id = Guid.Parse(h.Authority($"SELECT form_version_id FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND item_ordinal = 0;")), item_candidate_digest_hex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), parent_form_record_id = (Guid?)null, form_relationship_definition_id = (Guid?)null, owner_team_id = (Guid?)null };
        foreach (var (label, items, digest) in new[]
        {
            ("outside the approved set", new[] { (object)outsider }, session),
            ("another item's candidate digest", new[] { Item(59, digestOf: 58) }, session),
            ("an expanded record id", new[] { Item(58, recordId: Guid.CreateVersion7()) }, session),
            ("another session", new[] { Item(57) }, await h.SessionAsync(s.Clerk)),
        })
        {
            var forged = await RegisterAsync(items, digest);
            C13ImportHarness.Note($"forged registration ({label}): {forged.Status ?? "refused at submission"} {forged.Code}");
            Assert.NotEqual("Effective", forged.Status);
            Assert.Equal(registeredBefore, h.AuthorityRegistered(job));
        }

        // The job finishes; every approved item once, no duplicate record, no false integrity incident from the direct calls.
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("Completed", ran.Root.GetProperty("importJobState").GetString());
        Assert.Equal(60, h.AuthorityRegistered(job));
        Assert.Equal(60, h.AuthorityCommitted(job));
        Assert.Equal(60, h.AccusedRecordCount());
        Assert.Equal(60, h.BusinessCount($"SELECT count(DISTINCT form_record_id) FROM form_records WHERE form_record_id IN (SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}');"));
        Assert.InRange(h.LargestRegistrationBatch(), 1, 25);
        Assert.Equal(0, h.ImportIncidents());
    }

    [Fact]
    public async Task AnApprovalReplayWithOtherInputsIsRefusedAndTheBoundApprovalNeverChanges()
    {
        var (h, session) = await WorkspaceAsync("c13-contract-approve");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Replay"), C13ImportHarness.AccusedCsvMapping());
        var bound = h.Authority($"SELECT encode(dry_run_digest, 'hex') || '|' || encode(approved_item_set_digest, 'hex') || '|' || approved_on::text FROM import_authorizations WHERE import_job_id = '{job:D}';");
        var stored = h.Authority($"SELECT approved_form_versions_json::text FROM import_authorizations WHERE import_job_id = '{job:D}';");
        var forms = JsonDocument.Parse(stored).RootElement.Clone();
        var item = h.Authority($"SELECT item_path || '|' || derived_form_record_id || '|' || form_version_id FROM import_authorization_items i JOIN import_authorizations a ON a.import_authorization_id = i.import_authorization_id WHERE a.import_job_id = '{job:D}' AND i.item_ordinal = 0;").Split('|');

        var replay = await fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/import-authorizations/approve", TestIdentity.WorkloadToken(), new
        {
            organization_id = s.OrganizationId, session_digest_base64 = session, import_job_id = job,
            dry_run_digest_hex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), parts_digest_hex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),
            job_seed_digest_hex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), owner_subject_kind = "User", owner_team_id = (Guid?)null, form_versions = forms,
            items = new[] { new { row_number = 1, item_path = item[0], parent_item_path = (string?)null, form_definition_id = s.AccusedFormId, form_version_id = Guid.Parse(item[2]), form_record_id = Guid.Parse(item[1]), form_relationship_definition_id = (Guid?)null, item_candidate_digest_hex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), document_entries = Array.Empty<object>() } },
            step_up_evidence = "synthetic-development-step-up",
        }, s.Token(s.Clerk));
        C13ImportHarness.Note($"approval replay with other inputs: {(int)replay.Status} {replay.ErrorCode}");
        Assert.False(replay.IsSuccess, replay.Body);
        Assert.Equal(bound, h.Authority($"SELECT encode(dry_run_digest, 'hex') || '|' || encode(approved_item_set_digest, 'hex') || '|' || approved_on::text FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        Assert.Equal("1", h.Authority($"SELECT count(*) FROM import_authorizations WHERE import_job_id = '{job:D}';"));

        // The business's own approval replay (an identical request) returns the same authorization; it never creates a second one.
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("1", h.Authority($"SELECT count(*) FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(2, h.AuthorityCommitted(job));
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 1; c70a2595): the additional read-only Authority route CheckImportPermission, on the real Authority. It
    /// answers Allowed only for import_records plus create_record on every named form; an absent form, another organization's form and a
    /// form the importer can create records in but not import (the Address form) get one indistinguishable 403 IMPORT_PERMISSION_REQUIRED in
    /// any position of the request; a principal naming an organization it is not bound to gets ACTOR_NOT_BOUND; and no call, allowed or
    /// refused, changes the authorization revision, the journal, commands, edges, resources or import authorizations. A passed check is no
    /// approval: the job's own approval evaluates the permissions again.
    /// </summary>
    [Fact]
    public async Task TheReadOnlyImportPermissionCheckBindsThePrincipalAnswersEveryRefusalAlikeAndRecordsNothing()
    {
        var (h, session) = await WorkspaceAsync("c13-contract-permission");
        using var _ = h;
        var s = h.Scenario;
        var other = new StageBScenario(fixture, "c13-contract-permission-other");
        await other.BootstrapAsync();
        await other.BuildAccusedWorkspaceAsync();
        var before = h.ProhibitedWriteSnapshot();

        var allowed = await h.RawPermissionAsync(s.Clerk, s.OrganizationId, s.AccusedFormId);
        Assert.True(allowed.IsSuccess, allowed.Body);
        Assert.True(allowed.Root.GetProperty("allowed").GetBoolean());
        Assert.Equal(before["authority.authorization_revision"], allowed.Root.GetProperty("authorization_revision").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture));

        // One answer for every refusal, wherever the refused form sits in the request (status, code, retryability and detail; the correlation
        // id differs per call by design).
        var refusals = new List<HttpResult>();
        foreach (var form in new[] { Guid.CreateVersion7(), other.AccusedFormId, s.AddressFormId })
        {
            refusals.Add(await h.RawPermissionAsync(s.Clerk, s.OrganizationId, form));
            refusals.Add(await h.RawPermissionAsync(s.Clerk, s.OrganizationId, s.AccusedFormId, form));
            refusals.Add(await h.RawPermissionAsync(s.Clerk, s.OrganizationId, form, s.AccusedFormId));
        }

        refusals.Add(await h.RawPermissionAsync(s.Reader, s.OrganizationId, s.AccusedFormId)); // no import permission at all
        static string Shape(HttpResult r) => $"{(int)r.Status}|{r.Root.GetProperty("error_code").GetString()}|{r.Root.GetProperty("retryable").GetBoolean()}|{r.Root.GetProperty("detail").GetString()}";
        Assert.All(refusals, r => Assert.Equal(403, (int)r.Status));
        Assert.All(refusals, r => Assert.Equal("IMPORT_PERMISSION_REQUIRED", r.ErrorCode));
        Assert.Single(refusals.Select(Shape).Distinct());

        // The delegated principal must be bound to the named organization.
        foreach (var unbound in new[] { await h.RawPermissionAsync(s.Clerk, other.OrganizationId, other.AccusedFormId), await h.RawPermissionAsync(other.Clerk, s.OrganizationId, s.AccusedFormId) })
        {
            Assert.Equal(403, (int)unbound.Status);
            Assert.Equal("ACTOR_NOT_BOUND", unbound.ErrorCode);
        }

        // Read-only on success and on refusal.
        C13ImportHarness.AssertSameSnapshot(before, h.ProhibitedWriteSnapshot());

        // A passed check confers nothing: the dry run (which checks) leaves no authorization, and the approval evaluates the permission itself.
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Check"), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal(string.Empty, h.AuthorizationId(job));
        await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
        Assert.Equal("IMPORT_PERMISSION_REQUIRED", (await h.ApproveAsync(s.Clerk, session, job)).ErrorCode);
        Assert.Equal(string.Empty, h.AuthorizationId(job));
        Assert.Equal(0, h.AccusedRecordCount());
    }
}
