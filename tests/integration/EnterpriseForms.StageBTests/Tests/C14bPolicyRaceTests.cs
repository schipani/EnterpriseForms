using System.Net;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.7.3, §11 "Concurrent policy changes"; AC-C14b-11): fault-injected interleavings of organization policy
/// commands with record content commits and import executions. The Testing-only <c>PauseBeforeContentCommit</c> fault holds a content
/// commit after its prepare (validated against the old head) and before the Authority's organization lock, so a policy change can commit in
/// between deterministically; the Authority's commit fence must then refuse (<c>CATALOG_POLICY_CHANGED</c>), and the disabled value is never
/// committed. While a head is Committed but not Finalized, writes validated against the previous revision and the business-only checks refuse
/// with <c>CATALOG_POLICY_PENDING</c>; a second command never supersedes the pending one (M7). A settings save and a policy batch racing for the
/// same default can never both commit (multi-head CAS, M6). The fault switch is global to the stack, so every test resets it in a finally
/// block. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bPolicyRaceTests(StageBFixture fixture)
{
    private async Task ArmPauseAsync(bool armed)
    {
        var result = await fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/fault-injection", new { fault_name = armed ? "PauseBeforeContentCommit" : "None" });
        Assert.True(result.IsSuccess, result.Body);
    }

    private async Task WaitPausedAsync(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            var status = await fixture.Authority.OperatorAsync(HttpMethod.Get, "/internal/v1/operator/fault-injection", null);
            Assert.True(status.IsSuccess, status.Body);
            if (status.Root.GetProperty("paused_operations").GetInt32() >= count)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"{count} content commit(s) did not reach the pause point");
    }

    [Fact]
    public async Task ARecordSaveValidatedBeforeAPolicyChangeIsRefusedAtTheAuthorityCommitFenceAndNeverStoresTheDisabledValue()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-race-record", workspace: true);
        var s = c.S;
        var record = await s.CreateAccusedAsync(s.Clerk);
        var closed = (await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"];
        var head = AuthorityOracle.Head(fixture.Stack, record);
        var fieldOptionRevision = c.Head("FIELD_OPTION").Revision;
        HttpResult saved;
        try
        {
            await ArmPauseAsync(true);
            var save = Task.Run(() => c.EditAsync(s.Clerk, record, new() { ["case_status"] = "closed" }));
            await WaitPausedAsync(1);
            // The policy command is not a content commit: it commits while the save is held after its prepare.
            await c.SetPoliciesAsync("FIELD_OPTION", (closed, false));
            Assert.Equal(fieldOptionRevision + 1, c.Head("FIELD_OPTION").Revision);
            await ArmPauseAsync(false);
            saved = await save;
        }
        finally
        {
            await ArmPauseAsync(false);
        }

        C14bCatalogue.AssertRefused(saved, HttpStatusCode.Conflict, "CATALOG_POLICY_CHANGED");
        Assert.Equal(head, AuthorityOracle.Head(fixture.Stack, record));
        Assert.Equal("open", C14bCatalogue.Values(await c.ViewAsync(s.Clerk, record))["case_status"].GetProperty("stringValue").GetString());
        // A retry revalidates against the new head and is refused for the disabled value itself.
        C14bCatalogue.AssertRefused(await c.EditAsync(s.Clerk, record, new() { ["case_status"] = "closed" }), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");
    }

    [Fact]
    public async Task AnImportExecutionRacingAPolicyChangeNeverCommitsTheDisabledValue()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-race-import", workspace: true);
        var s = c.S;
        using var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var closed = (await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"];
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "closed"), ("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping());
        HttpResult ran;
        try
        {
            await ArmPauseAsync(true);
            var run = Task.Run(() => h.RunAsync(s.Clerk, session, job));
            await WaitPausedAsync(1);
            await c.SetPoliciesAsync("FIELD_OPTION", (closed, false));
            await ArmPauseAsync(false);
            ran = await run;
        }
        finally
        {
            await ArmPauseAsync(false);
        }

        // Designed (OD-C14b-4 A): when the Authority's fence refuses the registration batch, the job PAUSES with the retryable
        // CATALOG_POLICY_CHANGED (nothing registered) and the next step revalidates every unregistered item against the new state. The
        // importer resumes it (bounded: one resume is expected).
        for (var resume = 0; !ran.IsSuccess && resume < 2; resume++)
        {
            C14bCatalogue.AssertRefused(ran, HttpStatusCode.Conflict, "CATALOG_POLICY_CHANGED");
            Assert.True(ran.Root.GetProperty("retryable").GetBoolean(), ran.Body);
            C14bCatalogue.Note("the import paused on the catalogue fence (CATALOG_POLICY_CHANGED); resuming");
            ran = await h.RunAsync(s.Clerk, session, job);
        }

        Assert.True(ran.IsSuccess, ran.Body);
        Assert.Contains(ran.Root.GetProperty("importJobState").GetString(), C13ImportHarness.TerminalStates);
        // Whatever the interleaving, no Authority-accepted content of the organization holds the disabled option.
        var records = h.DerivedRecordIds(job);
        var accepted = AuthorityOracle.Heads(fixture.Stack, records).Where(x => x.Value.OperationId is not null).Select(x => $"('{x.Key:D}'::uuid, '{x.Value.OperationId:D}'::uuid)").ToList();
        var holding = accepted.Count == 0 ? 0 : c.BusinessCount($"SELECT count(*) FROM field_option_values WHERE field_option_id = '{closed:D}' AND (form_record_id, content_change_operation_id) IN (VALUES {string.Join(",", accepted)});");
        Assert.Equal(0, holding);
        // The racing item is reported with the disabled-option issue: a data error before registration, or (C13 contract) RegisteredNotCommitted
        // when the create path refused it after registration (the record stays an empty registration).
        Assert.True(h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code IN ('DataError', 'Invalid', 'Failed', 'RegisteredNotCommitted') AND row_issue_codes_json::text LIKE '%ORGANIZATION_OPTION_DISABLED%';") >= 1, "the racing item is reported, never silently imported");
    }

    [Fact]
    public async Task ASettingsSaveAndAPolicyBatchRacingForTheSameDefaultCanNeverBothCommit()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-race-defaults");
        var s = c.S;
        Assert.True((await c.PutSettingsAsync(s.Designer, zone: "America/Toronto")).IsSuccess);
        foreach (var zone in new[] { "America/Winnipeg", "America/Edmonton", "America/Regina" })
        {
            var id = c.TimeZoneId(zone);
            var settings = Task.Run(() => c.PutSettingsAsync(s.Designer, zone: zone));
            var policy = Task.Run(async () => await c.PutPoliciesAsync(s.Designer, "TIME_ZONE", [(id, false)], c.Head("TIME_ZONE").Revision));
            var results = await Task.WhenAll(settings, policy);
            await C14bCatalogue.WaitAsync(() => c.Heads().Values.All(h => h.State == "Finalized"), TimeSpan.FromSeconds(30), "the heads to settle");

            // Invariant: the configured default is never a disabled zone.
            var current = (await c.SettingsAsync(s.Clerk)).Root.GetProperty("defaultIanaTimeZoneId").GetString();
            var enabled = await c.LookupKeysAsync(s.Clerk, "catalog/time-zones");
            Assert.Contains(current!, enabled);
            Assert.False(results[0].IsSuccess && results[1].IsSuccess, $"both commands committed for {zone}: {results[0].Body} / {results[1].Body}");
            Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Contains(r.ErrorCode, new[] { "PRECONDITION_FAILED", "ORGANIZATION_DEFAULT_DISABLED", "CATALOG_POLICY_PENDING", "CATALOG_POLICY_CHANGED" }));
            if (results[0].IsSuccess)
            {
                // Restore Toronto as the default for the next round (the zone stays enabled).
                Assert.True((await c.PutSettingsAsync(s.Designer, zone: "America/Toronto")).IsSuccess);
            }
        }
    }

    /// <summary>
    /// A catalogue command committed at the Authority whose business rows are staged but not yet switched (the window between the commit point
    /// and the business switch, CM-1). <paramref name="rows"/> is the complete candidate body of the head (every disabled entry, cumulative);
    /// only <paramref name="newEntry"/> is staged (the earlier entries are already the organization's Effective rows). The business recovery
    /// pass (60 s) later switches and finalizes it.
    /// </summary>
    private static async Task<Guid> CommittedButNotFinalizedAsync(C14bCatalogue c, string type, string typedColumn, IReadOnlyList<(Guid Id, string? Key, Guid? Form)> rows, Guid newEntry)
    {
        var commandId = Guid.CreateVersion7();
        var revision = c.Head(type).Revision;
        var prepared = await c.AuthorityCatalogAsync("/commands", new JsonObject
        {
            ["organization_id"] = c.Org,
            ["organization_catalog_command_id"] = commandId.ToString("D"),
            ["command_kind_name"] = "OPTION_POLICY_UPDATE",
            ["expected_head_revisions"] = new JsonArray(new JsonObject { ["catalog_type_key"] = type, ["head_revision"] = revision }),
            ["candidate_bodies"] = new JsonArray(new JsonObject
            {
                ["catalog_type_key"] = type,
                ["option_policies"] = new JsonArray(rows.Select(r => (JsonNode)new JsonObject { ["catalog_option_id"] = r.Id.ToString("D"), ["is_option_enabled"] = false, ["catalog_option_key"] = r.Key, ["form_definition_id"] = r.Form?.ToString("D") }).ToArray()),
            }),
            ["change_reason"] = C14bCatalogue.ReasonText,
        }, c.S.Designer, "c14b-" + Guid.NewGuid().ToString("N"));
        Assert.True(prepared.IsSuccess, prepared.Body);
        var entries = new JsonArray(new JsonObject { ["catalogTypeKey"] = type }).ToJsonString();
        c.Business($"""
            INSERT INTO organization_catalog_changes (organization_catalog_change_id, tenant_id, catalog_change_kind_name, candidate_head_entries_json, idempotency_key_digest, change_reason_text, change_state_name, change_staged_on, change_staged_by_user_id)
            VALUES ('{commandId:D}', '{c.Org}', 'OptionPolicies', '{entries}'::jsonb, '{new string('b', 64)}', 'C14b Stage B', 'Staged', now(), '{c.S.Designer.AuthorityUserId:D}');
            INSERT INTO organization_catalog_option_policies (organization_catalog_option_policy_id, tenant_id, catalog_type_key, {typedColumn}, is_option_enabled, policy_reason_text, policy_revision, policy_modified_on, policy_modified_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id)
            VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', '{type}', '{newEntry:D}', false, 'C14b Stage B', 1, now(), '{c.S.Designer.AuthorityUserId:D}', 'Staged', '{commandId:D}');
            """);
        var committed = await c.AuthorityCatalogAsync($"/commands/{commandId:D}/commit", new { organization_id = c.S.OrganizationId }, c.S.Designer);
        Assert.True(committed.IsSuccess && committed.Root.GetProperty("command_state_name").GetString() == "Committed", committed.Body);
        return commandId;
    }

    [Fact]
    public async Task WhileAHeadIsCommittedButNotFinalizedWritesValidatedAgainstThePreviousRevisionAndNewCommandsRefuseAsPending()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-race-pending");
        var s = c.S;
        // A form with three options per dropdown (the Accused workspace has only open and closed). The record holds "open" on case_status;
        // the attempts disable options the record does not hold, so the save after finalize stays valid on every attempt.
        var form = await c.OptionFormAsync("Pending", ["case_title"], ["case_status", "spare_status"]);
        var record = await c.CreateRecordAsync(s.Clerk, form.FormId, new() { ["case_title"] = "Pending", ["case_status"] = "open" });
        var caseOptions = await c.OptionIdsAsync(form.FormId, "case_status");
        var spareOptions = await c.OptionIdsAsync(form.FormId, "spare_status");
        var disabled = new List<(Guid Id, string? Key, Guid? Form)>();
        foreach (var (attempt, option) in new[] { (1, caseOptions["archived"]), (2, caseOptions["closed"]), (3, spareOptions["archived"]) })
        {
            disabled.Add((option, null, form.FormId));
            var commandId = await CommittedButNotFinalizedAsync(c, "FIELD_OPTION", "field_option_id", disabled, option);

            // Readers serve the last finalized state (no marker): a save that validated against the previous revision cannot commit
            // (CATALOG_POLICY_PENDING, retryable after finalize); a new command on the pending head is refused, never superseding it (M7).
            var save = await c.EditAsync(s.Clerk, record, new() { ["case_title"] = "Pending " + attempt });
            var second = await c.PutPoliciesAsync(s.Designer, "FIELD_OPTION", [(option, true)], c.Head("FIELD_OPTION").Revision);
            var stillPending = c.Head("FIELD_OPTION") is { State: "Committed" } h && h.CommittedCommand == commandId.ToString("D");
            if (!stillPending && attempt < 3)
            {
                // The business recovery pass settled the command between the checks: inconclusive, repeat with a fresh command.
                C14bCatalogue.Note("pending window closed by the recovery pass; retrying");
                await C14bCatalogue.WaitAsync(() => c.CommandState(commandId) == "Finalized", TimeSpan.FromSeconds(200), "recovery to finalize the pending command");
                continue;
            }

            Assert.True(stillPending, "the command stayed Committed during the checks");
            C14bCatalogue.AssertRefused(save, HttpStatusCode.Conflict, "CATALOG_POLICY_PENDING");
            C14bCatalogue.AssertRefused(second, HttpStatusCode.Conflict, "CATALOG_POLICY_PENDING");
            Assert.Equal("Committed", c.CommandState(commandId));

            // Recovery switches the staged rows and finalizes (CM-1, no incident); the save then succeeds on retry.
            await C14bCatalogue.WaitAsync(() => c.CommandState(commandId) == "Finalized", TimeSpan.FromSeconds(200), "recovery to finalize the pending command");
            Assert.Equal(0, c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked"));
            var after = await c.EditAsync(s.Clerk, record, new() { ["case_title"] = "After finalize" });
            Assert.True(after.IsSuccess, after.Body);
            return;
        }
    }

    [Fact]
    public async Task BusinessOnlyChecksRefuseAsPendingWhileTheirHeadIsCommittedButNotFinalized()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-race-business-only", workspace: true);
        var s = c.S;
        var exports = new C12ExportHarness(s);
        await exports.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var exportSession = await exports.SessionAsync(s.Clerk);
        var disabled = new List<(Guid Id, string? Key, Guid? Form)>();
        foreach (var (attempt, zone) in new[] { (1, "America/Halifax"), (2, "America/Regina"), (3, "America/Moncton") })
        {
            disabled.Add((c.TimeZoneId(zone), zone, null));
            var commandId = await CommittedButNotFinalizedAsync(c, "TIME_ZONE", "time_zone_catalog_id", disabled, c.TimeZoneId(zone));

            // Re-review m-2: a preference save with an explicit zone and the export zone check validate TIME_ZONE and refuse as pending.
            var preference = await c.PutPreferencesAsync(s.Clerk, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Toronto"));
            var export = await exports.SubmitAsync(s.Clerk, exportSession, C12ExportHarness.Scope(s.AccusedFormId));
            var stillPending = c.CommandState(commandId) == "Committed";
            if (!stillPending && attempt < 3)
            {
                C14bCatalogue.Note("pending window closed by the recovery pass; retrying");
                await C14bCatalogue.WaitAsync(() => c.CommandState(commandId) == "Finalized", TimeSpan.FromSeconds(200), "recovery to finalize the pending command");
                continue;
            }

            Assert.True(stillPending, "the command stayed Committed during the checks");
            C14bCatalogue.AssertRefused(preference, HttpStatusCode.Conflict, "CATALOG_POLICY_PENDING");
            C14bCatalogue.AssertRefused(export, HttpStatusCode.Conflict, "CATALOG_POLICY_PENDING");
            await C14bCatalogue.WaitAsync(() => c.CommandState(commandId) == "Finalized", TimeSpan.FromSeconds(200), "recovery to finalize the pending command");
            Assert.True((await c.PutPreferencesAsync(s.Clerk, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Toronto"))).IsSuccess);
            return;
        }
    }
}
