using System.Diagnostics;
using System.Globalization;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.7.3 "Budget", §11 "Performance"; AC-C14b-27; ADR-PB-009): measured p50/p95/p99 of catalogue-validating
/// requests on the security-test stack WITH verification enabled (one batched Authority head read plus the row digest per request): the
/// time-zone lookup (321 zones, organization ordering and availability), a dependent list lookup, an availability policy listing and a
/// validating record save with option fields (fence carried to the Authority commit). The organization holds a realistic policy set (half the
/// zones disabled, field-option and list-option restrictions). Numbers are written to the test output and to
/// <c>artifacts/perf/c14b-performance.txt</c> (git-ignored); the only assertions are the PB-09 objectives (record write p95 &lt; 2 s, dashboard card / lookup p95
/// &lt; 2 s), which are engineering objectives on a development machine, not product guarantees. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bPerformanceMeasurementTests(StageBFixture fixture)
{
    private const int Warmup = 3;
    private const int LookupSamples = 40;
    private const int SaveSamples = 20;

    private static string Line(string name, List<double> samples)
    {
        var sorted = samples.Order().ToList();
        double P(double q) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(q * sorted.Count) - 1)];
        return string.Create(CultureInfo.InvariantCulture, $"{name,-28} n={sorted.Count,4} p50={P(0.50),8:F1} p95={P(0.95),8:F1} p99={P(0.99),8:F1} max={sorted[^1],8:F1} ms");
    }

    private static double P95(List<double> samples)
    {
        var sorted = samples.Order().ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(0.95 * sorted.Count) - 1)];
    }

    private static async Task<List<double>> MeasureAsync(int count, Func<int, Task<HttpResult>> call)
    {
        for (var i = 0; i < Warmup; i++)
        {
            var warm = await call(-1 - i);
            Assert.True(warm.IsSuccess, warm.Body);
        }

        var samples = new List<double>();
        for (var i = 0; i < count; i++)
        {
            var timer = Stopwatch.StartNew();
            var result = await call(i);
            timer.Stop();
            Assert.True(result.IsSuccess, result.Body);
            samples.Add(timer.Elapsed.TotalMilliseconds);
        }

        return samples;
    }

    [Fact]
    [Trait("Category", "Benchmark")]
    public async Task CatalogueValidatingRequestsStayWithinThePb09ObjectivesWithVerificationEnabled()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-performance", workspace: true);
        var s = c.S;
        var zones = c.Business("SELECT string_agg(time_zone_catalog_id::text, ',' ORDER BY time_zone_sort_order) FROM time_zone_catalog WHERE is_time_zone_active AND iana_time_zone_id NOT IN ('America/Toronto');").Split(',').Select(Guid.Parse).ToList();
        await c.SetPoliciesAsync("TIME_ZONE", [.. zones.Where((_, i) => i % 2 == 0).Select(z => (z, false))]);
        await c.SetPoliciesAsync("FIELD_OPTION", ((await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"], false), ((await c.OptionIdsAsync(s.AddressFormId, "address_kind"))["work"], false));
        var provinces = c.GlobalListId("administrative_divisions_ca");
        await c.SetPoliciesAsync("LIST_OPTION", (c.ListItemId(provinces, "ca_yt"), false));
        var canada = c.ListItemId(c.GlobalListId("countries"), "ca");
        var record = await s.CreateAccusedAsync(s.Clerk);

        var lookups = await MeasureAsync(LookupSamples, _ => c.LookupAsync(s.Clerk, "catalog/time-zones"));
        var dependent = await MeasureAsync(LookupSamples, _ => c.LookupAsync(s.Clerk, $"lists/{provinces:D}/options?parentOptionId={canada:D}"));
        var policies = await MeasureAsync(LookupSamples, _ => c.GetPoliciesAsync(s.Designer, "TIME_ZONE"));
        var saves = await MeasureAsync(SaveSamples, async i =>
        {
            var revision = C14bCatalogue.Revision(await c.ViewAsync(s.Clerk, record));
            return await fixture.Api.PatchAsync($"/api/v1/form-records/{record:D}", s.Token(s.Clerk), new { expectedContentRevision = revision, values = new Dictionary<string, string> { ["given_name"] = "Perf " + i.ToString(CultureInfo.InvariantCulture), ["case_status"] = "open" } });
        });

        var report = new[]
        {
            "C14b AC-27 measurement (Development/Test security-test stack, verification enabled); commit " + fixture.CommitSha,
            Line("GET catalog/time-zones", lookups),
            Line("GET lists/{id}/options?parent", dependent),
            Line("GET policies TIME_ZONE", policies),
            Line("PATCH record (option fields)", saves),
        };
        foreach (var line in report)
        {
            C14bCatalogue.Note(line);
        }

        var artifacts = Path.Combine(EnterpriseForms.SecurityTests.Harness.ComposeStack.RepositoryRoot, "artifacts", "perf");
        Directory.CreateDirectory(artifacts);
        await File.WriteAllLinesAsync(Path.Combine(artifacts, "c14b-performance.txt"), report, TestContext.Current.CancellationToken);

        // PB-09 objectives (unverified engineering targets): dashboard card / lookup < 2 s, record write < 2 s at p95.
        // Only the PB-09 objectives are asserted; the numbers above are the recorded measurement (AC-C14b-27).
        static string Objective(string what, List<double> samples) =>
            $"AC-C14b-27 / ADR-PB-009: the p95 of {what} must stay below the 2000 ms PB-09 objective (an engineering target measured on the Development/Test stack with verification enabled, not a product guarantee); measured: {Line(what, samples)}";
        Assert.True(P95(lookups) < 2000, Objective("the time-zone lookup (dashboard card class)", lookups));
        Assert.True(P95(dependent) < 2000, Objective("the dependent list lookup (dashboard card class)", dependent));
        Assert.True(P95(policies) < 2000, Objective("the policy listing (dashboard card class)", policies));
        Assert.True(P95(saves) < 2000, Objective("a validating record save (record write)", saves));
    }
}
