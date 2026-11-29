using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Phase C12 focused Stage B harness (WP-0 §12): export calls on the real stack. Exports need a browser session; the harness registers an
/// Authority session for the identity and names it with <c>X-Testing-Session-Digest</c> (honoured in the Testing environment only).
/// Prepared, not run: Stage B runs only under an explicit release-testing authorization (C-131).
/// </summary>
public sealed class C12ExportHarness(StageBScenario s) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http = new() { BaseAddress = new Uri(StageBFixture.ApiBaseAddress), Timeout = TimeSpan.FromMinutes(5) };

    public StageBScenario Scenario { get; } = s;

    public StageBFixture Fixture => Scenario.Fixture;

    /// <summary>A new Authority browser session of the user (its digest).</summary>
    public async Task<string> SessionAsync(TestUser user)
    {
        var digest = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var created = await Fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/sessions", TestIdentity.WorkloadToken(), new { organization_id = Scenario.OrganizationId, session_digest_base64 = digest, absolute_expires_on = DateTimeOffset.UtcNow.AddHours(2) }, Scenario.Token(user));
        Assert.True(created.IsSuccess, created.Body);
        return digest;
    }

    /// <summary>Grants <c>record_exporter</c> on a form (a Security Administrator, step-up; never a self-grant).</summary>
    public async Task GrantExporterAsync(Guid formDefinitionId, params TestUser[] users)
    {
        var granted = await Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formDefinitionId:D}/record-exporters", Scenario.Token(Scenario.Administrator),
            new { grantUserIds = users.Select(u => u.AuthorityUserId).ToArray(), revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.True(granted.IsSuccess, granted.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
    }

    public async Task<HttpResult> SendAsync(HttpMethod method, string path, TestUser user, string? session, object? body, string? idempotencyKey = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Scenario.Token(user));
        if (session is not null)
        {
            request.Headers.Add("X-Testing-Session-Digest", session);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }

        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonDocument? document = null;
        try
        {
            document = text.Length > 0 ? JsonDocument.Parse(text) : null;
        }
        catch (JsonException)
        {
        }

        return new HttpResult(response.StatusCode, text, document);
    }

    public static object Scope(Guid formDefinitionId, string format = "JsonArchive", bool documents = false, bool related = false, IReadOnlyList<Guid>? fields = null, IReadOnlyList<Guid>? records = null) => records is null
        ? new { exportIntent = "AuthorizedProjection", exportFormat = format, scopeKind = "Form", formDefinitionId, formRecordIds = (Guid[]?)null, documentsIncluded = documents, relatedRecordsIncluded = related, selectedFieldDefinitionIds = fields, presentationIanaTimeZoneId = "America/Toronto", useDevelopmentStepUp = true }
        : new { exportIntent = "AuthorizedProjection", exportFormat = format, scopeKind = "RecordList", formDefinitionId = (Guid?)null, formRecordIds = records, documentsIncluded = documents, relatedRecordsIncluded = related, selectedFieldDefinitionIds = fields, presentationIanaTimeZoneId = "America/Toronto", useDevelopmentStepUp = true };

    public Task<HttpResult> SubmitAsync(TestUser user, string session, object scope, string? key = null) =>
        SendAsync(HttpMethod.Post, "/api/v1/exports", user, session, scope, key ?? "c12-" + Guid.NewGuid().ToString("N"));

    public Task<HttpResult> AdvanceAsync(TestUser user, string session, Guid job, bool resume = false) =>
        SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/advance", user, session, new { resumeInThisSession = resume, useDevelopmentStepUp = resume });

    /// <summary>Advances until Ready or a terminal state (the app-shell runner's loop, without back-off); returns the last response.</summary>
    public async Task<HttpResult> RunAsync(TestUser user, string session, Guid job, int maximumSteps = 200)
    {
        HttpResult last = await SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", user, session, null);
        for (var i = 0; i < maximumSteps; i++)
        {
            var state = last.IsSuccess ? last.Root.GetProperty("exportJobState").GetString() : null;
            if (state is null or "Ready" or "Cancelled" or "Failed" or "Invalidated" or "Expired")
            {
                return last;
            }

            last = await AdvanceAsync(user, session, job);
        }

        return last;
    }

    public async Task<Guid> ReadyExportAsync(TestUser user, string session, object scope)
    {
        var submitted = await SubmitAsync(user, session, scope);
        Assert.True(submitted.IsSuccess, submitted.Body);
        var job = submitted.Root.GetProperty("exportJobId").GetGuid();
        var ran = await RunAsync(user, session, job);
        Assert.Equal("Ready", ran.Root.GetProperty("exportJobState").GetString());
        return job;
    }

    public async Task<Guid> AuthorizeDownloadAsync(TestUser user, string session, Guid job)
    {
        var authorized = await SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", user, session, new { useDevelopmentStepUp = true });
        Assert.True(authorized.IsSuccess, authorized.Body);
        return authorized.Root.GetProperty("downloadAuthorizationId").GetGuid();
    }

    /// <summary>The raw download (status and bytes; a stream aborted by a re-check surfaces as an exception or a short body).</summary>
    public async Task<(int Status, byte[] Bytes, string? Error)> DownloadAsync(TestUser user, string session, Guid job, Guid downloadAuthorization)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/exports/{job:D}/content?downloadAuthorizationId={downloadAuthorization:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Scenario.Token(user));
        request.Headers.Add("X-Testing-Session-Digest", session);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            return ((int)response.StatusCode, bytes, null);
        }
        catch (HttpRequestException ex)
        {
            return (-1, [], ex.Message);
        }
    }

    public int BusinessCount(string sql) => int.Parse(Fixture.Stack.AttackerSql(sql).Trim(), CultureInfo.InvariantCulture);

    public string BusinessScalar(string sql) => Fixture.Stack.AttackerSql(sql).Trim();

    public static string? Code(HttpResult result) => result.ErrorCode;

    public void Dispose() => http.Dispose();
}
