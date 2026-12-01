using System.Net;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// C-226 (C13 residual R10) focused Stage B: the revocation reason recorded in the Authority journal (<c>ImportAuthorizationRevoked</c>)
/// and in <c>import_authorizations</c> is a fixed code-path reason that a hostile BusinessDb cannot choose. On the real stack: the Authority
/// refuses every reason not permitted for the revoker and revokes nothing; a hostile rewrite of the job's business-held expiry makes the
/// sweeper's expiry path revoke early, and the Authority records the neutral <c>STOPPED</c> (its own expiry has not passed); a hostile
/// state reason on an ended job never reaches the Authority (the sweeper sends <c>STOPPED</c>). The journal entry carries the
/// Authority-held approved, registered and first-committed counts. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportRevocationReasonTests(StageBFixture fixture)
{
    private static readonly TimeSpan SweepTimeout = TimeSpan.FromMinutes(4);

    private async Task<(StageBScenario S, C13ImportHarness H, string Session)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        return (s, h, await h.SessionAsync(s.Clerk));
    }

    private static string RevokedReason(C13ImportHarness h, Guid job) =>
        h.Authority($"SELECT coalesce(authorization_revocation_reason_code, '') FROM import_authorizations WHERE import_job_id = '{job:D}';");

    private static string RevokedBy(C13ImportHarness h, Guid job) =>
        h.Authority($"SELECT coalesce(authorization_revoked_by_name, '') FROM import_authorizations WHERE import_job_id = '{job:D}';");

    private static string RevokedJournalBody(C13ImportHarness h, Guid job) =>
        h.Authority($"SELECT coalesce(string_agg(journal_event_body_json, '|'), '') FROM security_journal_entries WHERE journal_event_kind = 'ImportAuthorizationRevoked' AND journal_event_body_json LIKE '%{job:D}%';");

    [Fact]
    public async Task AReasonNotPermittedForTheRevokerIsRefusedAndRevokesNothing()
    {
        var (s, h, session) = await WorkspaceAsync("c13-r10-allowlist");
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2), C13ImportHarness.AccusedCsvMapping());

        // The workload (the sweeper's credential, no user assertion) may send only EXPIRED or STOPPED.
        foreach (var forged in new[] { "CANCELLED", "COMPLETED", "APPROVAL_NOT_BOUND", "IMPORT_FORM_VERSION_CHANGED", "SECURITY_REVIEW_PASSED" })
        {
            var refused = await fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/import-authorizations/revoke", TestIdentity.WorkloadToken(),
                new { organization_id = s.OrganizationId, import_job_id = job, reason_code = forged }, null);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        }

        // The requester (user assertion) may send only CANCELLED, COMPLETED, APPROVAL_NOT_BOUND or STOPPED.
        foreach (var forged in new[] { "EXPIRED", "WITHDRAWN" })
        {
            var refused = await fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/import-authorizations/revoke", TestIdentity.WorkloadToken(),
                new { organization_id = s.OrganizationId, import_job_id = job, reason_code = forged }, s.Token(s.Clerk));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        }

        Assert.Equal(string.Empty, RevokedReason(h, job));
        Assert.Equal(string.Empty, RevokedJournalBody(h, job));

        // The importer's own cancel is recorded as CANCELLED by the requester, with the Authority-held counts.
        var cancelled = await h.CancelAsync(s.Clerk, session, job);
        Assert.True(cancelled.IsSuccess, cancelled.Body);
        Assert.Equal(("CANCELLED", "Requester"), (RevokedReason(h, job), RevokedBy(h, job)));
        var body = RevokedJournalBody(h, job);
        Assert.Contains("\"revocation_reason\":\"CANCELLED\"", body, StringComparison.Ordinal);
        Assert.Contains("\"approved_item_count\":2", body, StringComparison.Ordinal);
        Assert.Contains("\"registered_item_count\":0", body, StringComparison.Ordinal);
        Assert.Contains("\"first_content_committed_item_count\":0", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHostileExpiryRewriteIsRecordedAsStoppedNotExpired()
    {
        var (s, h, session) = await WorkspaceAsync("c13-r10-expiry");
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2), C13ImportHarness.AccusedCsvMapping());

        // A hostile BusinessDb moves the job's business-held expiry into the past; the Authority-held expiry is about 24 hours away.
        h.HostileSql($"UPDATE import_jobs SET expires_on = now() - interval '1 minute' WHERE import_job_id = '{job:D}';", "import_jobs");
        await C13ImportHarness.WaitSweeperAsync(() => RevokedReason(h, job).Length > 0, SweepTimeout, "revoke the job whose expiry was rewritten");

        Assert.Equal(("STOPPED", "BusinessWorkload"), (RevokedReason(h, job), RevokedBy(h, job)));
        var body = RevokedJournalBody(h, job);
        Assert.Contains("\"revocation_reason\":\"STOPPED\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("EXPIRED", body, StringComparison.Ordinal);
        Assert.Contains("\"approved_item_count\":2", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHostileStateReasonOnAnEndedJobNeverReachesTheAuthority()
    {
        var (s, h, session) = await WorkspaceAsync("c13-r10-state-reason");
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(2), C13ImportHarness.AccusedCsvMapping());

        // The Worker is stopped while a hostile BusinessDb ends the job with forged reasons claiming the importer cancelled it and that it
        // completed; its Authority authorization is still live.
        var startWorker = h.StopWorker();
        try
        {
            h.HostileSql($"UPDATE import_jobs SET import_job_state = 'Failed', state_reason_code = 'CANCELLED', last_error_code = 'COMPLETED', terminal_on = now() WHERE import_job_id = '{job:D}';", "import_jobs");
            Assert.Equal(string.Empty, RevokedReason(h, job));
        }
        finally
        {
            startWorker();
        }

        await C13ImportHarness.WaitSweeperAsync(() => RevokedReason(h, job).Length > 0, SweepTimeout, "revoke the ended job");
        Assert.Equal(("STOPPED", "BusinessWorkload"), (RevokedReason(h, job), RevokedBy(h, job)));
        var body = RevokedJournalBody(h, job);
        Assert.Contains("\"revocation_reason\":\"STOPPED\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("CANCELLED", body, StringComparison.Ordinal);
        Assert.DoesNotContain("COMPLETED", body, StringComparison.Ordinal);
    }
}
