using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportHostileDatabaseTests; §3.4 "Hostile BusinessDb", §3.5 "Use at execution"; AC-C13-16, -23):
/// a hostile BusinessDb administrator (the attacker container, user triggers disabled around the write, as a DBA can) rewrites the import
/// after approval — mapping, column indexes, presets, owner, digests, duplicate choices, format, rule-set version, a re-pointed authorization,
/// row outcomes, the requester, the target form version, the published layout, an expanded item set, a forged completion and (owner decision
/// 2026-11-29 item 4) the source-key MACs stored on the rows at approval. Every rewrite
/// stops the job or changes nothing, and nothing beyond the Authority's approved items is ever registered or created; terminal counts come
/// from Authority evidence. The guard triggers and runtime-role grants are exercised in <see cref="C13ImportMigrationTests"/>.
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportHostileDatabaseTests(StageBFixture fixture)
{
    private async Task<(C13ImportHarness H, string Session, Guid Job)> ApprovedAsync(string name, int rows = 3, object? mapping = null, byte[]? source = null)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, source ?? C13ImportHarness.AccusedCsv(Enumerable.Range(1, rows).Select(i => ("G" + i, "F" + i, "open")).ToArray()), mapping ?? C13ImportHarness.AccusedCsvMapping());
        return (h, session, job);
    }

    private static void AssertNothingRegistered(C13ImportHarness h, Guid job)
    {
        Assert.Equal(0, h.AuthorityCount($"SELECT count(*) FROM security_commands WHERE organization_id = '{h.Scenario.OrganizationId:D}' AND command_kind_name = 'RegisterImportedRecords';"));
        Assert.Equal(0, h.AuthorityRegistered(job));
        Assert.Equal(0, h.AccusedRecordCount());
    }

    [Theory]
    [InlineData("UPDATE import_jobs SET mapping_configuration_json = replace(mapping_configuration_json::text, 'DoNotImport', 'Field')::jsonb WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET mapping_configuration_json = replace(mapping_configuration_json::text, 'Invariant', 'de-DE')::jsonb WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET mapping_configuration_json = replace(replace(replace(mapping_configuration_json::text, '\"columnIndex\": 0', '\"columnIndex\": 9'), '\"columnIndex\": 1', '\"columnIndex\": 0'), '\"columnIndex\": 9', '\"columnIndex\": 1')::jsonb WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET mapping_configuration_json = replace(mapping_configuration_json::text, 'America/Toronto', 'Asia/Tokyo')::jsonb WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET dry_run_digest_hex = repeat('a', 64) WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET parts_digest_hex = repeat('a', 64) WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET job_seed_digest_hex = repeat('a', 64) WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET owner_subject_kind = 'Team', owner_team_id = gen_random_uuid() WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET duplicate_detection_enabled = true WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET validator_rule_set_version = validator_rule_set_version + 1 WHERE import_job_id = '{0}';")]
    [InlineData("UPDATE import_jobs SET import_source_format = 'Json' WHERE import_job_id = '{0}';")]
    public async Task ARewriteAfterApprovalStopsTheJobBeforeAnyRegistration(string rewrite)
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-" + Math.Abs(rewrite.GetHashCode(StringComparison.Ordinal)));
        using var _ = h;
        var s = h.Scenario;
        h.HostileSql(string.Format(System.Globalization.CultureInfo.InvariantCulture, rewrite, job), "import_jobs");
        var step = await h.AdvanceAsync(s.Clerk, session, job);
        Assert.False(step.IsSuccess, step.Body);
        Assert.Contains(h.State(job), new[] { "Failed", "Quarantined" });
        AssertNothingRegistered(h, job);
        Assert.True(h.ImportIncidents() >= 1, "a rewrite of the import's bound inputs is an integrity incident");
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM upload_sessions WHERE tenant_id = '{s.OrganizationId:D}';")); // nothing staged either
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4): the source-key MAC stored on an approved row is the one its ledger entry will be written from; the
    /// guard keeps it once set, so only a DBA (triggers off) can clear or rewrite it. A cleared MAC is caught at the step's start
    /// (every approved keyed item must have one), a rewritten one when its item is checked before registration (it must be the item's own
    /// MAC under a retained key version). Either way: 423, the job Failed with IMPORT_DIGEST_MISMATCH, an integrity incident, and nothing
    /// registered, created or written to the ledger.
    /// </summary>
    [Theory]
    [InlineData("cleared")]
    [InlineData("rewritten")]
    public async Task AClearedOrRewrittenStoredLedgerMacStopsTheJobBeforeAnythingIsCreated(string change)
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-ledger-mac-" + change, rows: 3, mapping: C13ImportHarness.AccusedCsvMapping(duplicates: true));
        using var _ = h;
        var s = h.Scenario;
        Assert.Equal(3, h.RowsWithLedgerMac(job));
        h.HostileSql(change == "cleared"
            ? $"UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL WHERE import_job_id = '{job:D}' AND item_ordinal = 0;"
            : $"UPDATE import_job_rows SET source_key_mac_hex = repeat('0', 64) WHERE import_job_id = '{job:D}' AND item_ordinal = 2;", "import_job_rows");
        var step = await h.AdvanceAsync(s.Clerk, session, job);
        Assert.Equal(423, (int)step.Status);
        Assert.Equal("Failed", h.State(job));
        Assert.Equal("IMPORT_DIGEST_MISMATCH", h.LastError(job));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}' AND detection_source_name = 'ImportExecution' AND verification_error_code = 'IMPORT_DIGEST_MISMATCH';") >= 1);
        AssertNothingRegistered(h, job);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM upload_sessions WHERE tenant_id = '{s.OrganizationId:D}';"));

        // Review minor 1 (4cb8b9ab): a cleared MAC leaves fewer stored MACs than the approved keyed-item count frozen with the approval, so the
        // stored evidence is not whole and the stop does not mark the ledger reconciled (the job keeps counting as a possible commit of its keys
        // for other imports; the sweeper's later failed attempts record the integrity incident, C13ImportDuplicateLedgerReviewTests). A
        // rewritten MAC keeps the count, so the stop reconciles (nothing was committed).
        Assert.Equal("3", h.BusinessScalar($"SELECT approved_keyed_item_count FROM import_jobs WHERE import_job_id = '{job:D}';"));
        Assert.Equal(change == "cleared", h.LedgerReconciledOn(job).Length == 0);
    }

    [Fact]
    public async Task ARePointedAuthorizationIdIsDetectedAndRewrittenOutcomesDoNotChangeTheEvidence()
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-repoint");
        using var _ = h;
        var s = h.Scenario;
        var (second, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("X", "Y", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        h.HostileSql($"UPDATE import_jobs SET authority_import_authorization_id = (SELECT authority_import_authorization_id FROM import_jobs WHERE import_job_id = '{job:D}'), import_job_state = 'Approved', approved_on = now() WHERE import_job_id = '{second:D}';", "import_jobs");
        Assert.False((await h.AdvanceAsync(s.Clerk, session, second)).IsSuccess);
        Assert.Equal("Failed", h.State(second));
        Assert.Equal(0, h.AuthorityRegistered(job)); // the other job's approval registered nothing for the re-pointed job

        h.HostileSql($"UPDATE import_job_rows SET row_outcome_code = 'Committed' WHERE import_job_id = '{job:D}';", "import_job_rows");
        var cancelled = await h.CancelAsync(s.Clerk, session, job);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal(0, cancelled.Root.GetProperty("committedItemCount").GetInt32()); // the Authority's evidence, not the forged rows
        Assert.Equal(0, h.AccusedRecordCount());
    }

    [Fact]
    public async Task AForgedCompletionOrAForgedDuplicateChoiceCreatesNothingAndIsNotBackedByEvidence()
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-forged-completion");
        using var _ = h;
        var s = h.Scenario;

        // A DBA marks the approved job Completed with invented counts: the business shows the forged state, but nothing was registered or
        // created, no evidence-derived execution report exists and the Authority authorization is still live (unrevoked, bounded by expiry).
        h.HostileSql($"UPDATE import_jobs SET import_job_state = 'Completed', terminal_on = now(), committed_item_count = 3, import_job_revision = import_job_revision + 1 WHERE import_job_id = '{job:D}';", "import_jobs");
        Assert.Equal("Completed", (await h.AdvanceAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString()); // terminal: the step does nothing
        AssertNothingRegistered(h, job);
        Assert.Equal(409, (await h.ReportAsync(s.Clerk, session, job, "Execution")).Status);
        Assert.Equal(string.Empty, h.Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        var evidence = await h.RawEvidenceAsync(new { organization_id = s.OrganizationId, import_job_id = job, offset = 0, limit = 250 }, s.Clerk);
        Assert.Equal(0, evidence.Root.GetProperty("registered_item_count").GetInt32());
        Assert.Equal(0, evidence.Root.GetProperty("first_content_committed_item_count").GetInt32());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'IMPORT_COMPLETED';"));

        // A forged duplicate choice (Import as new rewritten to Exclude after approval) is a rewrite of a bound input: the job fails.
        var csv = System.Text.Encoding.UTF8.GetString(C13ImportHarness.AccusedCsv(("Mary", "Jackson", "open"), ("Mary", "Jackson", "open"))).Replace("K2", "K1", StringComparison.Ordinal);
        var (duplicated, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, System.Text.Encoding.UTF8.GetBytes(csv), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.Equal("ReviewRequired", dryRun.Root.GetProperty("importJobState").GetString());
        var group = dryRun.Root.GetProperty("collisionGroups")[0].GetProperty("collisionGroup").GetInt32();
        Assert.True((await h.SendAsync(HttpMethod.Post, $"/api/v1/imports/{duplicated:D}/duplicates", s.Clerk, session, new { choices = new[] { new { collisionGroup = group, choice = "ImportAsNew" } } })).IsSuccess);
        Assert.True((await h.ApproveAsync(s.Clerk, session, duplicated)).IsSuccess);
        h.HostileSql($"UPDATE import_jobs SET duplicate_resolution_json = replace(duplicate_resolution_json::text, 'ImportAsNew', 'Exclude')::jsonb WHERE import_job_id = '{duplicated:D}';", "import_jobs");
        Assert.False((await h.AdvanceAsync(s.Clerk, session, duplicated)).IsSuccess);
        Assert.Equal("Failed", h.State(duplicated));
        Assert.Equal(0, h.AuthorityRegistered(duplicated));
        Assert.Equal(0, h.AccusedRecordCount());
    }

    [Fact]
    public async Task AnExpandedItemSetRowIndexRewriteOrTargetVersionRewriteRegistersOnlyTheApprovedItems()
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-expansion");
        using var _ = h;
        var s = h.Scenario;
        var forged = Guid.CreateVersion7();
        var otherVersion = h.BusinessScalar($"SELECT current_form_version_id FROM form_definitions WHERE form_definition_id = '{s.AddressFormId:D}';");
        h.HostileSql(
            $"INSERT INTO import_job_rows (import_job_row_id, tenant_id, import_job_id, item_ordinal, row_number, item_path, parent_item_path, item_form_definition_id, row_outcome_code, row_issue_codes_json, created_form_record_id, item_candidate_digest_hex, document_entry_count, committed_document_version_count, row_modified_on) " +
            $"VALUES (gen_random_uuid(), '{s.OrganizationId:D}', '{job:D}', 999, 999, 'r999', NULL, '{s.AccusedFormId:D}', 'Valid', NULL, '{forged:D}', repeat('a', 64), 0, 0, now()); " +
            $"UPDATE import_job_rows SET row_number = 77 WHERE import_job_id = '{job:D}' AND item_ordinal = 0; " +
            $"UPDATE import_jobs SET target_form_version_id = '{otherVersion}' WHERE import_job_id = '{job:D}';",
            "import_job_rows", "import_jobs");
        var ran = await h.RunAsync(s.Clerk, session, job);
        var state = h.State(job);
        Assert.Contains(state, C13ImportHarness.TerminalStates);
        C13ImportHarness.Note($"expanded item set / row index / target version rewrite: terminal state {state}, last error {h.LastError(job)}");

        // Only the Authority's three approved items exist anywhere; the forged item is never registered, created or reported committed.
        Assert.Equal(3, h.AuthorityApproved(job));
        Assert.InRange(h.AuthorityRegistered(job), 0, 3);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id = '{forged:D}';"));
        Assert.Equal(0, h.AuthorityCount($"SELECT count(*) FROM authority_resources WHERE resource_entity_id = '{forged:D}';"));
        Assert.NotEqual("Committed", h.BusinessScalar($"SELECT row_outcome_code FROM import_job_rows WHERE import_job_id = '{job:D}' AND item_path = 'r999';"));
        Assert.Equal(h.AuthorityCommitted(job), h.AccusedRecordCount());
        if (ran.IsSuccess && state is "Completed" or "PartiallyCompleted")
        {
            Assert.Equal(h.AuthorityCommitted(job), ran.Root.GetProperty("committedItemCount").GetInt32());
        }

        // Every record created carries the Authority-approved form version, never the rewritten target version.
        var approvedVersion = h.Authority($"SELECT DISTINCT form_version_id FROM import_authorization_items i JOIN import_authorizations a ON a.import_authorization_id = i.import_authorization_id WHERE a.import_job_id = '{job:D}';");
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND created_form_version_id <> '{approvedVersion}';"));
    }

    [Fact]
    public async Task ARewrittenPublishedLayoutIsAnIntegrityFailureAndARewrittenRequesterGainsNothing()
    {
        var (h, session, job) = await ApprovedAsync("c13-hostile-db-layout");
        using var _ = h;
        var s = h.Scenario;

        // The same bound form version with another layout (published versions are immutable): IMPORT_LAYOUT_TAMPERED, Failed, incident.
        var version = h.BusinessScalar($"SELECT current_form_version_id FROM form_definitions WHERE form_definition_id = '{s.AccusedFormId:D}';");
        h.HostileSql($"UPDATE form_versions SET layout_json = jsonb_set(layout_json, '{{title}}', '\"Tampered\"') WHERE form_version_id = '{version}';", "form_versions");
        Assert.False((await h.AdvanceAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("Failed", h.State(job));
        Assert.Equal("IMPORT_LAYOUT_TAMPERED", h.LastError(job));
        Assert.True(h.ImportIncidents() >= 1);
        AssertNothingRegistered(h, job);

        // A second organization's approved job handed to another member by rewriting the requester: the importer loses it (one 404), the
        // new "requester" cannot run it (the Authority binds the approval to the importer), nothing is registered.
        var (h2, session2, job2) = await ApprovedAsync("c13-hostile-db-requester");
        using var __ = h2;
        var s2 = h2.Scenario;
        h2.HostileSql($"UPDATE import_jobs SET requested_by_user_id = '{s2.Reader.AuthorityUserId:D}' WHERE import_job_id = '{job2:D}';", "import_jobs");
        Assert.Equal(404, (int)(await h2.AdvanceAsync(s2.Clerk, session2, job2)).Status);
        var readerSession = await h2.SessionAsync(s2.Reader);
        var hijack = await h2.AdvanceAsync(s2.Reader, readerSession, job2);
        Assert.False(hijack.IsSuccess, hijack.Body);
        AssertNothingRegistered(h2, job2);
        Assert.Equal(s2.Clerk.AuthorityUserId.ToString("D"), h2.Authority($"SELECT requested_by_authority_user_id FROM import_authorizations WHERE import_job_id = '{job2:D}';"));
    }
}
