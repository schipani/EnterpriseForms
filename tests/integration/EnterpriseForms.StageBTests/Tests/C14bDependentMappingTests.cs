using System.Net;
using System.Text;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.3, §3.4, §11 "Dependent mappings"; AC-C14b-13, AC-C14b-26): catalogue-bound dependent selectors in forms
/// (Country → Canadian provinces and territories through the seeded global lists and dependencies, copy-on-bind, layout v3
/// <c>optionDependency</c>), at the top level and in a descendant repeating occurrence; placement rules at publication (m10); the
/// organization's own dependency associations, their removal (historical pair preserved and labelled) and the organization list default
/// (§4F precedence). Stored values are never changed by a dependency change (AC-C14b-19). Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bDependentMappingTests(StageBFixture fixture)
{
    private static async Task<HttpResult> PutDependenciesAsync(C14bCatalogue c, Guid parentList, Guid childList, params (Guid Parent, Guid Child, int Order)[] dependencies)
    {
        var current = await c.Fixture.Api.GetAsync($"/api/v1/organization/list-dependencies?parentOptionListId={parentList:D}&childOptionListId={childList:D}", c.S.Token(c.S.Designer));
        Assert.True(current.IsSuccess, current.Body);
        return await c.Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/list-dependencies", c.S.Token(c.S.Designer),
            new { parentOptionListId = parentList, childOptionListId = childList, dependencies = dependencies.Select(d => new { parentOptionListItemId = d.Parent, childOptionListItemId = d.Child, dependencySortOrder = d.Order }).ToArray(), reasonText = C14bCatalogue.ReasonText },
            Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(current.Root.GetProperty("policyRevision").GetInt64()));
    }

    [Fact]
    public async Task GlobalCountryToProvinceDependenciesFilterLookupsAndRefuseIncompatiblePairsAtTheTopLevelAndInRepeatingGroups()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-dep-global");
        var countries = c.GlobalListId("countries");
        var provinces = c.GlobalListId("administrative_divisions_ca");
        var canada = c.ListItemId(countries, "ca");
        var states = c.ListItemId(countries, "us");

        // Lookups: the 13 provinces and territories for Canada, none for the United States (another list), in database order.
        var forCanada = await c.LookupKeysAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={canada:D}");
        Assert.Equal(13, forCanada.Count);
        Assert.All(forCanada, k => Assert.StartsWith("ca_", k, StringComparison.Ordinal));
        Assert.Empty(await c.LookupKeysAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={states:D}"));
        Assert.Equal(forCanada, await c.LookupKeysAsync(c.S.Clerk, $"lists/{provinces:D}/options"));

        var form = await c.DependentFormAsync("Dependent", inGroup: true);
        Assert.Equal(13, (await c.OptionIdsAsync(form.FormId, "province")).Count); // copy-on-bind
        var record = await c.CreateRecordAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Pair", ["country"] = "ca", ["province"] = "ca_on" }, C14bCatalogue.Addresses((null, "ca_bc")));

        // The server refuses an incompatible pair at the top level and in a descendant repeating occurrence (its ancestor chain's country).
        var top = await c.CreateRecordRawAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Bad", ["country"] = "us", ["province"] = "ca_on" });
        C14bCatalogue.AssertRefused(top, HttpStatusCode.UnprocessableEntity, "DEPENDENT_OPTION_INVALID");
        Assert.Contains("province", top.Body, StringComparison.Ordinal);
        var grouped = await c.CreateRecordRawAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Bad group", ["country"] = "us" }, C14bCatalogue.Addresses((null, "ca_bc")));
        C14bCatalogue.AssertRefused(grouped, HttpStatusCode.UnprocessableEntity, "DEPENDENT_OPTION_INVALID");
        // A parent change that makes the stored child incompatible is a changed pair: refused, nothing stored changes.
        var revision = C14bCatalogue.Revision(await c.ViewAsync(c.S.Clerk, record));
        C14bCatalogue.AssertRefused(await c.EditAsync(c.S.Clerk, record, new() { ["country"] = "us" }), HttpStatusCode.UnprocessableEntity, "DEPENDENT_OPTION_INVALID");
        Assert.Equal(revision, C14bCatalogue.Revision(await c.ViewAsync(c.S.Clerk, record)));
        // Changing both together to a compatible pair is accepted (the client clears the incompatible child; the server validates the result).
        Assert.True((await c.EditAsync(c.S.Clerk, record, new() { ["country"] = "ca", ["province"] = "ca_qc" })).IsSuccess);

        // m10: a dependent child at the top level whose parent sits inside a repeating group is refused at publication.
        var illegal = await c.S.CreateFormAsync("Illegal placement " + c.S.Name, c.S.Clerk);
        var group = await fixture.Api.PostAsync($"/api/v1/form-definitions/{illegal:D}/groups", c.S.Token(c.S.Designer), new { groupKey = "places", groupDisplayName = "Places" });
        var groupId = group.Root.GetProperty("groupDefinitionId").GetGuid();
        var groupCountry = await c.AddListFieldAsync(illegal, "place_country", countries, groupId);
        var topProvince = await c.AddListFieldAsync(illegal, "top_province", provinces);
        var layout = C14LocalizationHarness.V3(StageBScenario.Layout("Illegal",
            StageBScenario.Section("main", "Main", StageBScenario.Field(topProvince, "select", "Province", 4)),
            $$"""{"sectionKey":"places","title":"Places","gridColumns":4,"repeat":{"groupDefinitionId":"{{groupId:D}}","minOccurrences":0,"maxOccurrences":3,"allowAdd":true,"allowRemove":true,"allowReorder":true},"elements":[{{StageBScenario.Field(groupCountry, "select", "Country", 4)}}]}"""),
            alter: root =>
            {
                var element = root["sections"]![0]!["elements"]![0]!.AsObject();
                element["optionDependency"] = new System.Text.Json.Nodes.JsonObject { ["parentFieldDefinitionId"] = groupCountry.ToString("D") };
            });
        var saved = await new C14LocalizationHarness(c.S).SaveDraftRawAsync(illegal, layout);
        Assert.True(saved.IsSuccess, "the shape is valid; the placement is checked at publication: " + saved.Body);
        var refused = await fixture.Api.PostAsync($"/api/v1/form-definitions/{illegal:D}/publish", c.S.Token(c.S.Designer), new { expectedDraftRevision = await c.S.CurrentDraftRevisionAsync(illegal), expectedCurrentVersionNumber = 0, changeReason = "illegal placement" });
        C14bCatalogue.AssertRefused(refused, HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID");
    }

    [Fact]
    public async Task AnOrganizationAssociationAndItsRemovalPreserveAndLabelTheHistoricalPairAndAffectOnlyNewSavesAndImports()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-dep-organization");
        var countries = c.GlobalListId("countries");
        var provinces = c.GlobalListId("administrative_divisions_ca");
        var states = c.ListItemId(countries, "us");
        var ontario = c.ListItemId(provinces, "ca_on");
        var form = await c.DependentFormAsync("Organization mapping");

        // The organization's own association (United States → Ontario) is added; global rows are untouched.
        var globalBefore = c.Business("SELECT md5(string_agg(row_to_json(d)::text, '|' ORDER BY d.list_option_dependency_id)) FROM list_option_dependencies d WHERE tenant_id IS NULL;");
        var added = await PutDependenciesAsync(c, countries, provinces, (states, ontario, 1));
        Assert.True(added.IsSuccess, added.Body);
        Assert.Equal(["ca_on"], await c.LookupKeysAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={states:D}"));
        var record = await c.CreateRecordAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Custom pair", ["country"] = "us", ["province"] = "ca_on" });
        Assert.True(c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_LIST_DEPENDENCY_UPDATED';") >= 1);

        // Removing it is a lifecycle change (a new committed set; the old row retained as non-current), never a rewrite of stored values.
        var before = c.StoredStateFingerprint();
        var removed = await PutDependenciesAsync(c, countries, provinces);
        Assert.True(removed.IsSuccess, removed.Body);
        Assert.Equal(before, c.StoredStateFingerprint());
        Assert.Equal(globalBefore, c.Business("SELECT md5(string_agg(row_to_json(d)::text, '|' ORDER BY d.list_option_dependency_id)) FROM list_option_dependencies d WHERE tenant_id IS NULL;"));
        Assert.Equal(1, c.BusinessCount($"SELECT count(*) FROM list_option_dependencies WHERE tenant_id = '{c.Org}' AND row_version_state_name = 'Superseded';"));
        Assert.Empty(await c.LookupKeysAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={states:D}"));

        // The historical pair is preserved and labelled (the parent is in the reader's projection, M4) and blocks only a save that keeps it
        // in the effective editable scope — with the one availability code and cause INCOMPATIBLE_WITH_PARENT.
        var values = C14bCatalogue.Values(await c.ViewAsync(c.S.Clerk, record));
        Assert.Equal(("us", "ca_on", "IncompatibleWithParent"), (values["country"].GetProperty("stringValue").GetString(), values["province"].GetProperty("stringValue").GetString(), C14bCatalogue.Status(values["province"])));
        var blocked = await c.EditAsync(c.S.Clerk, record, new() { ["case_title"] = "Unrelated" });
        C14bCatalogue.AssertRefused(blocked, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");
        Assert.Contains("INCOMPATIBLE_WITH_PARENT", blocked.Body, StringComparison.Ordinal);
        Assert.True((await c.EditAsync(c.S.Clerk, record, new() { ["case_title"] = "Fixed", ["country"] = "ca" })).IsSuccess);

        // An import row with the removed combination is a row issue DEPENDENT_OPTION_INVALID at the dry run; the valid row stays approvable.
        using var h = new C13ImportHarness(c.S);
        await h.GrantImporterAsync(form.FormId, c.S.Clerk);
        var session = await h.SessionAsync(c.S.Clerk);
        var csv = Encoding.UTF8.GetBytes("case_title,country,province\r\nBad,us,ca_on\r\nGood,ca,ca_on\r\n");
        var mapping = new
        {
            columns = new object[] { new { columnIndex = 0, target = "Field", fieldKey = "case_title" }, new { columnIndex = 1, target = "Field", fieldKey = "country" }, new { columnIndex = 2, target = "Field", fieldKey = "province" } },
            excludedSourceKeys = (string[]?)null,
            excludeFieldsNotInTargetVersion = false,
            presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "America/Toronto" },
            ownerSubjectKind = "User",
            ownerTeamId = (Guid?)null,
            duplicateDetection = false,
        };
        var (job, dryRun) = await h.PreparedAsync(c.S.Clerk, session, form.FormId, csv, mapping);
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal((1, 1), (dryRun.Root.GetProperty("errorItemCount").GetInt32(), dryRun.Root.GetProperty("validItemCount").GetInt32()));
        Assert.Contains("DEPENDENT_OPTION_INVALID", h.BusinessScalar($"SELECT coalesce(string_agg(row_issue_codes_json::text, ' '), '') FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Invalid';"), StringComparison.Ordinal);

        // Disabling a child item narrows the dependent lookup (global dependency minus the disabled item).
        await c.SetPoliciesAsync("LIST_OPTION", (ontario, false));
        Assert.DoesNotContain("ca_on", await c.LookupKeysAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={c.ListItemId(countries, "ca"):D}"));
    }

    /// <summary>
    /// C14b product defect PD-1 (found by the browser specs): re-saving the organization's dependencies with the same pairs in a new order
    /// staged replacements with the natural key of the rows they supersede; the switch activated them in the same statement batch, PostgreSQL's
    /// per-statement partial unique index <c>uq_list_option_dependencies_effective</c> refused it, and the LIST_DEPENDENCY head stayed
    /// Committed (every later save CATALOG_POLICY_PENDING; the recovery worker retried the failing switch every minute). The switch now
    /// supersedes and flushes first, then activates.
    /// </summary>
    [Fact]
    public async Task ReorderingAndResavingTheOrganizationDependenciesTwiceCommitsSwitchesAndFinalizesWithoutAWedge()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-dep-reorder");
        var countries = c.GlobalListId("countries");
        var provinces = c.GlobalListId("administrative_divisions_ca");
        var states = c.ListItemId(countries, "us");
        var mexico = c.ListItemId(countries, "mx");
        var ontario = c.ListItemId(provinces, "ca_on");
        var quebec = c.ListItemId(provinces, "ca_qc");
        var britishColumbia = c.ListItemId(provinces, "ca_bc");

        void AssertNotWedged(string step)
        {
            var head = c.Head("LIST_DEPENDENCY");
            Assert.True(head.State == "Finalized" && head.Pending.Length == 0, $"{step}: LIST_DEPENDENCY head {head.State}, pending '{head.Pending}'");
            Assert.Equal(0, c.BusinessCount($"SELECT count(*) FROM organization_catalog_changes WHERE tenant_id = '{c.Org}' AND change_state_name <> 'Registered' AND change_state_name <> 'Abandoned';"));
            Assert.Equal(0, c.BusinessCount($"SELECT count(*) FROM list_option_dependencies WHERE tenant_id = '{c.Org}' AND row_version_state_name = 'Staged';"));
        }

        async Task<(int Ontario, int Quebec)> SortOrdersAsync()
        {
            var map = await c.Fixture.Api.GetAsync($"/api/v1/organization/list-dependencies?parentOptionListId={countries:D}&childOptionListId={provinces:D}", c.S.Token(c.S.Designer));
            Assert.True(map.IsSuccess, map.Body);
            int Order(Guid child) => map.Root.GetProperty("dependencies").EnumerateArray()
                .Single(d => d.GetProperty("parentOptionListItemId").GetGuid() == states && d.GetProperty("childOptionListItemId").GetGuid() == child).GetProperty("dependencySortOrder").GetInt32();
            return (Order(ontario), Order(quebec));
        }

        var first = await PutDependenciesAsync(c, countries, provinces, (states, ontario, 1), (states, quebec, 2), (mexico, britishColumbia, 1));
        Assert.True(first.IsSuccess, first.Body);
        AssertNotWedged("initial save");
        var revision = c.Head("LIST_DEPENDENCY").Revision;

        // Reorder: the same three pairs, two with new sort orders (same natural keys as the rows they replace).
        var reordered = await PutDependenciesAsync(c, countries, provinces, (states, ontario, 2), (states, quebec, 1), (mexico, britishColumbia, 1));
        Assert.True(reordered.IsSuccess, "PD-1: a reorder must not wedge the head: " + reordered.Body);
        AssertNotWedged("reorder");
        Assert.Equal((2, 1), await SortOrdersAsync());

        // Re-save again (the original order): still committed, switched and finalized.
        var resaved = await PutDependenciesAsync(c, countries, provinces, (states, ontario, 1), (states, quebec, 2), (mexico, britishColumbia, 1));
        Assert.True(resaved.IsSuccess, "PD-1: a second re-save must not wedge the head: " + resaved.Body);
        AssertNotWedged("second re-save");
        Assert.Equal((1, 2), await SortOrdersAsync());
        Assert.Equal(revision + 2, c.Head("LIST_DEPENDENCY").Revision);
        Assert.Equal(3, c.BusinessCount($"SELECT count(*) FROM list_option_dependencies WHERE tenant_id = '{c.Org}' AND row_version_state_name = 'Effective';"));
        Assert.Equal(4, c.BusinessCount($"SELECT count(*) FROM list_option_dependencies WHERE tenant_id = '{c.Org}' AND row_version_state_name = 'Superseded';"));
        Assert.Equal(0, c.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{c.Org}' AND detection_source_name = 'CatalogueCommandStore';"));

        // A later save on the head — another map of the same organization — is accepted, never CATALOG_POLICY_PENDING.
        var unitedStatesList = c.GlobalListId("administrative_divisions_us");
        var other = await PutDependenciesAsync(c, countries, unitedStatesList, (c.ListItemId(countries, "ca"), c.ListItemId(unitedStatesList, "us_ny"), 1));
        Assert.True(other.IsSuccess, other.Body);
        AssertNotWedged("another map");
    }

    [Fact]
    public async Task TheOrganizationListDefaultIsServedOnlyWhenAvailableAndParentCompatibleAndIsNeverStoredUntilSubmitted()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-dep-default");
        var countries = c.GlobalListId("countries");
        var provinces = c.GlobalListId("administrative_divisions_ca");
        var ontario = c.ListItemId(provinces, "ca_on");
        var quebec = c.ListItemId(provinces, "ca_qc");

        async Task<HttpResult> ConfigureAsync(Guid? defaultItem)
        {
            var lists = await fixture.Api.GetAsync("/api/v1/organization/catalog-lists", c.S.Token(c.S.Designer));
            Assert.True(lists.IsSuccess, lists.Body);
            return await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/list-configurations", c.S.Token(c.S.Designer),
                new { optionListId = provinces, isListEnabled = true, defaultOptionListItemId = defaultItem, reasonText = C14bCatalogue.ReasonText }, Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(lists.Root.GetProperty("policyRevision").GetInt64()));
        }

        Assert.True((await ConfigureAsync(ontario)).IsSuccess);
        var forCanada = await c.LookupAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={c.ListItemId(countries, "ca"):D}");
        Assert.True(forCanada.IsSuccess, forCanada.Body);
        Assert.Equal(ontario, forCanada.Root.GetProperty("defaultOptionId").GetGuid());
        Assert.True(C14bCatalogue.Options(forCanada).Single(o => o.GetProperty("key").GetString() == "ca_on").GetProperty("isDefault").GetBoolean());
        // Not parent-compatible: no default for the United States.
        var forStates = await c.LookupAsync(c.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={c.ListItemId(countries, "us"):D}");
        Assert.True(forStates.IsSuccess, forStates.Body);
        Assert.True(!forStates.Root.TryGetProperty("defaultOptionId", out var none) || none.ValueKind == JsonValueKind.Null, forStates.Body);

        // The configured list default cannot be disabled, and a disabled item cannot become the default.
        var disableDefault = await c.PutPoliciesAsync(c.S.Designer, "LIST_OPTION", [(ontario, false)], await c.PolicyRevisionAsync("LIST_OPTION", $"optionListId={provinces:D}"));
        C14bCatalogue.AssertRefused(disableDefault, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_DEFAULT_DISABLED");
        await c.SetPoliciesAsync("LIST_OPTION", (quebec, false));
        Assert.False((await ConfigureAsync(quebec)).IsSuccess);

        // A new record is not given the default by the server: only a submitted value is stored, and it is validated like any value.
        var form = await c.DependentFormAsync("Default");
        var record = await c.CreateRecordAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "No province", ["country"] = "ca" });
        Assert.False(C14bCatalogue.Values(await c.ViewAsync(c.S.Clerk, record)).ContainsKey("province"));
        C14bCatalogue.AssertRefused(await c.CreateRecordRawAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Quebec", ["country"] = "ca", ["province"] = "ca_qc" }), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");
        Assert.True((await c.CreateRecordRawAsync(c.S.Clerk, form.FormId, new() { ["case_title"] = "Ontario", ["country"] = "ca", ["province"] = "ca_on" })).Status == HttpStatusCode.Created);
    }
}
