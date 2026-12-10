using System.Text.RegularExpressions;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// Phase C13 WP2/WP3 fitness functions (WP-0 §3.9, §3.12, §5; G08):
/// <list type="bullet">
/// <item>the import tables hold identifiers, counts, codes and keyed digests only — no value, label, header or file-name column;</item>
/// <item>the state, format, kind and outcome CHECKs equal the server constants;</item>
/// <item>the job guard permits exactly <see cref="ImportJobStates.Transitions"/> and guards identity, the authorization id and the bound digests;</item>
/// <item>the runtime role updates only the listed state columns of the job tables, never the duplicate ledger, and deletes nothing;</item>
/// <item>notifications of the import kinds carry exactly one target, the import job.</item>
/// </list>
/// </summary>
public sealed class C13ImportSchemaTests
{
    private static readonly Microsoft.EntityFrameworkCore.Metadata.IModel Model = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(new BusinessDesignTimeFactory().CreateDbContext([])).Model;

    private static readonly string MigrationPath = RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations", "20261129200000_BusinessC13ImportJobs.cs");

    private static IEnumerable<string> QuotedCodes(string text) => Regex.Matches(text, "'([A-Za-z]+)'").Select(m => m.Groups[1].Value);

    private static List<string> StringColumns<T>() =>
        [.. Model.FindEntityType(typeof(T))!.GetProperties().Where(p => p.ClrType == typeof(string)).Select(p => p.GetColumnName()).Order(StringComparer.Ordinal)];

    private static string Guard(string migration, string function) =>
        Regex.Match(migration, @"CREATE FUNCTION public\." + Regex.Escape(function) + @"\(\).*?\$guard\$;", RegexOptions.Singleline).Value;

    /// <summary>
    /// The import endpoints take the caller's context as the export endpoints do (the IX-4 rule): the harness's <c>X-Testing-Session-Digest</c>
    /// is honoured only in the <c>Testing</c> environment, only when the caller has no browser session, and ignored everywhere else.
    /// </summary>
    [Fact]
    public void TheImportEndpointsHonourTheTestingSessionHeaderOnlyInTheTestingEnvironmentAsTheExportEndpointsDo()
    {
        string Source(params string[] path) => File.ReadAllText(RepositoryPaths.Combine(path));
        var imports = Source("src", "backend", "EnterpriseForms.Api", "Features", "Imports", "ImportEndpoints.cs");
        var exports = Source("src", "backend", "EnterpriseForms.Api", "Features", "Exports", "ExportEndpoints.cs");
        const string Rule = "Context(HttpContext http) => Search.SearchTestingSession.Context(http);";
        Assert.Contains(Rule, imports, StringComparison.Ordinal);
        Assert.Contains(Rule, exports, StringComparison.Ordinal);
        Assert.DoesNotContain("BusinessAuthentication.RequireContext(", imports, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Testing-Session-Digest\"", imports, StringComparison.Ordinal); // the header is read in one place only
        var session = Source("src", "backend", "EnterpriseForms.Api", "Features", "Search", "SearchTestingSession.cs");
        Assert.Contains("context.SessionDigestBase64 is null", session, StringComparison.Ordinal);
        Assert.Contains(".IsEnvironment(\"Testing\")", session, StringComparison.Ordinal);
        Assert.Contains("return context;", session, StringComparison.Ordinal);
    }

    [Fact]
    public void TheImportTablesAreMappedWithTheirNames()
    {
        Assert.Equal("import_jobs", Model.FindEntityType(typeof(ImportJob))!.GetTableName());
        Assert.Equal("import_job_parts", Model.FindEntityType(typeof(ImportJobPart))!.GetTableName());
        Assert.Equal("import_job_rows", Model.FindEntityType(typeof(ImportJobRow))!.GetTableName());
        Assert.Equal("import_duplicate_keys", Model.FindEntityType(typeof(ImportDuplicateKey))!.GetTableName());
        Assert.Equal("import_duplicate_mac_keys", Model.FindEntityType(typeof(ImportDuplicateMacKey))!.GetTableName());
        Assert.Equal("target_import_job_id", Model.FindEntityType(typeof(UserNotification))!.FindProperty(nameof(UserNotification.TargetImportJobId))!.GetColumnName());
    }

    [Fact]
    public void ImportTablesHoldNoValueLabelOrFileNameColumn()
    {
        Assert.Equal(
            ["dry_run_digest_hex", "duplicate_resolution_json", "idempotency_key_digest", "import_job_state", "import_source_format", "job_lease_owner_text", "job_seed_digest_hex", "job_seed_key_reference",
                "last_error_code", "mapping_configuration_json", "owner_subject_kind", "parts_digest_hex", "request_digest_hex", "source_keyed_digest_hex", "source_manifest_sha256_hex", "state_reason_code"],
            StringColumns<ImportJob>());
        Assert.Equal(["ciphertext_sha256_hex", "encryption_key_reference", "part_content_kind_name", "report_kind_name", "storage_object_key"], StringColumns<ImportJobPart>());
        Assert.Equal(["item_candidate_digest_hex", "item_path", "parent_item_path", "row_issue_codes_json", "row_outcome_code", "source_key_mac_hex"], StringColumns<ImportJobRow>());
        Assert.Equal(["duplicate_key_kind_name", "source_key_mac_hex"], StringColumns<ImportDuplicateKey>());
        Assert.Equal(["mac_key_reference"], StringColumns<ImportDuplicateMacKey>());
        foreach (var type in new[] { typeof(ImportJob), typeof(ImportJobPart), typeof(ImportJobRow), typeof(ImportDuplicateKey), typeof(ImportDuplicateMacKey) })
        {
            Assert.All(Model.FindEntityType(type)!.GetProperties().Where(p => p.ClrType == typeof(string) && p.GetColumnType() != "jsonb"), p => Assert.NotNull(p.GetMaxLength()));
        }

        // The keyed and SHA-256 digests are 64 lowercase hex characters.
        var job = Model.FindEntityType(typeof(ImportJob))!;
        var digests = job.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_digests").Sql;
        foreach (var column in new[] { "idempotency_key_digest", "request_digest_hex", "source_keyed_digest_hex", "parts_digest_hex", "dry_run_digest_hex", "job_seed_digest_hex" })
        {
            Assert.Contains($"{column} ~ '^[0-9a-f]{{64}}$'", digests, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StateFormatKindAndOutcomeChecksEqualTheServerConstants()
    {
        var job = Model.FindEntityType(typeof(ImportJob))!;
        Assert.Equal(ImportJobStates.All, QuotedCodes(job.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_state").Sql).ToList());
        Assert.Equal(ImportSourceFormats.All, QuotedCodes(job.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_format").Sql).ToList());
        Assert.Equal(ImportJobStates.All.Where(ImportJobStates.IsTerminal).ToList(), QuotedCodes(job.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_terminal").Sql).ToList());
        Assert.Equal(["User", "Team"], QuotedCodes(job.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_owner").Sql).ToList());
        var part = Model.FindEntityType(typeof(ImportJobPart))!;
        Assert.Equal(ImportPartKinds.All, QuotedCodes(part.GetCheckConstraints().Single(c => c.Name == "ck_import_job_parts_kind").Sql).ToList());
        Assert.Equal(["Report", .. ImportReportKinds.All], QuotedCodes(part.GetCheckConstraints().Single(c => c.Name == "ck_import_job_parts_report_kind").Sql).ToList());
        var row = Model.FindEntityType(typeof(ImportJobRow))!;
        Assert.Equal(ImportRowOutcomes.All, QuotedCodes(row.GetCheckConstraints().Single(c => c.Name == "ck_import_job_rows_outcome").Sql).ToList());
        var key = Model.FindEntityType(typeof(ImportDuplicateKey))!;
        Assert.Equal(ImportDuplicateKeyKinds.All, QuotedCodes(key.GetCheckConstraints().Single(c => c.Name == "ck_import_duplicate_keys_kind").Sql).ToList());
        Assert.Contains("import_job_revision >= 1", job.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_counts").Sql, StringComparison.Ordinal);
        Assert.Contains("part_sequence_number >= 1", part.GetCheckConstraints().Single(c => c.Name == "ck_import_job_parts_sequence").Sql, StringComparison.Ordinal);
        Assert.Contains("duplicate_mac_key_version >= 1", key.GetCheckConstraints().Single(c => c.Name == "ck_import_duplicate_keys_mac").Sql, StringComparison.Ordinal);
        Assert.Contains("duplicate_mac_key_version >= 1", Model.FindEntityType(typeof(ImportDuplicateMacKey))!.GetCheckConstraints().Single(c => c.Name == "ck_import_duplicate_mac_keys_version").Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void TheIndexesBackIdempotencyKeysetPagingAndTheLedger()
    {
        var job = Model.FindEntityType(typeof(ImportJob))!;
        Assert.True(job.FindProperty(nameof(ImportJob.ImportJobRevision))!.IsConcurrencyToken);
        Assert.Contains(job.GetIndexes(), i => i.GetDatabaseName() == "uq_import_jobs_idempotency" && i.IsUnique
            && i.Properties.Select(p => p.GetColumnName()).SequenceEqual(["tenant_id", "requested_by_user_id", "idempotency_key_digest"]));
        Assert.Contains(job.GetIndexes(), i => i.GetDatabaseName() == "ix_import_jobs_requester"
            && i.Properties.Select(p => p.GetColumnName()).SequenceEqual(["tenant_id", "requested_by_user_id", "created_on", "import_job_id"]));
        var part = Model.FindEntityType(typeof(ImportJobPart))!;
        Assert.Contains(part.GetIndexes(), i => i.GetDatabaseName() == "uq_import_job_parts_attempt" && i.IsUnique);
        Assert.Contains(part.GetIndexes(), i => i.GetDatabaseName() == "uq_import_job_parts_committed_source" && i.IsUnique && i.GetFilter() == "part_content_kind_name = 'SourcePart' AND part_committed_on IS NOT NULL");
        var row = Model.FindEntityType(typeof(ImportJobRow))!;
        Assert.Contains(row.GetIndexes(), i => i.GetDatabaseName() == "uq_import_job_rows_ordinal" && i.IsUnique);
        Assert.Contains(row.GetIndexes(), i => i.GetDatabaseName() == "uq_import_job_rows_path" && i.IsUnique);
        var key = Model.FindEntityType(typeof(ImportDuplicateKey))!;
        Assert.Contains(key.GetIndexes(), i => i.GetDatabaseName() == "uq_import_duplicate_keys_mac" && i.IsUnique && i.GetAreNullsDistinct() == false
            && i.Properties.Select(p => p.GetColumnName()).SequenceEqual(["tenant_id", "target_form_definition_id", "duplicate_key_kind_name", "duplicate_mac_key_version", "source_key_mac_hex"]));
        var mac = Model.FindEntityType(typeof(ImportDuplicateMacKey))!;
        Assert.Contains(mac.GetIndexes(), i => i.GetDatabaseName() == "uq_import_duplicate_mac_keys_version" && i.IsUnique
            && i.Properties.Select(p => p.GetColumnName()).SequenceEqual(["tenant_id", "duplicate_mac_key_version"]));

        // The store's ON CONFLICT targets are exactly these unique indexes.
        var store = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "BusinessStore.cs"));
        Assert.Contains("ON CONFLICT (tenant_id, duplicate_mac_key_version) DO NOTHING", store, StringComparison.Ordinal);
        Assert.Contains("ON CONFLICT (tenant_id, target_form_definition_id, duplicate_key_kind_name, duplicate_mac_key_version, source_key_mac_hex) DO NOTHING", store, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationsOfTheImportKindsTargetExactlyTheImportJob()
    {
        var notification = Model.FindEntityType(typeof(UserNotification))!;
        Assert.Contains("target_import_job_id", notification.GetCheckConstraints().Single(c => c.Name == "ck_user_notifications_single_target").Sql, StringComparison.Ordinal);
        Assert.Equal(NotificationKinds.All, QuotedCodes(notification.GetCheckConstraints().Single(c => c.Name == "ck_user_notifications_kind").Sql).ToList());
        Assert.Equal(NotificationKinds.All.Where(NotificationKinds.TargetsImportJob).ToList(), QuotedCodes(notification.GetCheckConstraints().Single(c => c.Name == "ck_user_notifications_import_target").Sql).ToList());
        Assert.Contains(notification.GetIndexes(), i => i.GetDatabaseName() == "uq_user_notifications_import" && i.IsUnique && i.GetFilter() == "target_import_job_id IS NOT NULL");
        var store = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "BusinessStore.cs"));
        Assert.Contains("target_export_job_id, target_import_job_id, source_security_command_id", store, StringComparison.Ordinal);
    }

    [Fact]
    public void TheJobGuardPermitsExactlyTheDomainTransitions()
    {
        var guard = Guard(File.ReadAllText(MigrationPath), "import_jobs_guard");
        Assert.NotEmpty(guard);
        var end = guard.IndexOf("IMPORT_JOB_TRANSITION_REFUSED", StringComparison.Ordinal);
        var start = guard.LastIndexOf("NOT IN (", end, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var pairs = Regex.Matches(guard[start..end], @"\('([A-Za-z]+)','([A-Za-z]+)'\)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToHashSet();
        Assert.Equal(ImportJobStates.Transitions.ToHashSet(), pairs);

        // A same-state update of a terminal job only crypto-erases (the terminal list equals the domain's).
        var terminal = Regex.Match(guard, @"IF OLD\.import_job_state IN \((?<states>[^)]*)\) AND").Groups["states"].Value;
        Assert.Equal(ImportJobStates.All.Where(ImportJobStates.IsTerminal).ToList(), QuotedCodes(terminal).ToList());
        Assert.True(guard.IndexOf("IMPORT_JOB_TERMINAL", StringComparison.Ordinal) < start);
    }

    [Fact]
    public void TheJobGuardKeepsIdentityAuthorizationAndBoundDigestsImmutable()
    {
        var guard = Regex.Replace(Guard(File.ReadAllText(MigrationPath), "import_jobs_guard"), @"\s+", " ");
        var identity = Regex.Match(guard, @"IF (?<condition>.*?) THEN RAISE EXCEPTION 'IMPORT_JOB_IDENTITY_IMMUTABLE'").Groups["condition"].Value;
        foreach (var column in new[] { "import_job_id", "tenant_id", "requested_by_user_id", "target_form_definition_id", "idempotency_key_digest", "request_digest_hex", "created_on" })
        {
            Assert.Contains($"NEW.{column} IS DISTINCT FROM OLD.{column}", identity, StringComparison.Ordinal);
        }

        Assert.Contains("OLD.authority_import_authorization_id IS NOT NULL AND NEW.authority_import_authorization_id IS DISTINCT FROM OLD.authority_import_authorization_id THEN RAISE EXCEPTION 'IMPORT_JOB_AUTHORIZATION_IMMUTABLE'", guard, StringComparison.Ordinal);
        var binding = Regex.Match(guard, @"IF OLD\.authority_import_authorization_id IS NOT NULL AND \((?<condition>.*?)\) THEN RAISE EXCEPTION 'IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE'").Groups["condition"].Value;
        foreach (var column in new[] { "dry_run_digest_hex", "parts_digest_hex", "mapping_configuration_json", "job_seed_digest_hex", "owner_subject_kind", "owner_team_id", "target_form_version_id", "import_source_format", "duplicate_resolution_json" })
        {
            Assert.Contains($"NEW.{column} IS DISTINCT FROM OLD.{column}", binding, StringComparison.Ordinal);
        }

        // The sealed seed and its wrapped key may only stay equal or become NULL once approved.
        Assert.Contains("NEW.sealed_job_seed_bytes IS DISTINCT FROM OLD.sealed_job_seed_bytes AND NEW.sealed_job_seed_bytes IS NOT NULL", binding, StringComparison.Ordinal);
        Assert.Contains("NEW.job_seed_wrapped_key_bytes IS DISTINCT FROM OLD.job_seed_wrapped_key_bytes AND NEW.job_seed_wrapped_key_bytes IS NOT NULL", binding, StringComparison.Ordinal);

        // Every update other than a lease-only one strictly increases the revision.
        Assert.Contains("IF NEW.import_job_revision <= OLD.import_job_revision THEN RAISE EXCEPTION 'IMPORT_JOB_REVISION_NOT_INCREASED'", guard, StringComparison.Ordinal);
        Assert.Contains("(to_jsonb(NEW) - ARRAY['job_lease_owner_text','job_lease_expires_on']) = (to_jsonb(OLD) - ARRAY['job_lease_owner_text','job_lease_expires_on'])", guard, StringComparison.Ordinal);
        Assert.True(guard.IndexOf("IMPORT_JOB_IDENTITY_IMMUTABLE", StringComparison.Ordinal) < guard.IndexOf("to_jsonb(NEW) - ARRAY['job_lease_owner_text'", StringComparison.Ordinal));
    }

    [Fact]
    public void PartRowAndLedgerGuardsAreInstalledAndDropped()
    {
        var migration = File.ReadAllText(MigrationPath);
        var parts = Regex.Replace(Guard(migration, "import_job_parts_guard"), @"\s+", " ");
        Assert.Contains("IMPORT_JOB_PART_IMMUTABLE", parts, StringComparison.Ordinal);
        Assert.Contains("IF OLD.part_purged_on IS NOT NULL AND to_jsonb(NEW) IS DISTINCT FROM to_jsonb(OLD) THEN RAISE EXCEPTION 'IMPORT_JOB_PART_PURGED'", parts, StringComparison.Ordinal);
        Assert.Contains("NEW.wrapped_data_key_bytes IS DISTINCT FROM OLD.wrapped_data_key_bytes AND NEW.wrapped_data_key_bytes IS NOT NULL) THEN RAISE EXCEPTION 'IMPORT_JOB_PART_COMMITTED_IMMUTABLE'", parts, StringComparison.Ordinal);
        var rows = Regex.Replace(Guard(migration, "import_job_rows_guard"), @"\s+", " ");
        foreach (var column in new[] { "import_job_id", "item_ordinal", "row_number", "item_path", "parent_item_path", "item_form_definition_id" })
        {
            Assert.Contains($"NEW.{column} IS DISTINCT FROM OLD.{column}", rows, StringComparison.Ordinal);
        }

        Assert.Contains("IF OLD.row_outcome_code = 'Committed' AND NEW.row_outcome_code IS DISTINCT FROM 'Committed' THEN RAISE EXCEPTION 'IMPORT_JOB_ROW_COMMITTED_FINAL'", rows, StringComparison.Ordinal);
        Assert.Contains("IMPORT_LEDGER_INSERT_ONLY", Guard(migration, "import_ledger_insert_only_guard"), StringComparison.Ordinal);
        foreach (var (trigger, table) in new[] { ("trg_import_jobs_guard", "import_jobs"), ("trg_import_job_parts_guard", "import_job_parts"), ("trg_import_job_rows_guard", "import_job_rows"), ("trg_import_duplicate_keys_guard", "import_duplicate_keys"), ("trg_import_duplicate_mac_keys_guard", "import_duplicate_mac_keys") })
        {
            Assert.Contains($"CREATE TRIGGER {trigger} BEFORE UPDATE ON {table} FOR EACH ROW", migration, StringComparison.Ordinal);
            Assert.Contains($"DROP TRIGGER IF EXISTS {trigger} ON {table};", migration, StringComparison.Ordinal);
        }

        Assert.Equal(4, Regex.Count(migration, @"LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS \$guard\$"));
        Assert.Equal(4, Regex.Count(migration, @"REVOKE ALL ON FUNCTION public\.import_[a-z_]+\(\) FROM PUBLIC;"));
        Assert.Contains("migrationBuilder.Sql(GuardSql);", migration, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.Sql(DropGuardSql);", migration, StringComparison.Ordinal);
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4): migration <c>BusinessC13ImportLedgerEvidence</c> replaces the job and row guards with exactly the
    /// original functions plus the set-once rules of the stored source-key MAC and <c>ledger_reconciled_on</c> (which a terminal job's
    /// same-state update may set), restores the originals on Down, and the stored MAC is 64 lowercase hex with its key version. Duplicate-ledger
    /// review corrections add exactly: the approved keyed item count in the approval binding (minor 1), forward-only reconciliation attempts
    /// that a terminal job's same-state update may record (M3), and the one permitted clearing of a stored MAC (a row whose final outcome is not
    /// a commit, of a terminal, erased and reconciled job; minor 5). The late outcome reconciliation (WP-0 §3.14) adds exactly: the set-once
    /// <c>outcome_evidence_read_on</c>, which a terminal job's same-state update may set, together with the one evidence-direction correction of
    /// its committed, registered-only, not-started and document version counts (otherwise frozen), and that marker in the MAC clearing rule.
    /// </summary>
    [Fact]
    public void TheLedgerEvidenceMigrationOnlyAddsTheSetOnceRulesToTheGuards()
    {
        var original = File.ReadAllText(MigrationPath);
        var migration = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations", "20261130004939_BusinessC13ImportLedgerEvidence.cs"));
        string Replaced(string text, string function) =>
            Regex.Match(text, @"CREATE OR REPLACE FUNCTION public\." + Regex.Escape(function) + @"\(\).*?\$guard\$;", RegexOptions.Singleline).Value.Replace("CREATE OR REPLACE FUNCTION", "CREATE FUNCTION", StringComparison.Ordinal);
        var up = migration[..migration.IndexOf("GuardDownSql", StringComparison.Ordinal)];
        var down = migration[migration.IndexOf("GuardDownSql", StringComparison.Ordinal)..];

        const string ReconciledOnce = "\n                   OR OLD.ledger_reconciled_on IS NOT NULL AND NEW.ledger_reconciled_on IS DISTINCT FROM OLD.ledger_reconciled_on"
            + "\n                   OR OLD.outcome_evidence_read_on IS NOT NULL AND NEW.outcome_evidence_read_on IS DISTINCT FROM OLD.outcome_evidence_read_on"
            + "\n                   OR OLD.evidence_reconciliation_stopped_on IS NOT NULL AND NEW.evidence_reconciliation_stopped_on IS DISTINCT FROM OLD.evidence_reconciliation_stopped_on THEN";
        const string CountCorrection = "                           OR (NEW.committed_item_count, NEW.registered_only_item_count, NEW.not_started_item_count, NEW.committed_document_version_count)\n"
            + "                              IS DISTINCT FROM (OLD.committed_item_count, OLD.registered_only_item_count, OLD.not_started_item_count, OLD.committed_document_version_count)\n"
            + "                              AND NOT (OLD.outcome_evidence_read_on IS NULL AND NEW.outcome_evidence_read_on IS NOT NULL\n"
            + "                                       AND NEW.committed_item_count >= OLD.committed_item_count AND NEW.not_started_item_count <= OLD.not_started_item_count\n"
            + "                                       AND NEW.committed_document_version_count >= OLD.committed_document_version_count\n"
            + "                                       AND NEW.registered_only_item_count + NEW.not_started_item_count <= OLD.registered_only_item_count + OLD.not_started_item_count\n"
            + "                                       AND NEW.committed_item_count + NEW.registered_only_item_count + NEW.not_started_item_count <= NEW.valid_item_count)\n";
        const string RowMacOnce = "                IF OLD.source_key_mac_hex IS NOT NULL AND (NEW.source_key_mac_hex IS DISTINCT FROM OLD.source_key_mac_hex OR NEW.duplicate_mac_key_version IS DISTINCT FROM OLD.duplicate_mac_key_version)\n"
            + "                   AND NOT (NEW.source_key_mac_hex IS NULL AND NEW.duplicate_mac_key_version IS NULL AND NEW.row_outcome_code = OLD.row_outcome_code\n"
            + "                            AND OLD.row_outcome_code IN ('Invalid','Excluded','DataError','NotStarted','RegisteredNotCommitted','ChangedOutsideImport')\n"
            + "                            AND EXISTS (SELECT 1 FROM public.import_jobs j WHERE j.import_job_id = OLD.import_job_id AND j.terminal_on IS NOT NULL\n"
            + "                                        AND j.artifacts_erased_on IS NOT NULL AND j.ledger_reconciled_on IS NOT NULL AND j.outcome_evidence_read_on IS NOT NULL)) THEN\n"
            + "                    RAISE EXCEPTION 'IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE' USING ERRCODE = 'check_violation';\n"
            + "                END IF;\n";
        // The approved keyed item count and (fifth AI review F4-1) the approved (valid) item count that bounds the late correction are frozen
        // by the approval binding.
        const string KeyedCountBound = "                       OR NEW.approved_keyed_item_count IS DISTINCT FROM OLD.approved_keyed_item_count\n"
            + "                       OR NEW.valid_item_count IS DISTINCT FROM OLD.valid_item_count\n";
        const string AttemptsForwardOnly = "                IF NEW.evidence_reconciliation_attempt_count < OLD.evidence_reconciliation_attempt_count\n"
            + "                   OR OLD.evidence_reconciliation_attempted_on IS NOT NULL AND (NEW.evidence_reconciliation_attempted_on IS NULL OR NEW.evidence_reconciliation_attempted_on < OLD.evidence_reconciliation_attempted_on) THEN\n"
            + "                    RAISE EXCEPTION 'IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY' USING ERRCODE = 'check_violation';\n"
            + "                END IF;\n";
        const string TerminalMayRecord = "'ledger_reconciled_on','evidence_reconciliation_attempt_count','evidence_reconciliation_attempted_on','evidence_reconciliation_stopped_on','outcome_evidence_read_on','committed_item_count','registered_only_item_count','not_started_item_count','committed_document_version_count',";
        var jobs = Replaced(up, "import_jobs_guard");
        Assert.Contains(ReconciledOnce, jobs, StringComparison.Ordinal);
        Assert.Contains(KeyedCountBound, jobs, StringComparison.Ordinal);
        Assert.Contains(AttemptsForwardOnly, jobs, StringComparison.Ordinal);
        Assert.Contains(CountCorrection, jobs, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(jobs, "'artifacts_erased_on'," + TerminalMayRecord));
        Assert.Equal(Guard(original, "import_jobs_guard"), jobs.Replace(ReconciledOnce, " THEN", StringComparison.Ordinal).Replace(KeyedCountBound, string.Empty, StringComparison.Ordinal)
            .Replace(AttemptsForwardOnly, string.Empty, StringComparison.Ordinal).Replace(CountCorrection, string.Empty, StringComparison.Ordinal).Replace(TerminalMayRecord, "'ledger_reconciled_on',", StringComparison.Ordinal).Replace("'ledger_reconciled_on',", string.Empty, StringComparison.Ordinal));
        var rows = Replaced(up, "import_job_rows_guard");
        Assert.Contains(RowMacOnce, rows, StringComparison.Ordinal);
        Assert.Equal(Guard(original, "import_job_rows_guard"), rows.Replace(RowMacOnce, string.Empty, StringComparison.Ordinal));
        Assert.Equal(Guard(original, "import_jobs_guard"), Replaced(down, "import_jobs_guard"));
        Assert.Equal(Guard(original, "import_job_rows_guard"), Replaced(down, "import_job_rows_guard"));
        Assert.Contains("migrationBuilder.Sql(GuardUpSql);", migration, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.Sql(GuardDownSql);", migration, StringComparison.Ordinal);

        var row = Model.FindEntityType(typeof(ImportJobRow))!;
        var mac = row.GetCheckConstraints().Single(c => c.Name == "ck_import_job_rows_ledger_mac").Sql;
        Assert.Contains("source_key_mac_hex ~ '^[0-9a-f]{64}$'", mac, StringComparison.Ordinal);
        Assert.Contains("(source_key_mac_hex IS NULL) = (duplicate_mac_key_version IS NULL)", mac, StringComparison.Ordinal);
        Assert.Contains("ledger_reconciled_on IS NULL OR terminal_on IS NOT NULL", Model.FindEntityType(typeof(ImportJob))!.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_ledger_reconciled").Sql, StringComparison.Ordinal);
        var attempts = Model.FindEntityType(typeof(ImportJob))!.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_evidence_attempts").Sql;
        Assert.Contains("(evidence_reconciliation_attempted_on IS NULL) = (evidence_reconciliation_attempt_count = 0)", attempts, StringComparison.Ordinal);
        Assert.Contains("approved_keyed_item_count IS NULL OR approved_keyed_item_count >= 0", attempts, StringComparison.Ordinal);
        Assert.Contains("evidence_reconciliation_stopped_on IS NULL OR (terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL)", attempts, StringComparison.Ordinal);
        Assert.Equal("outcome_evidence_read_on IS NULL OR (terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL)",
            Model.FindEntityType(typeof(ImportJob))!.GetCheckConstraints().Single(c => c.Name == "ck_import_jobs_outcome_evidence").Sql);
        Assert.Equal("terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL AND evidence_reconciliation_stopped_on IS NULL AND (outcome_evidence_read_on IS NULL OR (duplicate_detection_enabled AND ledger_reconciled_on IS NULL))",
            Model.FindEntityType(typeof(ImportJob))!.GetIndexes().Single(i => i.GetDatabaseName() == "ix_import_jobs_evidence_reconciliation").GetFilter());
        Assert.Equal("source_key_mac_hex IS NOT NULL", row.GetIndexes().Single(i => i.GetDatabaseName() == "ix_import_job_rows_ledger_mac").GetFilter());
        var upMethod = migration[migration.IndexOf("protected override void Up", StringComparison.Ordinal)..migration.IndexOf("protected override void Down", StringComparison.Ordinal)];
        var downMethod = migration[migration.IndexOf("protected override void Down", StringComparison.Ordinal)..];
        foreach (var name in new[] { "ix_import_jobs_evidence_reconciliation", "ix_import_job_rows_ledger_mac", "ck_import_jobs_evidence_attempts", "ck_import_jobs_outcome_evidence", "approved_keyed_item_count", "evidence_reconciliation_attempt_count", "evidence_reconciliation_attempted_on", "evidence_reconciliation_stopped_on", "outcome_evidence_read_on" })
        {
            Assert.Contains("\"" + name + "\"", upMethod, StringComparison.Ordinal);
            Assert.Contains("\"" + name + "\"", downMethod, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheRuntimeRoleUpdatesOnlyStateColumnsOfTheJobTablesNeverTheLedgerAndDeletesNothing()
    {
        var source = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "BusinessRuntimeGrants.cs"));
        Assert.Contains("\"import_jobs\", \"import_job_parts\", \"import_job_rows\", \"import_duplicate_keys\", \"import_duplicate_mac_keys\",", source, StringComparison.Ordinal);
        Assert.DoesNotContain("[\"import_duplicate_keys\"]", source, StringComparison.Ordinal);
        Assert.DoesNotContain("[\"import_duplicate_mac_keys\"]", source, StringComparison.Ordinal);
        var projection = Regex.Match(source, @"ProjectionTables =\s*\[(?<tables>[^\]]*)\]", RegexOptions.Singleline).Groups["tables"].Value;
        Assert.DoesNotContain("import_", projection, StringComparison.Ordinal);

        var immutable = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["import_jobs"] = ["import_job_id", "tenant_id", "requested_by_user_id", "target_form_definition_id", "idempotency_key_digest", "request_digest_hex", "created_on"],
            ["import_job_parts"] = ["import_job_part_id", "tenant_id", "import_job_id", "part_content_kind_name", "report_kind_name", "part_sequence_number", "part_attempt_id", "storage_object_key", "part_created_on"],
            ["import_job_rows"] = ["import_job_row_id", "tenant_id", "import_job_id", "item_ordinal", "row_number", "item_path", "parent_item_path", "item_form_definition_id"],
        };
        foreach (var (table, columns) in immutable)
        {
            var grant = Regex.Match(source, @"\[""" + table + @"""\] =\s*\[(?<columns>[^\]]*)\]", RegexOptions.Singleline);
            Assert.True(grant.Success, table);
            var granted = Regex.Matches(grant.Groups["columns"].Value, "\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value).ToList();
            var entity = Model.GetEntityTypes().Single(e => e.GetTableName() == table);
            var all = entity.GetProperties().Select(p => p.GetColumnName()).ToHashSet(StringComparer.Ordinal);
            Assert.All(granted, c => Assert.Contains(c, all));
            Assert.All(columns, c => Assert.DoesNotContain(c, granted));
            Assert.Equal(all.Except(columns).Order(StringComparer.Ordinal), granted.Order(StringComparer.Ordinal));
        }

        Assert.DoesNotMatch(@"GRANT[^\n""]*DELETE", source);
    }
}
