using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §5, §3.12, §3.14; AC-C13-16, -12, -10): the real PostgreSQL verification of the C13 migrations on the
/// fresh stack (business <c>BusinessC13ImportJobs</c> and, owner decision 2026-11-29 item 4, <c>BusinessC13ImportLedgerEvidence</c>, which
/// adds the stored source-key MAC, the ledger reconciliation marker and replaced guard functions and, with the duplicate-ledger review
/// corrections of 4cb8b9ab, the frozen approved keyed-item count, the forward-only reconciliation attempt count and instant, the check
/// <c>ck_import_jobs_evidence_attempts</c>, the partial index <c>ix_import_job_rows_ledger_mac</c> (and the queue index, now
/// <c>ix_import_jobs_evidence_reconciliation</c>; the earlier name <c>ix_import_jobs_ledger_reconciliation</c> no longer exists)
/// and the MAC clearing rule and, with the late outcome reconciliation of bf2abf66, the evidence marker <c>outcome_evidence_read_on</c>, its
/// check <c>ck_import_jobs_outcome_evidence</c>, the queue index renamed <c>ix_import_jobs_evidence_reconciliation</c> with its wider predicate,
/// the one-time evidence-direction count correction of a terminal job and MAC clearing also requiring the marker; Authority <c>AuthorityC13ImportAuthorizations</c>) — applied (history), exactly the expected tables, columns,
/// constraints, indexes, triggers, guard refusal codes and runtime column grants (pg_catalog), the runtime
/// roles' grants (no DELETE, insert-only ledgers, column-level UPDATE only), and every guard trigger exercised against real rows as the
/// business runtime role and, where the threat model gives a DBA the write (WP-0 §3.4 "Hostile BusinessDb"), as the attacker with triggers
/// enabled. AuthorityDb's write-once evidence is exercised as the Authority runtime role. Every write is in a rolled-back transaction.
/// The pre-C13 → C13 upgrade is exercised by <see cref="C13ImportUpgradeTests"/>. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportMigrationTests(StageBFixture fixture)
{
    private static readonly string BusinessRuntime = C13ImportHarness.StackSetting("BUSINESS_RUNTIME_USER");

    private static readonly string AuthorityRuntime = C13ImportHarness.StackSetting("AUTHORITY_RUNTIME_USER");

    private string Business(string sql) => fixture.Stack.AttackerSqlStdin(sql).Trim();

    private string Authority(string sql) => fixture.Stack.AuthorityObserverSql(sql).Trim();

    /// <summary>Every migration id recorded in a history table (column-name agnostic: any value shaped like an EF migration id).</summary>
    private static List<string> MigrationIds(Func<string, string> query, string table) =>
        query($"SELECT coalesce(string_agg(j.value, ',' ORDER BY j.value), '') FROM {table} h, json_each_text(row_to_json(h)) j WHERE j.value ~ '^[0-9]{{14}}_';")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    [Fact]
    public void TheC13MigrationsAreAppliedLastInOrderOnTheFreshStack()
    {
        // Business: BusinessC13ImportJobs, then (owner decision 2026-11-29 item 4) BusinessC13ImportLedgerEvidence, the last business migration.
        var business = MigrationIds(Business, "public.\"__EFMigrationsHistory\"");
        Assert.Contains("20261129200000_BusinessC13ImportJobs", business);
        // The C13 migrations are applied in order, directly one after the other and after every pre-C13 migration; every migration applied after
        // them belongs to a later phase (C14 / C14b), so nothing unknown follows C13.
        var c13Jobs = business.IndexOf("20261129200000_BusinessC13ImportJobs");
        Assert.Equal("20261130004939_BusinessC13ImportLedgerEvidence", business[c13Jobs + 1]);
        Assert.All(business.Take(c13Jobs), id => Assert.True(string.CompareOrdinal(id, "20261129200000_BusinessC13ImportJobs") < 0, id));
        Assert.All(business.Skip(c13Jobs + 2), id => Assert.True(id.Contains("C14", StringComparison.Ordinal), "unknown migration after C13: " + id));
        Assert.Contains("20261129040000_BusinessC12ExportJobs", business);
        Assert.True(business.IndexOf("20261129040000_BusinessC12ExportJobs") < business.IndexOf("20261129200000_BusinessC13ImportJobs"));

        var authority = MigrationIds(Authority, "authority.ef_migrations_history");
        Assert.Contains("20261129173220_AuthorityC13ImportAuthorizations", authority);
        var c13Authorization = authority.IndexOf("20261129173220_AuthorityC13ImportAuthorizations");
        Assert.All(authority.Take(c13Authorization), id => Assert.True(string.CompareOrdinal(id, "20261129173220_AuthorityC13ImportAuthorizations") < 0, id));
        Assert.All(authority.Skip(c13Authorization + 1), id => Assert.True(id.Contains("C14", StringComparison.Ordinal), "unknown Authority migration after C13: " + id));
        Assert.True(authority.IndexOf("20261129024351_AuthorityC12ExportAuthorizations") < authority.IndexOf("20261129173220_AuthorityC13ImportAuthorizations"));
        C13ImportHarness.Note("business migrations: " + business.Count + ", last " + business[^1] + "; authority migrations: " + authority.Count + ", last " + authority[^1]);
    }

    [Fact]
    public void TheBusinessSchemaHasEveryC13TableColumnConstraintIndexTriggerAndGrant()
    {
        var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["import_jobs"] =
            [
                "import_job_id", "tenant_id", "requested_by_user_id", "target_form_definition_id", "target_form_version_id", "import_source_format", "import_job_state", "import_job_revision",
                "idempotency_key_digest", "request_digest_hex", "source_keyed_digest_hex", "source_digest_mac_key_version", "source_byte_length", "received_part_count", "parts_digest_hex",
                "mapping_configuration_json", "dry_run_digest_hex", "validator_rule_set_version", "sealed_job_seed_bytes", "job_seed_wrapped_key_bytes", "job_seed_key_reference",
                "job_seed_attempt_id", "job_seed_digest_hex", "authority_import_authorization_id", "owner_subject_kind", "owner_team_id", "duplicate_detection_enabled",
                "duplicate_resolution_json", "job_lease_owner_text", "job_lease_expires_on", "registration_attempt_number", "pacing_reserved_until", "item_count", "valid_item_count",
                "error_item_count", "excluded_item_count", "document_entry_count", "committed_item_count", "registered_only_item_count", "not_started_item_count", "rejected_document_count",
                "committed_document_version_count", "last_error_code", "state_reason_code", "consecutive_failure_count", "created_on", "dry_run_completed_on", "approved_on", "expires_on",
                "terminal_on", "artifacts_erased_on", "ledger_reconciled_on", "approved_keyed_item_count", "evidence_reconciliation_attempt_count",
                "evidence_reconciliation_attempted_on", "evidence_reconciliation_stopped_on", "outcome_evidence_read_on", "job_modified_on",
            ],
            ["import_job_parts"] =
            [
                "import_job_part_id", "tenant_id", "import_job_id", "part_content_kind_name", "report_kind_name", "part_sequence_number", "part_attempt_id", "storage_object_key",
                "wrapped_data_key_bytes", "encryption_key_reference", "ciphertext_byte_length", "plaintext_byte_length", "ciphertext_sha256_hex", "part_created_on", "part_committed_on", "part_purged_on",
            ],
            ["import_job_rows"] =
            [
                "import_job_row_id", "tenant_id", "import_job_id", "item_ordinal", "row_number", "item_path", "parent_item_path", "item_form_definition_id", "row_outcome_code",
                "row_issue_codes_json", "created_form_record_id", "item_candidate_digest_hex", "duplicate_mac_key_version", "source_key_mac_hex", "document_entry_count",
                "committed_document_version_count", "row_modified_on",
            ],
            ["import_duplicate_keys"] =
            [
                "import_duplicate_key_id", "tenant_id", "target_form_definition_id", "duplicate_key_kind_name", "duplicate_mac_key_version", "source_key_mac_hex", "import_job_id", "form_record_id", "duplicate_key_created_on",
            ],
            ["import_duplicate_mac_keys"] = ["import_duplicate_mac_key_id", "tenant_id", "duplicate_mac_key_version", "wrapped_mac_key_bytes", "mac_key_reference", "mac_key_created_on"],
        };
        foreach (var (table, columns) in expected)
        {
            var actual = Business($"SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = '{table}';").Split(',');
            Assert.Equal(columns.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        }

        Assert.Equal("1", Business("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'user_notifications' AND column_name = 'target_import_job_id';"));

        // Exactly these primary-key, check and foreign-key constraints per import table (the migrations' names; PostgreSQL 18's catalogued
        // NOT NULL constraints are not counted), so neither a missing nor an unexpected constraint goes unnoticed.
        var constraints = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["import_jobs"] =
            [
                "PK_import_jobs", "ck_import_jobs_approval", "ck_import_jobs_codes", "ck_import_jobs_counts", "ck_import_jobs_digests", "ck_import_jobs_erased", "ck_import_jobs_format",
                "ck_import_jobs_evidence_attempts", "ck_import_jobs_ledger_reconciled", "ck_import_jobs_outcome_evidence", "ck_import_jobs_owner", "ck_import_jobs_seed", "ck_import_jobs_source_digest", "ck_import_jobs_state",
                "ck_import_jobs_terminal", "fk_import_jobs_form", "fk_import_jobs_form_version", "fk_import_jobs_requester", "fk_import_jobs_tenant",
            ],
            ["import_job_parts"] =
            [
                "PK_import_job_parts", "ck_import_job_parts_committed", "ck_import_job_parts_digests", "ck_import_job_parts_kind", "ck_import_job_parts_purged", "ck_import_job_parts_report_kind",
                "ck_import_job_parts_sequence", "fk_import_job_parts_job", "fk_import_job_parts_tenant",
            ],
            ["import_job_rows"] =
            [
                "PK_import_job_rows", "ck_import_job_rows_committed", "ck_import_job_rows_digest", "ck_import_job_rows_ledger_mac", "ck_import_job_rows_numbers", "ck_import_job_rows_outcome",
                "ck_import_job_rows_parent", "fk_import_job_rows_form", "fk_import_job_rows_job", "fk_import_job_rows_tenant",
            ],
            ["import_duplicate_keys"] =
            [
                "PK_import_duplicate_keys", "ck_import_duplicate_keys_kind", "ck_import_duplicate_keys_mac", "ck_import_duplicate_keys_record", "fk_import_duplicate_keys_form",
                "fk_import_duplicate_keys_job", "fk_import_duplicate_keys_tenant",
            ],
            ["import_duplicate_mac_keys"] = ["PK_import_duplicate_mac_keys", "ck_import_duplicate_mac_keys_version", "fk_import_duplicate_mac_keys_tenant"],
        };
        foreach (var (table, names) in constraints)
        {
            var actual = Business($"SELECT string_agg(conname::text, ',') FROM pg_constraint WHERE conrelid = 'public.{table}'::regclass AND contype IN ('p','c','f','u','x');").Split(',');
            Assert.Equal(names.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        }

        foreach (var constraint in new[] { "ck_user_notifications_import_target", "ck_user_notifications_kind", "ck_user_notifications_single_target" })
        {
            Assert.True(Business($"SELECT count(*) FROM pg_constraint WHERE conname = '{constraint}' AND connamespace = 'public'::regnamespace;") == "1", "missing constraint " + constraint);
        }

        Assert.Contains("ImportCompleted", Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_user_notifications_kind';"), StringComparison.Ordinal);
        Assert.Contains("target_import_job_id", Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_user_notifications_single_target';"), StringComparison.Ordinal);

        // Item 4 (BusinessC13ImportLedgerEvidence): the stored source-key MAC and its key version, the reconciliation marker, their checks.
        Assert.Contains("terminal_on IS NOT NULL", Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_import_jobs_ledger_reconciled';"), StringComparison.Ordinal);
        Assert.Contains("[0-9a-f]{64}", Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_import_job_rows_ledger_mac';"), StringComparison.Ordinal);
        Assert.Equal("integer|timestamp with time zone|character(64)", Business(
            "SELECT string_agg(data_type || coalesce('(' || character_maximum_length || ')', ''), '|' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'public' AND ((table_name = 'import_job_rows' AND column_name IN ('source_key_mac_hex', 'duplicate_mac_key_version')) OR (table_name = 'import_jobs' AND column_name = 'ledger_reconciled_on'));"));

        // Review corrections (4cb8b9ab): the frozen keyed-item count (nullable until approval), the forward-only attempt count (NOT NULL,
        // default 0) and instant, and their check (count >= 0; an instant exactly when attempts were made; attempts only on a terminal job;
        // a non-negative keyed-item count).
        Assert.Equal("approved_keyed_item_count:integer:YES:|evidence_reconciliation_attempt_count:integer:NO:0|evidence_reconciliation_attempted_on:timestamp with time zone:YES:", Business(
            "SELECT string_agg(column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, ''), '|' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'import_jobs' AND column_name IN ('approved_keyed_item_count', 'evidence_reconciliation_attempt_count', 'evidence_reconciliation_attempted_on');"));
        var attemptsCheck = Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_import_jobs_evidence_attempts';");
        foreach (var part in new[] { "evidence_reconciliation_attempt_count >= 0", "evidence_reconciliation_attempted_on IS NULL", "evidence_reconciliation_attempt_count = 0", "terminal_on IS NOT NULL", "approved_keyed_item_count >= 0",
            "evidence_reconciliation_stopped_on IS NULL", "authority_import_authorization_id IS NOT NULL" })
        {
            Assert.Contains(part, attemptsCheck, StringComparison.Ordinal);
        }

        // The two guard functions replaced by BusinessC13ImportLedgerEvidence refuse with exactly these codes (no rule lost or silently added).
        static string Codes(string source) => string.Join(",", System.Text.RegularExpressions.Regex.Matches(source, "RAISE EXCEPTION '([A-Z_]+)'").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        var jobsGuard = Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_jobs_guard' AND pronamespace = 'public'::regnamespace;");
        var rowsGuard = Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_job_rows_guard' AND pronamespace = 'public'::regnamespace;");
        Assert.Equal("IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE,IMPORT_JOB_AUTHORIZATION_IMMUTABLE,IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY,IMPORT_JOB_IDENTITY_IMMUTABLE,IMPORT_JOB_REVISION_NOT_INCREASED,IMPORT_JOB_TERMINAL,IMPORT_JOB_TIMESTAMP_IMMUTABLE,IMPORT_JOB_TRANSITION_REFUSED", Codes(jobsGuard));
        Assert.Equal("IMPORT_JOB_ROW_APPROVED_IMMUTABLE,IMPORT_JOB_ROW_COMMITTED_FINAL,IMPORT_JOB_ROW_IMMUTABLE,IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE", Codes(rowsGuard));
        foreach (var column in new[] { "ledger_reconciled_on", "approved_keyed_item_count", "evidence_reconciliation_attempt_count", "evidence_reconciliation_attempted_on", "evidence_reconciliation_stopped_on", "outcome_evidence_read_on" })
        {
            Assert.Contains(column, jobsGuard, StringComparison.Ordinal);
        }

        Assert.Contains("'Invalid','Excluded','DataError','NotStarted','RegisteredNotCommitted','ChangedOutsideImport'", rowsGuard, StringComparison.Ordinal); // the clearable outcomes
        Assert.Contains("j.outcome_evidence_read_on IS NOT NULL", rowsGuard, StringComparison.Ordinal); // MAC clearing also needs evidence-derived outcomes

        // Third AI review: the attempt columns are named evidence_* (they count both reconciliations; minor 8) and the stop marker of an
        // integrity failure is a nullable timestamptz (minor 4).
        Assert.Equal("evidence_reconciliation_stopped_on:timestamp with time zone:YES:", Business(
            "SELECT column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, '') FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'import_jobs' AND column_name = 'evidence_reconciliation_stopped_on';"));
        Assert.Equal("0", Business("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'import_jobs' AND column_name LIKE 'ledger_reconciliation_attempt%';"));

        // Late outcome reconciliation (bf2abf66): the evidence marker (nullable timestamptz) and its check (only an approved terminal job).
        Assert.Equal("outcome_evidence_read_on:timestamp with time zone:YES:", Business(
            "SELECT column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, '') FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'import_jobs' AND column_name = 'outcome_evidence_read_on';"));
        var evidenceCheck = Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_import_jobs_outcome_evidence';");
        foreach (var part in new[] { "outcome_evidence_read_on IS NULL", "terminal_on IS NOT NULL", "authority_import_authorization_id IS NOT NULL" })
        {
            Assert.Contains(part, evidenceCheck, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("ix_import_jobs_ledger_reconciliation", Business("SELECT coalesce(string_agg(indexname, ','), '') FROM pg_indexes WHERE schemaname = 'public';"), StringComparison.Ordinal); // renamed

        // Exactly these indexes per import table (PostgreSQL's names: the EF foreign-key indexes keep their IX_ names), unique where marked.
        var indexes = new Dictionary<string, (string Name, bool Unique)[]>(StringComparer.Ordinal)
        {
            ["import_jobs"] =
            [
                ("PK_import_jobs", true), ("IX_import_jobs_requested_by_user_id", false), ("IX_import_jobs_target_form_definition_id", false), ("IX_import_jobs_target_form_version_id", false),
                ("ix_import_jobs_erasure", false), ("ix_import_jobs_evidence_reconciliation", false), ("ix_import_jobs_requester", false), ("ix_import_jobs_state", false), ("uq_import_jobs_idempotency", true),
            ],
            ["import_job_parts"] =
            [
                ("PK_import_job_parts", true), ("IX_import_job_parts_tenant_id", false), ("ix_import_job_parts_job", false), ("ix_import_job_parts_sweep", false), ("uq_import_job_parts_attempt", true),
                ("uq_import_job_parts_committed_source", true),
            ],
            ["import_job_rows"] =
            [
                ("PK_import_job_rows", true), ("IX_import_job_rows_item_form_definition_id", false), ("IX_import_job_rows_tenant_id", false), ("ix_import_job_rows_ledger_mac", false),
                ("uq_import_job_rows_ordinal", true), ("uq_import_job_rows_path", true),
            ],
            ["import_duplicate_keys"] =
            [
                ("PK_import_duplicate_keys", true), ("IX_import_duplicate_keys_target_form_definition_id", false), ("ix_import_duplicate_keys_job", false), ("uq_import_duplicate_keys_mac", true),
            ],
            ["import_duplicate_mac_keys"] = [("PK_import_duplicate_mac_keys", true), ("uq_import_duplicate_mac_keys_version", true)],
        };
        foreach (var (table, list) in indexes)
        {
            var actual = Business($"SELECT string_agg(c.relname::text || ':' || CASE WHEN i.indisunique THEN 't' ELSE 'f' END, ',') FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = 'public.{table}'::regclass;").Split(',');
            Assert.Equal(list.Select(x => x.Name + ":" + (x.Unique ? "t" : "f")).Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        }

        Assert.True(Business("SELECT count(*) FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'uq_user_notifications_import';") == "1", "missing index uq_user_notifications_import");
        Assert.Contains("NULLS NOT DISTINCT", Business("SELECT indexdef FROM pg_indexes WHERE indexname = 'uq_import_duplicate_keys_mac';"), StringComparison.Ordinal);
        Assert.Contains("WHERE", Business("SELECT indexdef FROM pg_indexes WHERE indexname = 'uq_import_job_parts_committed_source';"), StringComparison.Ordinal);

        // Review M3: the sweeper's reconciliation queue, least recently attempted first, over unreconciled terminal duplicate-detecting
        // approved jobs only; review M2 (a): another open import's stored MAC, led by the selective MAC, only where one is stored.
        var queue = Business("SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_import_jobs_evidence_reconciliation';");
        foreach (var part in new[] { "(evidence_reconciliation_attempted_on, terminal_on, import_job_id)", "terminal_on IS NOT NULL", "authority_import_authorization_id IS NOT NULL", "outcome_evidence_read_on IS NULL", "duplicate_detection_enabled", "ledger_reconciled_on IS NULL",
            "evidence_reconciliation_stopped_on IS NULL" })
        {
            Assert.Contains(part, queue, StringComparison.Ordinal);
        }

        var macIndex = Business("SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_import_job_rows_ledger_mac';");
        Assert.Contains("(source_key_mac_hex, item_form_definition_id)", macIndex, StringComparison.Ordinal);
        Assert.Contains("WHERE (source_key_mac_hex IS NOT NULL)", macIndex, StringComparison.Ordinal);

        // Exactly one (enabled) user trigger per import table: its guard.
        foreach (var (table, trigger) in new[]
        {
            ("import_jobs", "trg_import_jobs_guard"), ("import_job_parts", "trg_import_job_parts_guard"), ("import_job_rows", "trg_import_job_rows_guard"),
            ("import_duplicate_keys", "trg_import_duplicate_keys_guard"), ("import_duplicate_mac_keys", "trg_import_duplicate_mac_keys_guard"),
        })
        {
            Assert.Equal(trigger + ":O", Business($"SELECT string_agg(tgname::text || ':' || tgenabled::text, ',') FROM pg_trigger WHERE tgrelid = 'public.{table}'::regclass AND NOT tgisinternal;"));
        }

        // The guard functions: fixed search_path, no EXECUTE for PUBLIC, not owned by (and not alterable by) the runtime role (G08).
        foreach (var function in new[] { "import_jobs_guard", "import_job_parts_guard", "import_job_rows_guard", "import_ledger_insert_only_guard" })
        {
            Assert.Contains("search_path=pg_catalog, pg_temp", Business($"SELECT array_to_string(proconfig, ';') FROM pg_proc WHERE proname = '{function}' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);
            Assert.Equal("f", Business($"SELECT CASE WHEN has_function_privilege('public', 'public.{function}()', 'EXECUTE') THEN 't' ELSE 'f' END;"));
            Assert.NotEqual(BusinessRuntime, Business($"SELECT pg_get_userbyid(proowner) FROM pg_proc WHERE proname = '{function}' AND pronamespace = 'public'::regnamespace;"));
        }

        // Grants of the real runtime role (BusinessRuntimeGrants): SELECT and INSERT on every import table, never DELETE or TRUNCATE; UPDATE only
        // on the listed columns of jobs, parts and rows, never on identity columns; the two ledgers are insert-only.
        foreach (var table in expected.Keys)
        {
            Assert.Equal("t|t|f|f", Business($"SELECT concat_ws('|', has_table_privilege('{BusinessRuntime}', 'public.{table}', 'SELECT')::text, has_table_privilege('{BusinessRuntime}', 'public.{table}', 'INSERT')::text, has_table_privilege('{BusinessRuntime}', 'public.{table}', 'DELETE')::text, has_table_privilege('{BusinessRuntime}', 'public.{table}', 'TRUNCATE')::text);")
                .Replace("true", "t", StringComparison.Ordinal).Replace("false", "f", StringComparison.Ordinal));
            Assert.Equal("f", Business($"SELECT CASE WHEN has_table_privilege('{BusinessRuntime}', 'public.{table}', 'UPDATE') THEN 't' ELSE 'f' END;")); // no table-level UPDATE
            Assert.NotEqual(BusinessRuntime, Business($"SELECT tableowner FROM pg_tables WHERE schemaname = 'public' AND tablename = '{table}';"));
        }

        foreach (var ledger in new[] { "import_duplicate_keys", "import_duplicate_mac_keys" })
        {
            Assert.Equal("0", Business($"SELECT count(*) FROM information_schema.column_privileges WHERE grantee = '{BusinessRuntime}' AND table_name = '{ledger}' AND privilege_type = 'UPDATE';"));
        }

        foreach (var (table, column, updatable) in new[]
        {
            ("import_jobs", "import_job_state", true), ("import_jobs", "authority_import_authorization_id", true), ("import_jobs", "import_job_id", false), ("import_jobs", "tenant_id", false),
            ("import_jobs", "requested_by_user_id", false), ("import_jobs", "target_form_definition_id", false), ("import_jobs", "idempotency_key_digest", false), ("import_jobs", "created_on", false),
            ("import_job_parts", "part_purged_on", true), ("import_job_parts", "storage_object_key", false), ("import_job_parts", "part_sequence_number", false), ("import_job_parts", "import_job_id", false),
            ("import_job_rows", "row_outcome_code", true), ("import_job_rows", "item_path", false), ("import_job_rows", "row_number", false), ("import_job_rows", "item_ordinal", false),
            ("import_jobs", "ledger_reconciled_on", true), ("import_job_rows", "source_key_mac_hex", true), ("import_job_rows", "duplicate_mac_key_version", true),
            ("import_jobs", "approved_keyed_item_count", true), ("import_jobs", "evidence_reconciliation_attempt_count", true), ("import_jobs", "evidence_reconciliation_attempted_on", true), ("import_jobs", "evidence_reconciliation_stopped_on", true), ("import_jobs", "outcome_evidence_read_on", true),
        })
        {
            Assert.Equal(updatable ? "t" : "f", Business($"SELECT CASE WHEN has_column_privilege('{BusinessRuntime}', 'public.{table}', '{column}', 'UPDATE') THEN 't' ELSE 'f' END;"));
        }

        // Exactly the runtime's column UPDATE grants of BusinessRuntimeGrants (4cb8b9ab adds the three review columns of import_jobs).
        var updatableColumns = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["import_jobs"] =
            [
                "target_form_version_id", "import_source_format", "import_job_state", "import_job_revision", "source_keyed_digest_hex", "source_digest_mac_key_version", "source_byte_length",
                "received_part_count", "parts_digest_hex", "mapping_configuration_json", "dry_run_digest_hex", "validator_rule_set_version", "sealed_job_seed_bytes", "job_seed_wrapped_key_bytes",
                "job_seed_key_reference", "job_seed_attempt_id", "job_seed_digest_hex", "authority_import_authorization_id", "owner_subject_kind", "owner_team_id", "duplicate_detection_enabled",
                "duplicate_resolution_json", "job_lease_owner_text", "job_lease_expires_on", "registration_attempt_number", "pacing_reserved_until", "item_count", "valid_item_count", "error_item_count",
                "excluded_item_count", "document_entry_count", "committed_item_count", "registered_only_item_count", "not_started_item_count", "rejected_document_count",
                "committed_document_version_count", "last_error_code", "state_reason_code", "consecutive_failure_count", "dry_run_completed_on", "approved_on", "expires_on", "terminal_on",
                "artifacts_erased_on", "ledger_reconciled_on", "approved_keyed_item_count", "evidence_reconciliation_attempt_count", "evidence_reconciliation_attempted_on", "evidence_reconciliation_stopped_on", "outcome_evidence_read_on", "job_modified_on",
            ],
            ["import_job_parts"] = ["wrapped_data_key_bytes", "encryption_key_reference", "ciphertext_byte_length", "plaintext_byte_length", "ciphertext_sha256_hex", "part_committed_on", "part_purged_on"],
            ["import_job_rows"] =
            [
                "row_outcome_code", "row_issue_codes_json", "created_form_record_id", "item_candidate_digest_hex", "duplicate_mac_key_version", "source_key_mac_hex", "document_entry_count",
                "committed_document_version_count", "row_modified_on",
            ],
        };
        foreach (var (table, columns) in updatableColumns)
        {
            var actual = Business($"SELECT string_agg(column_name, ',') FROM information_schema.column_privileges WHERE grantee = '{BusinessRuntime}' AND table_schema = 'public' AND table_name = '{table}' AND privilege_type = 'UPDATE';").Split(',');
            Assert.Equal(columns.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        }

        Assert.Equal("f", Business($"SELECT CASE WHEN rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb THEN 't' ELSE 'f' END FROM pg_roles WHERE rolname = '{BusinessRuntime}';"));
    }

    [Fact]
    public void TheAuthoritySchemaHasTheC13TablesWriteOnceTriggersAndNoRuntimeDelete()
    {
        var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["import_authorizations"] =
            [
                "import_authorization_id", "organization_id", "import_job_id", "requested_by_authority_user_id", "requested_by_identity_binding_id", "bound_authenticated_session_id",
                "bound_session_digest", "session_bound_on", "session_rebind_count", "approval_request_digest", "dry_run_digest", "parts_digest", "job_seed_digest", "approved_item_set_digest",
                "owner_subject_kind_name", "owner_team_id", "approved_form_versions_json", "approved_item_count", "approved_document_entry_count", "approved_authorization_revision", "approved_on",
                "original_expires_on", "authorization_expires_on", "expiry_extended_on", "authorization_revoked_on", "authorization_revocation_reason_code", "authorization_revoked_by_name",
            ],
            ["import_authorization_items"] =
            [
                "import_authorization_item_id", "import_authorization_id", "organization_id", "item_ordinal", "source_row_number", "item_path", "parent_item_path", "form_definition_id",
                "form_version_id", "form_relationship_definition_id", "derived_form_record_id", "parent_form_record_id", "item_candidate_digest", "document_entries_json", "document_entry_count",
                "registered_by_security_command_id", "record_registered_on", "first_content_operation_id", "first_content_committed_on",
            ],
        };
        foreach (var (table, columns) in expected)
        {
            var actual = Authority($"SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'authority' AND table_name = '{table}';").Split(',');
            Assert.Equal(columns.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        }

        foreach (var constraint in new[]
        {
            "ck_import_authorization_counts", "ck_import_authorization_digests", "ck_import_authorization_expiry", "ck_import_authorization_owner", "ck_import_authorization_revocation",
            "fk_import_authorization_binding", "fk_import_authorization_org", "fk_import_authorization_session", "ck_import_authorization_item_digest", "ck_import_authorization_item_first_content",
            "ck_import_authorization_item_numbers", "ck_import_authorization_item_parent", "ck_import_authorization_item_registration", "fk_import_authorization_item_authorization",
            "fk_import_authorization_item_org", "fk_import_authorization_item_registered_command",
        })
        {
            Assert.True(Authority($"SELECT count(*) FROM pg_constraint WHERE conname = '{constraint}' AND connamespace = 'authority'::regnamespace;") == "1", "missing constraint " + constraint);
        }

        foreach (var index in new[] { "uq_import_authorization_item_ordinal", "uq_import_authorization_item_path", "uq_import_authorization_item_record", "uq_import_authorization_job", "ix_import_authorization_requester" })
        {
            Assert.True(Authority($"SELECT count(*) FROM pg_indexes WHERE schemaname = 'authority' AND indexname = '{index}';") == "1", "missing index " + index);
        }

        Assert.Equal("1", Authority("SELECT count(*) FROM pg_trigger WHERE tgname = 'trg_import_authorization_update' AND tgrelid = 'authority.import_authorizations'::regclass AND tgenabled = 'O';"));
        Assert.Equal("1", Authority("SELECT count(*) FROM pg_trigger WHERE tgname = 'trg_import_authorization_item_update' AND tgrelid = 'authority.import_authorization_items'::regclass AND tgenabled = 'O';"));
        foreach (var table in expected.Keys)
        {
            var privileges = Authority($"SELECT concat_ws('|', has_table_privilege('{AuthorityRuntime}', 'authority.{table}', 'SELECT')::text, has_table_privilege('{AuthorityRuntime}', 'authority.{table}', 'INSERT')::text, has_table_privilege('{AuthorityRuntime}', 'authority.{table}', 'UPDATE')::text, has_table_privilege('{AuthorityRuntime}', 'authority.{table}', 'DELETE')::text, has_table_privilege('{AuthorityRuntime}', 'authority.{table}', 'TRUNCATE')::text);");
            Assert.Equal("true|true|true|false|false", privileges);
            Assert.NotEqual(AuthorityRuntime, Authority($"SELECT tableowner FROM pg_tables WHERE schemaname = 'authority' AND tablename = '{table}';"));
        }

        // The business runtime role does not exist in AuthorityDb's cluster, or holds nothing there (separate administrative boundary, G08).
        Assert.Equal("0", Authority($"SELECT count(*) FROM information_schema.role_table_grants WHERE grantee = '{BusinessRuntime}' AND table_schema = 'authority';"));
    }

    [Fact]
    public async Task TheBusinessGuardTriggersRefuseEveryForbiddenWriteAsTheRuntimeRoleAndAsTheAttacker()
    {
        var s = new StageBScenario(fixture, "c13-migration-guards");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);

        // Real rows in three shapes: a completed import with ledger entries (duplicate detection), an approved one and an un-approved one.
        var completed = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Guard"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        var approved = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Approved"), C13ImportHarness.AccusedCsvMapping());
        var (validated, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Validated"), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.True(h.BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{completed:D}';") >= 2);

        // A terminal job without duplicate detection: its ledger reconciliation marker is unset (only duplicate-detecting jobs set it).
        var plain = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Plain"), C13ImportHarness.AccusedCsvMapping());
        Assert.Equal(string.Empty, h.LedgerReconciledOn(plain));
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(completed));
        Assert.Equal(2, h.RowsWithLedgerMac(completed));

        // Review minor 1: the keyed-item count is frozen with the approval of a duplicate-detecting job (2 here) and absent otherwise.
        Assert.Equal("2", h.BusinessScalar($"SELECT coalesce(approved_keyed_item_count::text, '') FROM import_jobs WHERE import_job_id = '{completed:D}';"));
        Assert.Equal(string.Empty, h.BusinessScalar($"SELECT coalesce(approved_keyed_item_count::text, '') FROM import_jobs WHERE import_job_id = '{approved:D}';"));
        Assert.Equal((0, string.Empty), h.LedgerAttempts(completed));

        // A cancelled duplicate-detecting job before any step: terminal, reconciled at cancellation, its rows NotStarted with their stored MACs
        // (the shape whose MACs the sweeper clears after erasure, review minor 5). Distinct source keys: the completed job above already holds
        // K1/K2 in the ledger, so reusing them would (correctly) stop the approval at IMPORT_DUPLICATES_UNRESOLVED.
        var cancelledKeyed = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.KeyedRows(2, "Cancelled", "CK"), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        var cancelled = await h.CancelAsync(s.Clerk, session, cancelledKeyed);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal("Cancelled", h.State(cancelledKeyed));
        Assert.NotEqual(string.Empty, h.LedgerReconciledOn(cancelledKeyed));
        Assert.Equal(2, h.RowsWithLedgerMac(cancelledKeyed));
        Assert.Equal("NotStarted", h.BusinessScalar($"SELECT string_agg(DISTINCT row_outcome_code, ',') FROM import_job_rows WHERE import_job_id = '{cancelledKeyed:D}';"));

        string Runtime(string sql) => h.Exports.BusinessRuntimeSql(sql);
        string Attacker(string sql) => fixture.Stack.AttackerSqlStdin($"BEGIN; {sql} ROLLBACK;", throwOnError: false); // superuser, triggers enabled
        static void Refused(string output, string reason) => Assert.Contains(reason, output, StringComparison.Ordinal);
        static void Denied(string output) => Assert.Contains("permission denied", output, StringComparison.OrdinalIgnoreCase);
        static void Accepted(string output) => Assert.DoesNotContain("ERROR", output, StringComparison.Ordinal);
        var c = $"WHERE import_job_id = '{completed:D}'";
        var a = $"WHERE import_job_id = '{approved:D}'";
        var v = $"WHERE import_job_id = '{validated:D}'";

        // No DELETE for the runtime role on any import table (and no TRUNCATE).
        foreach (var table in new[] { "import_jobs", "import_job_parts", "import_job_rows", "import_duplicate_keys", "import_duplicate_mac_keys" })
        {
            Denied(Runtime($"DELETE FROM {table} WHERE tenant_id = '{s.OrganizationId:D}';"));
            Denied(Runtime($"TRUNCATE {table};"));
        }

        // The ledgers are insert-only: no UPDATE grant for the runtime, and the trigger refuses a DBA's UPDATE of existing rows.
        Denied(Runtime($"UPDATE import_duplicate_keys SET source_key_mac_hex = repeat('c', 64) {c};"));
        Denied(Runtime($"UPDATE import_duplicate_mac_keys SET mac_key_created_on = now() WHERE tenant_id = '{s.OrganizationId:D}';"));
        Refused(Attacker($"UPDATE import_duplicate_keys SET source_key_mac_hex = repeat('c', 64) {c};"), "IMPORT_LEDGER_INSERT_ONLY");
        Refused(Attacker($"UPDATE import_duplicate_mac_keys SET mac_key_created_on = now() WHERE tenant_id = '{s.OrganizationId:D}';"), "IMPORT_LEDGER_INSERT_ONLY");

        // Identity columns: no column grant for the runtime; the trigger refuses a DBA's rewrite.
        Denied(Runtime($"UPDATE import_jobs SET tenant_id = gen_random_uuid(), import_job_revision = import_job_revision + 1 {a};"));
        Refused(Attacker($"UPDATE import_jobs SET requested_by_user_id = '{s.Reader.AuthorityUserId:D}', import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_IDENTITY_IMMUTABLE");

        // Revision and lease: a lease-only change passes without a revision change; anything else must increase the revision.
        Accepted(Runtime($"UPDATE import_jobs SET job_lease_owner_text = 'x', job_lease_expires_on = now() + interval '1 minute' {a};"));
        Refused(Runtime($"UPDATE import_jobs SET job_lease_owner_text = 'x', last_error_code = 'X' {a};"), "IMPORT_JOB_REVISION_NOT_INCREASED");
        Refused(Runtime($"UPDATE import_jobs SET import_job_revision = import_job_revision - 1, last_error_code = 'X' {a};"), "IMPORT_JOB_REVISION_NOT_INCREASED");

        // The Authority authorization id is set once and never changed or cleared.
        Refused(Runtime($"UPDATE import_jobs SET authority_import_authorization_id = gen_random_uuid(), import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_AUTHORIZATION_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET authority_import_authorization_id = NULL, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_AUTHORIZATION_IMMUTABLE");

        // After approval the bound inputs are frozen.
        foreach (var rewrite in new[]
        {
            "dry_run_digest_hex = repeat('b', 64)", "parts_digest_hex = repeat('b', 64)", "job_seed_digest_hex = repeat('b', 64)",
            "mapping_configuration_json = jsonb_set(mapping_configuration_json, '{duplicateDetection}', 'true')", "owner_subject_kind = 'Team', owner_team_id = gen_random_uuid()",
            "duplicate_detection_enabled = true", "duplicate_resolution_json = '[{\"x\":1}]'::jsonb", "validator_rule_set_version = validator_rule_set_version + 1", "approved_on = now()",
            "job_seed_key_reference = 'x'", "import_source_format = 'Json'",
        })
        {
            Refused(Runtime($"UPDATE import_jobs SET {rewrite}, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        }

        // The sealed seed may only stay equal or become NULL (crypto-erase) once approved; any other value is refused.
        Refused(Runtime($"UPDATE import_jobs SET sealed_job_seed_bytes = '\\x00'::bytea, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET job_seed_wrapped_key_bytes = '\\x00'::bytea, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Accepted(Runtime($"UPDATE import_jobs SET sealed_job_seed_bytes = NULL, job_seed_wrapped_key_bytes = NULL, import_job_revision = import_job_revision + 1 {a};"));

        // The state machine is forward-only; a terminal job never changes (except the sweeper's crypto-erase); terminal_on is set once.
        Refused(Runtime($"UPDATE import_jobs SET import_job_state = 'Processing', import_job_revision = import_job_revision + 1 {v};"), "IMPORT_JOB_TRANSITION_REFUSED");
        Refused(Runtime($"UPDATE import_jobs SET import_job_state = 'Validated', import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_TRANSITION_REFUSED");
        Refused(Runtime($"UPDATE import_jobs SET import_job_state = 'Processing', import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TRANSITION_REFUSED");
        Refused(Runtime($"UPDATE import_jobs SET committed_item_count = committed_item_count + 1, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TERMINAL");
        Refused(Runtime($"UPDATE import_jobs SET terminal_on = now() - interval '9 days', import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Accepted(Runtime($"UPDATE import_jobs SET sealed_job_seed_bytes = NULL, job_seed_wrapped_key_bytes = NULL, artifacts_erased_on = now(), import_job_revision = import_job_revision + 1 {c};"));
        Refused(Attacker($"UPDATE import_jobs SET import_job_state = 'Processing', import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TRANSITION_REFUSED");

        // Parts: identity immutable (DBA), committed parts change only by purge.
        Denied(Runtime($"UPDATE import_job_parts SET storage_object_key = 'imports/x' {c};"));
        Refused(Attacker($"UPDATE import_job_parts SET storage_object_key = 'imports/x' {c};"), "IMPORT_JOB_PART_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_parts SET ciphertext_sha256_hex = repeat('d', 64) {c} AND part_committed_on IS NOT NULL;"), "IMPORT_JOB_PART_COMMITTED_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_parts SET wrapped_data_key_bytes = '\\x00'::bytea {c} AND part_committed_on IS NOT NULL;"), "IMPORT_JOB_PART_COMMITTED_IMMUTABLE");
        Accepted(Runtime($"UPDATE import_job_parts SET wrapped_data_key_bytes = NULL, part_purged_on = now() {c} AND part_committed_on IS NOT NULL;"));
        Refused(Runtime($"UPDATE import_job_parts SET wrapped_data_key_bytes = NULL, part_purged_on = now() {c} AND part_committed_on IS NOT NULL; UPDATE import_job_parts SET part_purged_on = now() + interval '1 second' {c} AND part_committed_on IS NOT NULL;"), "IMPORT_JOB_PART_PURGED");

        // Rows: structural identity immutable (DBA), approved record ids and candidate digests set once, a Committed outcome is final.
        Denied(Runtime($"UPDATE import_job_rows SET item_path = 'r999' {a};"));
        Refused(Attacker($"UPDATE import_job_rows SET item_path = 'r999' {a};"), "IMPORT_JOB_ROW_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_rows SET created_form_record_id = gen_random_uuid() {a};"), "IMPORT_JOB_ROW_APPROVED_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_rows SET item_candidate_digest_hex = repeat('e', 64) {a};"), "IMPORT_JOB_ROW_APPROVED_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_rows SET row_outcome_code = 'Valid' {c} AND row_outcome_code = 'Committed';"), "IMPORT_JOB_ROW_COMMITTED_FINAL");
        Refused(Attacker($"UPDATE import_job_rows SET row_outcome_code = 'NotStarted' {c} AND row_outcome_code = 'Committed';"), "IMPORT_JOB_ROW_COMMITTED_FINAL");
        Accepted(Runtime($"UPDATE import_job_rows SET created_form_record_id = gen_random_uuid() {v};")); // before approval the derived id may still change (a new dry run)

        // Item 4: the source-key MAC stored at approval, and its key version, are set once: never changed or cleared, by the runtime role or a
        // DBA with the triggers enabled. A row without one may receive one only in the checked shape (64 lowercase hex with a version >= 1).
        var keyed = $"{c} AND source_key_mac_hex IS NOT NULL";
        Refused(Runtime($"UPDATE import_job_rows SET source_key_mac_hex = repeat('f', 64) {keyed};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {keyed};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_rows SET duplicate_mac_key_version = duplicate_mac_key_version + 1 {keyed};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Attacker($"UPDATE import_job_rows SET source_key_mac_hex = repeat('f', 64) {keyed};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Attacker($"UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {keyed};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Runtime($"UPDATE import_job_rows SET source_key_mac_hex = repeat('A', 64), duplicate_mac_key_version = 1 {a};"), "ck_import_job_rows_ledger_mac");
        Refused(Runtime($"UPDATE import_job_rows SET source_key_mac_hex = repeat('a', 64) {a};"), "ck_import_job_rows_ledger_mac");
        Refused(Runtime($"UPDATE import_job_rows SET source_key_mac_hex = repeat('a', 64), duplicate_mac_key_version = 0 {a};"), "ck_import_job_rows_ledger_mac");

        // Item 4: ledger_reconciled_on is set once; it may be set on a terminal job (the sweeper's later reconciliation) with a higher revision
        // and nothing else changed, never on a job that has not ended, never without the revision, never with another terminal-job change.
        var p = $"WHERE import_job_id = '{plain:D}'";
        Refused(Runtime($"UPDATE import_jobs SET ledger_reconciled_on = ledger_reconciled_on + interval '1 minute', import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET ledger_reconciled_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Attacker($"UPDATE import_jobs SET ledger_reconciled_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Accepted(Runtime($"UPDATE import_jobs SET ledger_reconciled_on = now(), import_job_revision = import_job_revision + 1 {p};"));
        Refused(Runtime($"UPDATE import_jobs SET ledger_reconciled_on = now() {p};"), "IMPORT_JOB_REVISION_NOT_INCREASED");
        Refused(Runtime($"UPDATE import_jobs SET ledger_reconciled_on = now(), committed_item_count = committed_item_count + 1, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");
        Refused(Runtime($"UPDATE import_jobs SET ledger_reconciled_on = now(), import_job_revision = import_job_revision + 1 {a};"), "ck_import_jobs_ledger_reconciled");

        // Review M3: the sweeper's failed-reconciliation attempt count and instant move forward only (also on a terminal job, where they are
        // the only change besides the revision), are never cleared once set, need the revision like every other change, and are checked
        // (an instant exactly when attempts were made; attempts only on a terminal job).
        const string FirstAttempt = "UPDATE import_jobs SET evidence_reconciliation_attempt_count = 1, evidence_reconciliation_attempted_on = now(), import_job_revision = import_job_revision + 1";
        Accepted(Runtime($"{FirstAttempt} {c};"));
        Accepted(Runtime($"{FirstAttempt} {c}; UPDATE import_jobs SET evidence_reconciliation_attempt_count = evidence_reconciliation_attempt_count + 1, evidence_reconciliation_attempted_on = evidence_reconciliation_attempted_on + interval '1 minute', import_job_revision = import_job_revision + 1 {c};"));
        Refused(Runtime($"{FirstAttempt} {c}; UPDATE import_jobs SET evidence_reconciliation_attempt_count = 0, evidence_reconciliation_attempted_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY");
        Refused(Runtime($"{FirstAttempt} {c}; UPDATE import_jobs SET evidence_reconciliation_attempted_on = evidence_reconciliation_attempted_on - interval '1 minute', evidence_reconciliation_attempt_count = 2, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY");
        Refused(Runtime($"{FirstAttempt} {c}; UPDATE import_jobs SET evidence_reconciliation_attempted_on = NULL, evidence_reconciliation_attempt_count = 2, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY");
        Refused(Attacker($"{FirstAttempt} {c}; UPDATE import_jobs SET evidence_reconciliation_attempt_count = 0, evidence_reconciliation_attempted_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY");
        Refused(Runtime($"UPDATE import_jobs SET evidence_reconciliation_attempt_count = 1, evidence_reconciliation_attempted_on = now() {c};"), "IMPORT_JOB_REVISION_NOT_INCREASED");
        Refused(Runtime($"UPDATE import_jobs SET evidence_reconciliation_attempt_count = 1, import_job_revision = import_job_revision + 1 {c};"), "ck_import_jobs_evidence_attempts");
        Refused(Runtime($"{FirstAttempt} {a};"), "ck_import_jobs_evidence_attempts"); // not terminal

        // Third AI review minor 4: the stop marker of an integrity failure is set once, on an approved terminal job only.
        const string Stop = "UPDATE import_jobs SET evidence_reconciliation_stopped_on = now(), import_job_revision = import_job_revision + 1";
        Accepted(Runtime($"{Stop} {c};"));
        Refused(Runtime($"{Stop} {c}; UPDATE import_jobs SET evidence_reconciliation_stopped_on = clock_timestamp(), import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Runtime($"{Stop} {c}; UPDATE import_jobs SET evidence_reconciliation_stopped_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Attacker($"{Stop} {c}; UPDATE import_jobs SET evidence_reconciliation_stopped_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Runtime($"{Stop} {a};"), "ck_import_jobs_evidence_attempts"); // not terminal
        Refused(Runtime($"{Stop} {v};"), "ck_import_jobs_evidence_attempts"); // not approved either

        // Review minor 1: the keyed-item count is part of the approval binding (frozen once approved, for the runtime and a DBA with the
        // triggers enabled); before approval it is free but checked.
        Refused(Runtime($"UPDATE import_jobs SET approved_keyed_item_count = approved_keyed_item_count + 1, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET approved_keyed_item_count = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET approved_keyed_item_count = 5, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Attacker($"UPDATE import_jobs SET approved_keyed_item_count = 0, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Accepted(Runtime($"UPDATE import_jobs SET approved_keyed_item_count = 1, import_job_revision = import_job_revision + 1 {v};"));
        Refused(Runtime($"UPDATE import_jobs SET approved_keyed_item_count = -1, import_job_revision = import_job_revision + 1 {v};"), "ck_import_jobs_evidence_attempts");

        // Fifth AI review F4-1: the approved (valid) item count, which bounds the late correction, is part of the approval binding too: the
        // runtime cannot raise it between approval and the job's end (or lower it), nor together with a correction, and neither can a DBA with
        // the triggers enabled; before approval the dry run still sets it.
        Refused(Runtime($"UPDATE import_jobs SET valid_item_count = valid_item_count + 1, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET valid_item_count = 0, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET valid_item_count = valid_item_count + 1, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Attacker($"UPDATE import_jobs SET valid_item_count = valid_item_count + 1, import_job_revision = import_job_revision + 1 {a};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Refused(Attacker($"UPDATE import_jobs SET valid_item_count = valid_item_count + 1, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
        Accepted(Runtime($"UPDATE import_jobs SET valid_item_count = valid_item_count + 1, import_job_revision = import_job_revision + 1 {v};"));

        // Review minor 5: a stored MAC may be cleared (both columns, the outcome unchanged) only on a row whose outcome is not a commit, of a job
        // that is terminal, erased and reconciled. A committed row's MAC is never cleared; nor is any MAC before erasure, or of an unreconciled
        // job (a DBA unsets the marker in the same transaction), nor partly cleared, rewritten or cleared together with an outcome change.
        var k = $"WHERE import_job_id = '{cancelledKeyed:D}'";
        var erase = "UPDATE import_jobs SET sealed_job_seed_bytes = NULL, job_seed_wrapped_key_bytes = NULL, artifacts_erased_on = now(), import_job_revision = import_job_revision + 1";
        Refused(Runtime($"UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {k};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE"); // not erased
        Accepted(Runtime($"{erase} {k}; UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {k};"));
        Accepted(Attacker($"{erase} {k}; UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {k};"));
        Refused(Runtime($"{erase} {k}; UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL, row_outcome_code = 'DataError' {k};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Runtime($"{erase} {k}; UPDATE import_job_rows SET source_key_mac_hex = NULL {k};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Runtime($"{erase} {k}; UPDATE import_job_rows SET source_key_mac_hex = repeat('f', 64) {k};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Runtime($"{erase} {c}; UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {keyed};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE"); // committed rows
        Refused(Attacker($"{erase} {c}; UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {keyed};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
        Refused(Attacker($"ALTER TABLE import_jobs DISABLE TRIGGER USER; UPDATE import_jobs SET ledger_reconciled_on = NULL, sealed_job_seed_bytes = NULL, job_seed_wrapped_key_bytes = NULL, artifacts_erased_on = now() {k}; ALTER TABLE import_jobs ENABLE TRIGGER USER; UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {k};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE"); // unreconciled
        Refused(h.RuntimeAfterSetupSql($"ALTER TABLE import_jobs DISABLE TRIGGER USER; UPDATE import_jobs SET outcome_evidence_read_on = NULL, sealed_job_seed_bytes = NULL, job_seed_wrapped_key_bytes = NULL, artifacts_erased_on = now() {k}; ALTER TABLE import_jobs ENABLE TRIGGER USER;",
            $"UPDATE import_job_rows SET source_key_mac_hex = NULL, duplicate_mac_key_version = NULL {k};"), "IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE"); // bf2abf66: outcomes still provisional

        // Late outcome reconciliation (bf2abf66): the evidence marker is set once; on a terminal job the committed, registered-only, not-started
        // and document version counts change only in the update that sets it, in the evidence direction (committed and document versions never
        // fall, not started never rises, their total never rises); the marker needs an approved terminal job. The provisional job is made by a
        // DBA in the same rolled-back transaction (the completed plain job's marker unset and its one committed item counted as not started),
        // then every write runs as the runtime role.
        foreach (var (job, name) in new[] { (completed, "completed"), (plain, "plain"), (cancelledKeyed, "cancelled") })
        {
            Assert.True(h.OutcomeEvidenceReadOn(job).Length > 0, "outcomes from complete evidence at the end of the " + name + " job");
        }

        Assert.Equal("1|0|0", h.JobCounts(plain));
        var provisional = $"ALTER TABLE import_jobs DISABLE TRIGGER USER; UPDATE import_jobs SET outcome_evidence_read_on = NULL, committed_item_count = 0, not_started_item_count = 1 {p}; ALTER TABLE import_jobs ENABLE TRIGGER USER;";
        const string Correct = "UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = committed_item_count + 1, not_started_item_count = not_started_item_count - 1, import_job_revision = import_job_revision + 1";
        Accepted(h.RuntimeAfterSetupSql(provisional, $"{Correct} {p};"));
        Refused(h.RuntimeAfterSetupSql(provisional, $"{Correct} {p}; UPDATE import_jobs SET outcome_evidence_read_on = clock_timestamp(), import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE"); // set once
        Refused(h.RuntimeAfterSetupSql(provisional, $"{Correct} {p}; {Correct} {p};"), "IMPORT_JOB_TERMINAL"); // a second correction (same marker value) changes frozen counts
        Refused(h.RuntimeAfterSetupSql(provisional, $"{Correct} {p}; UPDATE import_jobs SET committed_item_count = committed_item_count + 1, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL"); // frozen once set
        Refused(h.RuntimeAfterSetupSql(provisional, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), not_started_item_count = not_started_item_count + 1, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");
        Refused(h.RuntimeAfterSetupSql(provisional, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = committed_item_count + 5, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");
        Refused(h.RuntimeAfterSetupSql(provisional, $"UPDATE import_jobs SET committed_item_count = committed_item_count + 1, not_started_item_count = not_started_item_count - 1, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL"); // no marker
        Refused(h.RuntimeAfterSetupSql(provisional, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = committed_item_count + 1, not_started_item_count = not_started_item_count - 1, last_error_code = 'X', import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL"); // nothing else changes
        Refused(h.RuntimeAfterSetupSql(provisional, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = committed_item_count + 1, not_started_item_count = not_started_item_count - 1 {p};"), "IMPORT_JOB_REVISION_NOT_INCREASED");
        Refused(Runtime($"UPDATE import_jobs SET committed_item_count = committed_item_count - 1, not_started_item_count = not_started_item_count + 1, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL"); // marker already set
        Refused(Runtime($"UPDATE import_jobs SET outcome_evidence_read_on = outcome_evidence_read_on + interval '1 minute', import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET outcome_evidence_read_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Attacker($"UPDATE import_jobs SET outcome_evidence_read_on = NULL, import_job_revision = import_job_revision + 1 {c};"), "IMPORT_JOB_TIMESTAMP_IMMUTABLE");
        Refused(Runtime($"UPDATE import_jobs SET outcome_evidence_read_on = now(), import_job_revision = import_job_revision + 1 {a};"), "ck_import_jobs_outcome_evidence"); // not terminal
        Refused(Runtime($"UPDATE import_jobs SET outcome_evidence_read_on = now(), import_job_revision = import_job_revision + 1 {v};"), "ck_import_jobs_outcome_evidence"); // not approved either
        Refused(h.RuntimeAfterSetupSql(provisional, $"{Correct} {p}; UPDATE import_job_rows SET row_outcome_code = 'NotStarted' {p} AND row_outcome_code = 'Committed';"), "IMPORT_JOB_ROW_COMMITTED_FINAL"); // a correction never moves a row away from Committed

        // Third AI review minor 3: a business data error that the evidence shows committed under the import may become committed in the
        // correction (committed rises while registered-only plus not started does not; fourth AI review F4: the three never exceed the job's
        // approved (valid) item count, frozen on a terminal job).
        var dataError = $"ALTER TABLE import_jobs DISABLE TRIGGER USER; UPDATE import_jobs SET outcome_evidence_read_on = NULL, committed_item_count = 0, not_started_item_count = 0 {p}; ALTER TABLE import_jobs ENABLE TRIGGER USER;";
        Accepted(h.RuntimeAfterSetupSql(dataError, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = committed_item_count + 1, import_job_revision = import_job_revision + 1 {p};"));
        Refused(h.RuntimeAfterSetupSql(dataError, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = item_count + 1, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");
        Refused(h.RuntimeAfterSetupSql(dataError, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = committed_item_count + 1, registered_only_item_count = registered_only_item_count + 1, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");

        // Fourth AI review F4: with Invalid and Excluded rows in the job (item_count above valid_item_count), a "correction" that counts them as
        // committed is refused even though it stays within the item count; the legitimate correction of the one approved item is still accepted.
        var withUnapproved = $"ALTER TABLE import_jobs DISABLE TRIGGER USER; UPDATE import_jobs SET outcome_evidence_read_on = NULL, committed_item_count = 0, not_started_item_count = 0, item_count = valid_item_count + 2, error_item_count = error_item_count + 1, excluded_item_count = excluded_item_count + 1 {p}; ALTER TABLE import_jobs ENABLE TRIGGER USER;";
        Accepted(h.RuntimeAfterSetupSql(withUnapproved, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = valid_item_count, import_job_revision = import_job_revision + 1 {p};"));
        Refused(h.RuntimeAfterSetupSql(withUnapproved, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = valid_item_count + error_item_count, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");
        Refused(h.RuntimeAfterSetupSql(withUnapproved, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = valid_item_count + excluded_item_count, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");
        Refused(h.RuntimeAfterSetupSql(withUnapproved, $"UPDATE import_jobs SET outcome_evidence_read_on = now(), committed_item_count = item_count, import_job_revision = import_job_revision + 1 {p};"), "IMPORT_JOB_TERMINAL");

        // Check constraints hold where the trigger permits the update.
        Refused(Runtime($"UPDATE import_jobs SET owner_subject_kind = 'Team', import_job_revision = import_job_revision + 1 {v};"), "ck_import_jobs_owner");
        Refused(Runtime($"UPDATE import_jobs SET last_error_code = 'lower case', import_job_revision = import_job_revision + 1 {v};"), "ck_import_jobs_codes");

        // Nothing above persisted: every statement ran in a rolled-back transaction.
        Assert.Equal("Completed", h.State(completed));
        Assert.Equal("Approved", h.State(approved));
        Assert.Equal("0", h.BusinessScalar($"SELECT count(*) FROM import_job_parts {c} AND part_purged_on IS NOT NULL;"));
        Assert.Equal(string.Empty, h.LedgerReconciledOn(plain));
        Assert.Equal(2, h.RowsWithLedgerMac(completed));
        Assert.Equal((0, string.Empty), h.LedgerAttempts(completed));
        Assert.Equal("2", h.BusinessScalar($"SELECT approved_keyed_item_count FROM import_jobs WHERE import_job_id = '{completed:D}';"));
        Assert.Equal(2, h.RowsWithLedgerMac(cancelledKeyed));
        Assert.Equal(string.Empty, h.ArtifactsErasedOn(cancelledKeyed));
        Assert.Equal("1|0|0", h.JobCounts(plain));
        Assert.NotEqual(string.Empty, h.OutcomeEvidenceReadOn(plain));
        Assert.Equal("1", h.BusinessScalar("SELECT count(*) FROM pg_trigger WHERE tgrelid = 'public.import_jobs'::regclass AND NOT tgisinternal AND tgenabled = 'O';"));
    }

    [Fact]
    public async Task TheAuthorityImportEvidenceIsWriteOnceForTheRuntimeRole()
    {
        var s = new StageBScenario(fixture, "c13-migration-authority");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var completed = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2, "Evidence"), C13ImportHarness.AccusedCsvMapping());
        var authorization = h.AuthorizationId(completed);
        Assert.NotEqual(string.Empty, authorization);
        Assert.NotEqual(string.Empty, h.Authority($"SELECT coalesce(authorization_revoked_on::text, '') FROM import_authorizations WHERE import_authorization_id = '{authorization}';")); // revoked on completion

        string Runtime(string sql) => h.Exports.AuthorityRuntimeSql(sql);
        static void Refused(string output, string reason) => Assert.Contains(reason, output, StringComparison.Ordinal);
        var w = $"WHERE import_authorization_id = '{authorization}'";

        Assert.Contains("permission denied", Runtime($"DELETE FROM import_authorizations {w};"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permission denied", Runtime($"DELETE FROM import_authorization_items {w};"), StringComparison.OrdinalIgnoreCase);
        foreach (var rewrite in new[]
        {
            "import_job_id = gen_random_uuid()", "requested_by_authority_user_id = gen_random_uuid()", "dry_run_digest = sha256('x'::bytea)", "parts_digest = sha256('x'::bytea)",
            "job_seed_digest = sha256('x'::bytea)", "approved_item_set_digest = sha256('x'::bytea)", "owner_subject_kind_name = 'Team', owner_team_id = gen_random_uuid()",
            "approved_form_versions_json = '[]'::jsonb", "approved_item_count = approved_item_count + 1", "approved_on = approved_on - interval '1 hour'", "original_expires_on = original_expires_on + interval '1 hour'",
        })
        {
            Refused(Runtime($"UPDATE import_authorizations SET {rewrite} {w};"), "the import authorization binding is immutable");
        }

        Refused(Runtime($"UPDATE import_authorizations SET authorization_revoked_on = NULL, authorization_revocation_reason_code = NULL, authorization_revoked_by_name = NULL {w};"), "a revoked import authorization is final");
        Refused(Runtime($"UPDATE import_authorizations SET authorization_revocation_reason_code = 'OTHER' {w};"), "a revoked import authorization is final");
        Refused(Runtime($"UPDATE import_authorizations SET authorization_expires_on = authorization_expires_on + interval '1 hour' {w};"), "moves at most once");
        Refused(Runtime($"UPDATE import_authorizations SET session_rebind_count = session_rebind_count - 1 {w};"), "moves at most once");

        foreach (var rewrite in new[]
        {
            "item_candidate_digest = sha256('x'::bytea)", "derived_form_record_id = gen_random_uuid()", "item_path = 'r999'", "form_version_id = gen_random_uuid()",
            "document_entries_json = '[{\"x\":1}]'::jsonb", "parent_item_path = 'r1'", "item_ordinal = item_ordinal + 100",
        })
        {
            Refused(Runtime($"UPDATE import_authorization_items SET {rewrite} {w};"), "an approved import item is immutable");
        }

        Refused(Runtime($"UPDATE import_authorization_items SET registered_by_security_command_id = NULL, record_registered_on = NULL {w};"), "registered once");
        Refused(Runtime($"UPDATE import_authorization_items SET first_content_committed_on = now() {w};"), "registered once");
        Assert.Equal(2, h.AuthorityCommitted(completed)); // nothing above persisted
    }
}
