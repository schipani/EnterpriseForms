using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportDryRunTests; §3.5; AC-C13-01, -12, -21, -23): the no-write dry run with before/after
/// snapshots of BusinessDb and AuthorityDb, the exact source and mapping binding, stale dry runs (mapping, republication, permission,
/// changed source), approval replay, the explicit "Do not import" rule and designer-deactivated options at the dry run and at execution;
/// owner decision 2026-11-29 item 4 (AC-C13-10): no ledger or MAC key from a dry run, the keyed MACs stored at approval, an unusable key.
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportDryRunTests(StageBFixture fixture)
{
    private async Task<C13ImportHarness> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return h;
    }

    [Fact]
    public async Task TheDryRunWritesNothingProhibitedAndTheApprovalBindsExactlyItsSourceAndMapping()
    {
        using var h = await WorkspaceAsync("c13-dry-run-no-write");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var before = h.ProhibitedWriteSnapshot();

        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "open"), ("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal("Validated", dryRun.Root.GetProperty("importJobState").GetString());
        Assert.Equal(2, dryRun.Root.GetProperty("validItemCount").GetInt32());

        // §3.5 "Prohibited": no record, value, group, relationship, attachment, upload session, document job, ledger entry, share, other
        // notification or non-import audit; at the Authority no security command, edge, resource, content head or operation, no import
        // authorization, no journal entry, no revision change.
        C13ImportHarness.AssertSameSnapshot(before, h.ProhibitedWriteSnapshot());
        Assert.All(h.Parts(job), p => Assert.StartsWith("imports/", p.Key, StringComparison.Ordinal));
        Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{s.OrganizationId:D}' AND target_import_job_id IS NOT NULL AND recipient_user_id <> '{s.Clerk.AuthorityUserId:D}';"));

        // A second dry run of the same inputs writes nothing prohibited either.
        Assert.True((await h.DryRunAsync(s.Clerk, session, job)).IsSuccess);
        C13ImportHarness.AssertSameSnapshot(before, h.ProhibitedWriteSnapshot());

        // The approval binds exactly what the dry run validated: its digest, the parts digest and the job seed digest.
        var digests = h.BusinessScalar($"SELECT dry_run_digest_hex || '|' || parts_digest_hex || '|' || job_seed_digest_hex FROM import_jobs WHERE import_job_id = '{job:D}';");
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal(digests, h.Authority($"SELECT encode(dry_run_digest, 'hex') || '|' || encode(parts_digest, 'hex') || '|' || encode(job_seed_digest, 'hex') FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        Assert.Equal(2, h.AuthorityApproved(job));
        Assert.Equal(0, h.AuthorityRegistered(job)); // the approval registers nothing
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4; §3.9): a duplicate-detecting dry run writes no ledger entry and creates no MAC key (the first MAC key
    /// version is created at approval, never by a dry run); the approval stores, on each approved keyed row only, the keyed source-key MAC
    /// (64 lowercase hex, key version 1, never the source key) and on the job the keyed source digest, and writes nothing to the ledger;
    /// execution then writes the ledger exactly from those stored values.
    /// </summary>
    [Fact]
    public async Task ADuplicateDetectingDryRunWritesNoLedgerOrMacKeyAndTheApprovalStoresTheKeyedMacsOfApprovedRowsOnly()
    {
        using var h = await WorkspaceAsync("c13-dry-run-ledger-macs");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var before = h.ProhibitedWriteSnapshot();
        var csv = System.Text.Encoding.UTF8.GetBytes("given_name,family_name,date_of_birth,case_status,source_key\r\nAda,Lovelace,1990-01-01,open,LK-1\r\nAlan,Turing,not-a-date,open,LK-2\r\nGrace,Hopper,1990-01-03,open,LK-3\r\n");
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, csv, C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal("Validated", dryRun.Root.GetProperty("importJobState").GetString());
        Assert.Equal(2, dryRun.Root.GetProperty("validItemCount").GetInt32());

        // The dry run: no ledger entry, no MAC key, no stored MAC; without a key version it computes no keyed source digest either.
        C13ImportHarness.AssertSameSnapshot(before, h.ProhibitedWriteSnapshot());
        Assert.Equal(0, h.MacKeyRows());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND (source_key_mac_hex IS NOT NULL OR duplicate_mac_key_version IS NOT NULL);"));
        Assert.Equal(string.Empty, h.BusinessScalar($"SELECT coalesce(source_keyed_digest_hex, '') FROM import_jobs WHERE import_job_id = '{job:D}';"));

        // The approval: MAC key version 1 (purpose import-duplicate-mac), one MAC per approved keyed row, none on the invalid row, the keyed
        // source digest on the job, and still nothing in the ledger.
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal(1, h.MacKeyRows());
        Assert.Equal("1|import-duplicate-mac", h.BusinessScalar($"SELECT duplicate_mac_key_version || '|' || split_part(mac_key_reference, ':', 3) FROM import_duplicate_mac_keys WHERE tenant_id = '{s.OrganizationId:D}';"));
        Assert.Equal(2, h.AuthorityApproved(job));
        Assert.Equal(2, h.RowsWithLedgerMac(job));
        Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Valid' AND duplicate_mac_key_version = 1;"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code <> 'Valid' AND source_key_mac_hex IS NOT NULL;"));
        Assert.Equal(2, h.BusinessCount($"SELECT count(DISTINCT source_key_mac_hex) FROM import_job_rows WHERE import_job_id = '{job:D}' AND source_key_mac_hex IS NOT NULL;"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows r WHERE r.import_job_id = '{job:D}' AND row_to_json(r)::text LIKE '%LK-%';")); // never the source key
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs j WHERE j.import_job_id = '{job:D}' AND row_to_json(j)::text LIKE '%LK-%';"));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{job:D}' AND source_keyed_digest_hex ~ '^[0-9a-f]{{64}}$' AND source_digest_mac_key_version = 1;"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{s.OrganizationId:D}';"));
        Assert.Equal(string.Empty, h.LedgerReconciledOn(job));

        // Execution writes the ledger from exactly those values: the record key entries carry the stored MACs and the Authority's derived ids,
        // the source digest entry the job's keyed digest; the job is marked reconciled.
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(h.BusinessScalar($"SELECT string_agg(source_key_mac_hex, ',' ORDER BY source_key_mac_hex) FROM import_job_rows WHERE import_job_id = '{job:D}' AND source_key_mac_hex IS NOT NULL;"),
            h.BusinessScalar($"SELECT string_agg(source_key_mac_hex, ',' ORDER BY source_key_mac_hex) FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = 'RecordKey' AND duplicate_mac_key_version = 1;"));
        Assert.Equal(h.AuthorityCommittedIds(job).Order(), h.LedgerRecordIds(job));
        Assert.Equal(h.BusinessScalar($"SELECT source_keyed_digest_hex FROM import_jobs WHERE import_job_id = '{job:D}';"),
            h.BusinessScalar($"SELECT source_key_mac_hex FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = 'SourceDigest';"));
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(job));
        Assert.Equal(0, h.ImportIncidents());
    }

    /// <summary>
    /// Item 4 and the duplicate-ledger review corrections (4cb8b9ab): an organization's import-duplicate-mac key version that fails to unwrap
    /// or authenticate (a DBA flipped one byte of its wrapped bytes; the stack's local keyring cannot be made unavailable, so the 503
    /// ENCRYPTION_UNAVAILABLE path of a key-provider outage is not reachable here) is the integrity failure
    /// <c>IMPORT_DUPLICATE_MAC_KEY_TAMPERED</c> wherever the key is needed, never a 500: the approval fails before the Authority is asked
    /// (no import authorization, no security command, no revision change, no stored MAC, no new key version), a step of an approved job
    /// fails the job before anything is registered or created, and a dry run fails its job — each 423 <c>INTEGRITY_VERIFICATION_FAILED</c>,
    /// the job Failed with that code, and the integrity incident recorded (observations without a record share one active incident per code,
    /// so the three are absorbed into one, its occurrence count rising). With the key restored a new import of the same source is approved.
    /// </summary>
    [Fact]
    public async Task ATamperedMacKeyFailsTheApprovalAStepAndADryRunClosedAsAnIntegrityFailure()
    {
        const string Tampered = "IMPORT_DUPLICATE_MAC_KEY_TAMPERED";
        using var h = await WorkspaceAsync("c13-dry-run-mac-key-tampered");
        var s = h.Scenario;
        var org = s.OrganizationId.ToString("D");
        var session = await h.SessionAsync(s.Clerk);
        await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "First"), C13ImportHarness.AccusedCsvMapping(duplicates: true)); // creates MAC key version 1
        Assert.Equal(1, h.MacKeyRows());
        var ledger = h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}';");
        static byte[] Csv(string key) => System.Text.Encoding.UTF8.GetBytes($"given_name,family_name,date_of_birth,case_status,source_key\r\nBea,{key},1990-01-01,open,{key}-1\r\nCal,{key},1990-01-02,open,{key}-2\r\n");

        // Under the intact key: one job approved (its MACs stored), one dry-run only; other keys than the first import, so no collision.
        var stepped = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, Csv("ST"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.Equal(2, h.RowsWithLedgerMac(stepped));
        var (approving, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Csv("AP"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal("Validated", dryRun.Root.GetProperty("importJobState").GetString());
        var authorizations = h.AuthorityCount($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{org}';");
        var commands = h.AuthorityCount($"SELECT count(*) FROM security_commands WHERE organization_id = '{org}';");
        var revision = h.Authority($"SELECT authorization_revision FROM organization_authorization_states WHERE organization_id = '{org}';");
        var registrations = h.EffectiveRegistrationCommands();
        Assert.Equal(0, h.ImportIncidents());
        // The dry run under the intact key already computed and stored the keyed source digest (design §3.14 B2: the approval computes it
        // only "when the dry run computed no keyed source digest"); the refused approval must leave it exactly as the dry run stored it.
        string SourceDigest(Guid job) => h.BusinessScalar($"SELECT coalesce(source_keyed_digest_hex, '') FROM import_jobs WHERE import_job_id = '{job:D}';");
        var sourceDigest = SourceDigest(approving);
        Assert.Matches("^[0-9a-f]{64}$", sourceDigest);

        var restore = h.TamperMacKeys();
        try
        {
            // The approval: refused before the Authority is asked.
            var refused = await h.ApproveAsync(s.Clerk, session, approving);
            Assert.Equal(423, (int)refused.Status);
            Assert.Equal("INTEGRITY_VERIFICATION_FAILED", refused.ErrorCode);
            Assert.Equal("Failed", h.State(approving));
            Assert.Equal(Tampered, h.LastError(approving));
            Assert.Equal(string.Empty, h.AuthorizationId(approving));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{approving:D}' AND (authority_import_authorization_id IS NOT NULL OR approved_keyed_item_count IS NOT NULL);"));
            Assert.Equal(sourceDigest, SourceDigest(approving)); // the dry run's keyed source digest (§3.14 B2), untouched by the refused approval
            Assert.Equal(authorizations, h.AuthorityCount($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{org}';"));
            Assert.Equal(commands, h.AuthorityCount($"SELECT count(*) FROM security_commands WHERE organization_id = '{org}';"));
            Assert.Equal(revision, h.Authority($"SELECT authorization_revision FROM organization_authorization_states WHERE organization_id = '{org}';"));
            Assert.Equal(0, h.RowsWithLedgerMac(approving));
            Assert.Equal(1, h.MacKeyRows());
            Assert.Equal(ledger, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}';"));
            Assert.Equal(1, h.Incidents("ImportExecution", Tampered));
            Assert.Equal(1, h.IncidentOccurrences(Tampered));

            // A step of the job approved under the intact key: it needs the key for the collision check; nothing is registered or created.
            var step = await h.AdvanceAsync(s.Clerk, session, stepped);
            Assert.Equal(423, (int)step.Status);
            Assert.Equal("INTEGRITY_VERIFICATION_FAILED", step.ErrorCode);
            Assert.Equal("Failed", h.State(stepped));
            Assert.Equal(Tampered, h.LastError(stepped));
            Assert.Equal(0, h.AuthorityRegistered(stepped));
            Assert.Equal(0, h.AuthorityCommitted(stepped));
            Assert.Equal(registrations, h.EffectiveRegistrationCommands());
            Assert.Equal(1, h.AccusedRecordCount());
            Assert.Equal(0, h.LedgerEntries(stepped, "RecordKey"));
            Assert.NotEqual(string.Empty, h.Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM import_authorizations WHERE import_job_id = '{stepped:D}';")); // the stop revokes
            Assert.Equal(2, h.IncidentOccurrences(Tampered));

            // A dry run of a new duplicate-detecting job: its job fails too.
            var (dryRunJob, failedDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, Csv("DR"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
            Assert.Equal(423, (int)failedDryRun.Status);
            Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failedDryRun.ErrorCode);
            Assert.Equal("Failed", h.State(dryRunJob));
            Assert.Equal(Tampered, h.LastError(dryRunJob));
            Assert.Equal(3, h.IncidentOccurrences(Tampered));
            Assert.Equal(1, h.MacKeyRows()); // no key version was created to work around the tampered one
            Assert.Equal(ledger, h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE tenant_id = '{org}';"));
        }
        finally
        {
            restore();
        }

        // With the key restored, a new import of the refused source is approved and its MACs stored (the refused jobs stay Failed).
        var again = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, Csv("AP"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.Equal(2, h.RowsWithLedgerMac(again));
        Assert.Equal("Failed", h.State(approving));
        Assert.Equal(1, h.AccusedRecordCount());
    }

    [Fact]
    public async Task AChangedMappingAStepUpLessApprovalOrAnUnmappedColumnCannotImport()
    {
        using var h = await WorkspaceAsync("c13-dry-run-stale");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);

        // A changed mapping invalidates the dry run: approval needs a new dry run.
        Assert.True((await h.MapAsync(s.Clerk, session, job, C13ImportHarness.AccusedCsvMapping(duplicates: true))).IsSuccess);
        var stale = await h.ApproveAsync(s.Clerk, session, job);
        Assert.Equal(409, (int)stale.Status);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{job:D}' AND authority_import_authorization_id IS NOT NULL;"));
        Assert.Equal(string.Empty, h.AuthorizationId(job));

        // An approval without step-up is refused.
        Assert.True((await h.DryRunAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal(403, (int)(await h.ApproveAsync(s.Clerk, session, job, stepUp: false)).Status);
        Assert.Equal(string.Empty, h.AuthorizationId(job));

        // Nothing is discarded silently: a source column that is neither mapped nor explicitly "Do not import" refuses the dry run.
        Assert.True((await h.MapAsync(s.Clerk, session, job, C13ImportHarness.AccusedCsvMapping(omitSourceKeyColumn: true))).IsSuccess);
        Assert.Equal("MAPPING_INCOMPLETE", (await h.DryRunAsync(s.Clerk, session, job)).ErrorCode);
        Assert.Equal(string.Empty, h.AuthorizationId(job));

        // Explicitly marked Do not import, the column is accepted and its values are stored nowhere.
        Assert.True((await h.MapAsync(s.Clerk, session, job, C13ImportHarness.AccusedCsvMapping())).IsSuccess);
        Assert.True((await h.DryRunAsync(s.Clerk, session, job)).IsSuccess);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM field_string_values WHERE tenant_id = '{s.OrganizationId:D}' AND string_value = 'K1';"));
    }

    [Fact]
    public async Task ARepublishedFormOrARevokedPermissionAfterTheDryRunCannotBeApproved()
    {
        using var h = await WorkspaceAsync("c13-dry-run-version");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);

        var (versioned, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Version"), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        await h.RepublishAccusedAsync("republish after a dry run");
        var refused = await h.ApproveAsync(s.Clerk, session, versioned);
        Assert.False(refused.IsSuccess, refused.Body);
        Assert.Contains(refused.ErrorCode, new[] { "IMPORT_DRY_RUN_STALE", "IMPORT_FORM_VERSION_CHANGED" });
        Assert.Equal(string.Empty, h.AuthorizationId(versioned));
        Assert.Equal(0, h.AccusedRecordCount());
        if (!C13ImportHarness.TerminalStates.Contains(h.State(versioned)))
        {
            Assert.True((await h.CancelAsync(s.Clerk, session, versioned)).IsSuccess);
        }

        var (revoked, secondDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Revoked"), C13ImportHarness.AccusedCsvMapping());
        Assert.True(secondDryRun.IsSuccess, secondDryRun.Body);
        await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
        var denied = await h.ApproveAsync(s.Clerk, session, revoked);
        Assert.Equal(403, (int)denied.Status);
        Assert.Equal("IMPORT_PERMISSION_REQUIRED", denied.ErrorCode);
        Assert.Equal(string.Empty, h.AuthorizationId(revoked));
        Assert.Equal(403, (int)(await h.DryRunAsync(s.Clerk, session, revoked)).Status); // the dry run itself rechecks the permission
        Assert.Equal(0, h.AccusedRecordCount());
        Assert.Equal(0, h.ImportIncidents());
    }

    [Fact]
    public async Task AChangedSourceAfterTheDryRunIsTamperEvidenceAndIsNeverApproved()
    {
        using var h = await WorkspaceAsync("c13-dry-run-source");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(3, "Source"), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);

        // A storage-level writer replaces the staged source part with a shorter copy of itself (its ciphertext digest no longer matches).
        var part = h.Parts(job).First(p => p.Kind == "SourcePart");
        var probe = new AzuriteProbe(fixture.Stack);
        var length = probe.GetBlob(C13ImportHarness.StagingContainer, part.Key).Body.Length;
        Assert.Equal(201, probe.Rewrite(C13ImportHarness.StagingContainer, part.Key, part.Key, truncateTo: length - 17));

        var approval = await h.ApproveAsync(s.Clerk, session, job);
        Assert.False(approval.IsSuccess, approval.Body);
        Assert.Equal(423, (int)approval.Status);
        Assert.Equal(string.Empty, h.AuthorizationId(job));
        Assert.Contains(h.State(job), new[] { "Failed", "Quarantined" });
        Assert.True(h.ImportIncidents() >= 1); // tamper evidence is an incident
        Assert.Equal(0, h.AccusedRecordCount());
    }

    [Fact]
    public async Task AnApprovalIsBoundOnceToItsJobAndNeitherAReplayedCreationNorACancelledJobGetsASecondOne()
    {
        using var h = await WorkspaceAsync("c13-dry-run-replay");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);

        // Creation is idempotent: the same key returns the same job, never a clone; the same key with another body is refused.
        var key = "c13-replay-" + Guid.NewGuid().ToString("N");
        var created = await h.CreateAsync(s.Clerk, session, s.AccusedFormId, key);
        var replayed = await h.CreateAsync(s.Clerk, session, s.AccusedFormId, key);
        Assert.True(created.IsSuccess && replayed.IsSuccess, created.Body + replayed.Body);
        Assert.Equal(created.Root.GetProperty("importJobId").GetGuid(), replayed.Root.GetProperty("importJobId").GetGuid());
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE tenant_id = '{s.OrganizationId:D}';"));
        Assert.False((await h.SendAsync(HttpMethod.Post, "/api/v1/imports", s.Clerk, session, new { targetFormDefinitionId = s.AddressFormId }, key)).IsSuccess);
        var job = created.Root.GetProperty("importJobId").GetGuid();
        Assert.True((await h.UploadAsync(s.Clerk, session, job, C13ImportHarness.Rows(2, "Replay"))).IsSuccess);
        Assert.True((await h.MapAsync(s.Clerk, session, job, C13ImportHarness.AccusedCsvMapping())).IsSuccess);
        Assert.True((await h.DryRunAsync(s.Clerk, session, job)).IsSuccess);

        // Approving twice binds one authorization (an identical replay returns it).
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("1", h.Authority($"SELECT count(*) FROM import_authorizations WHERE import_job_id = '{job:D}';"));

        // Cancelled, the revocation is final: approving again neither re-opens the job nor adds an authorization; nothing was registered.
        Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess);
        await h.ApproveAsync(s.Clerk, session, job);
        Assert.Equal("Cancelled", h.State(job));
        Assert.Equal("Cancelled", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal("1", h.Authority($"SELECT count(*) FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        Assert.NotEqual(string.Empty, h.Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM import_authorizations WHERE import_job_id = '{job:D}';"));
        Assert.Equal(0, h.AuthorityRegistered(job));
        Assert.Equal(0, h.AccusedRecordCount());
    }

    [Fact]
    public async Task ADeactivatedOptionIsARowErrorAtTheDryRunAndAPerItemDataErrorAtExecution()
    {
        using var h = await WorkspaceAsync("c13-dry-run-options");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);

        // At execution: the option is deactivated after the approval; that item is a per-item data error, never imported or remapped.
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "closed"), ("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        await h.DeactivateOptionAsync(s.AccusedFormId, "case_status", "closed");
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("PartiallyCompleted", ran.Root.GetProperty("importJobState").GetString());
        Assert.Equal(1, ran.Root.GetProperty("committedItemCount").GetInt32());
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'DataError';"));
        Assert.Equal(1, h.AuthorityRegistered(job)); // the refused item was validated before batching and never registered
        Assert.Equal(1, h.AccusedRecordCount());

        // At the dry run: the deactivated option is a row error ORGANIZATION_OPTION_DISABLED; the valid row stays approvable.
        var (second, secondDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Grace", "Hopper", "closed"), ("Edsger", "Dijkstra", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(secondDryRun.IsSuccess, secondDryRun.Body);
        Assert.Equal(1, secondDryRun.Root.GetProperty("errorItemCount").GetInt32());
        Assert.Equal(1, secondDryRun.Root.GetProperty("validItemCount").GetInt32());
        Assert.Contains("ORGANIZATION_OPTION_DISABLED", h.BusinessScalar($"SELECT coalesce(string_agg(row_issue_codes_json::text, ' '), '') FROM import_job_rows WHERE import_job_id = '{second:D}' AND row_outcome_code = 'Invalid';"), StringComparison.Ordinal);
        Assert.True((await h.ApproveAsync(s.Clerk, session, second)).IsSuccess);
        Assert.Equal(1, h.AuthorityApproved(second)); // only the valid row is approved
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, second)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(2, h.AccusedRecordCount());
        Assert.Equal(0, h.ImportIncidents());
    }
}
