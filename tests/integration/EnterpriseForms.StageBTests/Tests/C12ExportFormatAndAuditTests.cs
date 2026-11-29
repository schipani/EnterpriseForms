using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C12 focused Stage B (C-211; WP-0 §3.1, §3.9, §3.10, §3.11; AC-C12-03/11/12): the JSON archive's full fidelity (layouts, child records
/// and links, documents with their versions, entry hashes), the lossy CSV (marker, quoting, BOM, CRLF, formula neutralization on real stored
/// values, numbers numeric), field and document selection, the EXPORT_* audit trail without values or file names, the Authority journal
/// digests, and the ExportReady/ExportInvalidated notifications delivered to the requester only.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C12ExportFormatAndAuditTests(StageBFixture fixture)
{
    private async Task<C12ExportHarness> HarnessAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return new C12ExportHarness(s);
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public async Task TheJsonArchiveHoldsLayoutsChildRecordsAndLinksAndEveryRetainedDocumentVersionWithMatchingEntryHashes()
    {
        var h = await HarnessAsync("c12-fmt-archive");
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        var child = await s.CreateAddressAsync(s.Clerk, record, "8 Fidelity Road", "Ottawa", "work");
        var first = Encoding.UTF8.GetBytes("c12 fidelity version one");
        var second = Encoding.UTF8.GetBytes("c12 fidelity version two, replaced");
        var attachment = await h.UploadAsync(record, "fidelity.txt", first, "text/plain");
        var replaced = await s.UploadAsync(s.Clerk, record, "fidelity-v2.txt", "text/plain", second, replacesFileAttachmentId: attachment);
        Assert.Equal(attachment, replaced.GetProperty("fileAttachmentId").GetGuid());
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantExporterAsync(s.AddressFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, documents: true, related: true, records: [record]));
        var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
        var manifest = C12ExportHarness.JsonOf(entries["manifest.json"]);
        Assert.Equal("JsonArchive", manifest.GetProperty("format").GetString());
        Assert.False(manifest.GetProperty("lossy").GetBoolean());
        Assert.Equal("America/Toronto", manifest.GetProperty("valueConventions").GetProperty("dateTimeTimeZone").GetString());
        Assert.True(manifest.GetProperty("identityMapping").GetProperty("reimportRequiresIdentityMapping").GetBoolean());

        // Records, child link and layouts.
        var parentEntry = C12ExportHarness.JsonOf(entries[$"records/{record:D}.json"]);
        var childEntry = C12ExportHarness.JsonOf(entries[$"records/{child:D}.json"]);
        Assert.Equal([child], parentEntry.GetProperty("childFormRecordIds").EnumerateArray().Select(c => c.GetGuid()).ToList());
        Assert.Equal(s.AddressFormId, childEntry.GetProperty("formDefinitionId").GetGuid());
        Assert.Contains(childEntry.GetProperty("values").EnumerateArray(), v => v.GetProperty("fieldDefinitionId").GetGuid() == s.AddressFields["city_name"] && v.GetProperty("value").GetString() == "Ottawa");
        var option = childEntry.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("fieldDefinitionId").GetGuid() == s.AddressFields["address_kind"]);
        Assert.Equal("Work", option.GetProperty("optionLabel").GetString());
        Assert.Equal(JsonValueKind.String, option.GetProperty("fieldOptionId").ValueKind);
        var arrest = parentEntry.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("fieldDefinitionId").GetGuid() == s.AccusedFields["arrest_time"]).GetProperty("value").GetString()!;
        Assert.Equal(DateTimeOffset.Parse("2026-03-08T19:30:00-05:00", CultureInfo.InvariantCulture), DateTimeOffset.Parse(arrest, CultureInfo.InvariantCulture));
        Assert.Matches(@"[+-]\d\d:\d\d$", arrest); // offset-bearing, in the chosen zone
        Assert.Equal(JsonValueKind.True, parentEntry.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("fieldDefinitionId").GetGuid() == s.AccusedFields["in_custody"]).GetProperty("value").ValueKind);
        foreach (var version in new[] { parentEntry.GetProperty("formVersionId").GetGuid(), childEntry.GetProperty("formVersionId").GetGuid() })
        {
            Assert.True(entries.ContainsKey($"layouts/{version:D}.json"), "missing layout " + version);
        }

        var layout = Encoding.UTF8.GetString(entries[$"layouts/{parentEntry.GetProperty("formVersionId").GetGuid():D}.json"]);
        Assert.Contains(s.AccusedFields["given_name"].ToString("D"), layout, StringComparison.OrdinalIgnoreCase);

        // Both document versions of a full reader, byte for byte, with the retained flag on version 1.
        var documents = parentEntry.GetProperty("documents").EnumerateArray().ToList();
        Assert.Equal([1, 2], documents.Select(d => d.GetProperty("versionNumber").GetInt32()).Order().ToList());
        Assert.True(documents.Single(d => d.GetProperty("versionNumber").GetInt32() == 1).GetProperty("retainedVersion").GetBoolean());
        Assert.False(documents.Single(d => d.GetProperty("versionNumber").GetInt32() == 2).GetProperty("retainedVersion").GetBoolean());
        Assert.Equal(first, entries[documents.Single(d => d.GetProperty("versionNumber").GetInt32() == 1).GetProperty("entryName").GetString()!]);
        Assert.Equal(second, entries[documents.Single(d => d.GetProperty("versionNumber").GetInt32() == 2).GetProperty("entryName").GetString()!]);
        Assert.All(documents, d => Assert.StartsWith($"documents/{attachment:D}/", d.GetProperty("entryName").GetString(), StringComparison.Ordinal));
        Assert.Equal(2, manifest.GetProperty("documents").GetArrayLength());

        // Every entry hash and length matches the manifest; nothing outside it except the manifest and its signature document.
        var listed = manifest.GetProperty("entries").EnumerateArray().ToDictionary(e => e.GetProperty("entryName").GetString()!, e => (Sha: e.GetProperty("sha256").GetString(), Length: e.GetProperty("byteLength").GetInt64()));
        Assert.Equal(entries.Keys.Where(k => k is not "manifest.json" and not "manifest.signature.json").Order(StringComparer.Ordinal), listed.Keys.Order(StringComparer.Ordinal));
        Assert.All(listed, e => Assert.Equal((e.Value.Sha, e.Value.Length), (Sha(entries[e.Key]), entries[e.Key].LongLength)));
        Assert.All(entries.Keys, k => Assert.False(k.Contains("..", StringComparison.Ordinal) || k.StartsWith('/') || k.Contains('\\', StringComparison.Ordinal)));
    }

    private sealed record CsvDownload(int Status, byte[] Bytes, string? ContentDisposition, string? ContentType);

    private static async Task<CsvDownload> RawDownloadAsync(C12ExportHarness h, TestUser user, string session, Guid job)
    {
        var authorization = await h.AuthorizeDownloadAsync(user, session, job);
        using var http = new HttpClient { BaseAddress = new Uri(StageBFixture.ApiBaseAddress) };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/exports/{job:D}/content?downloadAuthorizationId={authorization:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", h.Scenario.Token(user));
        request.Headers.Add("X-Testing-Session-Digest", session);
        using var response = await http.SendAsync(request);
        return new CsvDownload((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(), response.Content.Headers.ContentDisposition?.ToString(), response.Content.Headers.ContentType?.ToString());
    }

    private static List<List<string>> ParseCsv(string text)
    {
        // RFC 4180 with every field quoted: "..." separated by commas, CRLF between records, "" escapes a quote.
        var rows = new List<List<string>>();
        var row = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            Assert.Equal('"', text[i]);
            var cell = new StringBuilder();
            i++;
            while (true)
            {
                if (text[i] == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i += 2;
                        continue;
                    }

                    i++;
                    break;
                }

                cell.Append(text[i++]);
            }

            row.Add(cell.ToString());
            if (i < text.Length && text[i] == ',')
            {
                i++;
                continue;
            }

            Assert.Equal("\r\n", text.Substring(i, 2));
            i += 2;
            rows.Add(row);
            row = [];
        }

        return rows;
    }

    [Fact]
    public async Task TheCsvIsLossyMarkedFullyQuotedWithBomAndCrlfNeutralizesFormulaPrefixesInStoredValuesAndKeepsNumbersNumeric()
    {
        var h = await HarnessAsync("c12-fmt-csv");
        var s = h.Scenario;
        var prefixes = new (string Key, string Value)[]
        {
            ("eq_text", "=SUM(A1:A9)"), ("plus_text", "+1+1"), ("minus_text", "-2+3"), ("at_text", "@cmd"), ("tab_text", "\tTAB"), ("cr_text", "\rCR"),
            ("fw_eq_text", "\uFF1DHYPERLINK(\"x\")"), ("fw_plus_text", "\uFF0Bx"), ("fw_minus_text", "\uFF0Dy"), ("fw_at_text", "\uFF20z"),
            ("plain_text", "plain, with \"quotes\""),
        };
        var form = await s.CreateFormAsync("CsvProbe " + s.Name, s.Clerk);
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var (key, _) in prefixes)
        {
            ids[key] = await s.AddFieldAsync(form, key, key, "String");
        }

        ids["count_number"] = await s.AddFieldAsync(form, "count_number", "Count", "Integer");
        ids["amount_number"] = await s.AddFieldAsync(form, "amount_number", "Amount", "Decimal");
        var elements = prefixes.Select(p => StageBScenario.Field(ids[p.Key], "text", p.Key, 2)).Concat([StageBScenario.Field(ids["count_number"], "number", "Count", 2), StageBScenario.Field(ids["amount_number"], "decimal", "Amount", 2)]).ToArray();
        await s.SaveDraftAsync(form, StageBScenario.Layout("CsvProbe", StageBScenario.Section("main", "Main", elements)));
        await s.PublishAsync(form, "csv probe");
        var values = prefixes.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        values["count_number"] = "-5";
        values["amount_number"] = "-12.5";
        var created = await s.Fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/records", s.Token(s.Clerk), new { values, ownerTeamId = (Guid?)null });
        Assert.True(created.IsSuccess, created.Body);
        var record = created.Root.GetProperty("formRecordId").GetGuid();
        var stored = (await s.WaitProjectionAsync(s.Clerk, record)).Root.GetProperty("record").GetProperty("values").EnumerateArray()
            .ToDictionary(v => v.GetProperty("fieldKey").GetString()!, v => v.GetProperty("stringValue").GetString()!, StringComparer.Ordinal);

        await h.GrantExporterAsync(form, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(form, format: "Csv"));
        var download = await RawDownloadAsync(h, s.Clerk, session, job);
        Assert.Equal(200, download.Status);
        Assert.Matches(@"export-\d{8}-\d{4}-[0-9a-f]{8}\.lossy\.csv", download.ContentDisposition ?? string.Empty);
        Assert.StartsWith("text/csv", download.ContentType, StringComparison.Ordinal);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, download.Bytes[..3]);
        var text = Encoding.UTF8.GetString(download.Bytes, 3, download.Bytes.Length - 3);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        var rows = ParseCsv(text);
        Assert.Equal(2, rows.Count);
        var header = rows[0];
        var row = rows[1];
        Assert.Equal(header.Count, row.Count);
        string Cell(string label) => row[header.IndexOf(label)];

        var notes = new List<string>();
        foreach (var (key, _) in prefixes)
        {
            var value = stored.GetValueOrDefault(key);
            if (value is null)
            {
                notes.Add(key + ": not stored");
                continue;
            }

            var cell = Cell(key);
            var needs = value.Length > 0 && "=+-@\t\r\n\uFF1D\uFF0B\uFF0D\uFF20".Contains(value[0], StringComparison.Ordinal);
            Assert.Equal(needs ? "'" + value : value, cell);
            if (!needs && key != "plain_text")
            {
                notes.Add(key + ": stored without its prefix (" + JsonSerializer.Serialize(value) + ")");
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine("CSV probe notes: " + (notes.Count == 0 ? "every prefix stored as entered" : string.Join("; ", notes)));
        Assert.False(notes.Any(n => n.StartsWith("eq_text", StringComparison.Ordinal) || n.StartsWith("plus_text", StringComparison.Ordinal) || n.StartsWith("at_text", StringComparison.Ordinal) || n.StartsWith("fw_", StringComparison.Ordinal)), string.Join("; ", notes));
        Assert.Equal("-5", Cell("Count"));
        Assert.Equal(-12.5m, decimal.Parse(Cell("Amount"), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture));
        Assert.Equal(["formRecordId", "formVersionId", "contentRevision"], header.Take(3).ToList());
        Assert.Equal(record.ToString("D"), row[0]);

        // The CSV's Authority statement binds its bytes (contentSha256) and marks the format.
        var signature = await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}/manifest-signature", s.Clerk, session, null);
        Assert.True(signature.IsSuccess, signature.Body);
        var statement = C12ExportHarness.JsonOf(Convert.FromBase64String(signature.Root.GetProperty("statementBase64").GetString()!));
        Assert.Equal(Sha(download.Bytes), statement.GetProperty("contentSha256").GetString());
        Assert.Equal("Csv", statement.GetProperty("format").GetString());
        Assert.True(h.BusinessScalar($"SELECT export_format_name FROM export_jobs WHERE export_job_id = '{job:D}';") == "Csv");
    }

    [Fact]
    public async Task FieldSelectionIsHonouredAndDocumentsAppearOnlyWhenRequested()
    {
        var h = await HarnessAsync("c12-fmt-selection");
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        await h.UploadAsync(record, "selection.txt", Encoding.UTF8.GetBytes("c12 selection document"), "text/plain");
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var given = s.AccusedFields["given_name"];
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [record], fields: [given]));
        var entries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, job));
        var entry = C12ExportHarness.JsonOf(entries[$"records/{record:D}.json"]);
        Assert.Equal([given], entry.GetProperty("values").EnumerateArray().Select(v => v.GetProperty("fieldDefinitionId").GetGuid()).Distinct().ToList());
        Assert.Empty(entry.GetProperty("documents").EnumerateArray());
        Assert.DoesNotContain(entries.Keys, k => k.StartsWith("documents/", StringComparison.Ordinal));
        var manifest = C12ExportHarness.JsonOf(entries["manifest.json"]);
        Assert.Equal([given], manifest.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("fieldDefinitionId").GetGuid()).ToList());
        Assert.DoesNotContain("Synthetic", Encoding.UTF8.GetString(entries[$"records/{record:D}.json"]), StringComparison.Ordinal); // family_name not selected

        var withDocuments = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, documents: true, records: [record]));
        var documentEntries = C12ExportHarness.Entries(await h.DownloadReadyAsync(s.Clerk, session, withDocuments));
        Assert.Contains(documentEntries.Keys, k => k.StartsWith("documents/", StringComparison.Ordinal) && k.EndsWith("selection.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheExportAuditTrailIsCompleteAndCarriesNoValuesOrFileNamesAndTheAuthorityJournalHoldsTheDigests()
    {
        var h = await HarnessAsync("c12-fmt-audit");
        var s = h.Scenario;
        const string GivenName = "Zebulon-C12-Audit";
        const string FileName = "c12-audit-secret-name.txt";
        const string Contents = "c12 audit document contents marker";
        var record = await s.CreateAccusedAsync(s.Clerk, StageBScenario.AccusedValues(GivenName, "Quixote-C12"));
        await h.UploadAsync(record, FileName, Encoding.UTF8.GetBytes(Contents), "text/plain");
        var session = await h.SessionAsync(s.Clerk);
        var refused = await h.SubmitAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true));
        Assert.Equal("EXPORT_PERMISSION_REQUIRED", refused.ErrorCode);
        await h.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var job = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true));
        await h.DownloadReadyAsync(s.Clerk, session, job);
        var cancelled = await h.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        Assert.True((await h.CancelAsync(s.Clerk, session, cancelled)).IsSuccess);

        var tenant = $"tenant_id = '{s.OrganizationId:D}'";
        foreach (var action in new[] { "EXPORT_REFUSED", "EXPORT_REQUESTED", "EXPORT_RECORD_INCLUDED", "EXPORT_GENERATED", "EXPORT_DOWNLOAD_STARTED", "EXPORT_DOWNLOADED", "EXPORT_CANCELLED" })
        {
            Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE {tenant} AND event_action = '{action}';") >= 1, "missing audit action " + action);
        }

        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE {tenant} AND event_action = 'EXPORT_RECORD_INCLUDED' AND target_entity_id = '{job:D}' AND form_record_id = '{record:D}';"));
        var manifestDigest = h.BusinessScalar($"SELECT manifest_sha256_hex FROM export_jobs WHERE export_job_id = '{job:D}';");
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE {tenant} AND event_action = 'EXPORT_GENERATED' AND event_metadata_json::text LIKE '%{manifestDigest}%';"));
        foreach (var needle in new[] { GivenName, "Quixote-C12", FileName, Contents })
        {
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE {tenant} AND event_action LIKE 'EXPORT%' AND (coalesce(event_metadata_json::text, '') LIKE '%{needle}%' OR coalesce(event_description, '') LIKE '%{needle}%');"));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_jobs WHERE {tenant} AND row_to_json(export_jobs)::text LIKE '%{needle}%';"));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM export_job_records WHERE {tenant} AND row_to_json(export_job_records)::text LIKE '%{needle}%';"));
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE {tenant} AND row_to_json(user_notifications)::text LIKE '%{needle}%';"));
        }

        // The Authority journal holds the scope and record-set digests, the manifest digest and the download authorization (independent evidence).
        string Journal(string kind) => h.Fixture.Stack.AuthorityObserverSql($"SELECT coalesce(string_agg(journal_event_body_json::text, '\n'), '') FROM security_journal_entries WHERE organization_id = '{s.OrganizationId:D}' AND journal_event_kind = '{kind}' AND journal_event_body_json::text LIKE '%{job:D}%';");
        var authorized = Journal("ExportAuthorized");
        Assert.Contains(h.BusinessScalar($"SELECT record_set_digest_hex FROM export_jobs WHERE export_job_id = '{job:D}';"), authorized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(h.BusinessScalar($"SELECT scope_digest_hex FROM export_jobs WHERE export_job_id = '{job:D}';"), authorized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(manifestDigest, Journal("ExportPublished"), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(string.Empty, Journal("ExportDownloadAuthorized"));
        Assert.NotEqual(string.Empty, Journal("ExportDownloadStarted"));
        foreach (var needle in new[] { GivenName, FileName, Contents })
        {
            Assert.Equal("0", h.Fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM security_journal_entries WHERE organization_id = '{s.OrganizationId:D}' AND journal_event_body_json::text LIKE '%{needle}%';").Trim());
        }
    }

    [Fact]
    public async Task ExportReadyAndExportInvalidatedNotifyTheRequesterOnlyAndNobodyElseSeesTheJob()
    {
        var h = await HarnessAsync("c12-fmt-notify");
        var s = h.Scenario;
        var record = await s.CreateAccusedAsync(s.Clerk);
        var share = await h.ShareAsync(record, s.Reader, ["given_name"]);
        await h.GrantExporterAsync(s.AccusedFormId, s.Reader, s.Clerk);
        var session = await h.SessionAsync(s.Reader);
        var job = await h.ReadyExportAsync(s.Reader, session, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE target_export_job_id = '{job:D}' AND notification_kind_name = 'ExportReady' AND recipient_user_id = '{s.Reader.AuthorityUserId:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE target_export_job_id = '{job:D}' AND recipient_user_id <> '{s.Reader.AuthorityUserId:D}';"));

        await h.RevokeShareAsync(record, share);
        var authorization = await h.SendAsync(HttpMethod.Post, $"/api/v1/exports/{job:D}/download-authorizations", s.Reader, session, new { useDevelopmentStepUp = true });
        if (authorization.IsSuccess)
        {
            Assert.NotEqual(200, (await h.DownloadAsync(s.Reader, session, job, authorization.Root.GetProperty("downloadAuthorizationId").GetGuid())).Status);
        }

        Assert.Equal("Invalidated", h.State(job));
        Assert.Equal("AUTHORIZATION_CHANGED", h.BusinessScalar($"SELECT invalidation_reason_code FROM export_jobs WHERE export_job_id = '{job:D}';"));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE target_export_job_id = '{job:D}' AND notification_kind_name = 'ExportInvalidated' AND recipient_user_id = '{s.Reader.AuthorityUserId:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE target_export_job_id = '{job:D}' AND recipient_user_id <> '{s.Reader.AuthorityUserId:D}';"));
        // A lost share is an authorization change, never a security incident.
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM security_incidents WHERE tenant_id = '{s.OrganizationId:D}';"));

        var readerNotices = await s.Fixture.Api.GetAsync("/api/v1/me/notifications", s.Token(s.Reader));
        Assert.True(readerNotices.IsSuccess, readerNotices.Body);
        Assert.Contains(job.ToString("D"), readerNotices.Body, StringComparison.OrdinalIgnoreCase);
        foreach (var other in new[] { s.Clerk, s.Designer, s.Administrator })
        {
            var notices = await s.Fixture.Api.GetAsync("/api/v1/me/notifications", s.Token(other));
            Assert.True(notices.IsSuccess, notices.Body);
            Assert.DoesNotContain(job.ToString("D"), notices.Body, StringComparison.OrdinalIgnoreCase);
            var otherSession = await h.SessionAsync(other);
            Assert.Equal(404, (int)(await h.SendAsync(HttpMethod.Get, $"/api/v1/exports/{job:D}", other, otherSession, null)).Status);
            Assert.DoesNotContain(job.ToString("D"), (await h.SendAsync(HttpMethod.Get, "/api/v1/me/export-jobs", other, otherSession, null)).Body, StringComparison.OrdinalIgnoreCase);
        }
    }
}
