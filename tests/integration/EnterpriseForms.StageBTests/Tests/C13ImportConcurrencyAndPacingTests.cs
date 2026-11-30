using System.Diagnostics;
using System.Globalization;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §3.6 "Lease and concurrency", §3.14 "Pacing"; AC-C13-06, -17): one server lease per job shared by two
/// tabs of one session on the two real API instances (<c>api</c> 5180 and <c>api-secondary</c> 5181), a second sign-in that cannot take the
/// job over, independent concurrent jobs, and the organization's pacing of 5 records per second with a burst of one 25-item batch, measured
/// from the Authority's own first-content commit timestamps across concurrent jobs, while another organization is not slowed by it.
/// Legitimate concurrency must never raise an integrity incident. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportConcurrencyAndPacingTests(StageBFixture fixture)
{
    private async Task<(C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (h, await h.SessionAsync(s.Clerk));
    }

    [Fact]
    public async Task TwoTabsOnTwoApiInstancesShareOneLeaseAndASecondSignInCannotTakeTheJobOver()
    {
        var (h, session) = await WorkspaceAsync("c13-concurrency-lease");
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(40, "Lease"), C13ImportHarness.AccusedCsvMapping());

        // Both tabs of the importer's session advance at the same moment, one on each API instance; one lease admits one step at a time.
        var inProgress = 0;
        var refusals = new List<string>();
        for (var i = 0; i < 200 && !C13ImportHarness.TerminalStates.Contains(h.State(job)); i++)
        {
            var pair = await Task.WhenAll(h.AdvanceAsync(s.Clerk, session, job), h.AdvanceSecondaryAsync(s.Clerk, session, job));
            inProgress += pair.Count(r => r.ErrorCode == "IMPORT_STEP_IN_PROGRESS");
            refusals.AddRange(pair.Where(r => !r.IsSuccess && r.ErrorCode is not ("IMPORT_STEP_IN_PROGRESS" or "AUTHORITY_NOT_READY")).Select(r => r.ErrorCode ?? r.Status.ToString()));
            if (i == 0)
            {
                // A second sign-in of the same user (another browser) cannot advance the job bound to the first session: it pauses, retryably,
                // and nothing is registered or committed under it.
                var registered = h.AuthorityRegistered(job);
                var second = await h.SessionAsync(s.Clerk);
                HttpResult taken;
                var until = DateTimeOffset.UtcNow.AddSeconds(60);
                do
                {
                    taken = await h.AdvanceSecondaryAsync(s.Clerk, second, job);
                    if (taken.ErrorCode == "IMPORT_STEP_IN_PROGRESS")
                    {
                        await Task.Delay(500, TestContext.Current.CancellationToken);
                    }
                }
                while (taken.ErrorCode == "IMPORT_STEP_IN_PROGRESS" && DateTimeOffset.UtcNow < until);
                Assert.Equal("IMPORT_RESUME_REQUIRED", taken.ErrorCode);
                Assert.Equal(registered, h.AuthorityRegistered(job));
            }

            var wait = pair.Where(r => r.IsSuccess).Select(C13ImportHarness.RetryAfter).DefaultIfEmpty(0).Max();
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(wait, 250, 10_000)), TestContext.Current.CancellationToken);
        }

        C13ImportHarness.Note($"two tabs on two instances: {inProgress} IMPORT_STEP_IN_PROGRESS answers; other refusals: {string.Join(",", refusals)}");
        Assert.True(inProgress >= 1, "two simultaneous steps of one job never met the lease");
        Assert.Empty(refusals);
        Assert.Equal("Completed", h.State(job));
        Assert.Equal(40, h.AuthorityRegistered(job));
        Assert.Equal(40, h.AuthorityCommitted(job));
        Assert.Equal(40, h.AccusedRecordCount());
        Assert.InRange(h.LargestRegistrationBatch(), 1, 25);
        Assert.Equal(0, h.ImportIncidents());

        // The open-job limit holds under the same lease table: three open jobs per user, the fourth is refused.
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await h.CreateAsync(s.Clerk, session, s.AccusedFormId)).IsSuccess);
        }

        Assert.Equal(429, (int)(await h.CreateAsync(s.Clerk, session, s.AccusedFormId)).Status);
        Assert.Equal(429, (int)(await h.SendSecondaryAsync(HttpMethod.Post, "/api/v1/imports", s.Clerk, session, new { targetFormDefinitionId = s.AccusedFormId }, "c13-" + Guid.NewGuid().ToString("N"))).Status);
    }

    [Fact]
    public async Task PacingHoldsAcrossConcurrentJobsOfOneOrganizationAndDoesNotSlowAnotherOrganization()
    {
        var (a, sessionA) = await WorkspaceAsync("c13-pacing-a");
        using var _ = a;
        var (b, sessionB) = await WorkspaceAsync("c13-pacing-b");
        using var __ = b;
        var first = await a.ApprovedAsync(a.Scenario.Clerk, sessionA, a.Scenario.AccusedFormId, C13ImportHarness.Rows(40, "PaceOne"), C13ImportHarness.AccusedCsvMapping());
        var second = await a.ApprovedAsync(a.Scenario.Clerk, sessionA, a.Scenario.AccusedFormId, C13ImportHarness.Rows(40, "PaceTwo"), C13ImportHarness.AccusedCsvMapping());
        var other = await b.ApprovedAsync(b.Scenario.Clerk, sessionB, b.Scenario.AccusedFormId, C13ImportHarness.Rows(10, "Other"), C13ImportHarness.AccusedCsvMapping());

        async Task<(HttpResult Result, TimeSpan Elapsed)> Timed(Func<Task<HttpResult>> run)
        {
            var clock = Stopwatch.StartNew();
            var result = await run();
            return (result, clock.Elapsed);
        }

        var runs = await Task.WhenAll(
            Timed(() => a.RunAsync(a.Scenario.Clerk, sessionA, first, maximumSteps: 600)),
            Timed(() => a.RunAsync(a.Scenario.Clerk, sessionA, second, maximumSteps: 600)),
            Timed(() => b.RunAsync(b.Scenario.Clerk, sessionB, other, maximumSteps: 600)));
        Assert.All(runs, r => Assert.Equal("Completed", r.Result.Root.GetProperty("importJobState").GetString()));
        Assert.Equal(80, a.AccusedRecordCount());
        Assert.Equal(10, b.AccusedRecordCount());

        // The Authority's own first-content commit instants of both jobs of organization A: over any window of t seconds at most 5·t + 25.
        var instants = a.Authority($"SELECT string_agg(to_char(extract(epoch FROM i.first_content_committed_on), 'FM9999999999.999999'), ',' ORDER BY i.first_content_committed_on) FROM import_authorization_items i JOIN import_authorizations z ON z.import_authorization_id = i.import_authorization_id WHERE z.organization_id = '{a.Scenario.OrganizationId:D}' AND i.first_content_committed_on IS NOT NULL;")
            .Split(',').Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(80, instants.Count);
        var worst = double.MinValue;
        for (var i = 0; i < instants.Count; i++)
        {
            for (var j = i; j < instants.Count; j++)
            {
                worst = Math.Max(worst, (j - i + 1) - (5 * (instants[j] - instants[i])));
            }
        }

        var span = instants[^1] - instants[0];
        C13ImportHarness.Note($"pacing: 80 records of two concurrent jobs over {span:F2} s; worst window excess over 5·t = {worst:F2} (allowed 25); organization B: {runs[2].Elapsed.TotalSeconds:F1} s for 10 records; A jobs {runs[0].Elapsed.TotalSeconds:F1} s and {runs[1].Elapsed.TotalSeconds:F1} s");
        Assert.True(worst <= 25, $"organization A committed {worst:F2} records more than 5·t in some window (documented burst 25)");
        Assert.True(span >= (80 - 25) / 5.0 - 0.5, $"80 records committed in {span:F2} s, faster than 5/s after one burst");

        // Organization B, within its own burst, is not held behind A's budget: it finishes before either A job.
        Assert.True(runs[2].Elapsed < runs[0].Elapsed && runs[2].Elapsed < runs[1].Elapsed, "the other organization was slowed by organization A's pacing");

        // Independent jobs: disjoint items and records, each job's own evidence, no false integrity incident in either organization.
        Assert.Equal(40, a.AuthorityCommitted(first));
        Assert.Equal(40, a.AuthorityCommitted(second));
        Assert.Empty(a.DerivedRecordIds(first).Intersect(a.DerivedRecordIds(second)));
        Assert.Equal(0, a.ImportIncidents());
        Assert.Equal(0, b.ImportIncidents());
    }
}
