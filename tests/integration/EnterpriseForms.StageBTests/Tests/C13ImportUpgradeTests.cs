using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §5): the upgrade from the integrated pre-C13 schema. The stack itself is built from this branch, so its
/// databases are migrated from empty in order (<see cref="C13ImportMigrationTests"/>). This class exercises the separate upgrade path: the
/// business and Authority images of the pre-C13 integration commit (<c>f97e15f5</c>, main after PR #96/#97) are built from a temporary git
/// worktree and migrate a scratch database inside the stack's own PostgreSQL servers; then the branch's images (the stack's
/// <c>enterpriseforms/api:local</c> and <c>enterpriseforms/authority:local</c>) migrate the same database. The second run must apply exactly
/// the C13 migrations, last and in order — business <c>BusinessC13ImportJobs</c> then <c>BusinessC13ImportLedgerEvidence</c> (owner decision
/// 2026-11-29 item 4: the stored source-key MAC, the ledger reconciliation marker and the replaced guard functions), Authority
/// <c>AuthorityC13ImportAuthorizations</c> — and leave the complete C13 schema with its guards. With the duplicate-ledger review corrections
/// (4cb8b9ab: approved keyed-item count, forward-only reconciliation attempts, <c>ck_import_jobs_evidence_attempts</c>, two partial indexes,
/// and bf2abf66: the outcome evidence marker, <c>ck_import_jobs_outcome_evidence</c>, the renamed queue index,
/// replaced guard functions; the third AI review: the attempt columns renamed <c>evidence_reconciliation_*</c> and the stop marker
/// <c>evidence_reconciliation_stopped_on</c>) the upgraded business import schema is compared, object by object, with the stack's freshly migrated one:
/// columns with types, nullability and defaults; constraint definitions; index definitions; user triggers; guard function sources; the
/// runtime role's table and column grants. The scratch databases, the worktree
/// and the pre-C13 images are removed afterwards. Only the schema is upgraded (no pre-C13 rows are seeded); the constraint rewrite of
/// <c>user_notifications</c> over existing rows is therefore not exercised here. Release-testing only (C-131); the image builds make this
/// the slowest C13 class (several minutes on a warm Docker cache).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportUpgradeTests(StageBFixture fixture)
{
    private const string PreC13Commit = "f97e15f5";

    private string Network(string service)
    {
        var container = fixture.Stack.Compose($"ps -q {service}").Trim();
        var networks = ComposeStack.Run("docker", $"inspect --format \"{{{{range $k, $v := .NetworkSettings.Networks}}}}{{{{$k}}}} {{{{end}}}}\" {container}", 30);
        return networks.Split(' ', StringSplitOptions.RemoveEmptyEntries).First(n => n.EndsWith(service == "business-db" ? "business-net" : "authority-net", StringComparison.Ordinal));
    }

    private static List<string> History(Func<string, string> query, string table) =>
        query($"SELECT coalesce(string_agg(j.value, ',' ORDER BY j.value), '') FROM {table} h, json_each_text(row_to_json(h)) j WHERE j.value ~ '^[0-9]{{14}}_';")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    [Fact]
    public void ThePreC13SchemasUpgradeToC13WithOnlyTheC13MigrationsAppliedLast()
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var worktree = Path.Combine(Path.GetTempPath(), "c13-upgrade-" + suffix);
        var preApi = "enterpriseforms/api:c13-upgrade-pre-" + suffix;
        var preAuthority = "enterpriseforms/authority:c13-upgrade-pre-" + suffix;
        var businessDb = "c13_upgrade_business_" + suffix;
        var authorityDb = "c13_upgrade_authority_" + suffix;
        var businessAdmin = C13ImportHarness.StackSetting("BUSINESS_DB_ADMIN_USER");
        var businessPassword = C13ImportHarness.StackSetting("BUSINESS_DB_ADMIN_PASSWORD");
        var authorityAdmin = C13ImportHarness.StackSetting("AUTHORITY_DB_ADMIN_USER");
        var authorityPassword = C13ImportHarness.StackSetting("AUTHORITY_DB_ADMIN_PASSWORD");
        var businessRuntime = C13ImportHarness.StackSetting("BUSINESS_RUNTIME_USER");
        var authorityRuntime = C13ImportHarness.StackSetting("AUTHORITY_RUNTIME_USER");
        string Business(string sql) =>
            fixture.Stack.AttackerShell($"echo {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sql))} | base64 -d | psql -d {businessDb} -v ON_ERROR_STOP=1 -qAt").Trim();
        string AuthorityScratch(string sql)
        {
            var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sql));
            var shell = $"echo {encoded} | base64 -d | PGPASSWORD=\"$POSTGRES_PASSWORD\" psql -U \"$POSTGRES_USER\" -d {authorityDb} -v ON_ERROR_STOP=1 -qAt";
            var encodedShell = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(shell));
            return fixture.Stack.Compose($"exec -T authority-db sh -c \"echo {encodedShell} | base64 -d | sh\"", 60).Trim();
        }

        void Migrate(string image, string network, string variable, string connection, string runtime) =>
            ComposeStack.Run("docker", $"run --rm --network {network} -e \"{variable}={connection}\" -e \"Database__RuntimeRoleName={runtime}\" {image} --migrate", 600);

        try
        {
            ComposeStack.Run("git", $"worktree add --detach \"{worktree}\" {PreC13Commit}", 300);
            ComposeStack.Run("docker", $"build -f \"{Path.Combine(worktree, "infrastructure", "docker", "Dockerfile.api")}\" -t {preApi} \"{worktree}\"", 1800);
            ComposeStack.Run("docker", $"build -f \"{Path.Combine(worktree, "infrastructure", "docker", "Dockerfile.authority")}\" -t {preAuthority} \"{worktree}\"", 1800);
            fixture.Stack.AttackerSqlStdin($"CREATE DATABASE {businessDb};");
            fixture.Stack.AuthorityAdministratorSql($"CREATE DATABASE {authorityDb};");
            var businessConnection = $"Host=business-db;Database={businessDb};Username={businessAdmin};Password={businessPassword}";
            var authorityConnection = $"Host=authority-db;Database={authorityDb};Username={authorityAdmin};Password={authorityPassword}";

            // 1. The pre-C13 images migrate the scratch databases: the latest migrations are C12's and no C13 table exists.
            Migrate(preApi, Network("business-db"), "ConnectionStrings__BusinessDbMigration", businessConnection, businessRuntime);
            Migrate(preAuthority, Network("authority-db"), "ConnectionStrings__AuthorityDbMigration", authorityConnection, authorityRuntime);
            var businessBefore = History(Business, "public.\"__EFMigrationsHistory\"");
            var authorityBefore = History(AuthorityScratch, "authority.ef_migrations_history");
            Assert.Equal("20261129040000_BusinessC12ExportJobs", businessBefore[^1]);
            Assert.Equal("20261129024351_AuthorityC12ExportAuthorizations", authorityBefore[^1]);
            Assert.Equal("0", Business("SELECT count(*) FROM pg_tables WHERE tablename LIKE 'import_%';"));
            Assert.Equal("0", AuthorityScratch("SELECT count(*) FROM pg_tables WHERE schemaname = 'authority' AND tablename LIKE 'import_%';"));

            // 2. The branch images upgrade them: exactly the C13 migrations are added, last and in order (two business, one Authority).
            Migrate("enterpriseforms/api:local", Network("business-db"), "ConnectionStrings__BusinessDbMigration", businessConnection, businessRuntime);
            Migrate("enterpriseforms/authority:local", Network("authority-db"), "ConnectionStrings__AuthorityDbMigration", authorityConnection, authorityRuntime);
            var businessAfter = History(Business, "public.\"__EFMigrationsHistory\"");
            var authorityAfter = History(AuthorityScratch, "authority.ef_migrations_history");
            // The branch images also carry later phases (C14, C14b), so the C13 migrations are added first, in order, directly after the pre-C13 history;
            // every other migration added by the upgrade is a known later-phase (C14 / C14b) migration.
            var businessAdded = businessAfter.Except(businessBefore).ToList();
            Assert.Equal(["20261129200000_BusinessC13ImportJobs", "20261130004939_BusinessC13ImportLedgerEvidence"], businessAdded.Take(2).ToList());
            Assert.All(businessAdded.Skip(2), id => Assert.True(id.Contains("C14", StringComparison.Ordinal), "unknown migration after C13: " + id));
            Assert.Equal(businessBefore, businessAfter.Take(businessBefore.Count).ToList());
            Assert.Equal(businessAfter.Take(businessBefore.Count + 2).Skip(businessBefore.Count).ToList(), businessAdded.Take(2).ToList());
            var authorityAdded = authorityAfter.Except(authorityBefore).ToList();
            Assert.Equal("20261129173220_AuthorityC13ImportAuthorizations", authorityAdded[0]);
            Assert.All(authorityAdded.Skip(1), id => Assert.True(id.Contains("C14", StringComparison.Ordinal), "unknown Authority migration after C13: " + id));
            Assert.Equal(authorityBefore, authorityAfter.Take(authorityBefore.Count).ToList());
            Assert.Equal("20261129173220_AuthorityC13ImportAuthorizations", authorityAfter[authorityBefore.Count]);

            // 3. The upgraded schema is the C13 schema: tables, guards and the runtime grants (no DELETE).
            Assert.Equal("5", Business("SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tablename IN ('import_jobs','import_job_parts','import_job_rows','import_duplicate_keys','import_duplicate_mac_keys');"));
            Assert.Equal("5", Business("SELECT count(*) FROM pg_trigger WHERE tgname IN ('trg_import_jobs_guard','trg_import_job_parts_guard','trg_import_job_rows_guard','trg_import_duplicate_keys_guard','trg_import_duplicate_mac_keys_guard');"));
            Assert.Equal("f", Business($"SELECT CASE WHEN has_table_privilege('{businessRuntime}', 'public.import_jobs', 'DELETE') THEN 't' ELSE 'f' END;"));
            Assert.Contains("ImportFailed", Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_user_notifications_kind';"), StringComparison.Ordinal);
            Assert.Equal("3", Business("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND ((table_name = 'import_job_rows' AND column_name IN ('source_key_mac_hex', 'duplicate_mac_key_version')) OR (table_name = 'import_jobs' AND column_name = 'ledger_reconciled_on'));"));
            Assert.Equal("2", Business("SELECT count(*) FROM pg_constraint WHERE conname IN ('ck_import_jobs_ledger_reconciled', 'ck_import_job_rows_ledger_mac') AND connamespace = 'public'::regnamespace;"));
            Assert.Contains("IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE", Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_job_rows_guard' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);
            Assert.Contains("ledger_reconciled_on", Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_jobs_guard' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);
            Assert.Equal("t|t|t", Business($"SELECT concat_ws('|', has_column_privilege('{businessRuntime}', 'public.import_jobs', 'ledger_reconciled_on', 'UPDATE')::text, has_column_privilege('{businessRuntime}', 'public.import_job_rows', 'source_key_mac_hex', 'UPDATE')::text, has_column_privilege('{businessRuntime}', 'public.import_job_rows', 'duplicate_mac_key_version', 'UPDATE')::text);")
                .Replace("true", "t", StringComparison.Ordinal).Replace("false", "f", StringComparison.Ordinal));
            Assert.Equal("2", AuthorityScratch("SELECT count(*) FROM pg_tables WHERE schemaname = 'authority' AND tablename IN ('import_authorizations','import_authorization_items');"));
            Assert.Equal("2", AuthorityScratch("SELECT count(*) FROM pg_trigger WHERE tgname IN ('trg_import_authorization_update','trg_import_authorization_item_update');"));
            Assert.Equal("f", AuthorityScratch($"SELECT CASE WHEN has_table_privilege('{authorityRuntime}', 'authority.import_authorizations', 'DELETE') THEN 't' ELSE 'f' END;"));

            // Review corrections (4cb8b9ab) present after the upgrade: the three import_jobs columns, the attempts check, the two partial
            // indexes, the forward-only rule and the clearable-MAC rule in the replaced guards.
            Assert.Equal("3", Business("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'import_jobs' AND column_name IN ('approved_keyed_item_count', 'evidence_reconciliation_attempt_count', 'evidence_reconciliation_attempted_on');"));
            Assert.Equal("1", Business("SELECT count(*) FROM pg_constraint WHERE conname = 'ck_import_jobs_evidence_attempts' AND connamespace = 'public'::regnamespace;"));
            Assert.Equal("2", Business("SELECT count(*) FROM pg_indexes WHERE schemaname = 'public' AND indexname IN ('ix_import_jobs_evidence_reconciliation', 'ix_import_job_rows_ledger_mac');"));
            Assert.Contains("IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY", Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_jobs_guard' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);
            Assert.Contains("RegisteredNotCommitted", Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_job_rows_guard' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);

            // Late outcome reconciliation (bf2abf66): the evidence marker, its check, the evidence-direction count rule and the marker in the
            // MAC clearing rule; the renamed queue index replaces the old one.
            Assert.Equal("1", Business("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'import_jobs' AND column_name = 'outcome_evidence_read_on';"));
            Assert.Equal("1", Business("SELECT count(*) FROM pg_constraint WHERE conname = 'ck_import_jobs_outcome_evidence' AND connamespace = 'public'::regnamespace;"));
            // Third AI review (84573de9 → this commit, migration edited in place): the evidence_* attempt columns and the stop marker.
            Assert.Equal("1", Business("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'import_jobs' AND column_name = 'evidence_reconciliation_stopped_on';"));
            Assert.Contains("evidence_reconciliation_stopped_on IS NULL", Business("SELECT indexdef FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'ix_import_jobs_evidence_reconciliation';"), StringComparison.Ordinal);
            Assert.Equal("0", Business("SELECT count(*) FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'ix_import_jobs_ledger_reconciliation';"));
            Assert.Contains("OLD.outcome_evidence_read_on IS NULL AND NEW.outcome_evidence_read_on IS NOT NULL", Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_jobs_guard' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);
            Assert.Contains("j.outcome_evidence_read_on IS NOT NULL", Business("SELECT prosrc FROM pg_proc WHERE proname = 'import_job_rows_guard' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);

            // The upgraded business import schema equals the stack's freshly migrated one, object by object.
            const string Tables = "('import_jobs','import_job_parts','import_job_rows','import_duplicate_keys','import_duplicate_mac_keys')";
            foreach (var (what, sql) in new[]
            {
                ("columns", $"SELECT string_agg(table_name || '.' || column_name || ':' || data_type || ':' || coalesce(character_maximum_length::text, '') || ':' || is_nullable || ':' || coalesce(column_default, ''), ',' ORDER BY table_name, column_name) FROM information_schema.columns WHERE table_schema = 'public' AND table_name IN {Tables};"),
                ("constraints", $"SELECT string_agg(conrelid::regclass::text || '.' || conname::text || ':' || pg_get_constraintdef(oid), ' | ' ORDER BY conrelid::regclass::text, conname) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND conrelid::regclass::text IN {Tables} AND contype IN ('p','c','f','u','x');"),
                ("indexes", $"SELECT string_agg(indexdef, ' | ' ORDER BY indexname) FROM pg_indexes WHERE schemaname = 'public' AND tablename IN {Tables};"),
                ("triggers", $"SELECT string_agg(tgrelid::regclass::text || '.' || tgname::text || ':' || tgenabled::text, ',' ORDER BY tgname) FROM pg_trigger WHERE NOT tgisinternal AND tgrelid::regclass::text IN {Tables};"),
                ("guard functions", "SELECT string_agg(proname::text || ':' || md5(prosrc) || ':' || coalesce(array_to_string(proconfig, ';'), ''), ',' ORDER BY proname) FROM pg_proc WHERE pronamespace = 'public'::regnamespace AND proname IN ('import_jobs_guard','import_job_parts_guard','import_job_rows_guard','import_ledger_insert_only_guard');"),
                ("table grants", $"SELECT string_agg(table_name || ':' || privilege_type, ',' ORDER BY table_name, privilege_type) FROM information_schema.role_table_grants WHERE grantee = '{businessRuntime}' AND table_schema = 'public' AND table_name IN {Tables};"),
                ("column grants", $"SELECT string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, column_name, privilege_type) FROM information_schema.column_privileges WHERE grantee = '{businessRuntime}' AND table_schema = 'public' AND table_name IN {Tables} AND privilege_type = 'UPDATE';"),
            })
            {
                var fresh = fixture.Stack.AttackerSqlStdin(sql).Trim();
                Assert.NotEqual(string.Empty, fresh);
                Assert.True(fresh == Business(sql), "the upgraded import schema differs from the fresh one: " + what);
            }

            // 4. A second run of the branch migrators is a no-op (idempotent upgrade).
            Migrate("enterpriseforms/api:local", Network("business-db"), "ConnectionStrings__BusinessDbMigration", businessConnection, businessRuntime);
            Assert.Equal(businessAfter, History(Business, "public.\"__EFMigrationsHistory\""));
            C13ImportHarness.Note($"upgrade: business {businessBefore.Count} -> {businessAfter.Count} migrations, authority {authorityBefore.Count} -> {authorityAfter.Count}");
        }
        finally
        {
            fixture.Stack.AttackerSqlStdin($"DROP DATABASE IF EXISTS {businessDb} WITH (FORCE);", throwOnError: false);
            fixture.Stack.AuthorityAdministratorSql($"DROP DATABASE IF EXISTS {authorityDb} WITH (FORCE);", throwOnError: false);
            ComposeStack.Run("docker", $"image rm -f {preApi} {preAuthority}", 120, throwOnError: false);
            ComposeStack.Run("git", $"worktree remove --force \"{worktree}\"", 120, throwOnError: false);
        }
    }
}
