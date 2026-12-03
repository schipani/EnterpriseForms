using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Phase C12 focused Stage B harness (WP-0 §12): export calls on the real stack. Exports need a browser session; the harness registers an
/// Authority session for the identity and names it with <c>X-Testing-Session-Digest</c> (honoured in the Testing environment only).
/// Stage B runs only under an explicit release-testing authorization (C-131; executed under C-211).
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

    public int BusinessCount(string sql) => int.Parse(Fixture.Stack.AttackerSqlStdin(sql).Trim(), CultureInfo.InvariantCulture);

    public string BusinessScalar(string sql) => Fixture.Stack.AttackerSqlStdin(sql).Trim();

    public static string? Code(HttpResult result) => result.ErrorCode;

    // ---- focused Stage B (C-211) helpers ----

    /// <summary>The business and Authority runtime database roles the stack actually uses (infrastructure/docker/.env).</summary>
    public static string BusinessRuntimeRole => StackSetting("BUSINESS_RUNTIME_USER");

    public static string AuthorityRuntimeRole => StackSetting("AUTHORITY_RUNTIME_USER");

    public string State(Guid job) => BusinessScalar($"SELECT export_job_state FROM export_jobs WHERE export_job_id = '{job:D}';");

    /// <summary>
    /// A hostile BusinessDb administrator's write (the attacker container): the user triggers of the named tables are disabled around the
    /// statement, as a DBA can, so the write lands and the test proves the Authority-side checks, not the business trigger.
    /// </summary>
    public string HostileSql(string sql, params string[] tables)
    {
        var disable = string.Concat(tables.Select(t => $"ALTER TABLE {t} DISABLE TRIGGER USER; "));
        var enable = string.Concat(tables.Select(t => $"ALTER TABLE {t} ENABLE TRIGGER USER; "));
        return Fixture.Stack.AttackerSqlStdin(disable + sql + " " + enable);
    }

    /// <summary>SQL as the business API's own runtime role (not a superuser), rolled back; returns psql output including the error text.</summary>
    public string BusinessRuntimeSql(string sql) => Fixture.Stack.AttackerSqlStdin($"BEGIN; SET LOCAL ROLE {BusinessRuntimeRole}; {sql} ROLLBACK;", throwOnError: false);

    /// <summary>SQL as the Authority's runtime role (inside authority-db), rolled back; returns psql output including the error text.</summary>
    public string AuthorityRuntimeSql(string sql) => Fixture.Stack.AuthorityAdministratorSql($"BEGIN; SET LOCAL ROLE {AuthorityRuntimeRole}; {sql} ROLLBACK;", throwOnError: false);

    public async Task<Guid> ShareAsync(Guid record, TestUser recipient, string[] fieldKeys, object[]? documents = null, DateTimeOffset? expiresOn = null, Guid? team = null, string role = "Reader", TestUser? grantor = null)
    {
        var shared = await Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", Scenario.Token(grantor ?? Scenario.Clerk), new
        {
            useDevelopmentStepUp = true, recipientUserId = team is null ? recipient.AuthorityUserId : (Guid?)null, recipientTeamId = team, recipientRole = role, fieldKeys, documents,
            shareExpiresOn = expiresOn,
        });
        Assert.True(shared.IsSuccess, shared.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        return shared.Root.GetProperty("recordShareId").GetGuid();
    }

    public static object Document(Guid attachment) => new { fileAttachmentId = attachment, canDownloadDocument = true, canReplaceDocument = false };

    /// <summary>Revokes a share; returns the instant the command was accepted (the response arrived), before waiting for the gate.</summary>
    public async Task<DateTimeOffset> RevokeShareAsync(Guid record, Guid share)
    {
        var revoked = await Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares/{share:D}/revoke?useDevelopmentStepUp=true", Scenario.Token(Scenario.Clerk), new { });
        var accepted = DateTimeOffset.UtcNow;
        Assert.True(revoked.IsSuccess, revoked.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        return accepted;
    }

    public async Task<DateTimeOffset> RevokeExporterAsync(Guid formDefinitionId, params TestUser[] users)
    {
        var revoked = await Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formDefinitionId:D}/record-exporters", Scenario.Token(Scenario.Administrator),
            new { grantUserIds = Array.Empty<Guid>(), revokeUserIds = users.Select(u => u.AuthorityUserId).ToArray(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        var accepted = DateTimeOffset.UtcNow;
        Assert.True(revoked.IsSuccess, revoked.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        return accepted;
    }

    public async Task<Guid> CreateTeamAsync(params TestUser[] members)
    {
        var created = await Fixture.Api.PostAsync("/api/v1/teams", Scenario.Token(Scenario.Designer), new { teamName = "C12 export team " + Guid.NewGuid().ToString("N")[..8] });
        Assert.True(created.IsSuccess, created.Body);
        var team = created.Root.GetProperty("teamId").GetGuid();
        foreach (var member in members)
        {
            var added = await Fixture.Api.PostAsync($"/api/v1/teams/{team:D}/members", Scenario.Token(Scenario.Designer), new { userId = member.AuthorityUserId });
            Assert.True(added.IsSuccess, added.Body);
        }

        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        return team;
    }

    public async Task<DateTimeOffset> RemoveTeamMemberAsync(Guid team, TestUser member)
    {
        var removed = await Fixture.Api.PostAsync($"/api/v1/teams/{team:D}/members/{member.AuthorityUserId:D}/remove", Scenario.Token(Scenario.Designer), new { });
        var accepted = DateTimeOffset.UtcNow;
        Assert.True(removed.IsSuccess, removed.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        return accepted;
    }

    public async Task<DateTimeOffset> RevokeSessionAsync(TestUser user, string session)
    {
        var revoked = await Fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/sessions/revoke", TestIdentity.WorkloadToken(),
            new { organization_id = Scenario.OrganizationId, session_digest_base64 = session }, Scenario.Token(user));
        var accepted = DateTimeOffset.UtcNow;
        Assert.True(revoked.IsSuccess, revoked.Body);
        return accepted;
    }

    /// <summary>Uploads (and commits) one document of the Clerk's record; returns its attachment id.</summary>
    public async Task<Guid> UploadAsync(Guid record, string fileName, byte[] bytes, string contentType = "application/octet-stream")
    {
        var committed = await Scenario.UploadAsync(Scenario.Clerk, record, fileName, contentType, bytes, timeout: TimeSpan.FromMinutes(4));
        return committed.GetProperty("fileAttachmentId").GetGuid();
    }

    public async Task<string> ETagAsync(TestUser user, string session, Guid job)
    {
        var current = await SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", user, session, null);
        Assert.True(current.IsSuccess, current.Body);
        return "\"" + job.ToString("D") + ":" + current.Root.GetProperty("jobRevision").GetInt64().ToString(CultureInfo.InvariantCulture) + "\"";
    }

    public async Task<HttpResult> CancelAsync(TestUser user, string session, Guid job) =>
        await SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/cancel", user, session, null, ifMatch: await ETagAsync(user, session, job));

    /// <summary>Advances until the job reaches <paramref name="state"/> (or any terminal/Ready state); returns the last response.</summary>
    public async Task<HttpResult> RunUntilAsync(TestUser user, string session, Guid job, string state, int maximumSteps = 200)
    {
        HttpResult last = await SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", user, session, null);
        for (var i = 0; i < maximumSteps; i++)
        {
            var current = last.IsSuccess ? last.Root.GetProperty("exportJobState").GetString() : null;
            if (current is null || current == state || current is "Ready" or "Cancelled" or "Failed" or "Invalidated" or "Expired")
            {
                return last;
            }

            last = await AdvanceAsync(user, session, job);
        }

        return last;
    }

    /// <summary>Authorizes and downloads a Ready export (asserts 200); returns the bytes.</summary>
    public async Task<byte[]> DownloadReadyAsync(TestUser user, string session, Guid job)
    {
        var authorization = await AuthorizeDownloadAsync(user, session, job);
        var download = await DownloadAsync(user, session, job, authorization);
        Assert.True(download.Status == 200, $"download failed: {download.Status} {download.Error} {Encoding.UTF8.GetString(download.Bytes)}");
        return download.Bytes;
    }

    public static Dictionary<string, byte[]> Entries(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            entries.Add(entry.FullName, copy.ToArray());
        }

        return entries;
    }

    public static JsonElement JsonOf(byte[] utf8) => JsonDocument.Parse(utf8).RootElement.Clone();

    /// <summary>
    /// A download read from inside the Docker network with the testing session header (host reads are distorted by Docker Desktop's
    /// read-ahead; CONS-23), throttled to <paramref name="secondsPer64KiB"/>.
    /// </summary>
    public InNetworkDownload StartInNetworkDownload(TestUser user, string session, Guid job, Guid downloadAuthorization, double secondsPer64KiB) =>
        InNetworkDownload.Start(Fixture.Stack, $"/api/v1/exports/{job:D}/content?downloadAuthorizationId={downloadAuthorization:D}", Scenario.Token(user),
            pauseAfterBytes: null, secondsPer64KiB: secondsPer64KiB, extraHeaders: ["X-Testing-Session-Digest: " + session]);

    /// <summary>
    /// G10 cutoff evidence (C-211 step 2): appended to <c>artifacts/c12-g10-cutoffs.json</c> and written to the test output. Bytes already
    /// delivered (and buffered in transit) are never recalled; this records how many arrived and how long the server took to stop.
    /// </summary>
    public static void RecordCutoff(string caseName, long artifactBytes, long bytesBeforeAction, long bytesReceived, TimeSpan actionToAbort, bool streamCompleted, string notes = "", TimeSpan? serverActionToAbort = null, string? serverReason = null)
    {
        var entry = new Dictionary<string, object?>
        {
            ["case"] = caseName,
            ["commit"] = ComposeStack.GitCommit(),
            ["recordedOn"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["artifactBytes"] = artifactBytes,
            ["bytesReceivedWhenActionAccepted"] = bytesBeforeAction,
            ["bytesReceivedBeforeAbort"] = bytesReceived,
            ["secondsFromActionAcceptanceToServerAbort"] = serverActionToAbort is { } server ? Math.Round(server.TotalSeconds, 2) : null,
            ["serverAbortReason"] = serverReason,
            ["secondsFromActionAcceptanceToClientEndOfStream"] = Math.Round(actionToAbort.TotalSeconds, 2),
            ["configuredRecheckIntervalSeconds"] = 5,
            ["streamCompleted"] = streamCompleted,
            ["notes"] = notes,
        };
        TestContext.Current.TestOutputHelper?.WriteLine("G10 cutoff: " + JsonSerializer.Serialize(entry));
        var path = Path.Combine(ComposeStack.RepositoryRoot, "artifacts", "c12-g10-cutoffs.json");
        lock (CutoffLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var all = File.Exists(path) ? JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(File.ReadAllText(path)) ?? [] : [];
            all.Add(entry);
            File.WriteAllText(path, JsonSerializer.Serialize(all, Indented));
        }
    }

    private static readonly object CutoffLock = new();

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static string StackSetting(string name)
    {
        var envFile = Path.Combine(ComposeStack.DockerDirectory, File.Exists(Path.Combine(ComposeStack.DockerDirectory, ".env")) ? ".env" : "env.example");
        var line = File.ReadAllLines(envFile).Select(l => l.Trim()).LastOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal))
            ?? throw new InvalidOperationException(name + " is not set in " + envFile);
        return line[(name.Length + 1)..].Trim('"');
    }

    public void Dispose() => http.Dispose();
}
