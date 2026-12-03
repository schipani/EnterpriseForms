using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.5, §5, §11; AC-C14-22): the real PostgreSQL verification of the C14 business migration
/// <c>BusinessC14FormDefinitionTranslations</c> on the freshly migrated stack — history (applied last), the exact columns of
/// <c>form_definition_translations</c> and the two new <c>form_definitions</c> columns with their defaults, every constraint, the partial
/// unique index (one active translation per form and language), the schema-owned guard trigger and function, the runtime role's grants
/// (insert plus column-scoped UPDATE; never DELETE, TRUNCATE or an identity column) and row-level-security parity with
/// <c>form_definitions</c> (WP-0 §3.5: "the same tenant policies as form_definitions"). The guard is exercised against real rows written
/// through the name-translation endpoint, as the business runtime role and as the hostile database administrator (triggers enabled);
/// every probing write is rolled back. The pre-C14 → C14 upgrade is <see cref="C14LocalizationUpgradeTests"/>. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14LocalizationSchemaTests(StageBFixture fixture)
{
    private const string Migration = "20261201043134_BusinessC14FormDefinitionTranslations";

    private static readonly string BusinessRuntime = C13ImportHarness.StackSetting("BUSINESS_RUNTIME_USER");

    private string Business(string sql) => fixture.Stack.AttackerSqlStdin(sql).Trim();

    private static List<string> MigrationIds(Func<string, string> query, string table) =>
        query($"SELECT coalesce(string_agg(j.value, ',' ORDER BY j.value), '') FROM {table} h, json_each_text(row_to_json(h)) j WHERE j.value ~ '^[0-9]{{14}}_';")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    [Fact]
    public void TheC14MigrationIsAppliedLastAndOnlyOnTheBusinessDatabase()
    {
        var business = MigrationIds(Business, "public.\"__EFMigrationsHistory\"");
        // C14b (WP-A2) adds BusinessC14bOrganizationCatalogues after it: C14's migration directly follows C13's evidence migration.
        Assert.Equal(Migration, business[business.IndexOf("20261130004939_BusinessC13ImportLedgerEvidence") + 1]);
        Assert.All(business.SkipWhile(id => id != Migration).Skip(1), id => Assert.Contains("C14b", id, StringComparison.Ordinal));

        // C14 adds no Authority migration (OD-C14-10 A: translations do not join the Authority's registered field entries).
        var authority = MigrationIds(s => fixture.Stack.AuthorityObserverSql(s).Trim(), "authority.ef_migrations_history");
        Assert.DoesNotContain(authority, id => id.Contains("C14", StringComparison.Ordinal) && !id.Contains("C14b", StringComparison.Ordinal));
        C14LocalizationHarness.Note("business migrations: " + business.Count + ", last " + business[^1] + "; authority last " + authority[^1]);
    }

    [Fact]
    public void TheTranslationTableHasExactlyTheSpecifiedColumnsConstraintsIndexesTriggerAndGrants()
    {
        // Columns with type, nullability and default (descriptive multiword names; table-derived UUID primary key).
        Assert.Equal(string.Join("|",
            "created_by_user_id:uuid:NO:",
            "created_on:timestamp with time zone:NO:",
            "form_definition_id:uuid:NO:",
            "form_definition_translation_id:uuid:NO:",
            "language_code:character varying(16):NO:",
            "modified_by_user_id:uuid:NO:",
            "modified_on:timestamp with time zone:NO:",
            "tenant_id:uuid:NO:",
            "translated_form_definition_description:character varying(2000):YES:",
            "translated_form_definition_name:character varying(200):NO:",
            "translation_removed_by_user_id:uuid:YES:",
            "translation_removed_on:timestamp with time zone:YES:",
            "translation_source_digest:character(64):NO:"), Business(
            "SELECT string_agg(column_name || ':' || data_type || coalesce('(' || character_maximum_length || ')', '') || ':' || is_nullable || ':' || coalesce(column_default, ''), '|' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'form_definition_translations';"));
        Assert.Equal("0", Business("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'form_definition_translations' AND position('_' in column_name) = 0;"));

        // form_definitions gains the name source language (default en) and the aggregate token (default 1).
        Assert.Equal("name_source_language_code:character varying(16):NO:'en'::character varying|name_translations_revision:bigint:NO:1", Business(
            "SELECT string_agg(column_name || ':' || data_type || coalesce('(' || character_maximum_length || ')', '') || ':' || is_nullable || ':' || coalesce(column_default, ''), '|' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'form_definitions' AND column_name IN ('name_source_language_code', 'name_translations_revision');"));

        // Exactly these constraints (PostgreSQL 18's catalogued NOT NULL constraints are not counted).
        Assert.Equal(string.Join(",", new[]
        {
            "PK_form_definition_translations", "ck_form_definition_translations_description_present", "ck_form_definition_translations_language", "ck_form_definition_translations_name_present",
            "ck_form_definition_translations_removal", "ck_form_definition_translations_source_digest", "fk_form_definition_translations_definition", "fk_form_definition_translations_tenant",
        }.Order(StringComparer.Ordinal)), Business("SELECT string_agg(conname::text, ',' ORDER BY conname::text) FROM pg_constraint WHERE conrelid = 'public.form_definition_translations'::regclass AND contype IN ('p','c','f','u','x');"));
        var language = Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_form_definition_translations_language';");
        foreach (var code in C14LocalizationHarness.FormLanguages)
        {
            Assert.Contains("'" + code + "'", language, StringComparison.Ordinal);
        }

        Assert.Contains("(tenant_id, form_definition_id) REFERENCES form_definitions(tenant_id, form_definition_id)", Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'fk_form_definition_translations_definition';"), StringComparison.Ordinal);
        Assert.Contains("[0-9a-f]{64}", Business("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_form_definition_translations_source_digest';"), StringComparison.Ordinal);
        foreach (var constraint in new[] { "ck_form_definitions_name_source_language", "ck_form_definitions_name_translations_revision_positive", "uq_form_definitions_tenant_definition" })
        {
            Assert.True(Business($"SELECT count(*) FROM pg_constraint WHERE conname = '{constraint}' AND conrelid = 'public.form_definitions'::regclass;") == "1", "missing constraint " + constraint);
        }

        // Exactly these indexes; one active translation per form and language (partial unique), soft-removed rows beside it.
        Assert.Equal("PK_form_definition_translations:t,ix_form_definition_translations_tenant_definition:f,uq_form_definition_translations_active_language:t", Business(
            "SELECT string_agg(c.relname::text || ':' || CASE WHEN i.indisunique THEN 't' ELSE 'f' END, ',' ORDER BY c.relname::text) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = 'public.form_definition_translations'::regclass;"));
        var partial = Business("SELECT indexdef FROM pg_indexes WHERE indexname = 'uq_form_definition_translations_active_language';");
        Assert.Contains("(form_definition_id, language_code)", partial, StringComparison.Ordinal);
        Assert.Contains("WHERE (translation_removed_on IS NULL)", partial, StringComparison.Ordinal);

        // The guard: one enabled BEFORE UPDATE trigger, a fixed search_path, no EXECUTE for PUBLIC, not owned by the runtime role (G08).
        Assert.Equal("trg_form_definition_translations_guard:O", Business("SELECT string_agg(tgname::text || ':' || tgenabled::text, ',') FROM pg_trigger WHERE tgrelid = 'public.form_definition_translations'::regclass AND NOT tgisinternal;"));
        Assert.Contains("search_path=pg_catalog, pg_temp", Business("SELECT array_to_string(proconfig, ';') FROM pg_proc WHERE proname = 'form_definition_translations_guard' AND pronamespace = 'public'::regnamespace;"), StringComparison.Ordinal);
        Assert.Equal("f", Business("SELECT CASE WHEN has_function_privilege('public', 'public.form_definition_translations_guard()', 'EXECUTE') THEN 't' ELSE 'f' END;"));
        Assert.NotEqual(BusinessRuntime, Business("SELECT pg_get_userbyid(proowner) FROM pg_proc WHERE proname = 'form_definition_translations_guard' AND pronamespace = 'public'::regnamespace;"));
        var guard = Business("SELECT prosrc FROM pg_proc WHERE proname = 'form_definition_translations_guard' AND pronamespace = 'public'::regnamespace;");
        Assert.Contains("FORM_DEFINITION_TRANSLATION_IDENTITY_IMMUTABLE", guard, StringComparison.Ordinal);
        Assert.Contains("FORM_DEFINITION_TRANSLATION_REMOVED_FINAL", guard, StringComparison.Ordinal);

        // Runtime grants: SELECT and INSERT, never DELETE, TRUNCATE or table-level UPDATE; UPDATE only on these columns; not the owner.
        Assert.Equal("t|t|f|f|f", Business($"SELECT concat_ws('|', CASE WHEN has_table_privilege('{BusinessRuntime}', 'public.form_definition_translations', 'SELECT') THEN 't' ELSE 'f' END, CASE WHEN has_table_privilege('{BusinessRuntime}', 'public.form_definition_translations', 'INSERT') THEN 't' ELSE 'f' END, CASE WHEN has_table_privilege('{BusinessRuntime}', 'public.form_definition_translations', 'DELETE') THEN 't' ELSE 'f' END, CASE WHEN has_table_privilege('{BusinessRuntime}', 'public.form_definition_translations', 'TRUNCATE') THEN 't' ELSE 'f' END, CASE WHEN has_table_privilege('{BusinessRuntime}', 'public.form_definition_translations', 'UPDATE') THEN 't' ELSE 'f' END);"));
        Assert.Equal(string.Join(",", new[] { "modified_by_user_id", "modified_on", "translated_form_definition_description", "translated_form_definition_name", "translation_removed_by_user_id", "translation_removed_on", "translation_source_digest" }), Business(
            $"SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.column_privileges WHERE grantee = '{BusinessRuntime}' AND table_schema = 'public' AND table_name = 'form_definition_translations' AND privilege_type = 'UPDATE';"));
        Assert.NotEqual(BusinessRuntime, Business("SELECT tableowner FROM pg_tables WHERE schemaname = 'public' AND tablename = 'form_definition_translations';"));
        Assert.Equal("t|t", Business($"SELECT concat_ws('|', CASE WHEN has_column_privilege('{BusinessRuntime}', 'public.form_definitions', 'name_source_language_code', 'UPDATE') THEN 't' ELSE 'f' END, CASE WHEN has_column_privilege('{BusinessRuntime}', 'public.form_definitions', 'name_translations_revision', 'UPDATE') THEN 't' ELSE 'f' END);"));

        // Row-level security exactly as on form_definitions (ENABLE/FORCE flags and the number of policies).
        static string Rls(string table) => $"SELECT c.relrowsecurity::text || '|' || c.relforcerowsecurity::text || '|' || (SELECT count(*) FROM pg_policies p WHERE p.schemaname = 'public' AND p.tablename = '{table}') FROM pg_class c WHERE c.oid = 'public.{table}'::regclass;";
        Assert.Equal(Business(Rls("form_definitions")), Business(Rls("form_definition_translations")));
        Assert.Equal("f", Business($"SELECT CASE WHEN rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb THEN 't' ELSE 'f' END FROM pg_roles WHERE rolname = '{BusinessRuntime}';"));
    }

    [Fact]
    public async Task TheGuardAndGrantsRefuseIdentityChangesDeletionReuseAndChangesToARemovedTranslation()
    {
        var s = new StageBScenario(fixture, "c14-schema-guard");
        await s.BootstrapAsync();
        var h = new C14LocalizationHarness(s);
        var form = await s.CreateFormAsync("Intake " + s.Name, s.Clerk);
        Assert.Equal("en|1", h.Business($"SELECT name_source_language_code || '|' || name_translations_revision FROM form_definitions WHERE form_definition_id = '{form:D}';")); // a new form without a source language

        // Real rows through the endpoint: fr then de active; fr removed (soft), then fr added again (a new row).
        await h.SetNameTranslationsAsync(form, "en", ("fr", "Accueil", "Formulaire d'accueil"), ("de", "Aufnahme", null));
        await h.SetNameTranslationsAsync(form, "en", ("de", "Aufnahme", null));
        await h.SetNameTranslationsAsync(form, "en", ("fr", "Accueil", null), ("de", "Aufnahme", null));
        var where = $"form_definition_id = '{form:D}'";
        Assert.Equal("de:1:0,fr:2:1", h.Business($"SELECT string_agg(language_code || ':' || n || ':' || removed, ',' ORDER BY language_code) FROM (SELECT language_code, count(*) n, count(translation_removed_on) removed FROM form_definition_translations WHERE {where} GROUP BY language_code) x;"));
        Assert.Equal("4", h.Business($"SELECT name_translations_revision FROM form_definitions WHERE {where};")); // three changes from 1
        var removed = h.Business($"SELECT form_definition_translation_id FROM form_definition_translations WHERE {where} AND translation_removed_on IS NOT NULL;");
        var active = h.Business($"SELECT form_definition_translation_id FROM form_definition_translations WHERE {where} AND language_code = 'fr' AND translation_removed_on IS NULL;");

        string Runtime(string sql) => fixture.Stack.AttackerSqlStdin($"BEGIN; SET LOCAL ROLE {BusinessRuntime}; {sql} ROLLBACK;", throwOnError: false);
        string Attacker(string sql) => fixture.Stack.AttackerSqlStdin($"BEGIN; {sql} ROLLBACK;", throwOnError: false); // superuser, triggers enabled
        static void Refused(string output, string reason) => Assert.Contains(reason, output, StringComparison.Ordinal);
        static void Denied(string output) => Assert.Contains("permission denied", output, StringComparison.OrdinalIgnoreCase);
        static void Accepted(string output) => Assert.DoesNotContain("ERROR", output, StringComparison.Ordinal);

        // No DELETE or TRUNCATE for the runtime role; identity columns are not even updatable by it.
        Denied(Runtime($"DELETE FROM form_definition_translations WHERE {where};"));
        Denied(Runtime("TRUNCATE form_definition_translations;"));
        foreach (var column in new[] { "language_code = 'es'", "form_definition_id = gen_random_uuid()", "tenant_id = gen_random_uuid()", "created_on = now()", "created_by_user_id = gen_random_uuid()", "form_definition_translation_id = gen_random_uuid()" })
        {
            Denied(Runtime($"UPDATE form_definition_translations SET {column} WHERE form_definition_translation_id = '{active}';"));
        }

        // The runtime may edit an active row's texts (rolled back); a removed row is final; the trigger also binds the DBA.
        Accepted(Runtime($"UPDATE form_definition_translations SET translated_form_definition_name = 'Accueil 2' WHERE form_definition_translation_id = '{active}';"));
        Refused(Runtime($"UPDATE form_definition_translations SET translated_form_definition_name = 'Revived' WHERE form_definition_translation_id = '{removed}';"), "FORM_DEFINITION_TRANSLATION_REMOVED_FINAL");
        Refused(Runtime($"UPDATE form_definition_translations SET translation_removed_on = NULL, translation_removed_by_user_id = NULL WHERE form_definition_translation_id = '{removed}';"), "FORM_DEFINITION_TRANSLATION_REMOVED_FINAL");
        Refused(Attacker($"UPDATE form_definition_translations SET language_code = 'es' WHERE form_definition_translation_id = '{active}';"), "FORM_DEFINITION_TRANSLATION_IDENTITY_IMMUTABLE");
        Refused(Attacker($"UPDATE form_definition_translations SET created_on = now() - interval '1 day' WHERE form_definition_translation_id = '{active}';"), "FORM_DEFINITION_TRANSLATION_IDENTITY_IMMUTABLE");
        Refused(Attacker($"UPDATE form_definition_translations SET translated_form_definition_name = 'x' WHERE form_definition_translation_id = '{removed}';"), "FORM_DEFINITION_TRANSLATION_REMOVED_FINAL");

        // Inserts: a second active row in a language, an unsupported language, an empty name, a malformed digest, half a removal, a foreign tenant.
        var tenant = s.OrganizationId.ToString("D");
        string Insert(string language, string name, string digest = "repeat('a', 64)",string removedOn = "NULL", string removedBy = "NULL", string? tenantId = null) =>
            $"INSERT INTO form_definition_translations (form_definition_translation_id, tenant_id, form_definition_id, language_code, translated_form_definition_name, translation_source_digest, created_on, created_by_user_id, modified_on, modified_by_user_id, translation_removed_on, translation_removed_by_user_id) " +
            $"VALUES (gen_random_uuid(), '{tenantId ?? tenant}', '{form:D}', '{language}', {name}, {digest}, now(), '{s.Designer.AuthorityUserId:D}', now(), '{s.Designer.AuthorityUserId:D}', {removedOn}, {removedBy});";
        Refused(Runtime(Insert("fr", "'Second'")), "uq_form_definition_translations_active_language");
        Accepted(Runtime(Insert("fr", "'Removed twin'", removedOn: "now()", removedBy: $"'{s.Designer.AuthorityUserId:D}'"))); // a removed row beside the active one is allowed
        Refused(Runtime(Insert("xx", "'Unknown'")), "ck_form_definition_translations_language");
        Refused(Runtime(Insert("FR", "'Upper'")), "ck_form_definition_translations_language");
        Refused(Runtime(Insert("es", "'   '")), "ck_form_definition_translations_name_present");
        Refused(Runtime(Insert("es", "'Nombre'", digest: "'ABC'")), "ck_form_definition_translations_source_digest");
        Refused(Runtime(Insert("es", "'Nombre'", removedOn: "now()")), "ck_form_definition_translations_removal");
        var other = new StageBScenario(fixture, "c14-schema-guard-other");
        await other.BootstrapAsync();
        Refused(Runtime(Insert("es", "'Nombre'", tenantId: other.OrganizationId.ToString("D"))), "fk_form_definition_translations_definition");

        // form_definitions: the name source language must be one of the ten, the token positive.
        Refused(Runtime($"UPDATE form_definitions SET name_source_language_code = 'xx' WHERE {where};"), "ck_form_definitions_name_source_language");
        Refused(Runtime($"UPDATE form_definitions SET name_translations_revision = 0 WHERE {where};"), "ck_form_definitions_name_translations_revision_positive");

        // Nothing of the probes was kept.
        Assert.Equal("3", h.Business($"SELECT count(*) FROM form_definition_translations WHERE {where};"));
        Assert.Equal("Accueil", h.Business($"SELECT translated_form_definition_name FROM form_definition_translations WHERE form_definition_translation_id = '{active}';"));
    }
}
