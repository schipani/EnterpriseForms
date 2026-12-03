using System.Net;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §4 "Hostile BusinessDb", §11 "Hostile database"; AC-C14b-02, AC-C14b-25): the hostile BusinessDb
/// administrator (attacker container, user triggers disabled for the statement) tampers with, inserts, deletes or rolls back organization
/// policy rows, defaults, dependencies, affinities, list configurations and staged candidate rows, and with the global reference and global list
/// rows. Each fails closed for its type (<c>CATALOG_INTEGRITY_UNVERIFIED</c>), raises an incident in the business triage store and at the
/// Authority's independent intake (the head becomes RecoveryBlocked), is never served, and is never silently repaired: undoing the hostile
/// change does not reopen the type (only the dual-approved operator reconciliation does; see <see cref="C14bAuthorityCatalogueProtocolTests"/>).
/// The stated residuals of §4 (unsigned <c>field_options</c> list links and <c>user_preferences</c>, routed to G21) are demonstrated, not
/// claimed closed. The reference test restarts the business API processes (the verified snapshot is loaded once per process). Release-testing
/// only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bHostileCatalogueTests(StageBFixture fixture)
{
    private static readonly TimeSpan BlockWait = TimeSpan.FromSeconds(200);

    private const string PolicyTables = "organization_catalog_option_policies";

    /// <summary>The probe that exercises the affected type (a lookup or a validating save) and the head key that must fail closed.</summary>
    private sealed record Hostility(string HeadKey, Func<C14bCatalogue, Task> Prepare, Action<C14bCatalogue> Attack, Func<C14bCatalogue, Task<HttpResult>> Probe, Action<C14bCatalogue>? Undo = null);

    /// <summary>One legitimate, unrelated command, so the organization has a change record an inserted row can claim (check constraints).</summary>
    private static async Task AnyCommandAsync(C14bCatalogue c) => await c.SetPoliciesAsync("DATE_FORMAT", (c.DatePresetId("mdy-text-12h"), false));

    private static readonly Dictionary<string, Hostility> Cases = new(StringComparer.Ordinal)
    {
        // A tampered policy row: the disabled zone is flipped back to enabled.
        ["tampered-policy"] = new("TIME_ZONE",
            c => c.SetPoliciesAsync("TIME_ZONE", (c.TimeZoneId("America/Vancouver"), false)),
            c => c.HostileSql($"UPDATE organization_catalog_option_policies SET is_option_enabled = true WHERE tenant_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE' AND row_version_state_name = 'Effective';", PolicyTables),
            c => c.LookupAsync(c.S.Clerk, "catalog/time-zones"),
            c => c.HostileSql($"UPDATE organization_catalog_option_policies SET is_option_enabled = false WHERE tenant_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE' AND row_version_state_name = 'Effective';", PolicyTables)),
        // An inserted policy row that disables another zone without any command.
        ["inserted-policy"] = new("TIME_ZONE",
            AnyCommandAsync,
            c => c.Business($"INSERT INTO organization_catalog_option_policies (organization_catalog_option_policy_id, tenant_id, catalog_type_key, time_zone_catalog_id, is_option_enabled, policy_revision, policy_modified_on, policy_modified_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id) SELECT '{Guid.CreateVersion7():D}', '{c.Org}', 'TIME_ZONE', '{c.TimeZoneId("America/Edmonton"):D}', false, 1, now(), '{c.S.Designer.AuthorityUserId:D}', 'Effective', (SELECT organization_catalog_change_id FROM organization_catalog_changes WHERE tenant_id = '{c.Org}' ORDER BY change_staged_on LIMIT 1);"),
            c => c.LookupAsync(c.S.Clerk, "catalog/time-zones")),
        // A deleted policy row (the organization's restriction silently lifted).
        ["deleted-policy"] = new("FIELD_OPTION",
            async c =>
            {
                await c.SetPoliciesAsync("FIELD_OPTION", ((await c.OptionIdsAsync(c.S.AccusedFormId, "case_status"))["closed"], false));
            },
            c => c.HostileSql($"DELETE FROM organization_catalog_option_policies WHERE tenant_id = '{c.Org}' AND catalog_type_key = 'FIELD_OPTION';", PolicyTables),
            async c => await c.CreateRecordRawAsync(c.S.Clerk, c.S.AccusedFormId, new() { ["given_name"] = "Hostile", ["family_name"] = "Delete", ["case_status"] = "closed" })),
        // A rolled-back policy set: the previous committed rows are made current again (a restore from before the last command).
        ["rolled-back-policy"] = new("TIME_ZONE",
            async c =>
            {
                await c.SetPoliciesAsync("TIME_ZONE", (c.TimeZoneId("America/Regina"), false));
                await c.SetPoliciesAsync("TIME_ZONE", (c.TimeZoneId("America/Regina"), true));
            },
            c => c.HostileSql($"DELETE FROM organization_catalog_option_policies WHERE tenant_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE' AND row_version_state_name = 'Effective'; UPDATE organization_catalog_option_policies SET row_version_state_name = 'Effective', retired_by_organization_catalog_change_id = NULL WHERE tenant_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE' AND row_version_state_name = 'Superseded';", PolicyTables),
            c => c.LookupAsync(c.S.Clerk, "catalog/time-zones")),
        // A tampered organization default (settings row).
        ["tampered-default"] = new("ORGANIZATION_DEFAULTS",
            async c => Assert.True((await c.PutSettingsAsync(c.S.Designer, zone: "America/Winnipeg")).IsSuccess),
            c => c.HostileSql($"UPDATE organization_settings SET default_iana_time_zone_id = 'America/Halifax' WHERE tenant_id = '{c.Org}';", "organization_settings"),
            c => c.PutSettingsAsync(c.S.Designer, zone: "America/Regina")),
        // An inserted organization dependency association (United States → Ontario).
        ["inserted-dependency"] = new("LIST_DEPENDENCY",
            AnyCommandAsync,
            c => c.HostileSql($"INSERT INTO list_option_dependencies (list_option_dependency_id, parent_option_list_item_id, child_option_list_item_id, tenant_id, dependency_sort_order, dependency_revision, created_on, created_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id) VALUES ('{Guid.CreateVersion7():D}', '{c.ListItemId(c.GlobalListId("countries"), "us"):D}', '{c.ListItemId(c.GlobalListId("administrative_divisions_ca"), "ca_on"):D}', '{c.Org}', 1, 1, now(), '{c.S.Designer.AuthorityUserId:D}', 'Effective', (SELECT organization_catalog_change_id FROM organization_catalog_changes WHERE tenant_id = '{c.Org}' ORDER BY change_staged_on LIMIT 1));", "list_option_dependencies"),
            c => c.LookupAsync(c.S.Clerk, $"lists/{c.GlobalListId("administrative_divisions_ca"):D}/options?parentOptionId={c.ListItemId(c.GlobalListId("countries"), "us"):D}")),
        // An inserted affinity override (ordering only, but headed: it must not be served unverified).
        ["inserted-affinity"] = new("OPTION_AFFINITY",
            AnyCommandAsync,
            c => c.HostileSql($"INSERT INTO option_geographic_affinities (option_geographic_affinity_id, tenant_id, catalog_type_key, time_zone_catalog_id, affinity_country_id, affinity_priority, affinity_revision, row_version_state_name, staged_by_organization_catalog_change_id) VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', 'TIME_ZONE', '{c.TimeZoneId("Europe/Rome"):D}', '{c.CountryId("CA"):D}', 1, 1, 'Effective', (SELECT organization_catalog_change_id FROM organization_catalog_changes WHERE tenant_id = '{c.Org}' ORDER BY change_staged_on LIMIT 1));", "option_geographic_affinities"),
            c => c.Fixture.Api.GetAsync("/api/v1/organization/option-affinities?catalogTypeKey=TIME_ZONE", c.S.Token(c.S.Designer))),
        // An inserted list configuration disabling the global countries list.
        ["inserted-list-configuration"] = new("ORGANIZATION_DEFAULTS",
            AnyCommandAsync,
            c => c.HostileSql($"INSERT INTO organization_list_configurations (organization_list_configuration_id, tenant_id, option_list_id, is_list_enabled, list_configuration_revision, created_on, created_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id) VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', '{c.GlobalListId("countries"):D}', false, 1, now(), '{c.S.Designer.AuthorityUserId:D}', 'Effective', (SELECT organization_catalog_change_id FROM organization_catalog_changes WHERE tenant_id = '{c.Org}' ORDER BY change_staged_on LIMIT 1));", "organization_list_configurations"),
            c => c.Fixture.Api.GetAsync("/api/v1/organization/catalog-lists", c.S.Token(c.S.Designer))),
    };

    public static TheoryData<string> CaseNames() => new(Cases.Keys.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task AHostileWriteToAHeadedRowFailsClosedForItsTypeIsReportedIndependentlyAndIsNeverSilentlyRepaired(string caseName)
    {
        var hostility = Cases[caseName];
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-hostile-" + caseName, workspace: caseName == "deleted-policy");
        await hostility.Prepare(c);
        var incidents = c.BusinessIncidentCount();
        var otherHeads = c.Heads().Where(h => h.Key != hostility.HeadKey).ToDictionary(h => h.Key, h => (h.Value.State, h.Value.Revision));
        var stored = c.StoredStateFingerprint();

        hostility.Attack(c);
        var probe = await hostility.Probe(c);
        C14bCatalogue.AssertRefused(probe, HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");

        // Reported to the business triage store and to the Authority's independent intake (the head is blocked there).
        Assert.True(c.BusinessIncidentCount() > incidents, "a catalogue integrity incident is recorded");
        await C14bCatalogue.WaitAsync(() => c.Head(hostility.HeadKey).State == "RecoveryBlocked", BlockWait, $"the {hostility.HeadKey} head to be blocked at the Authority");
        Assert.True(c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked") >= 1);
        // Scoped to the affected type: the other heads are untouched and an unrelated lookup still works.
        Assert.Equal(otherHeads, c.Heads().Where(h => h.Key != hostility.HeadKey).ToDictionary(h => h.Key, h => (h.Value.State, h.Value.Revision)));
        // (Every lookup marks the organization default and orders by the organization's affinity overrides, so it also needs
        // ORGANIZATION_DEFAULTS and OPTION_AFFINITY; for those heads the unrelated probe is a request that consults no catalogue.)
        var unrelated = hostility.HeadKey is "ORGANIZATION_DEFAULTS" or "OPTION_AFFINITY"
            ? await c.Fixture.Api.GetAsync("/api/v1/users/me", c.S.Token(c.S.Clerk))
            : await c.LookupAsync(c.S.Clerk, "catalog/languages");
        Assert.True(unrelated.IsSuccess, unrelated.Body);
        // Stored record values are never rewritten by detection.
        Assert.Equal(stored, c.StoredStateFingerprint());

        // No silent repair: undoing the hostile change does not reopen the type (the head stays blocked until operator reconciliation).
        if (hostility.Undo is { } undo)
        {
            undo(c);
            C14bCatalogue.AssertRefused(await hostility.Probe(c), HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");
            Assert.Equal("RecoveryBlocked", c.Head(hostility.HeadKey).State);
        }
    }

    [Fact]
    public async Task TamperedStagedCandidateRowsOfACommittedCommandBlockItAtTheSwitchInsteadOfBeingServed()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-hostile-staged");
        var zone = c.TimeZoneId("America/Inuvik");
        var commandId = Guid.CreateVersion7();
        var prepared = await c.AuthorityCatalogAsync("/commands", new System.Text.Json.Nodes.JsonObject
        {
            ["organization_id"] = c.Org,
            ["organization_catalog_command_id"] = commandId.ToString("D"),
            ["command_kind_name"] = "OPTION_POLICY_UPDATE",
            ["expected_head_revisions"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["catalog_type_key"] = "TIME_ZONE", ["head_revision"] = 1 }),
            ["candidate_bodies"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["catalog_type_key"] = "TIME_ZONE",
                ["option_policies"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["catalog_option_id"] = zone.ToString("D"), ["is_option_enabled"] = false, ["catalog_option_key"] = "America/Inuvik", ["form_definition_id"] = null }),
            }),
            ["change_reason"] = C14bCatalogue.ReasonText,
        }, c.S.Designer, "c14b-" + Guid.NewGuid().ToString("N"));
        Assert.True(prepared.IsSuccess, prepared.Body);
        // The staged candidate written by "the business" names ANOTHER zone than the body the Authority journalled (hostile rewrite).
        var entries = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["catalogTypeKey"] = "TIME_ZONE" }).ToJsonString();
        c.Business($"""
            INSERT INTO organization_catalog_changes (organization_catalog_change_id, tenant_id, catalog_change_kind_name, candidate_head_entries_json, idempotency_key_digest, change_reason_text, change_state_name, change_staged_on, change_staged_by_user_id)
            VALUES ('{commandId:D}', '{c.Org}', 'OptionPolicies', '{entries}'::jsonb, '{new string('c', 64)}', 'C14b Stage B', 'Staged', now(), '{c.S.Designer.AuthorityUserId:D}');
            INSERT INTO organization_catalog_option_policies (organization_catalog_option_policy_id, tenant_id, catalog_type_key, time_zone_catalog_id, is_option_enabled, policy_reason_text, policy_revision, policy_modified_on, policy_modified_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id)
            VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', 'TIME_ZONE', '{c.TimeZoneId("America/Toronto"):D}', false, 'C14b Stage B', 1, now(), '{c.S.Designer.AuthorityUserId:D}', 'Staged', '{commandId:D}');
            """);
        var committed = await c.AuthorityCatalogAsync($"/commands/{commandId:D}/commit", new { organization_id = c.S.OrganizationId }, c.S.Designer);
        Assert.True(committed.IsSuccess, committed.Body);

        // Recovery verifies the staged candidate against the committed digest before switching: neither it nor the current rows verify.
        await C14bCatalogue.WaitAsync(() => c.Head("TIME_ZONE").State == "RecoveryBlocked", BlockWait, "recovery to block the tampered candidate");
        Assert.Equal("RecoveryBlocked", c.CommandState(commandId));
        Assert.NotEqual("Effective", c.Business($"SELECT row_version_state_name FROM organization_catalog_option_policies WHERE staged_by_organization_catalog_change_id = '{commandId:D}';"));
        C14bCatalogue.AssertRefused(await c.LookupAsync(c.S.Clerk, "catalog/time-zones"), HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");
    }

    private async Task RestartBusinessApisAsync()
    {
        fixture.Stack.Compose("restart api api-secondary", 240);
        await C14bCatalogue.WaitForAsync(async () =>
        {
            try
            {
                return (await fixture.Api.GetAsync("/health/ready", "x")).IsSuccess;
            }
            catch (HttpRequestException)
            {
                return false;
            }
            catch (TaskCanceledException)
            {
                return false;
            }
        }, ready => ready, TimeSpan.FromSeconds(180), "the business API to be ready after the restart");
    }

    [Fact]
    public async Task TamperedReferenceAndGlobalListRowsAreNeverServedAndFailClosedForTheirTypeOnceLoaded()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-hostile-reference");
        var zone = c.TimeZoneId("America/Atikokan");
        var countries = c.GlobalListId("countries");
        var canada = c.ListItemId(countries, "ca");
        var tamperedZone = $"UPDATE time_zone_catalog SET time_zone_sort_order = time_zone_sort_order + 1000 WHERE time_zone_catalog_id = '{zone:D}';";
        var tamperedItem = $"UPDATE option_list_items SET option_display_text = 'Hostile Canada' WHERE option_list_item_id = '{canada:D}';";
        var provinces = c.GlobalListId("administrative_divisions_ca");
        var ontario = c.ListItemId(provinces, "ca_on");
        var tamperedDependency = $"UPDATE list_option_dependencies SET dependency_sort_order = dependency_sort_order + 1000 WHERE tenant_id IS NULL AND parent_option_list_item_id = '{canada:D}' AND child_option_list_item_id = '{ontario:D}';";
        var incidents = c.BusinessIncidentCount();
        try
        {
            c.HostileSql(tamperedZone, "time_zone_catalog");
            c.HostileSql(tamperedItem, "option_list_items");
            c.HostileSql(tamperedDependency, "list_option_dependencies");

            // The running process serves its verified in-memory snapshot: the tampered rows are never served.
            var before = await c.LookupAsync(c.S.Clerk, "catalog/time-zones");
            Assert.True(before.IsSuccess, before.Body);
            Assert.DoesNotContain("Hostile Canada", (await c.LookupAsync(c.S.Clerk, $"lists/{countries:D}/options")).Body, StringComparison.Ordinal);

            // A process that loads the tampered tables detects the mismatch against the build-compiled digests: the affected types fail closed.
            await RestartBusinessApisAsync();
            C14bCatalogue.AssertRefused(await c.LookupAsync(c.S.Clerk, "catalog/time-zones"), HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");
            var list = await c.LookupAsync(c.S.Clerk, $"lists/{countries:D}/options");
            Assert.False(list.IsSuccess, list.Body);
            Assert.DoesNotContain("Hostile Canada", list.Body, StringComparison.Ordinal);
            var dependent = await c.LookupAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={canada:D}");
            Assert.False(dependent.IsSuccess, "a tampered global dependency is detected by the reference digest: " + dependent.Body);
            Assert.True((await c.LookupAsync(c.S.Clerk, "catalog/languages")).IsSuccess, "an untouched reference table stays available");
            Assert.True(c.BusinessIncidentCount() > incidents);
            Assert.True(c.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{c.Org}' AND detection_source_name = 'OrganizationCatalogVerification' AND verification_error_code LIKE 'CATALOG_REFERENCE_UNVERIFIED%';") >= 1);
        }
        finally
        {
            c.HostileSql($"UPDATE time_zone_catalog SET time_zone_sort_order = time_zone_sort_order - 1000 WHERE time_zone_catalog_id = '{zone:D}' AND time_zone_sort_order >= 1000;", "time_zone_catalog");
            c.HostileSql($"UPDATE option_list_items SET option_display_text = 'Canada' WHERE option_list_item_id = '{canada:D}';", "option_list_items");
            c.HostileSql($"UPDATE list_option_dependencies SET dependency_sort_order = dependency_sort_order - 1000 WHERE tenant_id IS NULL AND parent_option_list_item_id = '{canada:D}' AND child_option_list_item_id = '{ontario:D}' AND dependency_sort_order >= 1000;", "list_option_dependencies");
            await RestartBusinessApisAsync();
        }

        // Repaired from the release's own data (reference rows change only with a release), a reloaded process serves them again.
        Assert.True((await c.LookupAsync(c.S.Clerk, "catalog/time-zones")).IsSuccess);
        Assert.Contains("ca", await c.LookupKeysAsync(c.S.Clerk, $"lists/{countries:D}/options"));
    }

    [Fact]
    public async Task StatedResidualsUnsignedFieldOptionListLinksAndUserPreferencesAreDemonstratedNotClaimedClosed()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-hostile-residuals");
        var form = await c.DependentFormAsync("Residual");
        var provinces = c.GlobalListId("administrative_divisions_ca");
        var quebec = c.ListItemId(provinces, "ca_qc");
        var ontario = c.ListItemId(provinces, "ca_on");
        await c.SetPoliciesAsync("LIST_OPTION", (quebec, false));
        C14bCatalogue.AssertRefused(await c.CreateRecordRawAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Quebec", ["country"] = "ca", ["province"] = "ca_qc" }), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");

        // Residual (WP-0 §4, G21-TC): field_options are unsigned until G21 is implemented; a DBA who re-points the copied option's list link
        // to another item escapes the LIST_OPTION disable for new writes. Demonstrated here so it is never mistaken for a closed control.
        var quebecOption = (await c.OptionIdsAsync(form.FormId, "province"))["ca_qc"];
        c.Business($"UPDATE field_options SET option_list_item_id = '{ontario:D}' WHERE field_option_id = '{quebecOption:D}';");
        var escaped = await c.CreateRecordRawAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Residual", ["country"] = "ca", ["province"] = "ca_qc" });
        C14bCatalogue.Note($"RESIDUAL (not closed, routed to G21): re-pointed field option list link -> create {(int)escaped.Status} {escaped.ErrorCode}");
        Assert.True(escaped.Status == HttpStatusCode.Created, "the documented residual is still present (if this now fails closed, G21 closed it: update the residual register): " + escaped.Body);
        c.Business($"UPDATE field_options SET option_list_item_id = '{quebec:D}' WHERE field_option_id = '{quebecOption:D}';");

        // Residual (WP-0 §4): user_preferences are unsigned; a DBA can store a disabled Explicit value directly. It is then shown as disabled
        // on read and blocks the next validating save — never served as an available choice.
        await c.SetPoliciesAsync("TIME_ZONE", (c.TimeZoneId("America/Dawson"), false));
        Assert.True((await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Toronto"))).IsSuccess);
        c.Business($"UPDATE user_preferences SET iana_time_zone_id = 'America/Dawson' WHERE tenant_id = '{c.Org}' AND time_zone_preference_mode = 'Explicit';");
        var read = await c.PreferencesAsync(c.S.Clerk);
        Assert.Equal(("America/Dawson", "DisabledByOrganization"), (read.Root.GetProperty("ianaTimeZoneId").GetString(), read.Root.GetProperty("timeZoneAvailabilityStatus").GetString()));
        C14LocalizationHarness.AssertProblem(await c.PutPreferencesAsync(c.S.Clerk, C14bCatalogue.Prefs(tz: "Explicit", zone: "America/Dawson", date: "Explicit", datePreset: "iso-24h")), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED", "PREFERENCE_VALUE_DISABLED");
    }
}
