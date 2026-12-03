using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §6, §11; release-testing only, C-131): shared helpers of the <c>C14b*</c> classes. Every class creates its
/// own organizations (isolated per test), so no state leaks between tests; waits are bounded. Evidence is read from the independently
/// administered AuthorityDb (read-only observer) and from BusinessDb (the hostile administrator's view), never from the API under test alone.
/// <para>
/// Catalogue heads of a new Stage B organization: the operator bootstrap of <see cref="StageBScenario.BootstrapAsync"/> registers no heads
/// (that is the onboarding path, OD-C14b-8). The business worker's recovery pass registers them at most one interval later
/// (<c>CatalogueRecoveryWorker</c>, 60 s). <see cref="EnsureHeadsAsync"/> therefore sends the SAME typed
/// <c>BootstrapOrganizationCatalogueHeads</c> command the business workload sends for an organization without settings rows (workload
/// credential, no user; ORGANIZATION_DEFAULTS body without defaults or list configurations), accepting the Authority's "already bootstrapped"
/// answer when the recovery pass won the race. AC-C14b-20's own test (<see cref="C14bMigrationTests"/>) waits for the product path instead.
/// </para>
/// </summary>
internal sealed class C14bCatalogue(StageBScenario scenario)
{
    public const string ReasonText = "C14b Stage B synthetic policy change";

    /// <summary>The nine policy types (catalog_type_key) and the twelve head keys (WP-0 §3.7.1).</summary>
    public static readonly string[] PolicyTypes = ["REGION", "COUNTRY", "ADMINISTRATIVE_DIVISION", "TIME_ZONE", "LANGUAGE", "DATE_FORMAT", "NUMBER_FORMAT", "LIST_OPTION", "FIELD_OPTION"];

    public static readonly string[] HeadKeys = [.. PolicyTypes, "ORGANIZATION_DEFAULTS", "LIST_DEPENDENCY", "OPTION_AFFINITY"];

    public StageBScenario S { get; } = scenario;

    public StageBFixture Fixture => S.Fixture;

    public static void Note(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);

    /// <summary>A new isolated organization with the Stage B personas, its catalogue heads registered, optionally the Accused workspace.</summary>
    public static async Task<C14bCatalogue> NewAsync(StageBFixture fixture, string name, bool workspace = false, bool additionalOwners = false)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync(withAdditionalOwners: additionalOwners);
        var c = new C14bCatalogue(s);
        await c.EnsureHeadsAsync();
        if (workspace)
        {
            await s.BuildAccusedWorkspaceAsync();
        }

        return c;
    }

    // ------------------------------------------------------------------ SQL evidence

    public string Business(string sql) => Fixture.Stack.AttackerSqlStdin(sql).Trim();

    public int BusinessCount(string sql) => int.Parse(Business(sql), CultureInfo.InvariantCulture);

    public string Authority(string sql) => Fixture.Stack.AuthorityObserverSql(sql).Trim();

    public int AuthorityCount(string sql) => int.Parse(Authority(sql), CultureInfo.InvariantCulture);

    public static string BusinessRuntimeRole => C13ImportHarness.StackSetting("BUSINESS_RUNTIME_USER");

    public static string AuthorityRuntimeRole => C13ImportHarness.StackSetting("AUTHORITY_RUNTIME_USER");

    /// <summary>SQL as the business API's runtime role (not a superuser), always rolled back; returns psql output including the error text.</summary>
    public string BusinessRuntimeSql(string sql) => Fixture.Stack.AttackerSqlStdin($"BEGIN; SET LOCAL ROLE {BusinessRuntimeRole}; {sql} ROLLBACK;", throwOnError: false);

    /// <summary>SQL as the Authority's runtime role inside authority-db, always rolled back; returns psql output including the error text.</summary>
    public string AuthorityRuntimeSql(string sql) => Fixture.Stack.AuthorityAdministratorSql($"BEGIN; SET LOCAL ROLE {AuthorityRuntimeRole}; {sql} ROLLBACK;", throwOnError: false);

    /// <summary>SQL as the AuthorityDb administrator (table owner; triggers apply), always rolled back; returns the error text when refused.</summary>
    public string AuthorityAdministratorRolledBack(string sql) => Fixture.Stack.AuthorityAdministratorSql($"BEGIN; {sql} ROLLBACK;", throwOnError: false);

    /// <summary>The hostile BusinessDb administrator with the user triggers of <paramref name="tables"/> disabled for the statement (C12 pattern).</summary>
    public string HostileSql(string sql, params string[] tables)
    {
        var disable = string.Concat(tables.Select(t => $"ALTER TABLE {t} DISABLE TRIGGER USER; "));
        var enable = string.Concat(tables.Select(t => $"ALTER TABLE {t} ENABLE TRIGGER USER; "));
        return Fixture.Stack.AttackerSqlStdin(disable + sql + " " + enable);
    }

    public string Org => S.OrganizationId.ToString("D");

    // ------------------------------------------------------------------ reference ids (BusinessDb reference tables)

    public Guid TimeZoneId(string iana) => Guid.Parse(Business($"SELECT time_zone_catalog_id FROM time_zone_catalog WHERE iana_time_zone_id = '{iana}';"));

    public Guid CountryId(string code) => Guid.Parse(Business($"SELECT country_id FROM countries WHERE country_code = '{code}';"));

    public Guid RegionId(string code) => Guid.Parse(Business($"SELECT geographic_region_id FROM geographic_regions WHERE region_code = '{code}';"));

    public Guid LanguageId(string code) => Guid.Parse(Business($"SELECT supported_language_id FROM supported_languages WHERE language_code = '{code}';"));

    public Guid DatePresetId(string key) => Guid.Parse(Business($"SELECT date_format_preset_id FROM date_format_presets WHERE date_format_preset_key = '{key}';"));

    public Guid NumberPresetId(string key) => Guid.Parse(Business($"SELECT number_format_preset_id FROM number_format_presets WHERE number_format_preset_key = '{key}';"));

    public Guid DivisionId(string countryCode, string divisionCode) => Guid.Parse(Business(
        $"SELECT d.administrative_division_id FROM administrative_divisions d JOIN countries c ON c.country_id = d.country_id WHERE c.country_code = '{countryCode}' AND d.division_code = '{divisionCode}';"));

    public Guid GlobalListId(string globalListKey) => Guid.Parse(Business($"SELECT option_list_id FROM option_lists WHERE tenant_id IS NULL AND global_list_key = '{globalListKey}';"));

    public Guid ListItemId(Guid optionListId, string optionKey) => Guid.Parse(Business($"SELECT option_list_item_id FROM option_list_items WHERE option_list_id = '{optionListId:D}' AND option_key = '{optionKey}';"));

    // ------------------------------------------------------------------ Authority heads

    public sealed record HeadRow(string State, long Revision, string Digest, string Provenance, string Baseline, string Pending, string CommittedCommand, string PreviousDigest);

    public int AuthorityHeadCount() => AuthorityCount($"SELECT count(*) FROM organization_catalog_heads WHERE organization_id = '{Org}';");

    /// <summary>The Authority's heads of this organization (read-only observer), by head key.</summary>
    public Dictionary<string, HeadRow> Heads() => Heads(S.OrganizationId);

    public Dictionary<string, HeadRow> Heads(Guid organizationId)
    {
        var rows = Fixture.Stack.AuthorityObserverSql(
            $"SELECT catalog_type_key || '|' || head_state_name || '|' || head_revision || '|' || encode(committed_policy_digest, 'hex') || '|' || head_provenance_name || '|' || baseline_provenance_name || '|' || coalesce(pending_catalog_command_id::text, '') || '|' || committed_catalog_command_id || '|' || coalesce(encode(previous_policy_digest, 'hex'), '') FROM organization_catalog_heads WHERE organization_id = '{organizationId:D}';");
        return rows.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split('|'))
            .ToDictionary(p => p[0], p => new HeadRow(p[1], long.Parse(p[2], CultureInfo.InvariantCulture), p[3], p[4], p[5], p[6], p[7], p[8]), StringComparer.Ordinal);
    }

    public HeadRow Head(string key) => Heads()[key];

    /// <summary>The Authority's command state (Prepared, Committed, Finalized, Abandoned, RecoveryBlocked), or empty when unknown.</summary>
    public string CommandState(Guid commandId) => Authority($"SELECT command_state_name FROM organization_catalog_commands WHERE organization_catalog_command_id = '{commandId:D}';");

    /// <summary>Authority audit-journal entries of this organization of one event kind (the independent intake).</summary>
    public int AuthorityJournalCount(string eventKind) =>
        AuthorityCount($"SELECT count(*) FROM security_journal_entries WHERE organization_id = '{Org}' AND journal_event_kind = '{eventKind}';");

    /// <summary>Business triage incidents of this organization raised by catalogue verification.</summary>
    public int BusinessIncidentCount() =>
        BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{Org}' AND detection_source_name = 'OrganizationCatalogVerification';");

    /// <summary>
    /// Registers the twelve heads (fast path, see the class summary) unless they exist, then waits until the Authority holds all twelve.
    /// With <paramref name="viaProduct"/> the test sends nothing and waits for the business recovery pass (bounded).
    /// </summary>
    public async Task EnsureHeadsAsync(bool viaProduct = false, TimeSpan? timeout = null)
    {
        if (AuthorityHeadCount() == HeadKeys.Length)
        {
            return;
        }

        if (!viaProduct)
        {
            var bootstrap = await BootstrapAsync(S.OrganizationId);
            Assert.True(bootstrap.IsSuccess || bootstrap.ErrorCode == "CATALOG_ALREADY_BOOTSTRAPPED", "catalogue bootstrap failed: " + bootstrap.Body);
        }

        await WaitAsync(() => AuthorityHeadCount() == HeadKeys.Length, timeout ?? TimeSpan.FromSeconds(viaProduct ? 180 : 30), "the organization's twelve catalogue heads");
    }

    /// <summary>The business workload's typed bootstrap command for an organization without business settings, list configurations or rows.</summary>
    public Task<HttpResult> BootstrapAsync(Guid organizationId, string? userAssertion = null, JsonObject? defaultsBody = null) =>
        Fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/organization-catalogs/bootstrap", TestIdentity.WorkloadToken(), new JsonObject
        {
            ["organization_id"] = organizationId.ToString("D"),
            ["organization_defaults_body"] = defaultsBody ?? new JsonObject { ["catalog_type_key"] = "ORGANIZATION_DEFAULTS", ["list_configurations"] = new JsonArray(), ["organization_defaults"] = null },
            ["list_dependency_body"] = null,
            ["option_affinity_body"] = null,
        }, userAssertion);

    /// <summary>A call of the Authority's catalogue routes as the business workload (optionally with a member's delegated assertion).</summary>
    public Task<HttpResult> AuthorityCatalogAsync(string route, object body, TestUser? user = null, string? idempotencyKey = null) =>
        Fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/organization-catalogs" + route, TestIdentity.WorkloadToken(), body, user is null ? null : S.Token(user), idempotencyKey);

    public static async Task WaitAsync(Func<bool> condition, TimeSpan timeout, string what)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("timed out waiting for " + what);
            }

            await Task.Delay(500);
        }
    }

    public static async Task<T> WaitForAsync<T>(Func<Task<T>> probe, Func<T, bool> done, TimeSpan timeout, string what)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var value = await probe();
            if (done(value))
            {
                return value;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("timed out waiting for " + what + "; last: " + value);
            }

            await Task.Delay(500);
        }
    }

    // ------------------------------------------------------------------ catalogue HTTP

    public static string ETag(long revision) => "\"" + revision.ToString(CultureInfo.InvariantCulture) + "\"";

    public Task<HttpResult> GetPoliciesAsync(TestUser user, string type, string query = "") =>
        Fixture.Api.GetAsync($"/api/v1/organization/catalog-options/{type}/policies{(query.Length == 0 ? string.Empty : "?" + query)}", S.Token(user));

    public async Task<long> PolicyRevisionAsync(string type, string query = "")
    {
        var policies = await GetPoliciesAsync(S.Designer, type, query);
        Assert.True(policies.IsSuccess, "policies read failed: " + policies.Body);
        return policies.Root.GetProperty("policyRevision").GetInt64();
    }

    public Task<HttpResult> PutPoliciesAsync(TestUser user, string type, IEnumerable<(Guid Entry, bool Enabled)> changes, long? ifMatch, string? reason = ReasonText, object? defaultReplacement = null, IReadOnlyDictionary<string, long>? expected = null, string? idempotencyKey = null) =>
        Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/organization/catalog-options/{type}/policies", S.Token(user),
            new { changes = changes.Select(c => new { entryId = c.Entry, isOptionEnabled = c.Enabled }).ToArray(), reasonText = reason, defaultReplacement, expectedHeadRevisions = expected },
            idempotencyKey ?? Guid.NewGuid().ToString("N"), ifMatch is null ? null : ETag(ifMatch.Value));

    /// <summary>Changes one type as the organization owner from its current head revision (asserting success); returns the response.</summary>
    public async Task<HttpResult> SetPoliciesAsync(string type, params (Guid Entry, bool Enabled)[] changes)
    {
        // The If-Match value is the type's head revision (the policies GET ETag); read from the Authority, which also covers LIST_OPTION
        // (whose GET needs a list filter).
        var result = await PutPoliciesAsync(S.Designer, type, changes, Head(type).Revision);
        Assert.True(result.IsSuccess, $"{type} policy change failed: " + result.Body);
        return result;
    }

    public Task<HttpResult> BulkAsync(TestUser user, IEnumerable<(string Type, Guid Entry, bool Enabled)> changes, IReadOnlyDictionary<string, long> expected, object[]? defaultReplacements = null, string? reason = ReasonText, string? idempotencyKey = null) =>
        Fixture.Api.SendAsync(HttpMethod.Post, "/api/v1/organization/catalog-options/bulk-update", S.Token(user),
            new { changes = changes.Select(c => new { catalogTypeKey = c.Type, entryId = c.Entry, isOptionEnabled = c.Enabled }).ToArray(), reasonText = reason, expectedHeadRevisions = expected, defaultReplacements },
            idempotencyKey ?? Guid.NewGuid().ToString("N"));

    /// <summary>The current revision of every head (Authority observer).</summary>
    public Dictionary<string, long> HeadRevisions() => Heads().ToDictionary(h => h.Key, h => h.Value.Revision, StringComparer.Ordinal);

    public Task<HttpResult> LookupAsync(TestUser user, string path) => Fixture.Api.GetAsync("/api/v1/" + path, S.Token(user));

    /// <summary>The keys of a lookup's effectiveOptions, in the served order.</summary>
    public static List<string> Keys(HttpResult lookup) =>
        lookup.Root.GetProperty("effectiveOptions").EnumerateArray().Select(o => o.GetProperty("key").GetString()!).ToList();

    public static List<JsonElement> Options(HttpResult lookup) => lookup.Root.GetProperty("effectiveOptions").EnumerateArray().Select(o => o.Clone()).ToList();

    public async Task<List<string>> LookupKeysAsync(TestUser user, string path)
    {
        var lookup = await LookupAsync(user, path);
        Assert.True(lookup.IsSuccess, $"lookup {path} failed: " + lookup.Body);
        return Keys(lookup);
    }

    // ------------------------------------------------------------------ settings and preferences

    public Task<HttpResult> SettingsAsync(TestUser user) => Fixture.Api.GetAsync("/api/v1/organization/settings", S.Token(user));

    public static object SettingsBody(string country = "CA", string zone = "America/Toronto", string language = "en", string date = "iso-24h", string number = "en-ca", Guid? region = null, string? reason = ReasonText, IReadOnlyDictionary<string, long>? expected = null) =>
        new { defaultCountryCode = country, defaultIanaTimeZoneId = zone, defaultLanguageCode = language, defaultDateFormatPresetKey = date, defaultNumberFormatPresetKey = number, defaultRegionId = region, reasonText = reason, expectedHeadRevisions = expected };

    /// <summary>The heads a settings save validates against besides ORGANIZATION_DEFAULTS (If-Match carries that one; WP-0 §3.6, M6).</summary>
    public static readonly string[] SettingsValidatedHeads = ["REGION", "COUNTRY", "TIME_ZONE", "LANGUAGE", "DATE_FORMAT", "NUMBER_FORMAT"];

    /// <summary>
    /// A settings save as <paramref name="user"/> carrying the CURRENT head revisions (read from the Authority, as a client that just read
    /// the settings would send them): If-Match is the ORGANIZATION_DEFAULTS head revision, the other validated heads in expectedHeadRevisions.
    /// </summary>
    public async Task<HttpResult> PutSettingsAsync(TestUser user, string country = "CA", string zone = "America/Toronto", string language = "en", string date = "iso-24h", string number = "en-ca", Guid? region = null)
    {
        var heads = HeadRevisions();
        var expected = SettingsValidatedHeads.ToDictionary(k => k, k => heads[k], StringComparer.Ordinal);
        return await Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/settings", S.Token(user), SettingsBody(country, zone, language, date, number, region, expected: expected), Guid.NewGuid().ToString("N"), ETag(heads["ORGANIZATION_DEFAULTS"]));
    }

    private static readonly HttpClient EtagClient = new() { BaseAddress = new Uri(StageBFixture.ApiBaseAddress), Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>
    /// The <c>ETag</c> header of <c>GET /api/v1/organization/settings</c> exactly as served (Phase C14b: the ORGANIZATION_DEFAULTS catalogue head
    /// revision, no longer the settings revision); the If-Match value of the next settings save.
    /// </summary>
    public static async Task<string> SettingsETagAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/organization/settings");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await EtagClient.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, "settings read failed: " + (int)response.StatusCode);
        return response.Headers.ETag?.Tag ?? throw new InvalidOperationException("the settings read carries no ETag");
    }

    public Task<HttpResult> PreferencesAsync(TestUser user) => Fixture.Api.GetAsync("/api/v1/me/preferences", S.Token(user));

    public static object Prefs(string tz = "OrganizationDefault", string? zone = null, string date = "OrganizationDefault", string? datePreset = null, string number = "OrganizationDefault", string? numberPreset = null, string language = "OrganizationDefault", string? languageCode = null) =>
        new { timeZonePreferenceMode = tz, ianaTimeZoneId = zone, dateFormatPreferenceMode = date, dateFormatPresetKey = datePreset, numberFormatPreferenceMode = number, numberFormatPresetKey = numberPreset, languagePreferenceMode = language, languageCode };

    public async Task<HttpResult> PutPreferencesAsync(TestUser user, object body)
    {
        var current = await PreferencesAsync(user);
        Assert.True(current.IsSuccess, current.Body);
        var revision = current.Root.TryGetProperty("preferenceRevision", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt64() : 0;
        return await Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", S.Token(user), body, Guid.NewGuid().ToString("N"), ETag(revision));
    }

    // ------------------------------------------------------------------ forms and records

    public sealed record OptionForm(Guid FormId, Dictionary<string, Guid> Fields);

    /// <summary>
    /// A published form (layout v3) with the given text and dropdown fields; each dropdown has the options open, closed and archived.
    /// <paramref name="required"/> marks dropdown keys as required; behaviour Latest (edits use the current version). Form users: Clerk.
    /// </summary>
    public async Task<OptionForm> OptionFormAsync(string name, string[] textKeys, string[] optionKeys, string[]? required = null)
    {
        var formId = await S.CreateFormAsync(name + " " + S.Name, S.Clerk);
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var key in textKeys)
        {
            ids[key] = await S.AddFieldAsync(formId, key, key, "String");
        }

        foreach (var key in optionKeys)
        {
            ids[key] = await S.AddFieldAsync(formId, key, key, "Option", ("open", "Open"), ("closed", "Closed"), ("archived", "Archived"));
        }

        var layout = StageBScenario.Layout(name, StageBScenario.Section("main", "Main",
            ids.Select(p => StageBScenario.Field(p.Value, optionKeys.Contains(p.Key) ? "select" : "text", p.Key, 2, required: required?.Contains(p.Key) == true)).ToArray()));
        await S.SaveDraftAsync(formId, C14LocalizationHarness.V3(layout));
        await S.PublishAsync(formId, name + " v1");
        await SetLatestAsync(formId);
        return new OptionForm(formId, ids);
    }

    public async Task SetLatestAsync(Guid formId)
    {
        var revision = (await S.GetFormAsync(formId)).GetProperty("summary").GetProperty("formDefinitionRevision").GetInt64();
        var behavior = await Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formId:D}/version-behavior", S.Token(S.Designer), new { versionBehavior = "Latest", expectedFormDefinitionRevision = revision, changeReason = "edit with the current layout" }, null);
        Assert.True(behavior.IsSuccess, behavior.Body);
    }

    /// <summary>The option ids of a dropdown by key (designer form detail).</summary>
    public async Task<Dictionary<string, Guid>> OptionIdsAsync(Guid formId, string fieldKey) => await new C14LocalizationHarness(S).OptionIdsAsync(formId, fieldKey);

    public Task<HttpResult> CreateRecordRawAsync(TestUser user, Guid formId, Dictionary<string, string> values, object[]? groups = null) =>
        Fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/records", S.Token(user), new { values, ownerTeamId = (Guid?)null, groups });

    public async Task<Guid> CreateRecordAsync(TestUser user, Guid formId, Dictionary<string, string> values, object[]? groups = null)
    {
        var created = await CreateRecordRawAsync(user, formId, values, groups);
        Assert.True(created.Status == HttpStatusCode.Created, "create record failed: " + created.Body);
        var record = created.Root.GetProperty("formRecordId").GetGuid();
        await S.WaitProjectionAsync(user, record, TimeSpan.FromSeconds(40));
        return record;
    }

    public async Task<JsonElement> ViewAsync(TestUser user, Guid record) => (await S.WaitProjectionAsync(user, record, TimeSpan.FromSeconds(40))).Root.Clone();

    public static long Revision(JsonElement view) => view.GetProperty("record").GetProperty("contentRevision").GetInt64();

    public static Dictionary<string, JsonElement> Values(JsonElement view) =>
        view.GetProperty("record").GetProperty("values").EnumerateArray().Where(v => !v.TryGetProperty("formRecordGroupId", out var g) || g.ValueKind == JsonValueKind.Null)
            .ToDictionary(v => v.GetProperty("fieldKey").GetString()!, v => v.Clone());

    public static string? Status(JsonElement value) => value.TryGetProperty("availabilityStatus", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;

    public static List<string> UnverifiedTypes(JsonElement view) =>
        view.GetProperty("record").TryGetProperty("catalogIntegrityUnverifiedTypes", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => x.GetString()!).ToList() : [];

    public async Task<HttpResult> EditAsync(TestUser user, Guid record, Dictionary<string, string> values, object[]? groups = null) =>
        await Fixture.Api.PatchAsync($"/api/v1/form-records/{record:D}", S.Token(user), new { expectedContentRevision = Revision(await ViewAsync(user, record)), values, groups });

    public static List<JsonElement> UnavailableOptions(HttpResult result) =>
        result.Json is not null && result.Root.TryGetProperty("unavailable_options", out var list) ? list.EnumerateArray().Select(e => e.Clone()).ToList() : [];

    /// <summary>
    /// AC-C14b-19 evidence: a digest of every stored value row of the organization's records (every <c>field_*</c> table keyed by
    /// <c>form_record_id</c>, history included), every published version's layout, every field option row and the Authority's accepted content
    /// heads. Equal before and after a policy change ⇔ nothing stored was rewritten.
    /// </summary>
    public string StoredStateFingerprint()
    {
        var tables = Business("SELECT string_agg(DISTINCT c.table_name, ',' ORDER BY c.table_name) FROM information_schema.columns c JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.table_type = 'BASE TABLE' WHERE c.table_schema = 'public' AND c.column_name = 'form_record_id' AND (c.table_name LIKE 'field\\_%' OR c.table_name LIKE '%histor%' OR c.table_name LIKE 'form_record_group%');")
            .Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(tables);
        var records = $"(SELECT form_record_id FROM form_records WHERE tenant_id = '{Org}')";
        var parts = new StringBuilder();
        foreach (var table in tables)
        {
            parts.Append(table).Append('=').Append(Business($"SELECT coalesce(md5(string_agg(row_to_json(x)::text, '|' ORDER BY row_to_json(x)::text)), '-') FROM {table} x WHERE x.form_record_id IN {records};")).Append(';');
        }

        parts.Append("form_records=").Append(Business($"SELECT coalesce(md5(string_agg(form_record_id || ':' || record_revision || ':' || coalesce(accepted_content_change_operation_id::text, ''), '|' ORDER BY form_record_id)), '-') FROM form_records WHERE tenant_id = '{Org}';")).Append(';');
        parts.Append("form_versions=").Append(Business($"SELECT coalesce(md5(string_agg(v.form_version_id || ':' || v.layout_schema_version || ':' || v.layout_json::text, '|' ORDER BY v.form_version_id)), '-') FROM form_versions v JOIN form_definitions d ON d.form_definition_id = v.form_definition_id WHERE d.tenant_id = '{Org}';")).Append(';');
        parts.Append("field_options=").Append(Business($"SELECT coalesce(md5(string_agg(row_to_json(o)::text, '|' ORDER BY o.field_option_id)), '-') FROM field_options o JOIN field_definitions f ON f.field_definition_id = o.field_definition_id JOIN form_definitions d ON d.form_definition_id = f.form_definition_id WHERE d.tenant_id = '{Org}';")).Append(';');
        var recordIds = Business($"SELECT coalesce(string_agg(form_record_id::text, ',' ORDER BY form_record_id), '') FROM form_records WHERE tenant_id = '{Org}';").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse);
        parts.Append("authority=").Append(string.Join(",", AuthorityOracle.Heads(Fixture.Stack, recordIds).OrderBy(h => h.Key).Select(h => $"{h.Key:D}:{h.Value.OperationId}:{h.Value.ContentRevision}")));
        return parts.ToString();
    }

    // ------------------------------------------------------------------ catalogue-bound dependent selectors (OD-C14b-3 A)

    public sealed record DependentForm(Guid FormId, Guid Title, Guid Country, Guid Province, Guid? GroupId, Guid? GroupProvince);

    /// <summary>Adds an Option field bound to a list (copy-on-bind); returns the raw response.</summary>
    public Task<HttpResult> AddListFieldRawAsync(Guid formId, string key, Guid optionListId, Guid? groupId = null) =>
        Fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/fields", S.Token(S.Designer), new
        {
            fieldKey = key, fieldDisplayName = key, fieldDescription = string.Empty, fieldDataType = "Option", options = (object?)null, fieldClassification = (string?)null,
            fieldProtectionMode = (string?)null, optionSelectionMode = "Single", optionListId, groupDefinitionId = groupId,
        });

    public async Task<Guid> AddListFieldAsync(Guid formId, string key, Guid optionListId, Guid? groupId = null)
    {
        var added = await AddListFieldRawAsync(formId, key, optionListId, groupId);
        Assert.True(added.Status == HttpStatusCode.Created, $"bind {key} failed: " + added.Body);
        return added.Root.GetProperty("fieldDefinitionId").GetGuid();
    }

    /// <summary>
    /// A published layout-v3 form: <c>case_title</c> (text), <c>country</c> bound to the global "countries" list and <c>province</c> bound to
    /// "Canadian provinces and territories" with <c>optionDependency</c> on <c>country</c>; with <paramref name="inGroup"/> also a repeating
    /// "addresses" group whose <c>address_province</c> depends on the top-level country (a descendant occurrence, m10).
    /// </summary>
    public async Task<DependentForm> DependentFormAsync(string name, bool inGroup = false)
    {
        var formId = await S.CreateFormAsync(name + " " + S.Name, S.Clerk);
        var title = await S.AddFieldAsync(formId, "case_title", "Case title", "String");
        var country = await AddListFieldAsync(formId, "country", GlobalListId("countries"));
        var province = await AddListFieldAsync(formId, "province", GlobalListId("administrative_divisions_ca"));
        Guid? groupId = null;
        Guid? groupProvince = null;
        var sections = new List<string>
        {
            StageBScenario.Section("main", "Main", StageBScenario.Field(title, "text", "Case title", 4), StageBScenario.Field(country, "select", "Country", 2), StageBScenario.Field(province, "select", "Province", 2)),
        };
        if (inGroup)
        {
            var group = await Fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/groups", S.Token(S.Designer), new { groupKey = "addresses", groupDisplayName = "Addresses" });
            Assert.True(group.Status == HttpStatusCode.Created, group.Body);
            groupId = group.Root.GetProperty("groupDefinitionId").GetGuid();
            groupProvince = await AddListFieldAsync(formId, "address_province", GlobalListId("administrative_divisions_ca"), groupId);
            sections.Add($$"""{"sectionKey":"addresses","title":"Addresses","gridColumns":4,"repeat":{"groupDefinitionId":"{{groupId:D}}","minOccurrences":0,"maxOccurrences":5,"allowAdd":true,"allowRemove":true,"allowReorder":true},"elements":[{{StageBScenario.Field(groupProvince.Value, "select", "Province", 4)}}]}""");
        }

        var layout = C14LocalizationHarness.V3(StageBScenario.Layout(name, [.. sections]), alter: root =>
        {
            foreach (var element in root["sections"]!.AsArray().SelectMany(s => s!["elements"]!.AsArray()).Select(e => e!.AsObject()))
            {
                var id = (string?)element["fieldDefinitionId"];
                if (id == province.ToString("D") || (groupProvince is { } gp && id == gp.ToString("D")))
                {
                    element["optionDependency"] = new JsonObject { ["parentFieldDefinitionId"] = country.ToString("D") };
                }
            }
        });
        await S.SaveDraftAsync(formId, layout);
        await S.PublishAsync(formId, name + " v1");
        await SetLatestAsync(formId);
        return new DependentForm(formId, title, country, province, groupId, groupProvince);
    }

    public static object[] Addresses(params (Guid? Id, string Province)[] entries) =>
        [new { groupKey = "addresses", occurrences = entries.Select(e => new { formRecordGroupId = e.Id, values = new Dictionary<string, string> { ["address_province"] = e.Province } }).ToArray() }];

    /// <summary>Enables or resets (null) the Testing-only contributor-write switch of the security-test stack.</summary>
    public async Task SetContributorWritesAsync(bool? enabled)
    {
        var result = await Fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/testing/contributor-writes", new { enabled });
        Assert.True(result.IsSuccess, result.Body);
    }

    /// <summary>Asserts an RFC 9457 refusal with the code in <c>title</c> and no exception text.</summary>
    public static void AssertRefused(HttpResult result, HttpStatusCode status, string code)
    {
        Assert.True(result.Status == status && result.ErrorCode == code, $"expected {(int)status} {code}, got {(int)result.Status} {result.ErrorCode}: {result.Body}");
        C14LocalizationHarness.AssertNoExceptionText(result.Body);
    }
}
