using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (WP-0 §12, AC-C12-01/02/06/08/09/14/17): export authorization on the real stack. Prepared, NOT run: Stage B runs
/// only under an explicit release-testing authorization (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportAuthorizationTests(StageBFixture fixture)
{
    private async Task<(C12ExportHarness H, Guid Record)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return (new C12ExportHarness(s), await s.CreateAccusedAsync(s.Clerk));
    }

    [Fact]
    public async Task WithoutExportRecordsTheRequestIsRefusedAndAnUnavailableIntentIsRefused()
    {
        var (h, _) = await WorkspaceAsync("c12-auth-permission");
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var refused = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.Equal(403, (int)refused.Status);
        Assert.Equal("EXPORT_PERMISSION_REQUIRED", refused.ErrorCode);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_jobs WHERE tenant_id = '{s.OrganizationId:D}' AND authority_export_authorization_id IS NOT NULL;"));

        var intent = await h.SendAsync(HttpMethod.Post, "/api/v1/exports/preview", s.Clerk, session,
            new { exportIntent = "FullTenantAuthorized", exportFormat = "JsonArchive", scopeKind = "Form", formDefinitionId = s.AccusedFormId, documentsIncluded = false, relatedRecordsIncluded = false, presentationIanaTimeZoneId = "Etc/UTC" });
        Assert.Equal("EXPORT_INTENT_NOT_AVAILABLE", intent.ErrorCode);
    }

    [Fact]
    public async Task AnOrganizationOwnerWithoutReadGetsNothingAndAnExplicitListWithOneInaccessibleIdIsOneAnswer()
    {
        var (h, record) = await WorkspaceAsync("c12-auth-owner");
        var s = h.Scenario;
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk, s.Reader);
        var readerSession = await h.SessionAsync(s.Reader);
        var answers = new List<(int, string?)>();
        foreach (var ids in new[] { new[] { record }, new[] { Guid.CreateVersion7() } })
        {
            var refused = await h.SubmitAsync(s.Reader, readerSession, C12ExportHarness.Scope(Guid.Empty, records: ids));
            answers.Add(((int)refused.Status, refused.ErrorCode));
        }

        Assert.All(answers, a => Assert.Equal((404, "EXPORT_SCOPE_NOT_AVAILABLE"), a));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'EXPORT_REFUSED';") >= 2);
    }

    [Fact]
    public async Task APartialShareExportsExactlyTheSharedFieldsAndAnotherOrganizationsJobIsNotFound()
    {
        var (h, record) = await WorkspaceAsync("c12-auth-partial");
        var s = h.Scenario;
        var shared = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), new { useDevelopmentStepUp = true, recipientUserId = s.Reader.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys = new[] { "given_name" } });
        Assert.True(shared.IsSuccess, shared.Body);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader);
        var session = await h.SessionAsync(s.Reader);
        var preview = await h.SendAsync(HttpMethod.Post, "/api/v1/exports/preview", s.Reader, session,
            new { exportIntent = "AuthorizedProjection", exportFormat = "JsonArchive", scopeKind = "RecordList", formRecordIds = new[] { record }, documentsIncluded = false, relatedRecordsIncluded = false, presentationIanaTimeZoneId = "Etc/UTC" });
        Assert.True(preview.IsSuccess, preview.Body);
        var fields = preview.Root.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("fieldDefinitionId").GetGuid()).ToList();
        Assert.Equal([s.AccusedFields["given_name"]], fields);

        var job = await h.ReadyExportAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var other = new StageBScenario(fixture, "c12-auth-other-org");
        await other.BootstrapAsync();
        var foreign = await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", other.Clerk, null, null);
        Assert.Equal(404, (int)foreign.Status);
    }

    [Fact]
    public async Task SubmissionAndDownloadAuthorizationNeedStepUpAndExportDoesNotAdvanceTheAuthorizationRevision()
    {
        var (h, _) = await WorkspaceAsync("c12-auth-stepup");
        var s = h.Scenario;
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var gate = await s.WaitGateReadyAsync();
        var before = gate.GetProperty("authorization_revision").GetInt64();
        var session = await h.SessionAsync(s.Clerk);
        var noStepUp = await h.SendAsync(HttpMethod.Post, "/api/v1/exports", s.Clerk, session,
            new { exportIntent = "AuthorizedProjection", exportFormat = "JsonArchive", scopeKind = "Form", formDefinitionId = s.AccusedFormId, documentsIncluded = false, relatedRecordsIncluded = false, presentationIanaTimeZoneId = "Etc/UTC", useDevelopmentStepUp = false }, "c12-" + Guid.NewGuid().ToString("N"));
        Assert.Equal("STEP_UP_REQUIRED", noStepUp.ErrorCode);
        await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.Equal(before, (await s.WaitGateReadyAsync()).GetProperty("authorization_revision").GetInt64());
    }
}
