using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Phase C13 focused Stage B harness (WP-0 §12): import calls on the real stack. Imports need a browser session; the harness reuses the C12
/// session registration (<c>X-Testing-Session-Digest</c>, Testing environment only). Stage B runs only under an explicit release-testing
/// authorization (C-131); these classes are prepared, not yet executed.
/// <para>
/// Identifiers used here were checked against the EF migrations and configurations (BusinessDb <c>20261129200000_BusinessC13ImportJobs</c> and
/// <c>20261130004939_BusinessC13ImportLedgerEvidence</c>,
/// AuthorityDb <c>20261129173220_AuthorityC13ImportAuthorizations</c>, the model snapshots and the runtime grant lists) and the compose stack
/// (runtime roles from <c>infrastructure/docker/.env</c>, the second API instance <c>api-secondary</c> on 5181, the staging container
/// <c>upload-staging</c>). Authority tables live in schema <c>authority</c> (the observer's search path).
/// </para>
/// </summary>
public sealed class C13ImportHarness(StageBScenario s) : IDisposable
{
    /// <summary>The second business API instance of the security-test stack (compose service <c>api-secondary</c>).</summary>
    public const string SecondaryApiBaseAddress = "http://127.0.0.1:5181";

    /// <summary>Blob container of the staging area (<c>Storage:StagingContainerName</c> default); import objects are under <c>imports/</c>.</summary>
    public const string StagingContainer = "upload-staging";

    public static readonly string[] TerminalStates = ["Completed", "PartiallyCompleted", "Failed", "Cancelled", "Quarantined", "Stale"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient http = new() { BaseAddress = new Uri(StageBFixture.ApiBaseAddress), Timeout = TimeSpan.FromMinutes(5) };

    private readonly HttpClient secondary = new() { BaseAddress = new Uri(SecondaryApiBaseAddress), Timeout = TimeSpan.FromMinutes(5) };

    public C12ExportHarness Exports { get; } = new(s);

    public StageBScenario Scenario { get; } = s;

    public StageBFixture Fixture => Scenario.Fixture;

    public Task<string> SessionAsync(TestUser user) => Exports.SessionAsync(user);

    public Task<HttpResult> SendAsync(HttpMethod method, string path, TestUser user, string? session, object? body, string? idempotencyKey = null, string? ifMatch = null) =>
        Exports.SendAsync(method, path, user, session, body, idempotencyKey, ifMatch);

    /// <summary>The same request through the second API instance (one database, one lease table, one key ring).</summary>
    public async Task<HttpResult> SendSecondaryAsync(HttpMethod method, string path, TestUser user, string? session, object? body, string? idempotencyKey = null, string? ifMatch = null)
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

        using var response = await secondary.SendAsync(request);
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

    public int BusinessCount(string sql) => Exports.BusinessCount(sql);

    public string BusinessScalar(string sql) => Exports.BusinessScalar(sql);

    public string HostileSql(string sql, params string[] tables) => Exports.HostileSql(sql, tables);

    /// <summary>A read of the independently administered AuthorityDb (test oracle; schema <c>authority</c> on the search path).</summary>
    public string Authority(string sql) => Fixture.Stack.AuthorityObserverSql(sql).Trim();

    public int AuthorityCount(string sql) => int.Parse(Authority(sql), CultureInfo.InvariantCulture);

    public static void Note(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);

    // ------------------------------------------------------------------ grants

    /// <summary>Grants the form's record import permission (a Security Administrator, step-up; never a self-grant).</summary>
    public async Task GrantImporterAsync(Guid formDefinitionId, params TestUser[] users)
    {
        var granted = await UpdateImportersAsync(formDefinitionId, users, [], stepUp: true);
        Assert.True(granted.IsSuccess, granted.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
    }

    public async Task RevokeImporterAsync(Guid formDefinitionId, params TestUser[] users)
    {
        var revoked = await UpdateImportersAsync(formDefinitionId, [], users, stepUp: true);
        Assert.True(revoked.IsSuccess, revoked.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
    }

    public Task<HttpResult> UpdateImportersAsync(Guid formDefinitionId, TestUser[] grant, TestUser[] revoke, bool stepUp, TestUser? actor = null) =>
        Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formDefinitionId:D}/record-importers", Scenario.Token(actor ?? Scenario.Administrator),
            new { grantUserIds = grant.Select(u => u.AuthorityUserId).ToArray(), revokeUserIds = revoke.Select(u => u.AuthorityUserId).ToArray(), useDevelopmentStepUp = stepUp }, Guid.NewGuid().ToString("N"));

    /// <summary>Makes a user a form user (create_record) of a form (the Designer; FormAccessTests' route).</summary>
    public async Task GrantFormUserAsync(Guid formDefinitionId, TestUser user)
    {
        var granted = await Fixture.Api.PostAsync($"/api/v1/form-definitions/{formDefinitionId:D}/access", Scenario.Token(Scenario.Designer),
            new { grantUserIds = new[] { user.AuthorityUserId }, grantTeamIds = Array.Empty<Guid>(), revokeUserIds = Array.Empty<Guid>(), revokeTeamIds = Array.Empty<Guid>(), changeReason = "C13 Stage B" });
        Assert.True(granted.IsSuccess, granted.Body);
        await Scenario.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
    }

    // ------------------------------------------------------------------ job steps

    public Task<HttpResult> CreateAsync(TestUser user, string session, Guid formDefinitionId, string? key = null) =>
        SendAsync(HttpMethod.Post, "/api/v1/imports", user, session, new { targetFormDefinitionId = formDefinitionId }, key ?? "c13-" + Guid.NewGuid().ToString("N"));

    /// <summary>Uploads the source in 4 MiB chunks (raw bodies) and completes it.</summary>
    public async Task<HttpResult> UploadAsync(TestUser user, string session, Guid job, byte[] source)
    {
        var chunks = await UploadChunksAsync(user, session, job, source);
        return await CompleteSourceAsync(user, session, job, chunks, source.LongLength);
    }

    /// <summary>Uploads the source in 4 MiB chunks (raw bodies, each asserted accepted) without completing it; returns the chunk count.</summary>
    public async Task<int> UploadChunksAsync(TestUser user, string session, Guid job, byte[] source)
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

        return chunks;
    }

    public Task<HttpResult> CompleteSourceAsync(TestUser user, string session, Guid job, int chunkCount, long sourceBytes) =>
        SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/source/complete", user, session, new { chunkCount, sourceBytes });

    public async Task<string> ETagAsync(TestUser user, string session, Guid job)
    {
        var current = await GetAsync(user, session, job);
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

    public Task<HttpResult> AdvanceSecondaryAsync(TestUser user, string session, Guid job) => SendSecondaryAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/advance", user, session, new { });

    public Task<HttpResult> CancelAsync(TestUser user, string session, Guid job) => SendAsync(HttpMethod.Post, $"/api/v1/imports/{job:D}/cancel", user, session, new { });

    public Task<HttpResult> GetAsync(TestUser user, string session, Guid job) => SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", user, session, null);

    public string State(Guid job) => BusinessScalar($"SELECT import_job_state FROM import_jobs WHERE import_job_id = '{job:D}';");

    public string LastError(Guid job) => BusinessScalar($"SELECT coalesce(last_error_code, '') FROM import_jobs WHERE import_job_id = '{job:D}';");

    /// <summary>Advances until terminal (the runner's loop, with a short wait while the Worker scans documents); returns the last job response.</summary>
    public async Task<HttpResult> RunAsync(TestUser user, string session, Guid job, int maximumSteps = 300, bool viaSecondary = false)
    {
        var last = await GetAsync(user, session, job);
        for (var i = 0; i < maximumSteps; i++)
        {
            var state = last.IsSuccess ? last.Root.GetProperty("importJobState").GetString() : null;
            if (state is null || TerminalStates.Contains(state))
            {
                return last;
            }

            var advanced = viaSecondary ? await AdvanceSecondaryAsync(user, session, job) : await AdvanceAsync(user, session, job);
            last = advanced.IsSuccess ? advanced : await GetAsync(user, session, job);
            if (!advanced.IsSuccess && advanced.ErrorCode is not ("IMPORT_STEP_IN_PROGRESS" or "STORAGE_UNAVAILABLE" or "AUTHORITY_UNAVAILABLE" or "AUTHORITY_NOT_READY"))
            {
                return advanced;
            }

            // A step the organization's pacing budget held back did nothing and says when the next one can register (second AI review B6).
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(RetryAfter(advanced), 250, 10_000)));
        }

        return last;
    }

    public static int RetryAfter(HttpResult advanced) =>
        advanced.IsSuccess && advanced.Root.TryGetProperty("retryAfterMilliseconds", out var hint) && hint.ValueKind == JsonValueKind.Number ? hint.GetInt32() : 0;

    /// <summary>
    /// After a killed step: the dead step's lease (120 s, <c>Imports:LeaseSeconds</c>) must expire first, so this keeps running the runner's loop
    /// while the answer is <c>IMPORT_STEP_IN_PROGRESS</c> (or the job is not terminal yet), up to <paramref name="timeout"/>.
    /// </summary>
    public async Task<HttpResult> RunPastDeadLeaseAsync(TestUser user, string session, Guid job, TimeSpan timeout)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        HttpResult last;
        do
        {
            last = await RunAsync(user, session, job);
            var running = last.IsSuccess && !TerminalStates.Contains(last.Root.GetProperty("importJobState").GetString());
            if (last.ErrorCode != "IMPORT_STEP_IN_PROGRESS" && !running)
            {
                return last;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < until);
        return last;
    }

    /// <summary>Waits until the job's lease (held by a killed step) has expired, so that the next step's outcome is not just the lease refusal.</summary>
    public async Task WaitLeaseExpiredAsync(Guid job, TimeSpan timeout)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (BusinessCount($"SELECT count(*) FROM import_jobs WHERE import_job_id = '{job:D}' AND job_lease_expires_on IS NOT NULL AND job_lease_expires_on > now();") > 0)
        {
            Assert.True(DateTimeOffset.UtcNow < until, "the dead step's lease never expired");
            await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Advances one step at a time until <paramref name="done"/> holds (or a terminal state / refusal); returns the last response.</summary>
    public async Task<HttpResult> RunUntilAsync(TestUser user, string session, Guid job, Func<bool> done, int maximumSteps = 300)
    {
        var last = await GetAsync(user, session, job);
        for (var i = 0; i < maximumSteps && !done(); i++)
        {
            var state = last.IsSuccess ? last.Root.GetProperty("importJobState").GetString() : null;
            if (state is null || TerminalStates.Contains(state))
            {
                return last;
            }

            var advanced = await AdvanceAsync(user, session, job);
            last = advanced.IsSuccess ? advanced : await GetAsync(user, session, job);
            if (!advanced.IsSuccess && advanced.ErrorCode is not ("IMPORT_STEP_IN_PROGRESS" or "STORAGE_UNAVAILABLE" or "AUTHORITY_UNAVAILABLE" or "AUTHORITY_NOT_READY"))
            {
                return advanced;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(RetryAfter(advanced), 250, 10_000)));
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

    /// <summary>Prepared and approved (asserts both); returns the job id.</summary>
    public async Task<Guid> ApprovedAsync(TestUser user, string session, Guid formDefinitionId, byte[] source, object mapping)
    {
        var (job, dryRun) = await PreparedAsync(user, session, formDefinitionId, source, mapping);
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        var approved = await ApproveAsync(user, session, job);
        Assert.True(approved.IsSuccess, approved.Body);
        return job;
    }

    /// <summary>Prepared, approved and run to the end; asserts the expected terminal state.</summary>
    public async Task<Guid> ImportedAsync(TestUser user, string session, Guid formDefinitionId, byte[] source, object mapping, string expected = "Completed")
    {
        var job = await ApprovedAsync(user, session, formDefinitionId, source, mapping);
        var ran = await RunAsync(user, session, job);
        Assert.True(ran.IsSuccess, ran.Body);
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

    /// <summary>
    /// The execution or dry-run report as CSV records (header first; the leading byte order mark removed). The report's cells are
    /// codes, numbers, item paths and ids (ExportCsv-neutralized), so a quoted cell never holds a comma; quotes are stripped.
    /// </summary>
    public static List<string[]> CsvRows(byte[] report)
    {
        var text = Encoding.UTF8.GetString(report).TrimStart('﻿');
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split(',').Select(c => c.Trim('"')).ToArray()).ToList();
    }

    // ------------------------------------------------------------------ sources and mappings

    /// <summary>The Accused CSV: given_name, family_name, date_of_birth, case_status, plus a source_key column (K1, K2, … by position).</summary>
    public static byte[] AccusedCsv(params (string Given, string Family, string Status)[] rows) => KeyedAccusedCsv("K", rows);

    /// <summary>
    /// As <see cref="AccusedCsv"/> with source keys <paramref name="keyPrefix"/>1, 2, …. Duplicate-ledger review M2 (4cb8b9ab): of two
    /// duplicate-detecting imports of one organization that both hold a key while one of them is still open (or ended unreconciled), the later
    /// commit of that key is <c>IMPORT_DUPLICATE_IN_ACTIVE_IMPORT</c>; tests that keep such jobs side by side without meaning to collide use
    /// distinct prefixes.
    /// </summary>
    public static byte[] KeyedAccusedCsv(string keyPrefix, params (string Given, string Family, string Status)[] rows) =>
        Encoding.UTF8.GetBytes(string.Join("\r\n", new[] { "given_name,family_name,date_of_birth,case_status,source_key" }
            .Concat(rows.Select((r, i) => $"{r.Given},{r.Family},1990-01-0{(i % 9) + 1},{r.Status},{keyPrefix}{i + 1}"))) + "\r\n");

    public static byte[] Rows(int count, string prefix = "Given") => AccusedCsv(Enumerable.Range(1, count).Select(i => (prefix + i, "Family" + i, "open")).ToArray());

    /// <summary><see cref="Rows"/> with source keys <paramref name="keyPrefix"/>1, 2, … instead of K1, K2, ….</summary>
    public static byte[] KeyedRows(int count, string prefix, string keyPrefix) =>
        KeyedAccusedCsv(keyPrefix, Enumerable.Range(1, count).Select(i => (prefix + i, "Family" + i, "open")).ToArray());

    public static object AccusedCsvMapping(bool duplicates = false, string owner = "User", Guid? team = null, bool omitSourceKeyColumn = false) => new
    {
        columns = new object[]
        {
            new { columnIndex = 0, target = "Field", fieldKey = "given_name" },
            new { columnIndex = 1, target = "Field", fieldKey = "family_name" },
            new { columnIndex = 2, target = "Field", fieldKey = "date_of_birth" },
            new { columnIndex = 3, target = "Field", fieldKey = "case_status" },
            new { columnIndex = 4, target = duplicates ? "SourceRecordKey" : "DoNotImport", fieldKey = (string?)null },
        }.Take(omitSourceKeyColumn ? 4 : 5).ToArray(),
        excludedSourceKeys = (string[]?)null,
        excludeFieldsNotInTargetVersion = false,
        presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "America/Toronto" },
        ownerSubjectKind = owner,
        ownerTeamId = team,
        duplicateDetection = duplicates,
    };

    public static object KeyMapping(string[]? excluded = null, bool excludeNotInVersion = false, string owner = "User", Guid? team = null, bool duplicates = false) => new
    {
        columns = (object[]?)null,
        excludedSourceKeys = excluded,
        excludeFieldsNotInTargetVersion = excludeNotInVersion,
        presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
        ownerSubjectKind = owner,
        ownerTeamId = team,
        duplicateDetection = duplicates,
    };

    /// <summary>A JSON source (<c>enterpriseforms.import.records.v1</c>) of Accused roots, each with Address children under <paramref name="relationshipKey"/>.</summary>
    public static byte[] AccusedJson(int roots, int childrenPerRoot, string relationshipKey = "accused_address_list") =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            format = "enterpriseforms.import.records.v1",
            records = Enumerable.Range(1, roots).Select(r => new Dictionary<string, object>
            {
                ["recordKey"] = "root-" + r,
                ["values"] = new Dictionary<string, object> { ["given_name"] = "Root" + r, ["family_name"] = "Tree" + r, ["case_status"] = "open" },
                ["children"] = new Dictionary<string, object>
                {
                    [relationshipKey] = Enumerable.Range(1, childrenPerRoot).Select(c => new Dictionary<string, object>
                    {
                        ["recordKey"] = $"root-{r}-child-{c}",
                        ["values"] = new Dictionary<string, object> { ["street_address"] = $"{c} Synthetic Way", ["city_name"] = "Toronto", ["address_kind"] = "home" },
                    }).ToArray(),
                },
            }).ToArray(),
        }));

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

    /// <summary>Publishes a new Accused version (a saved draft with a changed document limit; the CSV-mapped fields are unchanged).</summary>
    public async Task RepublishAccusedAsync(string reason, int maxFiles = 4, long maxFileSizeBytes = 20L * 1024 * 1024)
    {
        await Scenario.SaveDraftAsync(Scenario.AccusedFormId, Scenario.AccusedLayout(maxFiles, maxFileSizeBytes));
        await Scenario.PublishAsync(Scenario.AccusedFormId, reason);
    }

    // ------------------------------------------------------------------ business and Authority evidence

    /// <summary>A record count of the organization's Accused form (business rows; a hint only, used to prove that nothing was written).</summary>
    public int AccusedRecordCount() => BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{Scenario.OrganizationId:D}' AND form_definition_id = '{Scenario.AccusedFormId:D}';");

    /// <summary>The record ids the dry run derived for the job's approvable rows, in item order.</summary>
    public List<Guid> DerivedRecordIds(Guid job) => BusinessScalar($"SELECT coalesce(string_agg(created_form_record_id::text, ',' ORDER BY item_ordinal), '') FROM import_job_rows WHERE import_job_id = '{job:D}' AND created_form_record_id IS NOT NULL;")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();

    public string AuthorizationId(Guid job) => Authority($"SELECT coalesce(max(import_authorization_id::text), '') FROM import_authorizations WHERE organization_id = '{Scenario.OrganizationId:D}' AND import_job_id = '{job:D}';");

    /// <summary>Approved items the Authority registered for the job (registered_by_security_command_id set once).</summary>
    public int AuthorityRegistered(Guid job) => AuthorityCount($"SELECT count(*) FROM import_authorization_items i JOIN import_authorizations a ON a.import_authorization_id = i.import_authorization_id WHERE a.import_job_id = '{job:D}' AND i.registered_by_security_command_id IS NOT NULL;");

    /// <summary>Approved items whose first content head the Authority recorded as committed under the job's authorization.</summary>
    public int AuthorityCommitted(Guid job) => AuthorityCount($"SELECT count(*) FROM import_authorization_items i JOIN import_authorizations a ON a.import_authorization_id = i.import_authorization_id WHERE a.import_job_id = '{job:D}' AND i.first_content_operation_id IS NOT NULL;");

    public int AuthorityApproved(Guid job) => AuthorityCount($"SELECT coalesce(max(a.approved_item_count), 0) FROM import_authorizations a WHERE a.import_job_id = '{job:D}';");

    /// <summary>RegisterImportedRecords commands of the organization that became Effective.</summary>
    public int EffectiveRegistrationCommands() => AuthorityCount($"SELECT count(*) FROM security_commands WHERE organization_id = '{Scenario.OrganizationId:D}' AND command_kind_name = 'RegisterImportedRecords' AND command_state_name = 'Effective';");

    /// <summary>The largest item count of one Effective RegisterImportedRecords command (the journalled payload lists the items).</summary>
    public int LargestRegistrationBatch() => AuthorityCount($"SELECT coalesce(max(jsonb_array_length(command_payload_json->'items')), 0) FROM security_commands WHERE organization_id = '{Scenario.OrganizationId:D}' AND command_kind_name = 'RegisterImportedRecords' AND command_state_name = 'Effective';");

    /// <summary>Import integrity incidents of the organization (the execution, dry-run and report-download detection sources).</summary>
    public int ImportIncidents() => BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{Scenario.OrganizationId:D}' AND detection_source_name LIKE 'Import%';");

    /// <summary>Raw GetImportEvidence on the real Authority internal endpoint, with the business workload credential and (optionally) the user's assertion.</summary>
    public Task<HttpResult> RawEvidenceAsync(object body, TestUser? asUser) =>
        Fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/import-authorizations/evidence", TestIdentity.WorkloadToken(), body, asUser is null ? null : Scenario.Token(asUser));

    /// <summary>
    /// Raw CheckImportPermission on the real Authority internal endpoint (owner decision 2026-11-29 item 1: the read-only route the business
    /// calls at job creation, source completion and dry run), with the business workload credential and the user's delegated assertion for
    /// the named organization (so a refusal is the Authority's binding decision, not an assertion mismatch).
    /// </summary>
    public Task<HttpResult> RawPermissionAsync(TestUser asUser, Guid organizationId, params Guid[] formDefinitionIds) =>
        Fixture.Authority.SendAsync(HttpMethod.Post, "/internal/v1/import-authorizations/permission", TestIdentity.WorkloadToken(),
            new { organization_id = organizationId, form_definition_ids = formDefinitionIds }, StageBScenario.TokenFor(asUser, organizationId));

    /// <summary>
    /// <c>GET /api/v1/teams/mine</c> (owner decision 2026-11-29 item 3: the PG-076 owner picker's ownership targets): status, Cache-Control and
    /// the listed teams, each element as returned.
    /// </summary>
    public async Task<(int Status, string? CacheControl, List<JsonElement> Teams)> MyTeamsAsync(TestUser user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/teams/mine");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Scenario.Token(user));
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var teams = response.IsSuccessStatusCode ? JsonDocument.Parse(text).RootElement.EnumerateArray().Select(e => e.Clone()).ToList() : [];
        return ((int)response.StatusCode, response.Headers.CacheControl?.ToString(), teams);
    }

    // ------------------------------------------------------------------ duplicate-ledger evidence (owner decision 2026-11-29 item 4)

    /// <summary>The derived record ids of the job's items whose first content the Authority recorded as committed under the import, in item order.</summary>
    public List<Guid> AuthorityCommittedIds(Guid job) => Authority($"SELECT coalesce(string_agg(i.derived_form_record_id::text, ',' ORDER BY i.item_ordinal), '') FROM import_authorization_items i JOIN import_authorizations a ON a.import_authorization_id = i.import_authorization_id WHERE a.import_job_id = '{job:D}' AND i.first_content_operation_id IS NOT NULL;")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();

    /// <summary>The record ids of the job's RecordKey ledger entries, in .NET <see cref="Guid"/> order (compare with <c>ids.Order()</c>).</summary>
    public List<Guid> LedgerRecordIds(Guid job) => BusinessScalar($"SELECT coalesce(string_agg(form_record_id::text, ',' ORDER BY form_record_id), '') FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = 'RecordKey';")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).Order().ToList();

    public int LedgerEntries(Guid job, string kind) => BusinessCount($"SELECT count(*) FROM import_duplicate_keys WHERE import_job_id = '{job:D}' AND duplicate_key_kind_name = '{kind}';");

    /// <summary><c>import_jobs.ledger_reconciled_on</c> as text, empty while unset.</summary>
    public string LedgerReconciledOn(Guid job) => BusinessScalar($"SELECT coalesce(ledger_reconciled_on::text, '') FROM import_jobs WHERE import_job_id = '{job:D}';");

    public string ArtifactsErasedOn(Guid job) => BusinessScalar($"SELECT coalesce(artifacts_erased_on::text, '') FROM import_jobs WHERE import_job_id = '{job:D}';");

    /// <summary>The organization's duplicate-ledger MAC key rows.</summary>
    public int MacKeyRows() => BusinessCount($"SELECT count(*) FROM import_duplicate_mac_keys WHERE tenant_id = '{Scenario.OrganizationId:D}';");

    /// <summary>Rows of the job holding a stored source-key MAC: 64 lowercase hex with a key version of at least 1.</summary>
    public int RowsWithLedgerMac(Guid job) => BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND source_key_mac_hex ~ '^[0-9a-f]{{64}}$' AND duplicate_mac_key_version >= 1;");

    /// <summary>A hostile DBA deletes every ledger entry of the job (user triggers off around the write): a lost entry without a crash.</summary>
    public void DeleteLedgerEntries(Guid job) => HostileSql($"DELETE FROM import_duplicate_keys WHERE import_job_id = '{job:D}';", "import_duplicate_keys");

    /// <summary>
    /// A DBA flips one byte (the last, inside the authentication tag) of every wrapped duplicate-ledger MAC key version of the organization
    /// (triggers off) and returns the action that restores them. Duplicate-ledger review corrections (4cb8b9ab): a key version that fails to
    /// unwrap or authenticate is the integrity failure <c>IMPORT_DUPLICATE_MAC_KEY_TAMPERED</c> wherever the key is needed — the dry run, the
    /// approval (before the Authority is asked) and a step (the collision check) — never a 500 and never a retryable outage (an unavailable
    /// key service is <c>ENCRYPTION_UNAVAILABLE</c>, not reachable on this stack: its business key provider is the local keyring and its Vault
    /// is dev-mode, in-memory and the Authority's only). Cancellation, expiry and the sweeper's reconciliation never need the key.
    /// </summary>
    public Action TamperMacKeys()
    {
        var original = BusinessScalar($"SELECT coalesce(string_agg(import_duplicate_mac_key_id::text || '=' || encode(wrapped_mac_key_bytes, 'hex'), ';'), '') FROM import_duplicate_mac_keys WHERE tenant_id = '{Scenario.OrganizationId:D}';");
        Assert.NotEqual(string.Empty, original);
        HostileSql($"UPDATE import_duplicate_mac_keys SET wrapped_mac_key_bytes = set_byte(wrapped_mac_key_bytes, octet_length(wrapped_mac_key_bytes) - 1, get_byte(wrapped_mac_key_bytes, octet_length(wrapped_mac_key_bytes) - 1) # 1) WHERE tenant_id = '{Scenario.OrganizationId:D}';", "import_duplicate_mac_keys");
        Assert.NotEqual(original, BusinessScalar($"SELECT coalesce(string_agg(import_duplicate_mac_key_id::text || '=' || encode(wrapped_mac_key_bytes, 'hex'), ';'), '') FROM import_duplicate_mac_keys WHERE tenant_id = '{Scenario.OrganizationId:D}';"));
        return () =>
        {
            foreach (var pair in original.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')))
            {
                HostileSql($"UPDATE import_duplicate_mac_keys SET wrapped_mac_key_bytes = decode('{pair[1]}', 'hex') WHERE import_duplicate_mac_key_id = '{pair[0]}';", "import_duplicate_mac_keys");
            }
        };
    }

    /// <summary>The organization's integrity incidents (ConfirmedIntegrityMismatch) of one detection source and verification error code.</summary>
    public int Incidents(string detectionSource, string verificationErrorCode) =>
        BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{Scenario.OrganizationId:D}' AND incident_type_name = 'ConfirmedIntegrityMismatch' AND detection_source_name = '{detectionSource}' AND verification_error_code = '{verificationErrorCode}';");

    /// <summary>
    /// The occurrence count of the organization's active incidents for <paramref name="verificationErrorCode"/> (0: none). Observations
    /// without a record share one deduplication key per error code ("service:" + code), so repeats are absorbed into one active incident.
    /// </summary>
    public int IncidentOccurrences(string verificationErrorCode) =>
        BusinessCount($"SELECT coalesce(sum(occurrence_count), 0)::int FROM security_incidents WHERE tenant_id = '{Scenario.OrganizationId:D}' AND verification_error_code = '{verificationErrorCode}' AND incident_status_name IN ('Open','Investigating');");

    /// <summary>The job's failed ledger reconciliation attempts (duplicate-ledger review M3) and the last attempt instant ('' when none).</summary>
    public (int Count, string AttemptedOn) LedgerAttempts(Guid job)
    {
        var parts = BusinessScalar($"SELECT evidence_reconciliation_attempt_count || '|' || coalesce(to_char(evidence_reconciliation_attempted_on AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US'), '') FROM import_jobs WHERE import_job_id = '{job:D}';").Split('|');
        return (int.Parse(parts[0], CultureInfo.InvariantCulture), parts[1]);
    }

    /// <summary>The job's state, revision and lease columns ('' for NULL), one comparable string.</summary>
    public string StateRevisionAndLease(Guid job) => BusinessScalar($"SELECT import_job_state || '|' || import_job_revision || '|' || coalesce(job_lease_owner_text, '') || '|' || coalesce(job_lease_expires_on::text, '') FROM import_jobs WHERE import_job_id = '{job:D}';");

    /// <summary>The stored source-key MAC of the job's row at <paramref name="itemOrdinal"/> ('' when none).</summary>
    public string RowMac(Guid job, int itemOrdinal) => BusinessScalar($"SELECT coalesce(source_key_mac_hex, '') FROM import_job_rows WHERE import_job_id = '{job:D}' AND item_ordinal = {itemOrdinal};");

    /// <summary>The outcome of the job's row at <paramref name="itemOrdinal"/> and its issue codes (outcome|issue codes JSON).</summary>
    public string RowOutcome(Guid job, int itemOrdinal) => BusinessScalar($"SELECT row_outcome_code || '|' || coalesce(row_issue_codes_json::text, '') FROM import_job_rows WHERE import_job_id = '{job:D}' AND item_ordinal = {itemOrdinal};");

    /// <summary>
    /// Late outcome reconciliation (bf2abf66, WP-0 §3.14): when the job's outcomes were derived from the Authority's complete evidence ('' while
    /// they are provisional: the job ended without readable evidence).
    /// </summary>
    public string OutcomeEvidenceReadOn(Guid job) => BusinessScalar($"SELECT coalesce(outcome_evidence_read_on::text, '') FROM import_jobs WHERE import_job_id = '{job:D}';");

    /// <summary>The job's committed|registered-only|not-started counts.</summary>
    public string JobCounts(Guid job) => BusinessScalar($"SELECT committed_item_count || '|' || registered_only_item_count || '|' || not_started_item_count FROM import_jobs WHERE import_job_id = '{job:D}';");

    /// <summary>The same three counts derived from the job's rows (Committed|RegisteredNotCommitted|NotStarted).</summary>
    public string RowCounts(Guid job) => BusinessScalar($"SELECT count(*) FILTER (WHERE row_outcome_code = 'Committed') || '|' || count(*) FILTER (WHERE row_outcome_code = 'RegisteredNotCommitted') || '|' || count(*) FILTER (WHERE row_outcome_code = 'NotStarted') FROM import_job_rows WHERE import_job_id = '{job:D}';");

    /// <summary>The organization's audit events of <paramref name="action"/> whose metadata names the job.</summary>
    public int JobAuditEvents(Guid job, string action) => BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{Scenario.OrganizationId:D}' AND event_action = '{action}' AND event_metadata_json->>'importJobId' = '{job:D}';");

    /// <summary>The job's revision.</summary>
    public long Revision(Guid job) => long.Parse(BusinessScalar($"SELECT import_job_revision FROM import_jobs WHERE import_job_id = '{job:D}';"), CultureInfo.InvariantCulture);

    /// <summary>The job's staged parts (sources and reports) whose data key is not yet erased.</summary>
    public int UnpurgedParts(Guid job) => BusinessCount($"SELECT count(*) FROM import_job_parts WHERE import_job_id = '{job:D}' AND part_purged_on IS NULL;");

    /// <summary>
    /// Superuser <paramref name="setup"/> (user triggers may be disabled and re-enabled inside it), then <paramref name="sql"/> as the business
    /// runtime role in the same transaction, rolled back; returns psql output including the error text.
    /// </summary>
    public string RuntimeAfterSetupSql(string setup, string sql) =>
        Fixture.Stack.AttackerSqlStdin($"BEGIN; {setup} SET LOCAL ROLE {C12ExportHarness.BusinessRuntimeRole}; {sql} ROLLBACK;", throwOnError: false);

    /// <summary>
    /// Approves a 40-row duplicate-detecting Accused job and advances it until the Authority shows at least one record committed under it; a
    /// step's budget leaves the job running (as <c>CancellationAtAnItemBoundary…</c> relies on). Asserts the ordinary path's ledger entries and
    /// returns the job and the committed record ids.
    /// </summary>
    public async Task<(Guid Job, List<Guid> Committed)> PartlyCommittedKeyedAsync(TestUser user, string session, string prefix)
    {
        var job = await ApprovedAsync(user, session, Scenario.AccusedFormId, Rows(40, prefix), AccusedCsvMapping(duplicates: true));
        Assert.Equal(40, RowsWithLedgerMac(job)); // stored at approval
        await RunUntilAsync(user, session, job, () => AuthorityCommitted(job) > 0);
        var committed = AuthorityCommittedIds(job);
        Assert.InRange(committed.Count, 1, 39);
        Assert.DoesNotContain(State(job), TerminalStates);
        Assert.Equal(committed.Order(), LedgerRecordIds(job)); // written after each commit
        return (job, committed);
    }

    /// <summary>
    /// A before/after picture of every table the dry run must not write (WP-0 §3.5): business records, values, groups, relationships,
    /// attachments, upload sessions, document jobs, the ledger and its MAC keys (owner decision 2026-11-29 item 4: the first MAC key version
    /// is created at approval, never by a dry run), notifications other than import ones and record shares; Authority security
    /// commands, edges, resources, content heads and operations, import authorizations and the security journal.
    /// </summary>
    public Dictionary<string, string> ProhibitedWriteSnapshot()
    {
        var org = Scenario.OrganizationId.ToString("D");
        var business = new[]
        {
            "form_records", "field_string_values", "field_integer_values", "field_decimal_values", "field_date_values", "field_date_time_values", "field_boolean_values", "field_guid_values",
            "field_option_values", "field_encrypted_values", "form_record_revisions", "form_record_group_revisions", "form_record_creation_attempts", "form_record_relationships",
            "file_attachments", "file_attachment_versions", "upload_sessions", "document_processing_jobs", "import_duplicate_keys", "import_duplicate_mac_keys", "record_shares",
            "authority_command_operations",
        };
        var picture = business.ToDictionary(t => "business." + t, t => BusinessScalar($"SELECT count(*) FROM {t} WHERE tenant_id = '{org}';"), StringComparer.Ordinal);
        picture["business.user_notifications(non-import)"] = BusinessScalar($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{org}' AND target_import_job_id IS NULL;");
        picture["business.audit_events(non-IMPORT)"] = BusinessScalar($"SELECT count(*) FROM audit_events WHERE tenant_id = '{org}' AND event_action NOT LIKE 'IMPORT_%';");
        foreach (var table in new[] { "security_commands", "authority_relationship_edges", "authority_resources", "record_content_heads", "content_change_operations", "import_authorizations", "import_authorization_items", "security_journal_entries" })
        {
            picture["authority." + table] = Authority($"SELECT count(*) FROM {table} WHERE organization_id = '{org}';");
        }

        picture["authority.authorization_revision"] = Authority($"SELECT authorization_revision FROM organization_authorization_states WHERE organization_id = '{org}';");
        return picture;
    }

    public static void AssertSameSnapshot(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        var changed = before.Where(kv => after[kv.Key] != kv.Value).Select(kv => $"{kv.Key}: {kv.Value} -> {after[kv.Key]}").ToList();
        Assert.True(changed.Count == 0, "prohibited state changed: " + string.Join("; ", changed));
    }

    /// <summary>The job's committed staged import objects (source parts and reports): object key, key reference, part kind.</summary>
    public List<(string Key, string KeyReference, string Kind)> Parts(Guid job) => BusinessScalar($"SELECT coalesce(string_agg(storage_object_key || '|' || coalesce(encryption_key_reference, '') || '|' || part_content_kind_name, ',' ORDER BY part_content_kind_name, part_sequence_number), '') FROM import_job_parts WHERE import_job_id = '{job:D}' AND part_committed_on IS NOT NULL;")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('|')).Select(p => (p[0], p[1], p[2])).ToList();

    // ------------------------------------------------------------------ crash injection (test-only; no product seam)

    /// <summary>
    /// A superuser BEFORE INSERT trigger that holds (pg_sleep 300 s) an insert into <paramref name="table"/> matching
    /// <paramref name="condition"/> (a PL/pgSQL expression over NEW), so that the API can be killed with that transaction uncommitted
    /// (the C12-VF1 R1 pattern).
    /// </summary>
    /// <remarks><paramref name="operation"/> is INSERT or UPDATE (an UPDATE condition may also name OLD).</remarks>
    public void HoldInsert(string name, string table, string condition, string operation = "INSERT") =>
        Fixture.Stack.AttackerSqlStdin(
            $"CREATE OR REPLACE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF {condition} THEN PERFORM pg_sleep(300); END IF; RETURN NEW; END $$; " +
            $"DROP TRIGGER IF EXISTS {name} ON {table}; CREATE TRIGGER {name} BEFORE {operation} ON {table} FOR EACH ROW EXECUTE FUNCTION {name}();");

    // ------------------------------------------------------------------ releasable holds (test-only; no product seam)

    /// <summary>The advisory lock class of the organization's import lock (<c>BusinessStore.ImportOrganizationLockClass</c>).</summary>
    public const int ImportOrganizationLockClass = 0x0C13_0002;

    /// <summary>An advisory lock class for the tests' own gates (no product lock uses it).</summary>
    public const int TestGateLockClass = 0x0C13_0F01;

    /// <summary>The organization's import lock key, derived as <c>BusinessStore.AcquireImportOrganizationLockAsync</c> derives it.</summary>
    public int OrganizationLockKey() => BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(Scenario.OrganizationId.ToByteArray()), 0);

    /// <summary>
    /// A superuser session takes the session advisory lock (<paramref name="classId"/>, <paramref name="key"/>) and sleeps holding it (at most
    /// <paramref name="seconds"/>) until <see cref="ReleaseSleeper"/> ends it by <paramref name="marker"/>; its waiters then continue normally
    /// (unlike a hold trigger's pg_sleep, whose end aborts the held transaction).
    /// </summary>
    public Task HoldAdvisoryLockAsync(int classId, int key, string marker, int seconds = 600) =>
        Task.Run(() =>
        {
            var sql = $"SELECT pg_advisory_lock({classId}, {key}); SELECT '{marker}', pg_sleep({seconds});";
            Fixture.Stack.AttackerShell($"echo {Convert.ToBase64String(Encoding.UTF8.GetBytes(sql))} | base64 -d | psql -v ON_ERROR_STOP=1 -qAt", throwOnError: false, timeoutSeconds: seconds + 60);
        });

    /// <summary>Whether a session holds (granted) the advisory lock (<paramref name="classId"/>, <paramref name="key"/>).</summary>
    public bool AdvisoryHeld(int classId, int key) =>
        BusinessCount($"SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 2 AND classid::bigint = {(uint)classId} AND objid::bigint = {(uint)key};") > 0;

    /// <summary>Sessions waiting (not granted) for the advisory lock (<paramref name="classId"/>, <paramref name="key"/>).</summary>
    public int AdvisoryWaiters(int classId, int key) =>
        BusinessCount($"SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND objsubid = 2 AND classid::bigint = {(uint)classId} AND objid::bigint = {(uint)key};");

    /// <summary>Ends the sleeping superuser session of one hold (by its marker), leaving every other hold in place.</summary>
    public void ReleaseSleeper(string marker) =>
        Fixture.Stack.AttackerSqlStdin($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND query LIKE '%{marker}%' AND pid <> pg_backend_pid();", throwOnError: false);

    /// <summary>
    /// A releasable gate: a superuser SECURITY DEFINER BEFORE UPDATE trigger on <paramref name="table"/> that, when <paramref name="condition"/>
    /// holds (over NEW and OLD), waits for the shared advisory lock (<see cref="TestGateLockClass"/>, <paramref name="gateKey"/>); while
    /// <see cref="HoldAdvisoryLockAsync"/> holds that lock the update waits, and once the holder is ended it continues normally.
    /// </summary>
    public void GateUpdate(string name, string table, string condition, int gateKey) =>
        Fixture.Stack.AttackerSqlStdin(
            $"CREATE OR REPLACE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$ BEGIN IF {condition} THEN PERFORM pg_advisory_xact_lock_shared({TestGateLockClass}, {gateKey}); END IF; RETURN NEW; END $$; " +
            $"DROP TRIGGER IF EXISTS {name} ON {table}; CREATE TRIGGER {name} BEFORE UPDATE ON {table} FOR EACH ROW EXECUTE FUNCTION {name}();");

    /// <summary>Removes a gate or hold trigger and its function, and nothing else.</summary>
    public void DropTrigger(string name, string table) =>
        Fixture.Stack.AttackerSqlStdin($"DROP TRIGGER IF EXISTS {name} ON {table}; DROP FUNCTION IF EXISTS {name}();", throwOnError: false);

    /// <summary>Polls <paramref name="done"/> every 200 ms; fails with <paramref name="what"/> after <paramref name="timeout"/>.</summary>
    public static async Task WaitUntilAsync(Func<bool> done, TimeSpan timeout, string what)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (!done())
        {
            Assert.True(DateTimeOffset.UtcNow < until, "timed out waiting: " + what);
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Stops the Worker (no import sweeper meanwhile) and returns the action that starts it again.</summary>
    public Action StopWorker()
    {
        Fixture.Stack.Compose("stop worker", 120);
        return () => Fixture.Stack.Compose("up -d --no-deps --wait worker", 240);
    }

    /// <summary>Stops the Authority (an outage for the API, the Worker and the test's own Authority client).</summary>
    public void StopAuthority() => Fixture.Stack.Compose("stop authority", 120);

    /// <summary>
    /// Starts the Authority again and waits until its container is healthy and it answers the test's own client (stale pooled connections to
    /// the stopped process are consumed here), so the next statement, or the next test of the class, never meets a booting Authority. A bare
    /// <c>compose start</c> returns while the process is still starting, and a gate read then fails with a transport error (the cascade of
    /// the first full focused run, 20261129). Safe to call from a <c>finally</c>: it does not depend on the test's state.
    /// </summary>
    public async Task StartAuthorityAsync()
    {
        Fixture.Stack.Compose("up -d --no-deps --wait authority", 240);
        await Fixture.Authority.WaitReadyAsync(TimeSpan.FromMinutes(2));
    }

    public int SleepingBackends() => BusinessCount("SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep';");

    /// <summary>
    /// A superuser session takes an ACCESS EXCLUSIVE lock on <paramref name="table"/> and sleeps inside its transaction (300 s) until
    /// <see cref="ReleaseSleepers"/> ends it, so a step that reads the table waits there (test-only; no product seam).
    /// </summary>
    public Task HoldTableLockAsync(string table) =>
        Task.Run(() => Fixture.Stack.AttackerSqlStdin($"BEGIN; LOCK TABLE {table} IN ACCESS EXCLUSIVE MODE; SELECT pg_sleep(300); COMMIT;", throwOnError: false));

    /// <summary>Business backends waiting for a lock in a statement that names <paramref name="table"/>.</summary>
    public int LockWaiters(string table) => BusinessCount($"SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%{table}%';");

    /// <summary>Ends every sleeping business backend (a hold trigger's or a lock holder's; its transaction rolls back).</summary>
    public void ReleaseSleepers() => Fixture.Stack.AttackerSqlStdin("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND pid <> pg_backend_pid();");

    /// <summary>Waits until a business backend sleeps in a hold trigger; fails when <paramref name="pending"/> ends first (the hold never fired).</summary>
    public async Task WaitHeldAsync(Task<HttpResult> pending, TimeSpan timeout, string what)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (SleepingBackends() == 0)
        {
            if (pending.IsCompleted)
            {
                var detail = pending.IsCompletedSuccessfully ? pending.Result.Status + " " + pending.Result.Body : pending.Status.ToString();
                Assert.Fail($"the step ended before the hold ({what}) fired: {detail}");
            }

            Assert.True(DateTimeOffset.UtcNow < until, "the hold never fired: " + what);
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Kills the primary API (the step dies mid-transaction), ends the sleeping backend (its transaction rolls back) and removes the hold.</summary>
    public async Task KillApiAndReleaseAsync(string name, string table, Task pending)
    {
        try
        {
            Fixture.Stack.Compose("kill api", 60);
            try
            {
                await pending;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
            }
        }
        finally
        {
            DropHold(name, table);
        }
    }

    public void RestartApi() => Fixture.Stack.Compose("up -d --no-deps --wait api", 240);

    /// <summary>Ends sleeping backends and removes a hold (also a finally for tests that fail before the kill).</summary>
    public void DropHold(string name, string table)
    {
        Fixture.Stack.AttackerSqlStdin("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND pid <> pg_backend_pid();");
        Fixture.Stack.AttackerSqlStdin($"DROP TRIGGER IF EXISTS {name} ON {table}; DROP FUNCTION IF EXISTS {name}();");
    }

    /// <summary>Waits (Worker import sweeper, <c>Imports:SweepIntervalSeconds</c> 60 s on this stack) until <paramref name="done"/> holds.</summary>
    public static async Task WaitSweeperAsync(Func<bool> done, TimeSpan timeout, string what)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (!done())
        {
            Assert.True(DateTimeOffset.UtcNow < until, "the Worker's import sweeper did not " + what);
            await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A stack setting (infrastructure/docker/.env, or env.example on hosted runners).</summary>
    public static string StackSetting(string name)
    {
        var envFile = Path.Combine(ComposeStack.DockerDirectory, File.Exists(Path.Combine(ComposeStack.DockerDirectory, ".env")) ? ".env" : "env.example");
        var line = File.ReadAllLines(envFile).Select(l => l.Trim()).LastOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal))
            ?? throw new InvalidOperationException(name + " is not set in " + envFile);
        return line[(name.Length + 1)..].Trim('"');
    }

    public static JsonElement Parse(byte[] utf8) => JsonDocument.Parse(utf8).RootElement.Clone();

    public void Dispose()
    {
        http.Dispose();
        secondary.Dispose();
        Exports.Dispose();
    }
}
