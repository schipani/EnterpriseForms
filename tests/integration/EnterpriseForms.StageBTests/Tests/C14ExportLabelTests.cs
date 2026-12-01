using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.7, OD-C14-8 A, §11 "deterministic exports"; AC-C14-13): exports of a multilingual Accused form are
/// invariant. The same record exported by the same person with French and then Arabic as the explicit language preference yields the same
/// record entry values, the same field manifest and the same projected layout bytes; field labels in the manifest and the CSV header are the
/// source-language labels; option values keep their source label and stored option id; user-entered values are exported unaltered; the
/// exported layout carries the translations of exported elements only and never a designer <c>sourceDigest</c>. The manifest must record
/// <c>labelLanguage</c> = the form's source language (OD-C14-8 A); <see cref="TheExportManifestRecordsTheLabelLanguageOfTheSourceLabels"/>
/// checks it separately. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14ExportLabelTests(StageBFixture fixture)
{
    private async Task<(StageBScenario S, C12ExportHarness X, Guid Record)> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        await h.SaveAndPublishAsync(s.AccusedFormId, V3(s.AccusedLayout(),
            titleTranslations: RootTitles(("fr", "Accusé"), ("ar", ArabicTitle)),
            elements: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["given_name"]] = new JsonObject { ["fr"] = new JsonObject { ["label"] = Text("Prénom", DesignerDigest) }, ["ar"] = new JsonObject { ["label"] = Text(ArabicGivenName) } },
                [s.AccusedFields["family_name"]] = Labels(("fr", "Nom de famille")),
            },
            optionTranslations: new Dictionary<Guid, JsonObject> { [s.AccusedFields["case_status"]] = OptionMap((status["open"], "fr", "Ouvert"), (status["open"], "ar", ArabicOpen)) }), "multilingual");
        await h.SetNameTranslationsAsync(s.AccusedFormId, "en", ("fr", "Accusé (fiche)", null));
        var record = await s.CreateAccusedAsync(s.Clerk, StageBScenario.AccusedValues("Amélie", "الخوري"));
        var x = new C12ExportHarness(s);
        await x.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        return (s, x, record);
    }

    private async Task PreferAsync(StageBScenario s, string language)
    {
        var current = await fixture.Api.GetAsync("/api/v1/me/preferences", s.Token(s.Clerk));
        Assert.True(current.IsSuccess, current.Body);
        var saved = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/me/preferences", s.Token(s.Clerk), new
        {
            timeZonePreferenceMode = "OrganizationDefault", ianaTimeZoneId = (string?)null, dateFormatPreferenceMode = "OrganizationDefault", dateFormatPresetKey = (string?)null,
            numberFormatPreferenceMode = "OrganizationDefault", numberFormatPresetKey = (string?)null, languagePreferenceMode = "Explicit", languageCode = language,
        }, Guid.NewGuid().ToString("N"), "\"" + current.Root.GetProperty("preferenceRevision").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"");
        Assert.True(saved.IsSuccess, saved.Body);
    }

    private static string Values(JsonElement recordEntry) =>
        JsonSerializer.Serialize(recordEntry.GetProperty("values").EnumerateArray().OrderBy(v => v.GetProperty("fieldDefinitionId").GetString(), StringComparer.Ordinal).ToList());

    [Fact]
    public async Task ExportsKeepSourceLabelsAndUnalteredValuesAndAreIdenticalWhateverTheRequestersLanguage()
    {
        var (s, x, record) = await WorkspaceAsync("c14-export");
        var session = await x.SessionAsync(s.Clerk);

        await PreferAsync(s, "fr");
        var french = C12ExportHarness.Entries(await x.DownloadReadyAsync(s.Clerk, session, await x.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [record]))));
        await PreferAsync(s, "ar");
        var arabic = C12ExportHarness.Entries(await x.DownloadReadyAsync(s.Clerk, session, await x.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [record]))));

        // The record entry and its values are the same; values are stored values (unaltered user text, option key/id with the source label).
        var frenchRecord = C12ExportHarness.JsonOf(french[$"records/{record:D}.json"]);
        var arabicRecord = C12ExportHarness.JsonOf(arabic[$"records/{record:D}.json"]);
        Assert.Equal(Values(frenchRecord), Values(arabicRecord));
        string Value(string key) => frenchRecord.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("fieldDefinitionId").GetGuid() == s.AccusedFields[key]).GetProperty("value").GetString()!;
        Assert.Equal(("Amélie", "الخوري"), (Value("given_name"), Value("family_name")));
        var option = frenchRecord.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("fieldDefinitionId").GetGuid() == s.AccusedFields["case_status"]);
        Assert.Equal("Open", option.GetProperty("optionLabel").GetString());
        Assert.Equal(JsonValueKind.String, option.GetProperty("fieldOptionId").ValueKind);

        // The field manifest is the same and carries the source labels, never a translation.
        var frenchManifest = C12ExportHarness.JsonOf(french["manifest.json"]);
        var arabicManifest = C12ExportHarness.JsonOf(arabic["manifest.json"]);
        Assert.Equal(frenchManifest.GetProperty("fields").GetRawText(), arabicManifest.GetProperty("fields").GetRawText());
        var labels = frenchManifest.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("fieldDefinitionId").GetGuid(), f => f.GetProperty("fieldLabel").GetString());
        Assert.Equal(("Given name", "Family name"), (labels[s.AccusedFields["given_name"]], labels[s.AccusedFields["family_name"]]));
        foreach (var translated in new[] { "Prénom", "Nom de famille", "Ouvert", ArabicGivenName, ArabicOpen, "Accusé (fiche)" })
        {
            Assert.DoesNotContain(translated, Encoding.UTF8.GetString(french["manifest.json"]), StringComparison.Ordinal);
            Assert.DoesNotContain(translated, Encoding.UTF8.GetString(french[$"records/{record:D}.json"]), StringComparison.Ordinal);
        }

        // The projected layout is byte-identical across requesters' languages; it carries the exported elements' translations, no digest.
        var layoutName = $"layouts/{frenchRecord.GetProperty("formVersionId").GetGuid():D}.json";
        Assert.Equal(french[layoutName], arabic[layoutName]);
        var layout = Encoding.UTF8.GetString(french[layoutName]);
        Assert.Contains("Prénom", Strings(layout));
        Assert.DoesNotContain("sourceDigest", Strings(layout));
        Assert.DoesNotContain(DesignerDigest, layout, StringComparison.Ordinal);

        // CSV: source-language headers whatever the requester's language.
        var csvJob = await x.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, format: "Csv"));
        var csv = Encoding.UTF8.GetString(await x.DownloadReadyAsync(s.Clerk, session, csvJob));
        var header = csv.TrimStart('﻿').Split("\r\n")[0];
        Assert.Contains("\"Given name\"", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Prénom", header, StringComparison.Ordinal);
        Assert.DoesNotContain(ArabicGivenName, header, StringComparison.Ordinal);
        Assert.Contains("Amélie", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheExportManifestRecordsTheLabelLanguageOfTheSourceLabels()
    {
        var (s, x, record) = await WorkspaceAsync("c14-export-label-language");
        var session = await x.SessionAsync(s.Clerk);
        await PreferAsync(s, "fr");
        var entries = C12ExportHarness.Entries(await x.DownloadReadyAsync(s.Clerk, session, await x.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(Guid.Empty, records: [record]))));
        var manifest = JsonNode.Parse(entries["manifest.json"])!;
        var found = new List<string>();
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, value) in o)
                    {
                        if (key == "labelLanguage" && value is JsonValue v && v.TryGetValue<string>(out var text))
                        {
                            found.Add(text);
                        }

                        Walk(value);
                    }

                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
            }
        }

        Walk(manifest);
        Assert.True(found.Count > 0, "OD-C14-8 A: the export manifest must record labelLanguage (the form's source language); none found in manifest.json");
        Assert.All(found, language => Assert.Equal("en", language)); // the Accused form's source language, not the requester's French
    }
}
