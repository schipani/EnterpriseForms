using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Phase C13 focused Stage B harness (WP-0 §12): import calls on the real stack. Imports need a browser session; the harness reuses the C12
/// session registration (<c>X-Testing-Session-Digest</c>, Testing environment only). Stage B runs only under an explicit release-testing
/// authorization (C-131); these classes are prepared, not yet executed.
/// </summary>
public sealed class C13ImportHarness(StageBScenario s) : IDisposable
{
    private readonly HttpClient http = new() { BaseAddress = new Uri(StageBFixture.ApiBaseAddress), Timeout = TimeSpan.FromMinutes(5) };

    public C12ExportHarness Exports { get; } = new(s);

    public StageBScenario Scenario { get; } = s;

    public StageBFixture Fixture => Scenario.Fixture;

    public Task<string> SessionAsync(TestUser user) => Exports.SessionAsync(user);

    public Task<HttpResult> SendAsync(HttpMethod method, string path, TestUser user, string? session, object? body, string? idempotencyKey = null, string? ifMatch = null) =>
        Exports.SendAsync(method, path, user, session, body, idempotencyKey, ifMatch);

    public int BusinessCount(string sql) => Exports.BusinessCount(sql);

    public string BusinessScalar(string sql) => Exports.BusinessScalar(sql);

    public string HostileSql(string sql, params string[] tables) => Exports.HostileSql(sql, tables);

    /// <summary>Grants the form's record import permission (a Security Administrator, step-up; never a self-grant).</summary>
    public async Task GrantImporterAsync(Guid formDefinitionId, params TestUser[] users)
    {
        var granted = await Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formDefinitionId:D}/record-importers", Scenario.Token(Scenario.Administrator),
            new { grantUserIds = users.Select(u => u.AuthorityUserId).ToArray(), revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.True(granted.IsSuccess, granted.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
    }

    public async Task RevokeImporterAsync(Guid formDefinitionId, params TestUser[] users)
    {
        var revoked = await Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formDefinitionId:D}/record-importers", Scenario.Token(Scenario.Administrator),
            new { grantUserIds = Array.Empty<Guid>(), revokeUserIds = users.Select(u => u.AuthorityUserId).ToArray(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.True(revoked.IsSuccess, revoked.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
    }

    public Task<HttpResult> CreateAsync(TestUser user, string session, Guid formDefinitionId, string? key = null) =>
        SendAsync(HttpMethod.Post, "/api/v1/imports", user, session, new { targetFormDefinitionId = formDefinitionId }, key ?? "c13-" + Guid.NewGuid().ToString("N"));

    /// <summary>Uploads the source in 4 MiB chunks (raw bodies) and completes it.</summary>
    public async Task<HttpResult> UploadAsync(TestUser user, string session, Guid job, byte[] source)
    {
        var chunks = 0;
        for (var offset = 0; offset < source.Length; offset += 4 * 1024 * 1024)
        {
            chunks++;
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/imports/{job:D}/source/chunks/{chunks}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Scenario.Token(user));
            request.Headers.Add("X-Testing-Session-Digest", session);
            request.Content = new ByteArrayContent(source, offset, Math.Min(4 * 1024 * 1024, source.Length - offset));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var response = await http.SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        return await SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/source/complete", user, session, new { chunkCount = chunks, sourceBytes = source.LongLength });
    }

    public async Task<string> ETagAsync(TestUser user, string session, Guid job)
    {
        var current = await SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", user, session, null);
        Assert.True(current.IsSuccess, current.Body);
        return current.Root.GetProperty("eTag").GetString()!;
    }

    public async Task<HttpResult> MapAsync(TestUser user, string session, Guid job, object mapping) =>
        await SendAsync(HttpMethod.Put, $"/api/v1/imports/{job:D}/mapping", user, session, mapping, ifMatch: await ETagAsync(user, session, job));

    public Task<HttpResult> DryRunAsync(TestUser user, string session, Guid job) => SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/dry-run", user, session, new { });

    public async Task<HttpResult> ApproveAsync(TestUser user, string session, Guid job, bool stepUp = true) =>
        await SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/approve", user, session, new { useDevelopmentStepUp = stepUp }, ifMatch: await ETagAsync(user, session, job));

    public Task<HttpResult> RebindAsync(TestUser user, string session, Guid job) => SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/rebind", user, session, new { useDevelopmentStepUp = true });

    public Task<HttpResult> AdvanceAsync(TestUser user, string session, Guid job) => SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/advance", user, session, new { });

    public Task<HttpResult> CancelAsync(TestUser user, string session, Guid job) => SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/cancel", user, session, new { });

    public string State(Guid job) => BusinessScalar($"SELECT import_job_state FROM import_jobs WHERE import_job_id = '{job:D}';");

    /// <summary>Advances until terminal (the runner's loop, with a short wait while the Worker scans documents); returns the last job response.</summary>
    public async Task<HttpResult> RunAsync(TestUser user, string session, Guid job, int maximumSteps = 300)
    {
        var last = await SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", user, session, null);
        for (var i = 0; i < maximumSteps; i++)
        {
            var state = last.IsSuccess ? last.Root.GetProperty("importJobState").GetString() : null;
            if (state is null or "Completed" or "PartiallyCompleted" or "Failed" or "Cancelled" or "Quarantined" or "Stale")
            {
                return last;
            }

            var advanced = await AdvanceAsync(user, session, job);
            last = advanced.IsSuccess ? advanced : await SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", user, session, null);
            if (!advanced.IsSuccess && advanced.ErrorCode is not ("IMPORT_STEP_IN_PROGRESS" or "STORAGE_UNAVAILABLE" or "AUTHORITY_UNAVAILABLE" or "AUTHORITY_NOT_READY"))
            {
                return advanced;
            }

            // A step the organization's pacing budget held back did nothing and says when the next one can register (second AI review B6).
            var wait = advanced.IsSuccess && advanced.Root.TryGetProperty("retryAfterMilliseconds", out var hint) && hint.ValueKind == System.Text.Json.JsonValueKind.Number ? hint.GetInt32() : 0;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(wait, 250, 10_000)));
        }

        return last;
    }

    /// <summary>Creates, uploads, maps and dry-runs; returns the job id and the dry-run response.</summary>
    public async Task<(Guid Job, HttpResult DryRun)> PreparedAsync(TestUser user, string session, Guid formDefinitionId, byte[] source, object mapping)
    {
        var created = await CreateAsync(user, session, formDefinitionId);
        Assert.True(created.IsSuccess, created.Body);
        var job = created.Root.GetProperty("importJobId").GetGuid();
        var uploaded = await UploadAsync(user, session, job, source);
        Assert.True(uploaded.IsSuccess, uploaded.Body);
        var mapped = await MapAsync(user, session, job, mapping);
        Assert.True(mapped.IsSuccess, mapped.Body);
        return (job, await DryRunAsync(user, session, job));
    }

    /// <summary>Prepared, approved and run to the end; asserts the expected terminal state.</summary>
    public async Task<Guid> ImportedAsync(TestUser user, string session, Guid formDefinitionId, byte[] source, object mapping, string expected = "Completed")
    {
        var (job, dryRun) = await PreparedAsync(user, session, formDefinitionId, source, mapping);
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        var approved = await ApproveAsync(user, session, job);
        Assert.True(approved.IsSuccess, approved.Body);
        var ran = await RunAsync(user, session, job);
        Assert.Equal(expected, ran.Root.GetProperty("importJobState").GetString());
        return job;
    }

    public async Task<(int Status, string? CacheControl, string? Disposition, byte[] Bytes)> ReportAsync(TestUser user, string session, Guid job, string kind)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/imports/{job:D}/reports/{kind}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Scenario.Token(user));
        request.Headers.Add("X-Testing-Session-Digest", session);
        using var response = await http.SendAsync(request);
        return ((int)response.StatusCode, response.Headers.CacheControl?.ToString(), response.Content.Headers.ContentDisposition?.ToString(), await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>The Accused CSV: given_name, family_name, date_of_birth, case_status, plus an ignored column.</summary>
    public static byte[] AccusedCsv(params (string Given, string Family, string Status)[] rows) =>
        Encoding.UTF8.GetBytes(string.Join("\r\n", new[] { "given_name,family_name,date_of_birth,case_status,source_key" }
            .Concat(rows.Select((r, i) => $"{r.Given},{r.Family},1990-01-0{(i % 9) + 1},{r.Status},K{i + 1}"))) + "\r\n");

    public static object AccusedCsvMapping(bool duplicates = false, string owner = "User", Guid? team = null) => new
    {
        columns = new object[]
        {
            new { columnIndex = 0, target = "Field", fieldKey = "given_name" },
            new { columnIndex = 1, target = "Field", fieldKey = "family_name" },
            new { columnIndex = 2, target = "Field", fieldKey = "date_of_birth" },
            new { columnIndex = 3, target = "Field", fieldKey = "case_status" },
            new { columnIndex = 4, target = duplicates ? "SourceRecordKey" : "DoNotImport", fieldKey = (string?)null },
        },
        excludedSourceKeys = (string[]?)null,
        excludeFieldsNotInTargetVersion = false,
        presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "America/Toronto" },
        ownerSubjectKind = owner,
        ownerTeamId = team,
        duplicateDetection = duplicates,
    };

    public static object KeyMapping(string[]? excluded = null, bool excludeNotInVersion = false) => new
    {
        columns = (object[]?)null,
        excludedSourceKeys = excluded,
        excludeFieldsNotInTargetVersion = excludeNotInVersion,
        presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
        ownerSubjectKind = "User",
        ownerTeamId = (Guid?)null,
        duplicateDetection = false,
    };

    /// <summary>Designer deactivation of one option of an Option field (the option keeps its id; existing values keep it).</summary>
    public async Task DeactivateOptionAsync(Guid formId, string fieldKey, string optionKey)
    {
        var detail = await Scenario.GetFormAsync(formId);
        var field = detail.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("fieldKey").GetString() == fieldKey);
        var option = field.GetProperty("options").EnumerateArray().Single(o => o.GetProperty("optionKey").GetString() == optionKey);
        var changed = await Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formId:D}/fields/{field.GetProperty("fieldDefinitionId").GetGuid():D}/options", Scenario.Token(Scenario.Designer),
            new { changes = new object[] { new { fieldOptionId = option.GetProperty("fieldOptionId").GetGuid(), optionKey, optionDisplayText = optionKey, optionSortOrder = 1, isActive = false } } }, null);
        Assert.True(changed.IsSuccess, changed.Body);
    }

    /// <summary>A record count of the organization's Accused form (business rows; a hint only, used to prove that nothing was written).</summary>
    public int AccusedRecordCount() => BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{Scenario.OrganizationId:D}' AND form_definition_id = '{Scenario.AccusedFormId:D}';");

    public static JsonElement Parse(byte[] utf8) => JsonDocument.Parse(utf8).RootElement.Clone();

    public void Dispose()
    {
        http.Dispose();
        Exports.Dispose();
    }
}
