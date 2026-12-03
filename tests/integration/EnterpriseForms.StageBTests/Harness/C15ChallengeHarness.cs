using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>A business API answer seen by a browser session: status, body, the Problem Details code (<c>title</c>) and <c>Retry-After</c>.</summary>
public sealed record C15Response(HttpStatusCode Status, string Body, byte[] Bytes, JsonDocument? Json, double? RetryAfterSeconds)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;

    public JsonElement Root => Json?.RootElement ?? throw new InvalidOperationException("no JSON body: " + Body);

    public string? ErrorCode => Json is not null && Json.RootElement.ValueKind == JsonValueKind.Object && Json.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null;
}

/// <summary>
/// Phase C15: one browser of a seeded development persona — a real BFF cookie session (development login, CSRF token on every unsafe
/// method). Record unlocks are bound to the Authority session behind the cookie, so the challenge tests run through cookie sessions,
/// never bearer assertions (a bearer caller has no session and can never be unlocked). Every response body is appended to the shared
/// transcript so a test can prove a passphrase never comes back. A 503 (gate closed while a journal or archive step settles) is retried
/// with the same Idempotency-Key for a bounded time; nothing is counted or committed by a 503.
/// </summary>
public sealed class C15Browser : IDisposable
{
    private readonly HttpClientHandler handler = new() { CookieContainer = new CookieContainer(), UseCookies = true, AllowAutoRedirect = false };
    private readonly HttpClient client;
    private readonly List<string> transcript;

    private C15Browser(string personaKey, List<string> transcript)
    {
        PersonaKey = personaKey;
        this.transcript = transcript;
        client = new HttpClient(handler) { BaseAddress = new Uri(StageBFixture.ApiBaseAddress), Timeout = TimeSpan.FromMinutes(3) };
    }

    public string PersonaKey { get; }

    public Guid UserId { get; private set; }

    public Guid OrganizationId { get; private set; }

    public string CsrfToken { get; private set; } = string.Empty;

    /// <summary>A new browser session (its own cookie jar, so it never replaces another session of the same persona).</summary>
    public static async Task<C15Browser> SignInAsync(string personaKey, List<string> transcript)
    {
        var browser = new C15Browser(personaKey, transcript);
        using var login = await browser.client.PostAsJsonAsync("/api/v1/session/development-login", new { personaKey });
        var text = await login.Content.ReadAsStringAsync();
        Assert.True(login.IsSuccessStatusCode, $"development login of {personaKey} failed: {text}");
        using var session = JsonDocument.Parse(text);
        browser.CsrfToken = session.RootElement.GetProperty("csrfToken").GetString()!;
        browser.UserId = session.RootElement.GetProperty("userId").GetGuid();
        browser.OrganizationId = session.RootElement.GetProperty("organizationId").GetGuid();
        return browser;
    }

    public Task<C15Response> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    public Task<C15Response> PostAsync(string path, object? body) => SendAsync(HttpMethod.Post, path, body ?? new { });

    public Task<C15Response> PutAsync(string path, object body) => SendAsync(HttpMethod.Put, path, body);

    public Task<C15Response> SendAsync(HttpMethod method, string path, object? body)
    {
        var idempotencyKey = "c15-" + Guid.NewGuid().ToString("N");
        return SendCoreAsync(() =>
        {
            var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            Decorate(request, idempotencyKey);
            return request;
        });
    }

    public Task<C15Response> PutBytesAsync(string path, byte[] bytes)
    {
        var idempotencyKey = "c15-" + Guid.NewGuid().ToString("N");
        return SendCoreAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = new ByteArrayContent(bytes) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            Decorate(request, idempotencyKey);
            return request;
        });
    }

    public void Dispose()
    {
        client.Dispose();
        handler.Dispose();
    }

    private void Decorate(HttpRequestMessage request, string idempotencyKey)
    {
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (request.Method != HttpMethod.Get)
        {
            request.Headers.Add("X-CSRF-Token", CsrfToken);
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }
    }

    private async Task<C15Response> SendCoreAsync(Func<HttpRequestMessage> build)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
        while (true)
        {
            using var request = build();
            using var response = await client.SendAsync(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            var isText = mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) || mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || mediaType.Length == 0;
            var text = Encoding.UTF8.GetString(bytes);
            lock (transcript)
            {
                // Downloads (octet-stream) are compared byte-for-byte by the tests; everything else is kept for the secret check.
                transcript.Add(isText ? text : "[binary " + bytes.Length.ToString(CultureInfo.InvariantCulture) + " bytes]");
            }

            if (response.StatusCode == HttpStatusCode.ServiceUnavailable && DateTime.UtcNow < deadline)
            {
                await Task.Delay(500);
                continue;
            }

            JsonDocument? json = null;
            if (isText && text.Length > 0)
            {
                try
                {
                    json = JsonDocument.Parse(text);
                }
                catch (JsonException)
                {
                }
            }

            var retryAfter = response.Headers.RetryAfter is { } header
                ? header.Delta?.TotalSeconds ?? (header.Date is { } date ? (date - DateTimeOffset.UtcNow).TotalSeconds : null)
                : null;
            return new C15Response(response.StatusCode, text, bytes, json, retryAfter);
        }
    }
}

/// <summary>
/// Phase C15 focused Stage B workspace in the seeded development organization (the only organization whose personas can open real
/// browser sessions): the Organization Owner persona (<c>owner</c>) designs a small form whose only form user is the clerk; the clerk
/// (<see cref="RecordOwner"/>) creates the record and owns it; <c>reader</c> receives shares; <c>designer</c> (<see cref="Outsider"/>)
/// has no access to the record at all. Each test builds its own uniquely named form and record, so tests never share a record, a
/// challenge, an unlock or an attempt counter. Synthetic data only.
/// </summary>
public sealed class C15ChallengeWorkspace : IDisposable
{
    public const string GivenNameKey = "given_name";
    public const string FamilyNameKey = "family_name";
    public const string GivenName = "Avery";
    public const string ChildNoteKey = "child_note";
    public const string ChildNote = "Synthetic child note";

    private readonly List<C15Browser> browsers = [];

    private C15ChallengeWorkspace(StageBFixture fixture) => Fixture = fixture;

    public StageBFixture Fixture { get; }

    /// <summary>Every response body any browser of this workspace received.</summary>
    public List<string> Transcript { get; } = [];

    public Guid OrganizationId { get; private set; }

    public Guid FormDefinitionId { get; private set; }

    public Guid DocumentFieldId { get; private set; }

    public Guid RecordId { get; private set; }

    /// <summary>Organization Owner + Designer of the seeded organization; designs the form; not the record's owner.</summary>
    public C15Browser OrganizationOwner { get; private set; } = null!;

    /// <summary>The clerk: the form's user, the record's creator and owner.</summary>
    public C15Browser RecordOwner { get; private set; } = null!;

    /// <summary>A member with no grant until a test shares the record with them.</summary>
    public C15Browser Reader { get; private set; } = null!;

    /// <summary>A designer with no form-user grant and no share: never has any access to the record.</summary>
    public C15Browser Outsider { get; private set; } = null!;

    public static async Task<C15ChallengeWorkspace> CreateAsync(StageBFixture fixture, string name)
    {
        var workspace = new C15ChallengeWorkspace(fixture);
        workspace.OrganizationOwner = await workspace.SignInAsync("owner");
        workspace.RecordOwner = await workspace.SignInAsync("clerk");
        workspace.Reader = await workspace.SignInAsync("reader");
        workspace.Outsider = await workspace.SignInAsync("designer");
        workspace.OrganizationId = workspace.RecordOwner.OrganizationId;
        Assert.All(new[] { workspace.OrganizationOwner, workspace.Reader, workspace.Outsider }, b => Assert.Equal(workspace.OrganizationId, b.OrganizationId));
        await workspace.BuildFormAsync(name);
        workspace.RecordId = await workspace.CreateRecordAsync();
        return workspace;
    }

    /// <summary>A further browser session of a persona (a second session of the same user is a different Authority session).</summary>
    public async Task<C15Browser> SignInAsync(string personaKey)
    {
        var browser = await C15Browser.SignInAsync(personaKey, Transcript);
        browsers.Add(browser);
        return browser;
    }

    public static string Passphrase(string label) => $"c15 {label} passphrase {Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}";

    // ---- form and record ----

    private async Task BuildFormAsync(string name)
    {
        var designer = OrganizationOwner;
        var created = await designer.PostAsync("/api/v1/form-definitions/designer", new
        {
            formDefinitionName = $"C15 challenge {name} {Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}",
            formDefinitionDescription = "synthetic C15 Stage B form",
            formUserUserIds = new[] { RecordOwner.UserId },
            formUserTeamIds = Array.Empty<Guid>(),
        });
        Assert.True(created.Status == HttpStatusCode.Created, "create form failed: " + created.Body);
        FormDefinitionId = created.Root.GetProperty("summary").GetProperty("formDefinitionId").GetGuid();
        var given = await AddFieldAsync(GivenNameKey, "Given name", "String");
        var family = await AddFieldAsync(FamilyNameKey, "Family name", "String");
        DocumentFieldId = await AddFieldAsync("case_documents", "Case documents", "File");

        var layout = StageBScenario.Layout("C15 challenge", StageBScenario.Section("identity", "Identity",
            StageBScenario.Field(given, "text", "Given name", 2, validation: new { maxLength = 100 }),
            StageBScenario.Field(family, "text", "Family name", 2, validation: new { maxLength = 100 }),
            JsonSerializer.Serialize(new { kind = "documentCollection", fieldDefinitionId = DocumentFieldId, label = "Case documents", layout = new { columnSpan = 4, startOnNewRow = true }, upload = new { allowMultiple = true, maxFiles = 5, maxFileSizeBytes = 1024 * 1024, allowedContentTypes = new[] { "text/plain", "application/octet-stream" } } })));
        await PublishFirstVersionAsync(FormDefinitionId, layout);
    }

    private async Task PublishFirstVersionAsync(Guid formDefinitionId, string layout)
    {
        var designer = OrganizationOwner;
        var detail = await designer.GetAsync($"/api/v1/form-definitions/{formDefinitionId:D}");
        Assert.True(detail.IsSuccess, detail.Body);
        var draftRevision = detail.Root.GetProperty("draft").ValueKind == JsonValueKind.Object ? detail.Root.GetProperty("draft").GetProperty("draftRevision").GetInt64() : 0;
        var saved = await designer.PutAsync($"/api/v1/form-definitions/{formDefinitionId:D}/draft", new { expectedDraftRevision = draftRevision, layoutJson = layout });
        Assert.True(saved.IsSuccess, "save draft failed: " + saved.Body);
        var published = await designer.PostAsync($"/api/v1/form-definitions/{formDefinitionId:D}/publish", new { expectedDraftRevision = saved.Root.GetProperty("draftRevision").GetInt64(), expectedCurrentVersionNumber = 0, changeReason = "C15 Stage B" });
        Assert.True(published.Status == HttpStatusCode.Created, "publish failed: " + published.Body);
    }

    private Task<Guid> AddFieldAsync(string key, string name, string dataType) => AddFieldAsync(FormDefinitionId, key, name, dataType);

    private async Task<Guid> AddFieldAsync(Guid formDefinitionId, string key, string name, string dataType)
    {
        var added = await OrganizationOwner.PostAsync($"/api/v1/form-definitions/{formDefinitionId:D}/fields", new { fieldKey = key, fieldDisplayName = name, fieldDescription = string.Empty, fieldDataType = dataType });
        Assert.True(added.Status == HttpStatusCode.Created, $"add field {key} failed: " + added.Body);
        return added.Root.GetProperty("fieldDefinitionId").GetGuid();
    }

    private async Task<Guid> CreateRecordAsync()
    {
        var created = await RecordOwner.PostAsync($"/api/v1/form-definitions/{FormDefinitionId:D}/records", new
        {
            values = new Dictionary<string, string>(StringComparer.Ordinal) { [GivenNameKey] = GivenName, [FamilyNameKey] = "Synthetic" },
            ownerTeamId = (Guid?)null,
        });
        Assert.True(created.Status == HttpStatusCode.Created, "create record failed: " + created.Body);
        var id = created.Root.GetProperty("formRecordId").GetGuid();
        var projection = await RecordOwner.GetAsync($"/api/v1/form-records/{id:D}/projection");
        Assert.True(projection.IsSuccess, "record projection failed: " + projection.Body);
        return id;
    }

    public Task<C15Response> ProjectionAsync(C15Browser browser, Guid? recordId = null) => browser.GetAsync($"/api/v1/form-records/{recordId ?? RecordId:D}/projection");

    /// <summary>
    /// C15 review (ancestor unlock): a child form (the clerk its form user), a related-record list from the workspace form to it, and one
    /// child record of the workspace record, created by the record owner. Call it before enabling a challenge: creating a child needs an
    /// unlocked edit of the parent.
    /// </summary>
    public async Task<Guid> CreateChildRecordAsync()
    {
        var created = await OrganizationOwner.PostAsync("/api/v1/form-definitions/designer", new
        {
            formDefinitionName = $"C15 challenge child {Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}",
            formDefinitionDescription = "synthetic C15 Stage B child form",
            formUserUserIds = new[] { RecordOwner.UserId },
            formUserTeamIds = Array.Empty<Guid>(),
        });
        Assert.True(created.Status == HttpStatusCode.Created, "create child form failed: " + created.Body);
        var childFormId = created.Root.GetProperty("summary").GetProperty("formDefinitionId").GetGuid();
        var note = await AddFieldAsync(childFormId, ChildNoteKey, "Note", "String");
        await PublishFirstVersionAsync(childFormId, StageBScenario.Layout("C15 child", StageBScenario.Section("main", "Note", StageBScenario.Field(note, "text", "Note", 4, validation: new { maxLength = 200 }))));

        var relationship = await OrganizationOwner.PostAsync($"/api/v1/form-definitions/{FormDefinitionId:D}/relationships", new
        {
            childFormDefinitionId = childFormId, relationshipDefinitionKey = "c15_child_notes", relationshipDisplayName = "Child notes", minimumChildCount = 0, maximumChildCount = 5,
        });
        Assert.True(relationship.Status == HttpStatusCode.Created, "create relationship failed: " + relationship.Body);
        var child = await RecordOwner.PostAsync($"/api/v1/form-records/{RecordId:D}/related", new
        {
            formRelationshipDefinitionId = relationship.Root.GetProperty("formRelationshipDefinitionId").GetGuid(),
            values = new Dictionary<string, string>(StringComparer.Ordinal) { [ChildNoteKey] = ChildNote },
        });
        Assert.True(child.Status == HttpStatusCode.Created, "create child record failed: " + child.Body);
        var childId = child.Root.GetProperty("formRecordId").GetGuid();
        await AssertChildReadsAsync(RecordOwner, childId);
        return childId;
    }

    /// <summary>Asserts the caller reads the child record's note.</summary>
    public async Task AssertChildReadsAsync(C15Browser browser, Guid childId)
    {
        var projection = await ProjectionAsync(browser, childId);
        Assert.True(projection.IsSuccess, $"{browser.PersonaKey} could not read the child: {projection.Status} {projection.Body}");
        Assert.Contains(projection.Root.GetProperty("record").GetProperty("values").EnumerateArray(), v => v.GetProperty("fieldKey").GetString() == ChildNoteKey && v.GetProperty("stringValue").GetString() == ChildNote);
    }

    /// <summary>Asserts the child record is locked for the caller: 403 RECORD_CHALLENGE_REQUIRED and no note in the body.</summary>
    public async Task AssertChildLockedAsync(C15Browser browser, Guid childId)
    {
        var projection = await ProjectionAsync(browser, childId);
        Assert.True(projection.Status == HttpStatusCode.Forbidden && projection.ErrorCode == "RECORD_CHALLENGE_REQUIRED", $"{browser.PersonaKey} expected the child locked: {projection.Status} {projection.Body}");
        Assert.DoesNotContain(ChildNote, projection.Body, StringComparison.Ordinal);
    }

    public static string[] VisibleKeys(C15Response projection) =>
        [.. projection.Root.GetProperty("record").GetProperty("values").EnumerateArray().Select(v => v.GetProperty("fieldKey").GetString()!).Order(StringComparer.Ordinal)];

    /// <summary>Asserts the caller reads the record content (and the given name, decrypted).</summary>
    public async Task AssertReadsAsync(C15Browser browser, params string[] expectedKeys)
    {
        var projection = await ProjectionAsync(browser);
        Assert.True(projection.IsSuccess, $"{browser.PersonaKey} could not read: {projection.Status} {projection.Body}");
        Assert.Equal(expectedKeys.Order(StringComparer.Ordinal), VisibleKeys(projection));
        Assert.Contains(projection.Root.GetProperty("record").GetProperty("values").EnumerateArray(), v => v.GetProperty("fieldKey").GetString() == GivenNameKey && v.GetProperty("stringValue").GetString() == GivenName);
    }

    /// <summary>Asserts the record is locked for the caller: 403 RECORD_CHALLENGE_REQUIRED and no field value in the body.</summary>
    public async Task AssertLockedAsync(C15Browser browser)
    {
        var projection = await ProjectionAsync(browser);
        Assert.True(projection.Status == HttpStatusCode.Forbidden && projection.ErrorCode == "RECORD_CHALLENGE_REQUIRED", $"{browser.PersonaKey} expected locked: {projection.Status} {projection.Body}");
        Assert.DoesNotContain(GivenName, projection.Body, StringComparison.Ordinal);
    }

    // ---- documents ----

    /// <summary>The record owner uploads and commits one document (begin → chunks → complete → scanned → commit).</summary>
    public async Task<Guid> UploadAsync(string fileName, byte[] bytes)
    {
        var owner = RecordOwner;
        var begun = await owner.PostAsync("/api/v1/upload-sessions", new { formRecordId = RecordId, fieldDefinitionId = DocumentFieldId, originalFileName = fileName, contentType = "text/plain", sizeBytes = bytes.LongLength, replacesFileAttachmentId = (Guid?)null });
        Assert.True(begun.Status == HttpStatusCode.Created, "begin upload failed: " + begun.Body);
        var sessionId = begun.Root.GetProperty("uploadSessionId").GetGuid();
        var chunkSize = begun.Root.GetProperty("chunkSizeBytes").GetInt32();
        var chunks = begun.Root.GetProperty("expectedChunkCount").GetInt32();
        for (var index = 0; index < chunks; index++)
        {
            var receipt = await owner.PutBytesAsync($"/api/v1/upload-sessions/{sessionId:D}/chunks/{index}", [.. bytes.Skip(index * chunkSize).Take(chunkSize)]);
            Assert.True(receipt.IsSuccess, $"chunk {index} failed: " + receipt.Body);
        }

        var completed = await owner.PostAsync($"/api/v1/upload-sessions/{sessionId:D}/complete", null);
        Assert.True(completed.IsSuccess, "complete failed: " + completed.Body);
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(4);
        string state;
        do
        {
            var session = await owner.GetAsync($"/api/v1/upload-sessions/{sessionId:D}");
            Assert.True(session.IsSuccess, "session read failed: " + session.Body);
            state = session.Root.GetProperty("sessionState").GetString()!;
            if (state is "Processed" or "Rejected" or "Failed")
            {
                break;
            }

            await Task.Delay(500);
        }
        while (DateTime.UtcNow < deadline);
        Assert.Equal("Processed", state);
        var committed = await owner.PostAsync($"/api/v1/upload-sessions/{sessionId:D}/commit", null);
        Assert.True(committed.IsSuccess, "commit failed: " + committed.Body);
        Assert.True((await ProjectionAsync(owner)).IsSuccess);
        return committed.Root.GetProperty("fileAttachmentId").GetGuid();
    }

    public Task<C15Response> DownloadAsync(C15Browser browser, Guid fileAttachmentId) => browser.GetAsync($"/api/v1/form-records/{RecordId:D}/documents/{fileAttachmentId:D}/download");

    // ---- shares ----

    public async Task<Guid> ShareAsync(C15Browser recipient, string role, string[] fieldKeys, Guid? document = null)
    {
        var documents = document is { } attachment ? new object[] { new { fileAttachmentId = attachment, canDownloadDocument = true, canReplaceDocument = false } } : null;
        var created = await RecordOwner.PostAsync($"/api/v1/form-records/{RecordId:D}/shares", new
        {
            useDevelopmentStepUp = true, recipientUserId = recipient.UserId, recipientTeamId = (Guid?)null, recipientRole = role, fieldKeys, documents,
            shareExpiresOn = (DateTimeOffset?)null, parentRecordShareId = (Guid?)null,
        });
        Assert.True(created.IsSuccess, "create share failed: " + created.Body);
        await WaitGateReadyAsync();
        return created.Root.GetProperty("recordShareId").GetGuid();
    }

    public async Task RevokeShareAsync(Guid recordShareId)
    {
        var revoked = await RecordOwner.PostAsync($"/api/v1/form-records/{RecordId:D}/shares/{recordShareId:D}/revoke?useDevelopmentStepUp=true", null);
        Assert.True(revoked.IsSuccess, "revoke share failed: " + revoked.Body);
        await WaitGateReadyAsync();
    }

    // ---- challenge ----

    public Task<C15Response> SecurityAsync(C15Browser browser, Guid? recordId = null) => browser.GetAsync($"/api/v1/form-records/{recordId ?? RecordId:D}/security");

    public Task<C15Response> ConfigureAsync(C15Browser browser, string action, string? secret, bool stepUp = true, int? lifetime = null, long? expectedVersion = null) =>
        browser.PutAsync($"/api/v1/form-records/{RecordId:D}/security/challenge", new
        {
            challengeAction = action, challengeSecret = secret, unlockLifetimeMinutes = lifetime, expectedChallengePolicyVersion = expectedVersion, useDevelopmentStepUp = stepUp,
        });

    /// <summary>The record owner enables the passphrase challenge with step-up; returns the new state.</summary>
    public async Task<C15Response> EnableAsync(string secret, int lifetime = 15)
    {
        var enabled = await ConfigureAsync(RecordOwner, "Enable", secret, lifetime: lifetime, expectedVersion: 0);
        Assert.True(enabled.IsSuccess, "enable challenge failed: " + enabled.Body);
        await WaitGateReadyAsync();
        return enabled;
    }

    public Task<C15Response> VerifyAsync(C15Browser browser, string secret, Guid? recordId = null) => browser.PostAsync($"/api/v1/form-records/{recordId ?? RecordId:D}/challenge/verify", new { challengeSecret = secret });

    public Task<C15Response> RevokeUnlocksAsync(C15Browser browser, bool stepUp = true) => browser.PostAsync($"/api/v1/form-records/{RecordId:D}/challenge/revoke-unlocks", new { useDevelopmentStepUp = stepUp });

    public async Task WaitGateReadyAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
        while (true)
        {
            var gate = await Fixture.Authority.GateAsync(OrganizationId);
            if (gate.GetProperty("projection_gate_state").GetString() == "Ready")
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "organization gate did not open: " + gate.GetRawText());
            await Task.Delay(200);
        }
    }

    /// <summary>No response body any browser of this workspace received contains any of the passphrases.</summary>
    public void AssertSecretsNeverReturned(params string[] secrets)
    {
        List<string> bodies;
        lock (Transcript)
        {
            bodies = [.. Transcript];
        }

        Assert.NotEmpty(bodies);
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(bodies, body => body.Contains(secret, StringComparison.Ordinal));
        }
    }

    public void Dispose()
    {
        foreach (var browser in browsers)
        {
            browser.Dispose();
        }
    }
}
