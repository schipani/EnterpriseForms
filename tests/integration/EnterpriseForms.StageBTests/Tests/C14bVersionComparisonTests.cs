using System.Net;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.9, D9-9b; AC-C14b-16): the version comparison and the publish impact annotate the CURRENT organization
/// availability of the compared versions' options (aspect <c>OptionDisabledByOrganization</c>, value kind availability, cause
/// DISABLED_BY_ORGANIZATION; notices <c>OPTIONS_DISABLED_BY_ORGANIZATION</c> and <c>DEFAULT_OPTION_UNAVAILABLE</c>); published snapshots are
/// byte-identical before and after; callers without design permission get no comparison at all (so no annotation outside a projection); the
/// annotation disappears when the option is enabled again. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bVersionComparisonTests(StageBFixture fixture)
{
    private static List<JsonElement> Details(JsonElement comparison) =>
        comparison.GetProperty("changes").EnumerateArray().SelectMany(c => c.GetProperty("details").EnumerateArray()).Select(d => d.Clone()).ToList();

    private static List<string> NoticeCodes(HttpResult impact) =>
        impact.Root.GetProperty("notices").EnumerateArray().Select(n => n.GetProperty("code").GetString()!).ToList();

    [Fact]
    public async Task ComparisonAndPublishImpactAnnotateOptionsTheOrganizationDisabledWithoutChangingAnySnapshot()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-compare", workspace: true);
        var s = c.S;
        var h = new C14LocalizationHarness(s);
        var v1 = (await s.GetFormAsync(s.AccusedFormId)).GetProperty("summary").GetProperty("currentFormVersionId").GetGuid();
        // v2 changes an unrelated label (publishing an unchanged draft is refused with NO_DRAFT_CHANGES); case_status stays unchanged.
        await s.SaveDraftAsync(s.AccusedFormId, s.AccusedLayout().Replace("\"label\":\"Given name\"", "\"label\":\"Given name (v2)\"", StringComparison.Ordinal));
        var v2 = (await s.PublishAsync(s.AccusedFormId, "v2 for comparison")).GetProperty("formVersionId").GetGuid();
        var snapshots = c.Business($"SELECT md5(string_agg(form_version_id || ':' || layout_json::text, '|' ORDER BY form_version_id)) FROM form_versions WHERE form_definition_id = '{s.AccusedFormId:D}';");

        // Before any policy: no availability annotation.
        var plain = await h.CompareAsync(s.AccusedFormId, v1.ToString("D"), v2.ToString("D"));
        Assert.True(plain.IsSuccess, plain.Body);
        Assert.DoesNotContain(Details(plain.Root.GetProperty("comparison")), d => d.GetProperty("aspect").GetString() == "OptionDisabledByOrganization");
        var changeCount = plain.Root.GetProperty("comparison").GetProperty("changes").GetArrayLength();

        await c.SetPoliciesAsync("FIELD_OPTION", ((await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"], false));

        var annotated = await h.CompareAsync(s.AccusedFormId, v1.ToString("D"), v2.ToString("D"));
        Assert.True(annotated.IsSuccess, annotated.Body);
        var detail = Assert.Single(Details(annotated.Root.GetProperty("comparison")), d => d.GetProperty("aspect").GetString() == "OptionDisabledByOrganization");
        Assert.Equal("Closed", detail.GetProperty("subject").GetString());
        Assert.Contains("DISABLED_BY_ORGANIZATION", detail.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("vailab", detail.GetProperty("valueKind").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(annotated.Root.GetProperty("comparison").GetProperty("changes").GetArrayLength() <= changeCount + 1, "an unchanged element gets at most one annotation entry");

        // Publish impact of the draft: the options the organization disabled are noticed; a default that is not available is noticed.
        var revision = await s.SaveDraftAsync(s.AccusedFormId, s.AccusedLayout());
        var impact = await h.ImpactAsync(s.AccusedFormId, revision);
        Assert.True(impact.IsSuccess, impact.Body);
        Assert.Contains("OPTIONS_DISABLED_BY_ORGANIZATION", NoticeCodes(impact));
        var withDefault = s.AccusedLayout().Replace("\"label\":\"Case status\",\"required\":false", "\"label\":\"Case status\",\"required\":false,\"defaultOptionKeys\":[\"closed\"]", StringComparison.Ordinal);
        Assert.NotEqual(s.AccusedLayout(), withDefault);
        var defaultRevision = await s.SaveDraftAsync(s.AccusedFormId, withDefault);
        var defaultImpact = await h.ImpactAsync(s.AccusedFormId, defaultRevision);
        Assert.True(defaultImpact.IsSuccess, defaultImpact.Body);
        Assert.Contains("DEFAULT_OPTION_UNAVAILABLE", NoticeCodes(defaultImpact));

        // A caller without design permission gets no comparison at all, hence no annotation outside a projection.
        Assert.Contains((await h.CompareAsync(s.AccusedFormId, v1.ToString("D"), v2.ToString("D"), s.Clerk)).Status, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
        Assert.Contains((await h.ImpactAsync(s.AccusedFormId, defaultRevision, s.Clerk)).Status, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });

        // Snapshots are unchanged by the policy and by the annotations; enabling the option again removes the annotation.
        Assert.Equal(snapshots, c.Business($"SELECT md5(string_agg(form_version_id || ':' || layout_json::text, '|' ORDER BY form_version_id)) FROM form_versions WHERE form_definition_id = '{s.AccusedFormId:D}';"));
        await c.SetPoliciesAsync("FIELD_OPTION", ((await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"], true));
        var cleared = await h.CompareAsync(s.AccusedFormId, v1.ToString("D"), v2.ToString("D"));
        Assert.DoesNotContain(Details(cleared.Root.GetProperty("comparison")), d => d.GetProperty("aspect").GetString() == "OptionDisabledByOrganization");
    }
}
