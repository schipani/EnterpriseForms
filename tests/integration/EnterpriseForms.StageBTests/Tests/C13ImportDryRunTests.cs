using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportDryRunTests; §3.5; AC-C13-01, -12, -21, -23): the no-write dry run with before/after
/// snapshots of BusinessDb and AuthorityDb, the exact source and mapping binding, stale dry runs (mapping, republication, permission,
/// changed source), approval replay, the explicit "Do not import" rule and designer-deactivated options at the dry run and at execution.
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
