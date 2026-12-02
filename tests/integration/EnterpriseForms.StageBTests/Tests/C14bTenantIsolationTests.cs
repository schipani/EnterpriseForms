using System.Net;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §4 "No cross-tenant side channel", §11 "Tenant isolation"; AC-C14b-04, AC-C14b-14): two organizations
/// with conflicting availability policies, organization lists, dependency associations and affinity overrides; every lookup, save, policy
/// listing and count stays inside its organization, and cross-tenant references, dependency cycles and canonical-code mutation are refused.
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bTenantIsolationTests(StageBFixture fixture)
{
    private static async Task<(Guid List, Dictionary<string, Guid> Items)> OrganizationListAsync(C14bCatalogue c, string name, params string[] keys)
    {
        var created = await c.Fixture.Api.PostAsync("/api/v1/option-lists", c.S.Token(c.S.Designer), new { optionListName = name + " " + c.S.Name, optionListDescription = "C14b", items = keys.Select(k => new { optionKey = k, optionDisplayText = k.ToUpperInvariant() }).ToArray() });
        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        var list = created.Root.GetProperty("optionListId").GetGuid();
        return (list, keys.ToDictionary(k => k, k => c.ListItemId(list, k), StringComparer.Ordinal));
    }

    private static async Task<HttpResult> PutDependenciesAsync(C14bCatalogue c, Guid parentList, Guid childList, params (Guid Parent, Guid Child)[] dependencies) =>
        await c.Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/list-dependencies", c.S.Token(c.S.Designer),
            new { parentOptionListId = parentList, childOptionListId = childList, dependencies = dependencies.Select((d, i) => new { parentOptionListItemId = d.Parent, childOptionListItemId = d.Child, dependencySortOrder = i + 1 }).ToArray(), reasonText = C14bCatalogue.ReasonText },
            Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(c.Head("LIST_DEPENDENCY").Revision));

    private static async Task<HttpResult> PutAffinitiesAsync(C14bCatalogue c, string type, params (Guid Entry, string? Country, string? Region, int Priority)[] affinities) =>
        await c.Fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/option-affinities", c.S.Token(c.S.Designer),
            new { catalogTypeKey = type, affinities = affinities.Select(a => new { catalogOptionId = a.Entry, countryCode = a.Country, regionCode = a.Region, affinityPriority = a.Priority }).ToArray(), reasonText = C14bCatalogue.ReasonText },
            Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(c.Head("OPTION_AFFINITY").Revision));

    [Fact]
    public async Task TwoOrganizationsWithConflictingPoliciesListsDependenciesAndAffinitiesSeeOnlyTheirOwn()
    {
        var a = await C14bCatalogue.NewAsync(fixture, "c14b-iso-a");
        var b = await C14bCatalogue.NewAsync(fixture, "c14b-iso-b");
        await a.SetPoliciesAsync("TIME_ZONE", (a.TimeZoneId("America/Winnipeg"), false));
        await b.SetPoliciesAsync("TIME_ZONE", (b.TimeZoneId("America/Vancouver"), false));

        var aZones = await a.LookupKeysAsync(a.S.Clerk, "catalog/time-zones");
        var bZones = await b.LookupKeysAsync(b.S.Clerk, "catalog/time-zones");
        Assert.DoesNotContain("America/Winnipeg", aZones);
        Assert.Contains("America/Vancouver", aZones);
        Assert.DoesNotContain("America/Vancouver", bZones);
        Assert.Contains("America/Winnipeg", bZones);
        var aPolicies = await a.GetPoliciesAsync(a.S.Designer, "TIME_ZONE", "status=Disabled");
        Assert.True(aPolicies.IsSuccess, aPolicies.Body);
        Assert.Equal(["America/Winnipeg"], aPolicies.Root.GetProperty("policies").EnumerateArray().Select(p => p.GetProperty("optionKey").GetString()));
        Assert.Equal(1, aPolicies.Root.GetProperty("disabledCount").GetInt32());

        // An organization list is invisible to the other organization (404, like a nonexistent list).
        var (aList, _) = await OrganizationListAsync(a, "Severity", "low", "high");
        Assert.Equal(HttpStatusCode.NotFound, (await b.LookupAsync(b.S.Clerk, $"lists/{aList:D}/options")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await b.LookupAsync(b.S.Clerk, $"lists/{Guid.CreateVersion7():D}/options")).Status);
        Assert.Equal(["low", "high"], await a.LookupKeysAsync(a.S.Clerk, $"lists/{aList:D}/options"));

        // A's dependency association and affinity override change only A's lookups and ordering.
        var countries = a.GlobalListId("countries");
        var provinces = a.GlobalListId("administrative_divisions_ca");
        var states = a.ListItemId(countries, "us");
        Assert.True((await PutDependenciesAsync(a, countries, provinces, (states, a.ListItemId(provinces, "ca_on")))).IsSuccess);
        Assert.Equal(["ca_on"], await a.LookupKeysAsync(a.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={states:D}"));
        Assert.Empty(await b.LookupKeysAsync(b.S.Clerk, $"lists/{provinces:D}/options?parentOptionId={states:D}"));
        var rome = a.TimeZoneId("Europe/Rome");
        var affinity = await PutAffinitiesAsync(a, "TIME_ZONE", (rome, "CA", null, 1));
        Assert.True(affinity.IsSuccess, affinity.Body);
        var aOrder = await a.LookupKeysAsync(a.S.Clerk, "catalog/time-zones");
        var bOrder = await b.LookupKeysAsync(b.S.Clerk, "catalog/time-zones");
        var aRome = C14bCatalogue.Options(await a.LookupAsync(a.S.Clerk, "catalog/time-zones")).Single(o => o.GetProperty("key").GetString() == "Europe/Rome");
        var bRome = C14bCatalogue.Options(await b.LookupAsync(b.S.Clerk, "catalog/time-zones")).Single(o => o.GetProperty("key").GetString() == "Europe/Rome");
        Assert.Equal(0, aRome.GetProperty("contextPriority").GetInt32());
        Assert.NotEqual(0, bRome.GetProperty("contextPriority").GetInt32());
        Assert.True(aOrder.IndexOf("Europe/Rome") < bOrder.IndexOf("Europe/Rome"));

        // B's heads and rows are untouched by every change of A; no row of A carries B's tenant or the reverse.
        Assert.Equal(2L, b.Head("TIME_ZONE").Revision);
        Assert.All(new[] { "LIST_DEPENDENCY", "OPTION_AFFINITY", "FIELD_OPTION", "LIST_OPTION", "ORGANIZATION_DEFAULTS" }, k => Assert.Equal(1L, b.Head(k).Revision));
        Assert.Equal(0, b.BusinessCount($"SELECT count(*) FROM list_option_dependencies WHERE tenant_id = '{b.Org}';") + b.BusinessCount($"SELECT count(*) FROM option_geographic_affinities WHERE tenant_id = '{b.Org}';"));
        Assert.Equal(1, b.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE tenant_id = '{b.Org}';"));
    }

    [Fact]
    public async Task CrossTenantReferencesDependencyCyclesAndCanonicalCodeMutationAreRefused()
    {
        var a = await C14bCatalogue.NewAsync(fixture, "c14b-iso-refusals-a");
        var b = await C14bCatalogue.NewAsync(fixture, "c14b-iso-refusals-b");
        var bForm = await b.OptionFormAsync("Foreign", [], ["case_status"]);
        var bOption = (await b.OptionIdsAsync(bForm.FormId, "case_status"))["closed"];
        var (bList, bItems) = await OrganizationListAsync(b, "Foreign list", "x", "y");
        var (l1, i1) = await OrganizationListAsync(a, "Parent list", "a1", "a2");
        var (l2, i2) = await OrganizationListAsync(a, "Child list", "b1", "b2");
        var headsA = a.HeadRevisions();
        var headsB = b.HeadRevisions();

        // Another organization's field option is refused exactly like a nonexistent one; nothing moves in either organization.
        var foreign = await a.PutPoliciesAsync(a.S.Designer, "FIELD_OPTION", [(bOption, false)], headsA["FIELD_OPTION"]);
        var unknown = await a.PutPoliciesAsync(a.S.Designer, "FIELD_OPTION", [(Guid.CreateVersion7(), false)], headsA["FIELD_OPTION"]);
        Assert.False(foreign.IsSuccess, foreign.Body);
        Assert.Equal((unknown.Status, unknown.ErrorCode), (foreign.Status, foreign.ErrorCode));
        Assert.DoesNotContain(bForm.FormId.ToString("D"), foreign.Body, StringComparison.OrdinalIgnoreCase);
        // Another organization's list items cannot join a dependency association; a list cannot depend on itself.
        var crossTenant = await PutDependenciesAsync(a, l1, bList, (i1["a1"], bItems["x"]));
        Assert.True(crossTenant.Status is HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound, crossTenant.Body);
        var self = await PutDependenciesAsync(a, l1, l1, (i1["a1"], i1["a2"]));
        Assert.True(self.Status is HttpStatusCode.UnprocessableEntity, self.Body);
        Assert.Equal("DEPENDENCY_SCOPE_INVALID", self.ErrorCode);

        // A cycle across two of the organization's own maps is refused.
        Assert.True((await PutDependenciesAsync(a, l1, l2, (i1["a1"], i2["b1"]))).IsSuccess);
        var cycle = await PutDependenciesAsync(a, l2, l1, (i2["b1"], i1["a1"]));
        C14bCatalogue.AssertRefused(cycle, HttpStatusCode.UnprocessableEntity, "DEPENDENCY_CYCLE");
        // A cycle through a GLOBAL dependency (Canada → Ontario) is refused too (review m-12: global edges are part of the check).
        var countries = a.GlobalListId("countries");
        var provinces = a.GlobalListId("administrative_divisions_ca");
        var globalCycle = await PutDependenciesAsync(a, provinces, countries, (a.ListItemId(provinces, "ca_on"), a.ListItemId(countries, "ca")));
        C14bCatalogue.AssertRefused(globalCycle, HttpStatusCode.UnprocessableEntity, "DEPENDENCY_CYCLE");

        // Canonical codes are global facts: an affinity to a code that is not a country (Europe is a region) is refused; global rows never change.
        var globalAffinities = a.Business("SELECT md5(string_agg(row_to_json(x)::text, '|' ORDER BY x.option_geographic_affinity_id)) FROM option_geographic_affinities x WHERE tenant_id IS NULL;");
        var fakeCountry = await PutAffinitiesAsync(a, "TIME_ZONE", (a.TimeZoneId("Europe/Paris"), "EU", null, 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, fakeCountry.Status);
        Assert.Equal(globalAffinities, a.Business("SELECT md5(string_agg(row_to_json(x)::text, '|' ORDER BY x.option_geographic_affinity_id)) FROM option_geographic_affinities x WHERE tenant_id IS NULL;"));
        Assert.Equal("0", a.Business("SELECT count(*) FROM countries WHERE country_code = 'EU';"));

        // Only the one accepted dependency change moved A's heads; B's heads never moved.
        Assert.Equal(headsA["LIST_DEPENDENCY"] + 1, a.Head("LIST_DEPENDENCY").Revision);
        Assert.Equal(headsA["FIELD_OPTION"], a.Head("FIELD_OPTION").Revision);
        Assert.Equal(headsA["OPTION_AFFINITY"], a.Head("OPTION_AFFINITY").Revision);
        Assert.Equal(headsB, b.HeadRevisions());

        // A token of B's owner can never act on A (the delegated identity is not bound in A).
        var foreignOwner = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/catalog-options/TIME_ZONE/policies", TestIdentity.UserToken(b.S.Designer, a.S.OrganizationId),
            new { changes = new[] { new { entryId = a.TimeZoneId("America/Regina"), isOptionEnabled = false } }, reasonText = C14bCatalogue.ReasonText }, Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(a.Head("TIME_ZONE").Revision));
        Assert.True(foreignOwner.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, foreignOwner.Body);
        Assert.Equal(headsA["TIME_ZONE"], a.Head("TIME_ZONE").Revision);
    }
}
