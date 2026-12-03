using System.Net;
using System.Text.Json;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §6, §11 "Option availability and historical values"; CLAUDE.md §4G acceptance scenarios 1–9): the nine
/// organization availability scenarios on the real stack (business API, independent Authority, both PostgreSQL databases). Each test creates
/// its own organizations. Stored values, published snapshots and history are compared byte for byte before and after every policy change
/// (AC-C14b-19). Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bAvailabilityScenarioTests(StageBFixture fixture)
{
    private static Dictionary<string, Guid> ActiveZones(C14bCatalogue c) =>
        c.Business("SELECT string_agg(iana_time_zone_id || '=' || time_zone_catalog_id, ',' ORDER BY time_zone_sort_order) FROM time_zone_catalog WHERE is_time_zone_active;")
            .Split(',').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Guid.Parse(p[1]), StringComparer.Ordinal);

    private static string GlobalCatalogueFingerprint(C14bCatalogue c) => c.Business(
        "SELECT md5((SELECT string_agg(row_to_json(t)::text, '|' ORDER BY t.time_zone_catalog_id) FROM time_zone_catalog t) || (SELECT string_agg(row_to_json(m)::text, '|' ORDER BY m.time_zone_geographic_mapping_id) FROM time_zone_geographic_mappings m) || (SELECT string_agg(row_to_json(n)::text, '|' ORDER BY n.reference_catalog_name_id) FROM reference_catalog_names n));");

    // ---------------------------------------------------------------- scenarios 1 and 2 (AC-C14b-03, AC-C14b-04)

    [Fact]
    public async Task Scenario1And2AnOntarioOrganizationEnablingOnlyTorontoAndWinnipegSeesExactlyThoseInDatabaseOrderAndNobodyElseIsAffected()
    {
        var ontario = await C14bCatalogue.NewAsync(fixture, "c14b-s1-ontario");
        var other = await C14bCatalogue.NewAsync(fixture, "c14b-s2-other");
        var zones = ActiveZones(ontario);
        var globalBefore = GlobalCatalogueFingerprint(ontario);
        var otherBefore = await other.LookupKeysAsync(other.S.Clerk, "catalog/time-zones");
        Assert.Equal(zones.Count, otherBefore.Count);

        var revision = await ontario.PolicyRevisionAsync("TIME_ZONE");
        var changes = zones.Where(z => z.Key is not ("America/Toronto" or "America/Winnipeg")).Select(z => (z.Value, false)).ToArray();
        var saved = await ontario.PutPoliciesAsync(ontario.S.Designer, "TIME_ZONE", changes, revision);
        Assert.True(saved.IsSuccess, saved.Body);
        Assert.Equal(revision + 1, saved.Root.GetProperty("headRevisions").GetProperty("TIME_ZONE").GetInt64());

        // Scenario 1: every member's future lookup holds exactly the two enabled zones, Canadian tier first, database order, each once.
        var lookup = await ontario.LookupAsync(ontario.S.Clerk, "catalog/time-zones");
        Assert.True(lookup.IsSuccess, lookup.Body);
        Assert.Equal(["America/Toronto", "America/Winnipeg"], C14bCatalogue.Keys(lookup));
        var options = C14bCatalogue.Options(lookup);
        Assert.Equal([0, 1], options.Select(o => o.GetProperty("effectiveSortOrder").GetInt32()));
        Assert.All(options, o => Assert.Equal("ORGANIZATION_COUNTRY", o.GetProperty("contextReason").GetString()));
        Assert.True(options[0].GetProperty("databaseSortOrder").GetInt32() < options[1].GetProperty("databaseSortOrder").GetInt32());
        // The organization default (Toronto) stays selected; it is not moved above its tier.
        Assert.True(options[0].GetProperty("isDefault").GetBoolean());
        Assert.Equal(revision + 1, lookup.Root.GetProperty("policyRevision").GetInt64());
        Assert.Equal(revision + 1, ontario.Head("TIME_ZONE").Revision);

        // The "No longer available" group (record search pickers only, OD-C14b-5) lists the disabled zones separately, never as available.
        var withUnavailable = await ontario.LookupAsync(ontario.S.Clerk, "catalog/time-zones?includeUnavailable=true");
        Assert.True(withUnavailable.IsSuccess, withUnavailable.Body);
        Assert.All(C14bCatalogue.Options(withUnavailable).Where(o => o.GetProperty("key").GetString() is not ("America/Toronto" or "America/Winnipeg")),
            o => Assert.Equal("DisabledByOrganization", o.GetProperty("availabilityStatus").GetString()));

        // Scenario 2: the other organization still sees every zone in the same order; the global catalogue is byte-identical.
        Assert.Equal(otherBefore, await other.LookupKeysAsync(other.S.Clerk, "catalog/time-zones"));
        Assert.Equal(globalBefore, GlobalCatalogueFingerprint(ontario));
        Assert.Equal(0, other.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE tenant_id = '{other.Org}';"));
        Assert.Equal(1L, other.Head("TIME_ZONE").Revision);
        // The organization's policy rows are typed references (no polymorphic id) and are its own.
        Assert.Equal(changes.Length, ontario.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE tenant_id = '{ontario.Org}' AND catalog_type_key = 'TIME_ZONE' AND time_zone_catalog_id IS NOT NULL AND NOT is_option_enabled AND row_version_state_name = 'Effective';"));
    }

    // ---------------------------------------------------------------- scenarios 3, 4 and 5 (AC-C14b-05, AC-C14b-06, AC-C14b-19)

    [Fact]
    public async Task Scenario3To5ADisabledStoredValueKeepsItsValueAndStatusAndBlocksOnlySavesThatKeepItInTheEditableScope()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-s3-historical");
        var form = await c.OptionFormAsync("Historical", ["case_title"], ["case_status", "legacy_status"]);
        var r1 = await c.CreateRecordAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "One", ["case_status"] = "open", ["legacy_status"] = "closed" });
        var r2 = await c.CreateRecordAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Two", ["case_status"] = "closed", ["legacy_status"] = "open" });
        var caseOptions = await c.OptionIdsAsync(form.FormId, "case_status");
        var legacyOptions = await c.OptionIdsAsync(form.FormId, "legacy_status");
        var legacyItem = C14bCatalogue.Values(await c.ViewAsync(c.S.Clerk, r1))["legacy_status"].GetProperty("fieldValueItemId").GetGuid();

        // v2 no longer places legacy_status (it leaves the effective editable scope); then the organization disables "closed" on both fields.
        await c.S.SaveDraftAsync(form.FormId, C14LocalizationHarness.V3(StageBScenario.Layout("Historical", StageBScenario.Section("main", "Main",
            StageBScenario.Field(form.Fields["case_title"], "text", "case_title", 2), StageBScenario.Field(form.Fields["case_status"], "select", "case_status", 2)))));
        await c.S.PublishAsync(form.FormId, "v2 legacy removed");
        var before = c.StoredStateFingerprint();
        await c.SetPoliciesAsync("FIELD_OPTION", (caseOptions["closed"], false), (legacyOptions["closed"], false));
        Assert.Equal(before, c.StoredStateFingerprint()); // AC-19: nothing stored was rewritten

        // Scenario 3: the stored value and its item are unchanged; the projection marks it, it is never silently cleared or remapped.
        var r2View = C14bCatalogue.Values(await c.ViewAsync(c.S.Clerk, r2));
        Assert.Equal("closed", r2View["case_status"].GetProperty("stringValue").GetString());
        Assert.Equal("DisabledByOrganization", C14bCatalogue.Status(r2View["case_status"]));
        Assert.Equal("Available", C14bCatalogue.Status(r2View["legacy_status"]));
        var r1View = C14bCatalogue.Values(await c.ViewAsync(c.S.Clerk, r1));
        Assert.Equal(legacyItem, r1View["legacy_status"].GetProperty("fieldValueItemId").GetGuid());
        Assert.Equal("closed", r1View["legacy_status"].GetProperty("stringValue").GetString());

        // A new selection of the disabled option is refused everywhere (forged key in a create or an edit).
        var forged = await c.CreateRecordRawAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Forged", ["case_status"] = "closed" });
        C14bCatalogue.AssertRefused(forged, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");

        // Scenario 4: R2 holds the disabled option in an editable field; an unrelated change is refused with the field path, the historical
        // option id, reason ORGANIZATION_OPTION_DISABLED and cause DISABLED_BY_ORGANIZATION; nothing changes.
        var revisionBefore = C14bCatalogue.Revision(await c.ViewAsync(c.S.Clerk, r2));
        var blocked = await c.EditAsync(c.S.Clerk, r2, new() { ["case_title"] = "Two (edited)" });
        C14bCatalogue.AssertRefused(blocked, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");
        var entry = Assert.Single(C14bCatalogue.UnavailableOptions(blocked));
        Assert.Equal(("case_status", caseOptions["closed"], "ORGANIZATION_OPTION_DISABLED", "DISABLED_BY_ORGANIZATION"),
            (entry.GetProperty("field_key").GetString(), entry.GetProperty("field_option_id").GetGuid(), entry.GetProperty("reason").GetString(), entry.GetProperty("cause").GetString()));
        Assert.Equal(revisionBefore, C14bCatalogue.Revision(await c.ViewAsync(c.S.Clerk, r2)));
        Assert.Equal(before, c.StoredStateFingerprint());

        // Scenario 5: R1 holds the disabled option only in a field outside the effective editable scope: an unrelated save succeeds and the
        // historical value is carried unchanged (same item, same option).
        var saved = await c.EditAsync(c.S.Clerk, r1, new() { ["case_title"] = "One (edited)" });
        Assert.True(saved.IsSuccess, saved.Body);
        var afterSave = C14bCatalogue.Values(await c.ViewAsync(c.S.Clerk, r1));
        Assert.Equal((legacyItem, "closed"), (afterSave["legacy_status"].GetProperty("fieldValueItemId").GetGuid(), afterSave["legacy_status"].GetProperty("stringValue").GetString()));

        // Replacing the disabled value in the same save is accepted.
        var replaced = await c.EditAsync(c.S.Clerk, r2, new() { ["case_title"] = "Two (edited)", ["case_status"] = "open" });
        Assert.True(replaced.IsSuccess, replaced.Body);
    }

    // ---------------------------------------------------------------- scenario 6 (AC-C14b-07)

    [Fact]
    public async Task Scenario6ADefaultIsDisabledOnlyWithItsAtomicReplacementMandatoryCataloguesNeverEmptyAndEnglishStaysEnabled()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-s6-defaults");
        var settings = await c.PutSettingsAsync(c.S.Designer, zone: "America/Toronto");
        Assert.True(settings.IsSuccess, settings.Body);
        var toronto = c.TimeZoneId("America/Toronto");
        var winnipeg = c.TimeZoneId("America/Winnipeg");
        var heads = c.HeadRevisions();

        // Disabling the configured default alone is refused; nothing moved.
        var alone = await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(toronto, false)], heads["TIME_ZONE"]);
        C14bCatalogue.AssertRefused(alone, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_DEFAULT_DISABLED");
        Assert.Equal(heads, c.HeadRevisions());

        // With the replacement in the same command it succeeds atomically: the settings now name Winnipeg and Toronto is disabled.
        var replaced = await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(toronto, false)], heads["TIME_ZONE"],
            defaultReplacement: new { catalogTypeKey = "TIME_ZONE", defaultOptionId = winnipeg }, expected: new Dictionary<string, long> { ["ORGANIZATION_DEFAULTS"] = heads["ORGANIZATION_DEFAULTS"] });
        Assert.True(replaced.IsSuccess, replaced.Body);
        Assert.Equal("America/Winnipeg", (await c.SettingsAsync(c.S.Clerk)).Root.GetProperty("defaultIanaTimeZoneId").GetString());
        Assert.Equal(heads["TIME_ZONE"] + 1, c.Head("TIME_ZONE").Revision);
        Assert.Equal(heads["ORGANIZATION_DEFAULTS"] + 1, c.Head("ORGANIZATION_DEFAULTS").Revision);
        Assert.Equal(c.Head("TIME_ZONE").CommittedCommand, c.Head("ORGANIZATION_DEFAULTS").CommittedCommand); // one command moved both heads
        Assert.DoesNotContain("America/Toronto", await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones"));

        // A mandatory catalogue can never become empty.
        var allNumbers = c.Business("SELECT string_agg(number_format_preset_id::text, ',') FROM number_format_presets WHERE is_preset_active;").Split(',').Select(Guid.Parse).ToArray();
        var empty = await c.PutPoliciesAsync(c.S.Designer, "NUMBER_FORMAT", allNumbers.Select(id => (id, false)), await c.PolicyRevisionAsync("NUMBER_FORMAT"));
        C14bCatalogue.AssertRefused(empty, HttpStatusCode.UnprocessableEntity, "CATALOG_WOULD_BE_EMPTY");
        // English, the translation fallback, stays enabled.
        var english = await c.PutPoliciesAsync(c.S.Designer, "LANGUAGE", [(c.LanguageId("en"), false)], await c.PolicyRevisionAsync("LANGUAGE"));
        C14bCatalogue.AssertRefused(english, HttpStatusCode.UnprocessableEntity, "FALLBACK_LANGUAGE_REQUIRED");

        // M10: a FIELD_OPTION batch that leaves a required field of a current published version with no available option is refused and
        // names the field for a form the owner may read.
        var form = await c.OptionFormAsync("Required", [], ["case_status"], required: ["case_status"]);
        var options = await c.OptionIdsAsync(form.FormId, "case_status");
        var leaveNone = await c.PutPoliciesAsync(c.S.Designer, "FIELD_OPTION", options.Values.Select(id => (id, false)), await c.PolicyRevisionAsync("FIELD_OPTION"));
        C14bCatalogue.AssertRefused(leaveNone, HttpStatusCode.UnprocessableEntity, "REQUIRED_FIELD_WOULD_HAVE_NO_OPTION");
        Assert.Equal("REQUIRED_FIELD_NAMED", leaveNone.Root.GetProperty("reason").GetString());
        Assert.Contains("case_status", leaveNone.Body, StringComparison.Ordinal);
        Assert.Equal(1L, c.Head("FIELD_OPTION").Revision);
    }

    // ---------------------------------------------------------------- scenario 7 (AC-C14b-08 preferences)

    [Fact]
    public async Task Scenario7BrowserDefaultAndADisabledExplicitPreferenceKeepTheirStoredModeAndValueButCannotSelectADisabledChoice()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-s7-preferences");
        var vancouver = c.TimeZoneId("America/Vancouver");

        var explicitZone = await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Vancouver", date: "BrowserDefault"));
        Assert.True(explicitZone.IsSuccess, explicitZone.Body);
        var browser = await c.PutPreferencesAsync(c.S.Reader, C14bCatalogue.Prefs(tz: "BrowserDefault"));
        Assert.True(browser.IsSuccess, browser.Body);
        var stored = c.Business($"SELECT string_agg(user_id || ':' || time_zone_preference_mode || ':' || coalesce(iana_time_zone_id, ''), ',' ORDER BY user_id) FROM user_preferences WHERE tenant_id = '{c.Org}';");

        await c.SetPoliciesAsync("TIME_ZONE", (vancouver, false));

        // The stored mode and value are unchanged; the read marks the explicit value as disabled by the organization (shown with a notice;
        // formatting uses the organization default meanwhile).
        Assert.Equal(stored, c.Business($"SELECT string_agg(user_id || ':' || time_zone_preference_mode || ':' || coalesce(iana_time_zone_id, ''), ',' ORDER BY user_id) FROM user_preferences WHERE tenant_id = '{c.Org}';"));
        var clerk = await c.PreferencesAsync(c.S.Clerk);
        Assert.Equal(("Explicit", "America/Vancouver", "DisabledByOrganization"),
            (clerk.Root.GetProperty("timeZonePreferenceMode").GetString(), clerk.Root.GetProperty("ianaTimeZoneId").GetString(), clerk.Root.GetProperty("timeZoneAvailabilityStatus").GetString()));
        var reader = await c.PreferencesAsync(c.S.Reader);
        Assert.Equal("BrowserDefault", reader.Root.GetProperty("timeZonePreferenceMode").GetString());

        // Selecting the disabled zone is refused; keeping it while changing another setting is refused (per-setting field path); switching the
        // setting away from Explicit is always allowed.
        var select = await c.PutPreferencesAsync(c.S.Reader, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Vancouver"));
        C14LocalizationHarness.AssertProblem(select, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED", "PREFERENCE_VALUE_DISABLED");
        var keep = await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Vancouver", date: "Explicit", datePreset: "iso-24h"));
        C14LocalizationHarness.AssertProblem(keep, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED", "PREFERENCE_VALUE_DISABLED");
        Assert.Contains("ianaTimeZoneId", keep.Body, StringComparison.Ordinal);
        Assert.Equal("America/Vancouver", (await c.PreferencesAsync(c.S.Clerk)).Root.GetProperty("ianaTimeZoneId").GetString());
        var away = await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(tz: "OrganizationDefault", date: "Explicit", datePreset: "iso-24h"));
        Assert.True(away.IsSuccess, away.Body);
        var enabled = await c.PutPreferencesAsync(c.S.Reader, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Winnipeg"));
        Assert.True(enabled.IsSuccess, enabled.Body);
    }

    // ---------------------------------------------------------------- scenario 8 (AC-C14b-09)

    [Fact]
    public async Task Scenario8ReEnablingTheSameStableIdRestoresNormalLookupAndSavesWithValuesAndHistoryIntact()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-s8-reenable");
        var form = await c.OptionFormAsync("Reenable", ["case_title"], ["case_status"]);
        var record = await c.CreateRecordAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "One", ["case_status"] = "closed" });
        var closed = (await c.OptionIdsAsync(form.FormId, "case_status"))["closed"];
        var halifax = c.TimeZoneId("America/Halifax");
        var before = c.StoredStateFingerprint();

        await c.SetPoliciesAsync("FIELD_OPTION", (closed, false));
        await c.SetPoliciesAsync("TIME_ZONE", (halifax, false));
        Assert.DoesNotContain("America/Halifax", await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones"));
        Assert.Equal("ORGANIZATION_OPTION_DISABLED", (await c.EditAsync(c.S.Clerk, record, new() { ["case_title"] = "blocked" })).ErrorCode);

        await c.SetPoliciesAsync("FIELD_OPTION", (closed, true));
        await c.SetPoliciesAsync("TIME_ZONE", (halifax, true));
        Assert.Equal(before, c.StoredStateFingerprint()); // AC-19: two changes and two restorations rewrote nothing

        Assert.Contains("America/Halifax", await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones"));
        Assert.Equal("Available", C14bCatalogue.Status(C14bCatalogue.Values(await c.ViewAsync(c.S.Clerk, record))["case_status"]));
        var saved = await c.EditAsync(c.S.Clerk, record, new() { ["case_title"] = "One (edited)" });
        Assert.True(saved.IsSuccess, saved.Body);
        // History intact: the earlier disable events stay in the audit trail; the heads advanced monotonically (3 = bootstrap + disable + enable).
        Assert.Equal(3L, c.Head("FIELD_OPTION").Revision);
        Assert.Equal(3L, c.Head("TIME_ZONE").Revision);
        Assert.True(c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_CATALOG_OPTION_DISABLED';") >= 2);
        Assert.True(c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_CATALOG_OPTION_ENABLED';") >= 2);
        // The superseded policy rows are retained as non-current (disabling is never deleting).
        Assert.True(c.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE tenant_id = '{c.Org}' AND row_version_state_name = 'Superseded';") >= 2);
    }

    // ---------------------------------------------------------------- scenario 9 (AC-C14b-10)

    [Fact]
    public async Task Scenario9PolicyChangesAreAuditedRevisionProtectedIdempotentAndRefusalsAreAuditedToo()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-s9-audit");
        var regina = c.TimeZoneId("America/Regina");
        var revision = await c.PolicyRevisionAsync("TIME_ZONE");

        // Concurrency: If-Match is required (428) and must be current (412); the reason is required.
        Assert.Equal((HttpStatusCode)428, (await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(regina, false)], null)).Status);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(regina, false)], revision + 7)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(regina, false)], revision, reason: null)).Status);

        // Idempotency: the same key replays the same outcome without a second head revision.
        var key = "c14b-s9-" + Guid.NewGuid().ToString("N");
        var first = await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(regina, false)], revision, idempotencyKey: key);
        Assert.True(first.IsSuccess, first.Body);
        var replay = await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(regina, false)], revision, idempotencyKey: key);
        Assert.True(replay.IsSuccess, replay.Body);
        Assert.Equal(revision + 1, c.Head("TIME_ZONE").Revision);
        // A stale writer that read the previous revision cannot overwrite (lost update prevented).
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await c.PutPoliciesAsync(c.S.Designer, "TIME_ZONE", [(regina, true)], revision)).Status);

        // Audit: codes, ids, counts and the Authority head revision; no reason text in the metadata, no labels.
        var audit = c.Business($"SELECT event_outcome || '|' || event_metadata_json::text FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_CATALOG_OPTION_DISABLED' ORDER BY audit_sequence DESC LIMIT 1;");
        Assert.StartsWith("Success|", audit, StringComparison.Ordinal);
        Assert.Contains(regina.ToString("D"), audit, StringComparison.Ordinal);
        Assert.Contains("TIME_ZONE", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(C14bCatalogue.ReasonText, audit, StringComparison.Ordinal);
        Assert.Equal(1, c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_CATALOG_OPTION_DISABLED';"));
        Assert.True(c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_OPTION_POLICY_UPDATED' AND event_outcome = 'Success';") >= 1);

        // The audit explorer reads these projection rows (AuditExplorerTests covers the explorer itself); every C14b action is catalogued.
        // A refused change (a member without the permission) is audited as a refusal outcome (#47) and changes nothing.
        var refused = await c.PutPoliciesAsync(c.S.Clerk, "TIME_ZONE", [(regina, true)], revision + 1);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.True(c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action IN ('ORGANIZATION_OPTION_POLICY_UPDATED', 'ORGANIZATION_CATALOG_OPTION_ENABLED') AND event_outcome <> 'Success';") >= 1,
            "a refused catalogue change must be audited as a refusal outcome");
        Assert.Equal(revision + 1, c.Head("TIME_ZONE").Revision);
    }
}
