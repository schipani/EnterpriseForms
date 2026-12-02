using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §2 invariants, §3.6, CLAUDE.md §4F "never automatically translate any user-entered field value, record
/// narrative, uploaded file … or audit text"; AC-C14-13): user-entered values, an uploaded document and audit evidence text read back exactly
/// as stored whatever the requester's interface language (explicit English, French or Arabic preference), browser language
/// (<c>Accept-Language</c>) or form display language (<c>formLang</c>/<c>lang</c> query parameters, which the API does not take and must
/// ignore). The document is compared by SHA-256 and by its original file name; the record values by their JSON; the audit evidence by the
/// stored description (shown as <c>StoredEvidence</c>) and the user-entered reason stored in the event metadata (compared as UTF-8 bytes).
/// The multilingual form carries translations of every element read here, so a translation applied to content would be visible.
/// Release-testing only (C-131): the orchestrator runs this class.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14UnalteredContentTests(StageBFixture fixture) : IDisposable
{
    private const string Explorer = "/api/v1/security/audit-events";

    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(40);

    // User-entered content in three scripts, including characters a translation or normalization would change (NFC é, Arabic, dashes, №).
    private const string GivenName = "Amélie-Ève";
    private const string FamilyName = "الخوري";
    private const string FileName = "Pièce à conviction №1 — شاهد.txt";
    private const string ArchiveReason = "Dossier clos — ne pas traduire ; سبب الإغلاق ; Closed: do not translate";

    /// <summary>The variants a requester can present: (interface preference, Accept-Language, form display language query).</summary>
    private static readonly (string Preference, string? AcceptLanguage, string Query)[] Variants =
    [
        ("en", null, string.Empty),
        ("fr", "fr-CA,fr;q=0.9,en;q=0.5", "?formLang=fr&lang=fr"),
        ("ar", "ar,fr-CA;q=0.6", "?formLang=ar&lang=ar-SA"),
        ("fr", "de-DE", "?formLang=es"),
    ];

    private readonly HttpClient http = new() { BaseAddress = new Uri(StageBFixture.ApiBaseAddress), Timeout = TimeSpan.FromMinutes(2) };

    public void Dispose() => http.Dispose();

    private static byte[] Document() => Encoding.UTF8.GetBytes("Témoignage original — ne pas traduire.\nشهادة أصلية — لا تترجم.\nOriginal statement: do not translate.\n№ 42, 1 234,56 $\n");

    private async Task<(HttpStatusCode Status, byte[] Body, string? ContentDisposition)> GetRawAsync(string path, string token, string? acceptLanguage)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken), response.Content.Headers.ContentDisposition?.ToString());
    }

    private async Task<JsonElement> GetJsonAsync(string path, string token, string? acceptLanguage)
    {
        for (var attempt = 0; ; attempt++)
        {
            var (status, body, _) = await GetRawAsync(path, token, acceptLanguage);
            var text = Encoding.UTF8.GetString(body);
            var busy = status == HttpStatusCode.ServiceUnavailable;
            if (!busy || attempt == 40)
            {
                Assert.True(status == HttpStatusCode.OK, $"{path} ({acceptLanguage}): {(int)status} {text}");
                return JsonDocument.Parse(text).RootElement.Clone();
            }

            // 503 while the content checkpoint or the audit evidence lock is pending (AUDIT_EVIDENCE_BUSY, F-M42-V1): retry like a client.
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
    }

    private async Task PreferAsync(StageBScenario s, TestUser user, string language)
    {
        var current = await fixture.Api.GetAsync("/api/v1/me/preferences", s.Token(user));
        Assert.True(current.IsSuccess, current.Body);
        var saved = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", s.Token(user), new
        {
            timeZonePreferenceMode = "OrganizationDefault", ianaTimeZoneId = (string?)null, dateFormatPreferenceMode = "OrganizationDefault", dateFormatPresetKey = (string?)null,
            numberFormatPreferenceMode = "OrganizationDefault", numberFormatPresetKey = (string?)null, languagePreferenceMode = "Explicit", languageCode = language,
        }, Guid.NewGuid().ToString("N"), "\"" + current.Root.GetProperty("preferenceRevision").GetInt64().ToString(CultureInfo.InvariantCulture) + "\"");
        Assert.True(saved.IsSuccess, saved.Body);
    }

    private static string Hex(string text) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text));

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public async Task ValuesDocumentsAndAuditEvidenceReadBackUnalteredWhateverTheRequestersLanguage()
    {
        var s = new StageBScenario(fixture, "c14-unaltered");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        await h.SaveAndPublishAsync(s.AccusedFormId, V3(s.AccusedLayout(),
            titleTranslations: RootTitles(("fr", "Accusé"), ("ar", ArabicTitle)),
            sections: new Dictionary<string, JsonObject> { ["identity"] = Titles(("fr", "Identité")), ["related"] = Titles(("fr", "Liés")) },
            elements: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["given_name"]] = Labels(("fr", "Prénom"), ("ar", ArabicGivenName)),
                [s.AccusedFields["family_name"]] = Labels(("fr", "Nom de famille"), ("es", "Apellido")),
                [s.AccusedFields["case_documents"]] = Labels(("fr", "Pièces du dossier"), ("ar", "مستندات")),
            },
            optionTranslations: new Dictionary<Guid, JsonObject> { [s.AccusedFields["case_status"]] = OptionMap((status["open"], "fr", "Ouvert"), (status["open"], "ar", ArabicOpen)) }), "multilingual");
        var record = await s.CreateAccusedAsync(s.Clerk, StageBScenario.AccusedValues(GivenName, FamilyName));
        var bytes = Document();
        var attachment = (await s.UploadAsync(s.Clerk, record, FileName, "text/plain", bytes, timeout: TimeSpan.FromMinutes(4))).GetProperty("fileAttachmentId").GetGuid();

        // ---- values and the document, read in every language variant ----
        var values = new List<string>();
        var documents = new List<string>();
        foreach (var (preference, acceptLanguage, query) in Variants)
        {
            await PreferAsync(s, s.Clerk, preference);
            var projection = await GetJsonAsync($"/api/v1/form-records/{record:D}/projection{query}", s.Token(s.Clerk), acceptLanguage);
            values.Add(projection.GetProperty("record").GetProperty("values").GetRawText());
            documents.Add(projection.GetProperty("documents").GetRawText());
            string Value(string key) => projection.GetProperty("record").GetProperty("values").EnumerateArray().Single(v => v.GetProperty("fieldKey").GetString() == key).GetProperty("stringValue").GetString()!;
            Assert.Equal((GivenName, FamilyName, "open"), (Value("given_name"), Value("family_name"), Value("case_status"))); // the option is its stored key, never a label
            Assert.Equal(FileName, projection.GetProperty("documents").EnumerateArray().Single(d => d.GetProperty("fileAttachmentId").GetGuid() == attachment).GetProperty("originalFileName").GetString());

            var download = await GetRawAsync($"/api/v1/form-records/{record:D}/documents/{attachment:D}/download{query}", s.Token(s.Clerk), acceptLanguage);
            Assert.Equal(HttpStatusCode.OK, download.Status);
            Assert.Equal(Sha256(bytes), Sha256(download.Body)); // byte-identical document
            Assert.Equal(bytes.Length, download.Body.Length);
        }

        Assert.Single(values.Distinct(StringComparer.Ordinal));
        Assert.Single(documents.Distinct(StringComparer.Ordinal));
        foreach (var translated in new[] { "Prénom", "Nom de famille", "Apellido", "Ouvert", ArabicOpen, "Pièces du dossier" })
        {
            Assert.DoesNotContain(translated, values[0], StringComparison.Ordinal);
            Assert.DoesNotContain(translated, documents[0], StringComparison.Ordinal);
        }

        // ---- audit evidence: a status change with a user-entered reason ----
        var archive = await fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/archive", s.Token(s.Clerk),
            new { expectedContentRevision = AuthorityOracle.Head(fixture.Stack, record).ContentRevision, expectedStatus = "Draft", reason = ArchiveReason });
        Assert.True(archive.IsSuccess, archive.Body);
        await s.WaitGateReadyAsync(Settle);
        var appointed = await fixture.Api.PostAsync("/api/v1/organization/security-auditors", s.Token(s.Administrator), new { userId = s.Reader.AuthorityUserId, reasonCode = "AuditCoverageAssignment", useDevelopmentStepUp = true });
        Assert.Equal(HttpStatusCode.NoContent, appointed.Status);
        await s.WaitGateReadyAsync(Settle);

        var eventId = Guid.Parse(h.Business($"SELECT audit_event_id FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND form_record_id = '{record:D}' AND event_action = 'RECORD_ARCHIVED' ORDER BY audit_sequence DESC LIMIT 1;"));
        string StoredDescriptionHex() => h.Business($"SELECT encode(convert_to(event_description, 'UTF8'), 'hex') FROM audit_events WHERE audit_event_id = '{eventId:D}';");
        string StoredReasonHex() => h.Business($"SELECT encode(convert_to(event_metadata_json::jsonb ->> 'reason', 'UTF8'), 'hex') FROM audit_events WHERE audit_event_id = '{eventId:D}';");
        var storedDescription = Encoding.UTF8.GetString(Convert.FromHexString(StoredDescriptionHex()));
        Assert.Equal("record status changed from Draft to Archived", storedDescription);
        Assert.Equal(Hex(ArchiveReason), StoredReasonHex()); // the reason is stored exactly as entered

        var details = new List<string>();
        foreach (var (preference, acceptLanguage, query) in Variants)
        {
            await PreferAsync(s, s.Reader, preference);
            var detail = await GetJsonAsync($"{Explorer}/{eventId:D}{query}", s.Token(s.Reader), acceptLanguage);
            Assert.Equal("RECORD_ARCHIVED", detail.GetProperty("event").GetProperty("action").GetString());
            Assert.Equal("StoredEvidence", detail.GetProperty("descriptionSource").GetString());
            Assert.Equal(storedDescription, detail.GetProperty("description").GetString()); // original evidence, unaltered
            Assert.DoesNotContain(ArchiveReason, detail.GetRawText(), StringComparison.Ordinal); // free text stays withheld (label only)
            Assert.Contains(detail.GetProperty("withheldMetadata").EnumerateArray(), w => w.GetProperty("key").GetString() == "reason");
            var page = await GetJsonAsync($"{Explorer}?formRecordId={record:D}&action=RECORD_ARCHIVED{query.Replace('?', '&')}", s.Token(s.Reader), acceptLanguage);
            Assert.Contains(page.GetProperty("items").EnumerateArray(), i => i.GetProperty("auditEventId").GetGuid() == eventId);
            details.Add(detail.GetProperty("description").GetString() + "|" + detail.GetProperty("descriptionSource").GetString() + "|" + detail.GetProperty("withheldMetadata").GetRawText());
        }

        Assert.Single(details.Distinct(StringComparer.Ordinal));

        // Reading in other languages changed nothing that was stored: the evidence is as recorded and the reason as entered.
        Assert.Equal(Encoding.UTF8.GetBytes(storedDescription), Convert.FromHexString(StoredDescriptionHex()));
        Assert.Equal(Hex(ArchiveReason), StoredReasonHex());
    }
}
