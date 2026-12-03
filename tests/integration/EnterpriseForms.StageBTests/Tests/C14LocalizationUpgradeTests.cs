using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §5, §11 "fresh schema and upgrade"; AC-C14-22): the upgrade from the integrated pre-C14 schema
/// (<c>d67626f0</c>, main after the C14 WP-0 PR #103). The business image of that commit is built from a temporary git worktree and migrates a
/// scratch database inside the stack's own business PostgreSQL server. Real pre-C14 rows are then placed in it: a tenant, a user, a form
/// definition and a published version copied from this stack (only the columns the pre-C14 schema has), with the version's layout set to a
/// layout schema version 2 document, as every version published before C14 is. The branch's image (the stack's
/// <c>enterpriseforms/api:local</c>) then migrates the same database: exactly <c>BusinessC14FormDefinitionTranslations</c> is applied, last;
/// the existing form gets <c>name_source_language_code</c> <c>en</c> and <c>name_translations_revision</c> 1 and no translation rows; the
/// stored v2 layout and its schema version are byte for byte unchanged (no published snapshot is rewritten); and the upgraded C14 schema
/// equals the stack's freshly migrated one object by object. C14 has no Authority migration (checked by
/// <see cref="C14LocalizationSchemaTests"/>). The scratch database, the worktree and the pre-C14 image are removed afterwards.
/// That a stored v1/v2 layout still canonicalizes to the digest the Authority registered before C14 is a codec property, verified by the
/// contract vectors (<c>C14FormsLegacyLayoutVectorTests</c>): no API path of this branch can write a v1/v2 version on the live stack.
/// Release-testing only (C-131); the image build makes this the slowest C14 class.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14LocalizationUpgradeTests(StageBFixture fixture)
{
    private const string PreC14Commit = "d67626f0";
    private const string C14Migration = "20261201043134_BusinessC14FormDefinitionTranslations";

    private string Network(string service)
    {
        var container = fixture.Stack.Compose($"ps -q {service}").Trim();
        var networks = ComposeStack.Run("docker", $"inspect --format \"{{{{range $k, $v := .NetworkSettings.Networks}}}}{{{{$k}}}} {{{{end}}}}\" {container}", 30);
        return networks.Split(' ', StringSplitOptions.RemoveEmptyEntries).First(n => n.EndsWith("business-net", StringComparison.Ordinal));
    }

    private static List<string> History(Func<string, string> query) =>
        query("SELECT coalesce(string_agg(j.value, ',' ORDER BY j.value), '') FROM public.\"__EFMigrationsHistory\" h, json_each_text(row_to_json(h)) j WHERE j.value ~ '^[0-9]{14}_';")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    [Fact]
    public async Task ThePreC14SchemaWithExistingFormsUpgradesWithOnlyTheC14MigrationAndUnchangedLayouts()
    {
        // Source rows on the live stack: one organization, one form with one field, published once.
        var s = new StageBScenario(fixture, "c14-upgrade");
        await s.BootstrapAsync();
        var form = await s.CreateFormAsync("Legacy intake " + s.Name, s.Clerk);
        var field = await s.AddFieldAsync(form, "legacy_note", "Legacy note", "String");
        await s.SaveDraftAsync(form, StageBScenario.Layout("Legacy", StageBScenario.Section("main", "Main", StageBScenario.Field(field, "text", "Legacy note", 4))));
        var version = (await s.PublishAsync(form, "legacy v1")).GetProperty("formVersionId").GetGuid();

        var suffix = Guid.NewGuid().ToString("N")[..10];
        var worktree = Path.Combine(Path.GetTempPath(), "c14-upgrade-" + suffix);
        var preApi = "enterpriseforms/api:c14-upgrade-pre-" + suffix;
        var scratch = "c14_upgrade_business_" + suffix;
        var admin = C13ImportHarness.StackSetting("BUSINESS_DB_ADMIN_USER");
        var password = C13ImportHarness.StackSetting("BUSINESS_DB_ADMIN_PASSWORD");
        var runtime = C13ImportHarness.StackSetting("BUSINESS_RUNTIME_USER");
        string Scratch(string sql) =>
            fixture.Stack.AttackerShell($"echo {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sql))} | base64 -d | psql -d {scratch} -v ON_ERROR_STOP=1 -qAt").Trim();
        void Migrate(string image) =>
            ComposeStack.Run("docker", $"run --rm --network {Network("business-db")} -e \"ConnectionStrings__BusinessDbMigration=Host=business-db;Database={scratch};Username={admin};Password={password}\" -e \"Database__RuntimeRoleName={runtime}\" {image} --migrate", 600);

        // Copies the selected live rows into the scratch database, limited to the columns the scratch schema has (no triggers, no FK checks).
        void CopyRows(string table, string predicate)
        {
            var columns = Scratch($"SELECT string_agg(column_name, ',' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = '{table}' AND is_generated = 'NEVER';");
            Assert.NotEqual(string.Empty, columns);
            var data = fixture.Stack.AttackerSqlStdin($"COPY (SELECT {columns} FROM public.{table} WHERE {predicate}) TO STDOUT;").TrimEnd('\r', '\n');
            Assert.NotEqual(string.Empty, data);
            Scratch($"SET session_replication_role = replica;\nCOPY public.{table} ({columns}) FROM STDIN;\n{data}\n\\.\n");
        }

        try
        {
            ComposeStack.Run("git", $"worktree add --detach \"{worktree}\" {PreC14Commit}", 300);
            ComposeStack.Run("docker", $"build -f \"{Path.Combine(worktree, "infrastructure", "docker", "Dockerfile.api")}\" -t {preApi} \"{worktree}\"", 1800);
            fixture.Stack.AttackerSqlStdin($"CREATE DATABASE {scratch};");

            // 1. The pre-C14 image migrates the scratch database: C13's evidence migration is last and no C14 object exists.
            Migrate(preApi);
            var before = History(Scratch);
            Assert.Equal("20261130004939_BusinessC13ImportLedgerEvidence", before[^1]);
            Assert.Equal("0", Scratch("SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tablename = 'form_definition_translations';"));
            Assert.Equal("0", Scratch("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'form_definitions' AND column_name IN ('name_source_language_code', 'name_translations_revision');"));

            // 2. Pre-C14 rows: tenant, user, form and its published version, the version holding a layout schema version 2 document.
            CopyRows("tenants", $"tenant_id = '{s.OrganizationId:D}'");
            CopyRows("users", $"user_id = '{s.Designer.AuthorityUserId:D}'");
            CopyRows("form_definitions", $"form_definition_id = '{form:D}'");
            CopyRows("form_versions", $"form_version_id = '{version:D}'");
            var legacyLayout = $$$"""{"layoutSchemaVersion":2,"title":"Legacy","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[{"kind":"field","fieldDefinitionId":"{{{field:D}}}","control":"text","label":"Legacy note","required":false,"layout":{"columnSpan":4,"startOnNewRow":false},"validation":{}}]}]}""";
            Scratch($"SET session_replication_role = replica; UPDATE public.form_versions SET layout_schema_version = 2, layout_json = {C14LocalizationHarness.Dollar(legacyLayout)}::jsonb WHERE form_version_id = '{version:D}';");
            var layoutBefore = Scratch($"SELECT layout_schema_version || '|' || layout_json::text || '|' || md5(layout_json::text) FROM public.form_versions WHERE form_version_id = '{version:D}';");
            var definitionBefore = Scratch($"SELECT form_definition_name || '|' || form_definition_revision || '|' || coalesce(current_form_version_id::text, '') FROM public.form_definitions WHERE form_definition_id = '{form:D}';");

            // 3. The branch image upgrades it: exactly the C14 migration is added, last.
            Migrate("enterpriseforms/api:local");
            var after = History(Scratch);
            // C14b (WP-A2): the branch may also add the later C14b catalogue migration; C14's is the first one added.
            Assert.Equal(C14Migration, after.Except(before).First());
            Assert.All(after.Except(before).Skip(1), id => Assert.Contains("C14b", id, StringComparison.Ordinal));

            // 4. Existing rows: the form's name is in English, its map at revision 1, no translations; the published v2 layout is untouched.
            Assert.Equal("en|1", Scratch($"SELECT name_source_language_code || '|' || name_translations_revision FROM public.form_definitions WHERE form_definition_id = '{form:D}';"));
            Assert.Equal("0", Scratch("SELECT count(*) FROM public.form_definition_translations;"));
            Assert.Equal(layoutBefore, Scratch($"SELECT layout_schema_version || '|' || layout_json::text || '|' || md5(layout_json::text) FROM public.form_versions WHERE form_version_id = '{version:D}';"));
            Assert.StartsWith("2|", layoutBefore, StringComparison.Ordinal);
            Assert.Equal(definitionBefore, Scratch($"SELECT form_definition_name || '|' || form_definition_revision || '|' || coalesce(current_form_version_id::text, '') FROM public.form_definitions WHERE form_definition_id = '{form:D}';"));
            Assert.Equal("1", Scratch($"SELECT count(*) FROM pg_constraint WHERE conname = 'uq_form_definitions_tenant_definition' AND conrelid = 'public.form_definitions'::regclass;"));

            // 5. The upgraded C14 schema equals the stack's freshly migrated one, object by object.
            const string Table = "'form_definition_translations'";
            foreach (var (what, sql) in new[]
            {
                ("columns", $"SELECT string_agg(table_name || '.' || column_name || ':' || data_type || ':' || coalesce(character_maximum_length::text, '') || ':' || is_nullable || ':' || coalesce(column_default, ''), ',' ORDER BY table_name, column_name) FROM information_schema.columns WHERE table_schema = 'public' AND (table_name = {Table} OR (table_name = 'form_definitions' AND column_name IN ('name_source_language_code', 'name_translations_revision')));"),
                ("constraints", $"SELECT string_agg(conrelid::regclass::text || '.' || conname::text || ':' || pg_get_constraintdef(oid), ' | ' ORDER BY conrelid::regclass::text, conname) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype IN ('p','c','f','u','x') AND (conrelid = 'public.form_definition_translations'::regclass OR conname IN ('ck_form_definitions_name_source_language', 'ck_form_definitions_name_translations_revision_positive', 'uq_form_definitions_tenant_definition'));"),
                ("indexes", $"SELECT string_agg(indexdef, ' | ' ORDER BY indexname) FROM pg_indexes WHERE schemaname = 'public' AND (tablename = {Table} OR indexname = 'uq_form_definitions_tenant_definition');"),
                ("triggers", "SELECT string_agg(tgname::text || ':' || tgenabled::text, ',' ORDER BY tgname) FROM pg_trigger WHERE NOT tgisinternal AND tgrelid = 'public.form_definition_translations'::regclass;"),
                ("guard function", "SELECT proname::text || ':' || md5(prosrc) || ':' || coalesce(array_to_string(proconfig, ';'), '') FROM pg_proc WHERE pronamespace = 'public'::regnamespace AND proname = 'form_definition_translations_guard';"),
                ("table grants", $"SELECT string_agg(table_name || ':' || privilege_type, ',' ORDER BY table_name, privilege_type) FROM information_schema.role_table_grants WHERE grantee = '{runtime}' AND table_schema = 'public' AND table_name = {Table};"),
                ("column grants", $"SELECT string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, column_name, privilege_type) FROM information_schema.column_privileges WHERE grantee = '{runtime}' AND table_schema = 'public' AND privilege_type = 'UPDATE' AND (table_name = {Table} OR (table_name = 'form_definitions' AND column_name IN ('name_source_language_code', 'name_translations_revision')));"),
            })
            {
                var fresh = fixture.Stack.AttackerSqlStdin(sql).Trim();
                Assert.NotEqual(string.Empty, fresh);
                Assert.True(fresh == Scratch(sql), "the upgraded C14 schema differs from the fresh one: " + what);
            }

            // 6. A second run of the branch migrator is a no-op.
            Migrate("enterpriseforms/api:local");
            Assert.Equal(after, History(Scratch));
            C14LocalizationHarness.Note($"upgrade: business {before.Count} -> {after.Count} migrations");
        }
        finally
        {
            fixture.Stack.AttackerSqlStdin($"DROP DATABASE IF EXISTS {scratch} WITH (FORCE);", throwOnError: false);
            ComposeStack.Run("docker", $"image rm -f {preApi}", 120, throwOnError: false);
            ComposeStack.Run("git", $"worktree remove --force \"{worktree}\"", 120, throwOnError: false);
        }
    }
}
