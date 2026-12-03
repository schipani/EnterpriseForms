using System.Net;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.1, §3.7.6, §5, §11 "Database migrations"; AC-C14b-01, AC-C14b-20): the freshly migrated schema (reference
/// seeds and their persisted order, the new tables' naming, runtime grants and schema-owned guards), the upgrade from <c>main</c>
/// <c>919b6394</c> (the pre-C14b image migrates a scratch database inside the stack's business PostgreSQL server, real pre-C14b rows are placed in
/// it, then the branch image upgrades it: existing settings, preferences and organization lists are unchanged, no policy row is created, the
/// seeds and the new schema equal the fresh ones) and the product's own head bootstrap of an existing organization by the business workload
/// (fails closed until bootstrapped; empty-set policy heads without business data; ORGANIZATION_DEFAULTS trust-on-first-use, recorded as such,
/// only because this stack runs the Testing environment; a pre-existing policy row then fails closed; existing settings and preferences resolve
/// unchanged). Release-testing only (C-131); the image build makes the upgrade the slowest C14b test.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bMigrationTests(StageBFixture fixture)
{
    private const string PreC14bCommit = "919b6394";
    private const string BusinessMigration = "20261202122504_BusinessC14bOrganizationCatalogues";
    private const string AuthorityMigration = "20261202230926_AuthorityC14bOrganizationCatalogueHeads";

    /// <summary>The later C14b business migrations (global-row guards, canonical row ids, tenant foreign keys RESTRICT).</summary>
    private static readonly string[] LaterBusinessMigrations = ["20261202190000_BusinessC14bCatalogueGlobalRowGuards", "20261202233028_BusinessC14bCatalogueCanonicalRowIds", "20261203025419_BusinessC14bCatalogueTenantForeignKeysRestrict"];

    private static readonly string[] ReferenceTables = ["geographic_regions", "countries", "administrative_divisions", "reference_catalog_names", "supported_languages", "time_zone_catalog", "time_zone_geographic_mappings", "date_format_presets", "number_format_presets"];

    private static readonly (string Table, string Key)[] ReferenceKeys =
    [
        ("geographic_regions", "geographic_region_id"), ("countries", "country_id"), ("administrative_divisions", "administrative_division_id"),
        ("reference_catalog_names", "reference_catalog_name_id"), ("supported_languages", "supported_language_id"), ("time_zone_catalog", "time_zone_catalog_id"),
        ("time_zone_geographic_mappings", "time_zone_geographic_mapping_id"), ("date_format_presets", "date_format_preset_id"), ("number_format_presets", "number_format_preset_id"),
    ];

    private static readonly string[] OrganizationTables = ["organization_catalog_option_policies", "organization_list_configurations", "list_option_dependencies", "option_geographic_affinities", "organization_catalog_changes", "organization_setting_candidates"];

    private string Business(string sql) => fixture.Stack.AttackerSqlStdin(sql).Trim();

    private static List<string> History(Func<string, string> query, string table) =>
        query($"SELECT coalesce(string_agg(j.value, ',' ORDER BY j.value), '') FROM {table} h, json_each_text(row_to_json(h)) j WHERE j.value ~ '^[0-9]{{14}}_';")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>The AC-C14b-01 seed facts, as one comparable string (used on the live database and on the upgraded scratch database).</summary>
    private static string SeedFacts(Func<string, string> query) => string.Join(" | ", new[]
    {
        query("SELECT 'regions=' || count(*) FROM geographic_regions;"),
        query("SELECT 'countries=' || count(*) FROM countries;"),
        query("SELECT 'divisions=' || count(*) || ' CA=' || count(*) FILTER (WHERE c.country_code = 'CA') || ' US=' || count(*) FILTER (WHERE c.country_code = 'US') || ' MX=' || count(*) FILTER (WHERE c.country_code = 'MX') FROM administrative_divisions d JOIN countries c ON c.country_id = d.country_id;"),
        query("SELECT 'languages=' || string_agg(language_code, ',' ORDER BY display_sort_order) FROM supported_languages;"),
        query("SELECT 'zones=' || count(*) FROM time_zone_catalog;"),
        query("SELECT 'mappings=' || count(*) || ' unsourced=' || count(*) FILTER (WHERE mapping_source_name IS NULL OR mapping_source_name = '') FROM time_zone_geographic_mappings;"),
        query("SELECT 'dates=' || count(*) FROM date_format_presets;"),
        query("SELECT 'numbers=' || count(*) FROM number_format_presets;"),
        query("SELECT 'top=' || string_agg(code || ':' || o, ',' ORDER BY o) FROM (SELECT country_code AS code, top_level_choice_sort_order AS o FROM countries WHERE top_level_choice_sort_order IS NOT NULL UNION ALL SELECT region_code, top_level_choice_sort_order FROM geographic_regions WHERE top_level_choice_sort_order IS NOT NULL) t;"),
        query("SELECT 'global-lists=' || count(*) FROM option_lists WHERE tenant_id IS NULL;"),
        query("SELECT 'global-items=' || count(*) FROM option_list_items i JOIN option_lists l ON l.option_list_id = i.option_list_id WHERE l.tenant_id IS NULL;"),
        query("SELECT 'global-dependencies=' || count(*) FROM list_option_dependencies WHERE tenant_id IS NULL;"),
        query("SELECT 'reference-digest=' || md5(string_agg(t, '|' ORDER BY t)) FROM (SELECT row_to_json(x)::text AS t FROM time_zone_catalog x UNION ALL SELECT row_to_json(x)::text FROM reference_catalog_names x UNION ALL SELECT row_to_json(x)::text FROM administrative_divisions x) r;"),
    }.Select(s => s.Trim()));

    [Fact]
    public void TheReferenceCataloguesAreSeededWithThePinnedCountsTopLevelOrderNamesAndSources()
    {
        var facts = SeedFacts(Business);
        C14bCatalogue.Note(facts);
        Assert.Contains("regions=2", facts, StringComparison.Ordinal);
        Assert.Contains("countries=19", facts, StringComparison.Ordinal);
        Assert.Contains("divisions=102 CA=13 US=57 MX=32", facts, StringComparison.Ordinal);
        Assert.Contains("languages=en,fr,es,it,zh-Hans,de,pt,ar,hi,ru", facts, StringComparison.Ordinal);
        Assert.Contains("zones=321", facts, StringComparison.Ordinal);
        Assert.Contains("mappings=93 unsourced=0", facts, StringComparison.Ordinal);
        Assert.Contains("dates=6", facts, StringComparison.Ordinal);
        Assert.Contains("numbers=7", facts, StringComparison.Ordinal);
        // Canada, Europe (a region, never a country), Mexico, United States, in the persisted top-level order (m8).
        Assert.Contains("top=CA:1,EUROPE:2,MX:3,US:4", facts, StringComparison.Ordinal);
        Assert.Equal("0", Business("SELECT count(*) FROM countries WHERE country_code IN ('EU', 'EUROPE');"));
        Assert.Equal("0", Business("SELECT count(*) FROM countries c JOIN geographic_regions r ON r.geographic_region_id = c.geographic_region_id WHERE r.region_code = 'EUROPE' AND c.top_level_choice_sort_order IS NOT NULL;"));
        Assert.Contains("global-dependencies=102", facts, StringComparison.Ordinal);

        // The 13 Canadian provinces and territories carry ISO 3166-2 codes and English and French names (pinned sources, m6).
        Assert.Equal("13", Business("SELECT count(*) FROM administrative_divisions d JOIN countries c ON c.country_id = d.country_id WHERE c.country_code = 'CA' AND d.division_code ~ '^CA-[A-Z]{2}$';"));
        Assert.Equal("13|13", Business("SELECT count(*) FILTER (WHERE n.language_code = 'en') || '|' || count(*) FILTER (WHERE n.language_code = 'fr') FROM reference_catalog_names n JOIN administrative_divisions d ON d.administrative_division_id = n.administrative_division_id JOIN countries c ON c.country_id = d.country_id WHERE c.country_code = 'CA';"));
        Assert.Equal("Québec", Business("SELECT n.localized_display_name FROM reference_catalog_names n JOIN administrative_divisions d ON d.administrative_division_id = n.administrative_division_id WHERE d.division_code = 'CA-QC' AND n.language_code = 'fr';"));
        Assert.Equal("Colombie-Britannique", Business("SELECT n.localized_display_name FROM reference_catalog_names n JOIN administrative_divisions d ON d.administrative_division_id = n.administrative_division_id WHERE d.division_code = 'CA-BC' AND n.language_code = 'fr';"));
        // Mapping sources are recorded; the Canadian affinity tier uses zone.tab-sourced rows only (m9).
        Assert.Equal("0", Business("SELECT count(*) FROM time_zone_geographic_mappings m JOIN time_zone_catalog z ON z.time_zone_catalog_id = m.time_zone_catalog_id JOIN countries c ON c.country_id = m.country_id WHERE c.country_code = 'CA' AND z.iana_time_zone_id IN ('America/Panama', 'America/Phoenix', 'America/Puerto_Rico') AND m.mapping_source_name LIKE '%zone.tab%' AND m.mapping_source_name NOT LIKE 'zone1970.tab';"));
    }

    [Fact]
    public async Task TheFreshSchemaHasTheMigrationsMultiwordNamesNoRuntimeWriteOnReferenceOrGlobalRowsNoRuntimeDeleteAndSchemaOwnedGuards()
    {
        var businessHistory = History(Business, "public.\"__EFMigrationsHistory\"");
        Assert.Contains(BusinessMigration, businessHistory);
        Assert.All(LaterBusinessMigrations, m => Assert.Contains(m, businessHistory));
        Assert.Contains(AuthorityMigration, History(s => fixture.Stack.AuthorityObserverSql(s).Trim(), "authority.ef_migrations_history"));

        // Descriptive multiword snake_case columns on every new table; entity-named primary keys.
        var tables = string.Join(",", ReferenceTables.Concat(OrganizationTables).Append("organization_catalog_option_policies").Distinct().Select(t => "'" + t + "'"));
        Assert.Equal("0", Business($"SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name IN ({tables}) AND position('_' in column_name) = 0;"));
        Assert.Equal("0", Business($"SELECT count(*) FROM information_schema.table_constraints tc JOIN information_schema.key_column_usage k ON k.constraint_name = tc.constraint_name AND k.table_name = tc.table_name WHERE tc.table_schema = 'public' AND tc.constraint_type = 'PRIMARY KEY' AND tc.table_name IN ({tables}) AND k.column_name NOT LIKE '%_id';"));

        var c = await C14bCatalogue.NewAsync(fixture, "c14b-schema-grants");
        await c.SetPoliciesAsync("TIME_ZONE", (c.TimeZoneId("America/Regina"), false));
        var policy = c.Business($"SELECT organization_catalog_option_policy_id FROM organization_catalog_option_policies WHERE tenant_id = '{c.Org}' AND row_version_state_name = 'Effective' LIMIT 1;");
        var change = c.Business($"SELECT organization_catalog_change_id FROM organization_catalog_changes WHERE tenant_id = '{c.Org}' AND change_state_name = 'Registered' LIMIT 1;");

        // m12: the runtime role reads reference tables and writes none of them (insert, update or delete).
        foreach (var (table, key) in ReferenceKeys)
        {
            Assert.Contains("permission denied", c.BusinessRuntimeSql($"DELETE FROM {table} WHERE false;"), StringComparison.Ordinal);
            Assert.Contains("permission denied", c.BusinessRuntimeSql($"UPDATE {table} SET {key} = {key} WHERE false;"), StringComparison.Ordinal);
            Assert.Contains("permission denied", c.BusinessRuntimeSql($"INSERT INTO {table} ({key}) VALUES ('{Guid.CreateVersion7():D}');"), StringComparison.Ordinal);
            Assert.DoesNotContain("permission denied", c.BusinessRuntimeSql($"SELECT count(*) FROM {table};"), StringComparison.Ordinal);
        }

        // No runtime DELETE on organization catalogue tables (an abandoned candidate is tombstoned by its state column); payload columns are not updatable.
        foreach (var table in OrganizationTables)
        {
            Assert.Contains("permission denied", c.BusinessRuntimeSql($"DELETE FROM {table} WHERE false;"), StringComparison.Ordinal);
        }

        Assert.Contains("permission denied", c.BusinessRuntimeSql($"UPDATE organization_catalog_option_policies SET is_option_enabled = true WHERE organization_catalog_option_policy_id = '{policy}';"), StringComparison.Ordinal);
        // m12: no runtime write on GLOBAL list rows (null tenant): global lists, their items and global dependencies.
        foreach (var statement in new[]
        {
            "UPDATE option_lists SET option_list_name = 'Hostile' WHERE tenant_id IS NULL;",
            "UPDATE option_list_items SET option_display_text = 'Hostile' WHERE option_list_id IN (SELECT option_list_id FROM option_lists WHERE tenant_id IS NULL);",
            $"INSERT INTO list_option_dependencies (list_option_dependency_id, parent_option_list_item_id, child_option_list_item_id, tenant_id, dependency_sort_order, dependency_revision, created_on, created_by_user_id, row_version_state_name) VALUES ('{Guid.CreateVersion7():D}', '{c.ListItemId(c.GlobalListId("countries"), "us"):D}', '{c.ListItemId(c.GlobalListId("administrative_divisions_ca"), "ca_on"):D}', NULL, 1, 1, now(), NULL, 'Effective');",
        })
        {
            var output = c.BusinessRuntimeSql(statement);
            Assert.True(output.Contains("ERROR", StringComparison.Ordinal) || output.Contains("UPDATE 0", StringComparison.Ordinal), "a runtime write on a global row must be refused: " + statement + "\n" + output);
        }

        // Schema-owned guards (triggers enabled; as the administrator, rolled back): payload immutability, forward-only states, global rows.
        string Guarded(string sql) => fixture.Stack.AttackerSqlStdin($"BEGIN; {sql} ROLLBACK;", throwOnError: false);
        // m12 prevention: the schema-owned global-row guard refuses every role except the tables' owner (shown with the runtime role, which
        // holds write grants for organization lists). By design (WP-0 §3.3 m12; migration 20261202190000_BusinessC14bCatalogueGlobalRowGuards)
        // the owner — the migration identity release migrations use to change the seeds — is not prevented: an owner or administrator write
        // to global rows is DETECTED by the build-compiled reference digest (C14bHostileCatalogueTests.TamperedReferenceAndGlobalListRows…),
        // never claimed prevented.
        foreach (var statement in new[]
        {
            "UPDATE option_lists SET option_list_name = 'Hostile' WHERE tenant_id IS NULL;",
            "UPDATE option_list_items SET option_display_text = 'Hostile' WHERE option_list_id IN (SELECT option_list_id FROM option_lists WHERE tenant_id IS NULL);",
            "DELETE FROM option_list_items WHERE option_list_id IN (SELECT option_list_id FROM option_lists WHERE tenant_id IS NULL);",
            "UPDATE list_option_dependencies SET dependency_sort_order = dependency_sort_order + 1 WHERE tenant_id IS NULL;",
            "DELETE FROM list_option_dependencies WHERE tenant_id IS NULL;",
        })
        {
            var output = c.BusinessRuntimeSql(statement);
            Assert.True(output.Contains("ERROR", StringComparison.Ordinal), "the guard trigger (or a missing grant) must refuse a non-owner write to a global list row: " + statement + "\n" + output);
        }

        Assert.Contains("CATALOG_ROW_VERSION_IMMUTABLE", Guarded($"UPDATE organization_catalog_option_policies SET is_option_enabled = true WHERE organization_catalog_option_policy_id = '{policy}';"), StringComparison.Ordinal);
        Assert.Contains("CATALOG_ROW_VERSION_TRANSITION", Guarded($"UPDATE organization_catalog_option_policies SET row_version_state_name = 'Staged' WHERE organization_catalog_option_policy_id = '{policy}';"), StringComparison.Ordinal);
        Assert.Contains("CATALOG_GLOBAL_ROW_IMMUTABLE", Guarded("UPDATE list_option_dependencies SET dependency_sort_order = dependency_sort_order + 1 WHERE tenant_id IS NULL;"), StringComparison.Ordinal);
        Assert.Contains("CATALOG_CHANGE_FINAL", Guarded($"UPDATE organization_catalog_changes SET change_state_name = 'Abandoned' WHERE organization_catalog_change_id = '{change}';"), StringComparison.Ordinal);
        Assert.Contains("DEPENDENCY_SCOPE_INVALID", Guarded($"INSERT INTO list_option_dependencies (list_option_dependency_id, parent_option_list_item_id, child_option_list_item_id, tenant_id, dependency_sort_order, dependency_revision, created_on, created_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id) VALUES ('{Guid.CreateVersion7():D}', '{c.ListItemId(c.GlobalListId("countries"), "us"):D}', '{c.ListItemId(c.GlobalListId("countries"), "ca"):D}', '{c.Org}', 1, 1, now(), '{c.S.Designer.AuthorityUserId:D}', 'Effective', '{change}');"), StringComparison.Ordinal);
        // Joined with '|': the search_path setting "pg_catalog, pg_temp" contains a comma.
        var functions = Business("SELECT string_agg(proname || ':' || prosecdef || ':' || coalesce(array_to_string(proconfig, ';'), ''), '|' ORDER BY proname) FROM pg_proc WHERE pronamespace = 'public'::regnamespace AND proname IN ('organization_catalog_row_version_guard', 'organization_catalog_changes_guard', 'organization_setting_candidates_guard', 'list_option_dependencies_scope_guard');");
        Assert.Equal(4, functions.Split('|').Length);
        Assert.All(functions.Split('|'), f => Assert.Contains(":false:search_path=pg_catalog, pg_temp", f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheBusinessWorkloadBootstrapsAnExistingOrganizationOnceFromItsRowsAndItFailsClosedUntilThen()
    {
        for (var attempt = 1; ; attempt++)
        {
            var s = new StageBScenario(fixture, "c14b-bootstrap-product-" + attempt);
            await s.BootstrapAsync();
            var c = new C14bCatalogue(s);
            if (c.AuthorityHeadCount() != 0)
            {
                // A product path (the on-demand bootstrap of a request during onboarding, or the 60 s recovery pass) bootstrapped the new
                // organization before the pre-C14b rows could be placed: inconclusive for this test, repeat with a new organization.
                Assert.True(attempt < 3, "the organization was bootstrapped before its pre-C14b rows could be placed (three attempts)");
                C14bCatalogue.Note("the organization was bootstrapped before the pre-C14b rows were placed; retrying with a new organization");
                continue;
            }

            const string now = "now()";
            // Pre-existing (pre-C14b) settings and an explicit preference, and a hostile policy row that no command ever registered.
            c.Business($"INSERT INTO organization_settings (organization_setting_id, tenant_id, default_country_code, default_iana_time_zone_id, default_language_code, default_date_format_preset_key, default_number_format_preset_key, organization_setting_revision, setting_created_by_user_id, setting_created_on, setting_modified_by_user_id, setting_modified_on) VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', 'CA', 'America/Winnipeg', 'fr', 'dmy-24h', 'fr-ca', 3, '{s.Designer.AuthorityUserId:D}', {now}, '{s.Designer.AuthorityUserId:D}', {now});");
            c.Business($"INSERT INTO user_preferences (user_preference_id, tenant_id, user_id, time_zone_preference_mode, iana_time_zone_id, date_format_preference_mode, number_format_preference_mode, language_preference_mode, preference_revision, preference_created_on, preference_modified_on) VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', '{s.Clerk.AuthorityUserId:D}', 'Explicit', 'America/Vancouver', 'BrowserDefault', 'OrganizationDefault', 'OrganizationDefault', 1, {now}, {now});");
            var fakeChange = Guid.CreateVersion7();
            c.Business($"INSERT INTO organization_catalog_changes (organization_catalog_change_id, tenant_id, catalog_change_kind_name, candidate_head_entries_json, idempotency_key_digest, change_state_name, change_staged_on, change_staged_by_user_id, change_resolved_on) VALUES ('{fakeChange:D}', '{c.Org}', 'OptionPolicies', '[{{\"catalogTypeKey\":\"DATE_FORMAT\"}}]'::jsonb, '{new string('d', 64)}', 'Registered', {now}, '{s.Designer.AuthorityUserId:D}', {now});");
            c.Business($"INSERT INTO organization_catalog_option_policies (organization_catalog_option_policy_id, tenant_id, catalog_type_key, date_format_preset_id, is_option_enabled, policy_revision, policy_modified_on, policy_modified_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id, row_version_resolved_on) VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', 'DATE_FORMAT', '{c.DatePresetId("mdy-12h"):D}', false, 1, {now}, '{s.Designer.AuthorityUserId:D}', 'Effective', '{fakeChange:D}', {now});");

            // Not bootstrapped yet: a catalogue lookup is never answered from an unbootstrapped organization (the bootstrap state comes from
            // the Authority, never BusinessDb). The product either bootstraps on demand before answering (the request's business workload
            // identity, idempotent; the 60 s recovery pass is the background path) or fails closed while it cannot.
            if (c.AuthorityHeadCount() != 0)
            {
                // The 60 s recovery pass bootstrapped the organization while its pre-C14b rows were being placed: inconclusive for this
                // test (designed product behaviour), repeat with a new organization.
                Assert.True(attempt < 3, "the organization was bootstrapped while its pre-C14b rows were being placed (three attempts)");
                C14bCatalogue.Note("the organization was bootstrapped while the pre-C14b rows were being placed; retrying with a new organization");
                continue;
            }

            var early = await c.LookupAsync(s.Clerk, "catalog/time-zones");
            if (early.IsSuccess)
            {
                Assert.Equal(C14bCatalogue.HeadKeys.Length, c.AuthorityHeadCount());
                C14bCatalogue.Note("the lookup bootstrapped the organization on demand before answering");
            }
            else
            {
                C14bCatalogue.AssertRefused(early, HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");
            }

            // The product path bootstraps the organization (on demand above, or the recovery pass: bounded wait, 60 s interval).
            await c.EnsureHeadsAsync(viaProduct: true);
            var heads = c.Heads();
            Assert.Equal(("TrustOnFirstUse", "TrustOnFirstUse"), (heads["ORGANIZATION_DEFAULTS"].Provenance, heads["ORGANIZATION_DEFAULTS"].Baseline));
            Assert.All(C14bCatalogue.HeadKeys.Where(k => k != "ORGANIZATION_DEFAULTS"), k => Assert.Equal(("Command", 1L), (heads[k].Provenance, heads[k].Revision)));
            Assert.Equal(1, c.AuthorityCount($"SELECT count(*) FROM organization_catalog_commands WHERE organization_id = '{c.Org}' AND command_kind_name = 'BOOTSTRAP';"));
            var defaultsBody = c.Authority($"SELECT policy_body_json::text FROM organization_catalog_head_revisions WHERE organization_id = '{c.Org}' AND catalog_type_key = 'ORGANIZATION_DEFAULTS' AND head_revision = 1;");
            Assert.Contains("America/Winnipeg", defaultsBody, StringComparison.Ordinal);

            // Existing settings and preferences resolve unchanged; everything is enabled for the organization (no policy rows were created).
            var settings = await c.SettingsAsync(s.Clerk);
            Assert.True(settings.IsSuccess, settings.Body);
            Assert.Equal(("America/Winnipeg", "fr", "dmy-24h", "fr-ca"), (settings.Root.GetProperty("defaultIanaTimeZoneId").GetString(), settings.Root.GetProperty("defaultLanguageCode").GetString(), settings.Root.GetProperty("defaultDateFormatPresetKey").GetString(), settings.Root.GetProperty("defaultNumberFormatPresetKey").GetString()));
            Assert.Equal(heads["ORGANIZATION_DEFAULTS"].Revision, settings.Root.GetProperty("headRevisions").GetProperty("ORGANIZATION_DEFAULTS").GetInt64());
            var preference = await c.PreferencesAsync(s.Clerk);
            Assert.Equal(("Explicit", "America/Vancouver", "Available"), (preference.Root.GetProperty("timeZonePreferenceMode").GetString(), preference.Root.GetProperty("ianaTimeZoneId").GetString(), preference.Root.GetProperty("timeZoneAvailabilityStatus").GetString()));
            Assert.Equal(321, (await c.LookupKeysAsync(s.Clerk, "catalog/time-zones")).Count);

            // The pre-existing policy row was never registered: the empty-set DATE_FORMAT head makes that type fail closed (only that type).
            C14bCatalogue.AssertRefused(await c.LookupAsync(s.Clerk, "catalog/date-formats"), HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");
            Assert.True((await c.LookupAsync(s.Clerk, "catalog/number-formats")).IsSuccess);

            // Bootstrap is accepted only while the organization has no heads: a later, different bootstrap is refused; nothing changes.
            var again = await c.BootstrapAsync(s.OrganizationId);
            Assert.Equal("CATALOG_ALREADY_BOOTSTRAPPED", again.ErrorCode);
            Assert.Equal(1, c.AuthorityCount($"SELECT count(*) FROM organization_catalog_commands WHERE organization_id = '{c.Org}' AND command_kind_name = 'BOOTSTRAP';"));
            return;
        }
    }

    private string Network(string service)
    {
        var container = fixture.Stack.Compose($"ps -q {service}").Trim();
        var networks = ComposeStack.Run("docker", $"inspect --format \"{{{{range $k, $v := .NetworkSettings.Networks}}}}{{{{$k}}}} {{{{end}}}}\" {container}", 30);
        return networks.Split(' ', StringSplitOptions.RemoveEmptyEntries).First(n => n.EndsWith("business-net", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpgradingFromMainWithExistingOrganizationsKeepsTheirSettingsPreferencesAndListsAndCreatesNoPolicyRows()
    {
        // Live rows to place in the pre-C14b database: settings, an explicit preference and an organization option list.
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-upgrade");
        var s = c.S;
        Assert.True((await c.PutSettingsAsync(s.Designer, zone: "America/Winnipeg", language: "fr", date: "dmy-24h", number: "fr-ca")).IsSuccess);
        Assert.True((await c.PutPreferencesAsync(s.Clerk, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Halifax", number: "BrowserDefault"))).IsSuccess);
        var list = await fixture.Api.PostAsync("/api/v1/option-lists", s.Token(s.Designer), new { optionListName = "Upgrade list " + s.Name, optionListDescription = "C14b", items = new[] { new { optionKey = "alpha", optionDisplayText = "Alpha" } } });
        Assert.True(list.Status == HttpStatusCode.Created, list.Body);
        var listId = list.Root.GetProperty("optionListId").GetGuid();

        var suffix = Guid.NewGuid().ToString("N")[..10];
        var worktree = Path.Combine(Path.GetTempPath(), "c14b-upgrade-" + suffix);
        var preApi = "enterpriseforms/api:c14b-upgrade-pre-" + suffix;
        var scratch = "c14b_upgrade_business_" + suffix;
        var admin = C13ImportHarness.StackSetting("BUSINESS_DB_ADMIN_USER");
        var password = C13ImportHarness.StackSetting("BUSINESS_DB_ADMIN_PASSWORD");
        var runtime = C13ImportHarness.StackSetting("BUSINESS_RUNTIME_USER");
        string Scratch(string sql) =>
            fixture.Stack.AttackerShell($"echo {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sql))} | base64 -d | psql -d {scratch} -v ON_ERROR_STOP=1 -qAt").Trim();
        void Migrate(string image) =>
            ComposeStack.Run("docker", $"run --rm --network {Network("business-db")} -e \"ConnectionStrings__BusinessDbMigration=Host=business-db;Database={scratch};Username={admin};Password={password}\" -e \"Database__RuntimeRoleName={runtime}\" {image} --migrate", 600);
        void CopyRows(string table, string predicate)
        {
            var columns = Scratch($"SELECT string_agg(column_name, ',' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = '{table}' AND is_generated = 'NEVER';");
            Assert.NotEqual(string.Empty, columns);
            var data = fixture.Stack.AttackerSqlStdin($"COPY (SELECT {columns} FROM public.{table} WHERE {predicate}) TO STDOUT;").TrimEnd('\r', '\n');
            Assert.NotEqual(string.Empty, data);
            Scratch($"SET session_replication_role = replica;\nCOPY public.{table} ({columns}) FROM STDIN;\n{data}\n\\.\n");
        }

        string Shared(string table, string predicate)
        {
            var columns = Scratch($"SELECT string_agg(column_name, ',' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = '{table}';");
            return Scratch($"SELECT md5(string_agg(t::text, '|' ORDER BY t::text)) FROM (SELECT {columns} FROM public.{table} WHERE {predicate}) t;") + "/" + columns;
        }

        try
        {
            ComposeStack.Run("git", $"worktree add --detach \"{worktree}\" {PreC14bCommit}", 300);
            ComposeStack.Run("docker", $"build -f \"{Path.Combine(worktree, "infrastructure", "docker", "Dockerfile.api")}\" -t {preApi} \"{worktree}\"", 1800);
            fixture.Stack.AttackerSqlStdin($"CREATE DATABASE {scratch};");

            // 1. Pre-C14b schema: no catalogue tables.
            Migrate(preApi);
            var before = History(Scratch, "public.\"__EFMigrationsHistory\"");
            Assert.DoesNotContain(before, id => id.Contains("C14b", StringComparison.Ordinal));
            Assert.Equal("0", Scratch("SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tablename IN ('organization_catalog_option_policies', 'time_zone_catalog');"));

            // 2. Pre-C14b rows of an existing organization.
            CopyRows("tenants", $"tenant_id = '{c.Org}'");
            CopyRows("users", $"tenant_id = '{c.Org}'");
            CopyRows("organization_settings", $"tenant_id = '{c.Org}'");
            CopyRows("user_preferences", $"tenant_id = '{c.Org}'");
            CopyRows("option_lists", $"option_list_id = '{listId:D}'");
            CopyRows("option_list_items", $"option_list_id = '{listId:D}'");
            var settingsBefore = Shared("organization_settings", $"tenant_id = '{c.Org}'");
            var preferencesBefore = Shared("user_preferences", $"tenant_id = '{c.Org}'");
            var itemsBefore = Shared("option_list_items", $"option_list_id = '{listId:D}'");

            // 3. The branch image upgrades it: only C14b migrations are added.
            Migrate("enterpriseforms/api:local");
            var after = History(Scratch, "public.\"__EFMigrationsHistory\"");
            var added = after.Except(before).ToList();
            Assert.Contains(BusinessMigration, added);
            Assert.All(added, id => Assert.Contains("C14b", id, StringComparison.Ordinal));

            // 4. Seeds equal the fresh database's; no organization rows were created; existing rows are unchanged.
            Assert.Equal(SeedFacts(Business), SeedFacts(Scratch));
            foreach (var table in OrganizationTables)
            {
                Assert.Equal("0", Scratch($"SELECT count(*) FROM {table} WHERE tenant_id IS NOT NULL;"));
            }

            Assert.Equal(settingsBefore.Split('/')[0], Scratch($"SELECT md5(string_agg(t::text, '|' ORDER BY t::text)) FROM (SELECT {settingsBefore.Split('/')[1]} FROM public.organization_settings WHERE tenant_id = '{c.Org}') t;"));
            Assert.Equal("|", Scratch($"SELECT coalesce(default_region_id::text, '') || '|' || coalesce(effective_organization_catalog_change_id::text, '') FROM organization_settings WHERE tenant_id = '{c.Org}';"));
            Assert.Equal(preferencesBefore, Shared("user_preferences", $"tenant_id = '{c.Org}'"));
            Assert.Equal(itemsBefore.Split('/')[0], Scratch($"SELECT md5(string_agg(t::text, '|' ORDER BY t::text)) FROM (SELECT {itemsBefore.Split('/')[1]} FROM public.option_list_items WHERE option_list_id = '{listId:D}') t;"));
            Assert.Equal(c.Org + "|", Scratch($"SELECT tenant_id || '|' || coalesce(global_list_key, '') FROM option_lists WHERE option_list_id = '{listId:D}';"));
            Assert.Equal(c.Business($"SELECT list_scope_name FROM option_lists WHERE option_list_id = '{listId:D}';"), Scratch($"SELECT list_scope_name FROM option_lists WHERE option_list_id = '{listId:D}';"));

            // 5. The upgraded C14b schema equals the fresh one, table by table, and grants to the runtime role match.
            var tables = string.Join(",", ReferenceTables.Concat(OrganizationTables).Select(t => "'" + t + "'"));
            foreach (var (what, sql) in new[]
            {
                ("columns", $"SELECT string_agg(table_name || '.' || column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, ''), ',' ORDER BY table_name, column_name) FROM information_schema.columns WHERE table_schema = 'public' AND table_name IN ({tables});"),
                ("constraints", $"SELECT string_agg(conrelid::regclass::text || '.' || conname::text || ':' || pg_get_constraintdef(oid), ' | ' ORDER BY conrelid::regclass::text, conname) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype IN ('p','c','f','u','x') AND conrelid::regclass::text IN ({tables});"),
                ("triggers", $"SELECT string_agg(tgrelid::regclass::text || '.' || tgname::text, ',' ORDER BY tgrelid::regclass::text, tgname) FROM pg_trigger WHERE NOT tgisinternal AND tgrelid::regclass::text IN ({tables});"),
                ("table grants", $"SELECT string_agg(table_name || ':' || privilege_type, ',' ORDER BY table_name, privilege_type) FROM information_schema.role_table_grants WHERE grantee = '{runtime}' AND table_schema = 'public' AND table_name IN ({tables});"),
            })
            {
                var fresh = Business(sql);
                Assert.NotEqual(string.Empty, fresh);
                Assert.True(fresh == Scratch(sql), "the upgraded C14b schema differs from the fresh one: " + what);
            }

            // 6. A second run of the branch migrator is a no-op.
            Migrate("enterpriseforms/api:local");
            Assert.Equal(after, History(Scratch, "public.\"__EFMigrationsHistory\""));
        }
        finally
        {
            fixture.Stack.AttackerSqlStdin($"DROP DATABASE IF EXISTS {scratch} WITH (FORCE);", throwOnError: false);
            ComposeStack.Run("docker", $"image rm -f {preApi}", 120, throwOnError: false);
            ComposeStack.Run("git", $"worktree remove --force \"{worktree}\"", 120, throwOnError: false);
        }
    }
}
