using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §11; release-testing only, C-131): helpers for multilingual forms on the real stack. Layouts are the
/// scenario's own Accused layout (<see cref="StageBScenario.AccusedLayout"/>) lifted to layout schema version 3 with translations nested on
/// the elements they translate (docs/dynamic-forms/layout-schema-v3.md), so every other property of the published Stage B workspace stays as
/// the other Stage B classes exercise it. Texts in Arabic, Devanagari, Han and Cyrillic are written as escapes so the source stays ASCII.
/// </summary>
public sealed class C14LocalizationHarness(StageBScenario s)
{
    /// <summary>The ten form languages in catalog order (WP-0 §3.4).</summary>
    public static readonly string[] FormLanguages = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

    /// <summary>A designer source digest (64 lowercase hex); designer metadata that must never reach a non-designer projection.</summary>
    public static readonly string DesignerDigest = new('c', 64);

    // Arabic "the accused", "first name", "open"; Devanagari "first name" (with ZWJ) and a conjunct with ZWNJ; Han; Cyrillic.
    public const string ArabicTitle = "المتهم";
    public const string ArabicGivenName = "الاسم الأول";
    public const string ArabicOpen = "مفتوح";
    public const string ArabicWithZwnj = "می‌خواهم";
    public const string HindiGivenName = "पहला नाम";
    public const string HindiWithZwj = "क्‍षेत्र";
    public const string HanGivenName = "名字";
    public const string CyrillicGivenName = "Имя";

    public StageBScenario Scenario { get; } = s;

    public StageBFixture Fixture => Scenario.Fixture;

    public static void Note(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);

    // ------------------------------------------------------------------ layout texts

    /// <summary>One translated text <c>{ "text": …, "sourceDigest"?: … }</c>.</summary>
    public static JsonObject Text(string text, string? sourceDigest = null)
    {
        var node = new JsonObject { ["text"] = text };
        if (sourceDigest is not null)
        {
            node["sourceDigest"] = sourceDigest;
        }

        return node;
    }

    /// <summary>A field/list/collection translation map with a label (and optional help text) per language.</summary>
    public static JsonObject Labels(params (string Language, string Label)[] labels)
    {
        var map = new JsonObject();
        foreach (var (language, label) in labels)
        {
            map[language] = new JsonObject { ["label"] = Text(label) };
        }

        return map;
    }

    /// <summary>A section translation map with a title per language.</summary>
    public static JsonObject Titles(params (string Language, string Title)[] titles)
    {
        var map = new JsonObject();
        foreach (var (language, title) in titles)
        {
            map[language] = new JsonObject { ["title"] = Text(title) };
        }

        return map;
    }

    /// <summary>A root title translation map (<c>titleTranslations</c>).</summary>
    public static JsonObject RootTitles(params (string Language, string Title)[] titles)
    {
        var map = new JsonObject();
        foreach (var (language, title) in titles)
        {
            map[language] = Text(title);
        }

        return map;
    }

    /// <summary>A draft dropdown's <c>optionTranslations</c>: option id → language → text.</summary>
    public static JsonObject OptionMap(params (Guid Option, string Language, string Label)[] entries)
    {
        var map = new JsonObject();
        foreach (var group in entries.GroupBy(e => e.Option))
        {
            var languages = new JsonObject();
            foreach (var entry in group)
            {
                languages[entry.Language] = Text(entry.Label);
            }

            map[group.Key.ToString("D")] = languages;
        }

        return map;
    }

    /// <summary>
    /// A version 3 layout derived from <paramref name="layoutJson"/>: source language, root title translations, section translations by
    /// section key, element translations by field or relationship id, and dropdown option translations by field id. Unlisted elements keep
    /// no translations; every other property is unchanged.
    /// </summary>
    public static string V3(string layoutJson, string sourceLanguage = "en", JsonObject? titleTranslations = null, IReadOnlyDictionary<string, JsonObject>? sections = null,
        IReadOnlyDictionary<Guid, JsonObject>? elements = null, IReadOnlyDictionary<Guid, JsonObject>? optionTranslations = null, Action<JsonObject>? alter = null)
    {
        var root = JsonNode.Parse(layoutJson)!.AsObject();
        root["layoutSchemaVersion"] = 3;
        root["sourceLanguage"] = sourceLanguage;
        if (titleTranslations is not null)
        {
            root["titleTranslations"] = titleTranslations.DeepClone();
        }

        foreach (var section in root["sections"]!.AsArray().Select(n => n!.AsObject()))
        {
            if (sections is not null && sections.TryGetValue((string)section["sectionKey"]!, out var sectionMap))
            {
                section["translations"] = sectionMap.DeepClone();
            }

            foreach (var element in section["elements"]!.AsArray().Select(n => n!.AsObject()))
            {
                var id = Guid.Parse((string?)element["fieldDefinitionId"] ?? (string)element["formRelationshipDefinitionId"]!);
                if (elements is not null && elements.TryGetValue(id, out var elementMap))
                {
                    element["translations"] = elementMap.DeepClone();
                }

                if (optionTranslations is not null && optionTranslations.TryGetValue(id, out var optionMap))
                {
                    element["optionTranslations"] = optionMap.DeepClone();
                }
            }
        }

        alter?.Invoke(root);
        return root.ToJsonString();
    }

    // ------------------------------------------------------------------ designer calls

    /// <summary>The option ids of a dropdown field by option key (the designer's form detail).</summary>
    public async Task<Dictionary<string, Guid>> OptionIdsAsync(Guid formId, string fieldKey)
    {
        var detail = await Scenario.GetFormAsync(formId);
        return detail.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("fieldKey").GetString() == fieldKey).GetProperty("options").EnumerateArray()
            .ToDictionary(o => o.GetProperty("optionKey").GetString()!, o => o.GetProperty("fieldOptionId").GetGuid(), StringComparer.Ordinal);
    }

    /// <summary>A raw draft save (the caller asserts the outcome); the expected revision defaults to the current one.</summary>
    public async Task<HttpResult> SaveDraftRawAsync(Guid formId, string layoutJson, long? expectedDraftRevision = null, TestUser? user = null) =>
        await Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formId:D}/draft", Scenario.Token(user ?? Scenario.Designer),
            new { expectedDraftRevision = expectedDraftRevision ?? await Scenario.CurrentDraftRevisionAsync(formId), layoutJson }, null);

    /// <summary>Saves the draft (asserting success) and publishes it; returns the publish response (a <c>FormVersionResponse</c>).</summary>
    public async Task<JsonElement> SaveAndPublishAsync(Guid formId, string layoutJson, string reason)
    {
        var saved = await SaveDraftRawAsync(formId, layoutJson);
        Assert.True(saved.IsSuccess, "save draft failed: " + saved.Body);
        var published = await Scenario.PublishAsync(formId, reason);
        Assert.True(published.GetProperty("authorityRegistered").GetBoolean(), "the published version must be registered with the Authority: " + published.GetRawText());
        return published;
    }

    public Task<HttpResult> RestoreToDraftAsync(Guid formId, Guid formVersionId) =>
        Fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/restore-draft", Scenario.Token(Scenario.Designer), new { fromFormVersionId = formVersionId });

    public Task<HttpResult> CompareAsync(Guid formId, string from, string to, TestUser? user = null) =>
        Fixture.Api.GetAsync($"/api/v1/form-definitions/{formId:D}/versions/compare?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}", Scenario.Token(user ?? Scenario.Designer));

    public Task<HttpResult> ImpactAsync(Guid formId, long draftRevision, TestUser? user = null) =>
        Fixture.Api.GetAsync($"/api/v1/form-definitions/{formId:D}/publish-impact?expectedDraftRevision={draftRevision.ToString(CultureInfo.InvariantCulture)}", Scenario.Token(user ?? Scenario.Designer));

    // ------------------------------------------------------------------ name translations

    public Task<HttpResult> GetNameTranslationsAsync(Guid formId, TestUser user) =>
        Fixture.Api.GetAsync($"/api/v1/form-definitions/{formId:D}/name-translations", Scenario.Token(user));

    public Task<HttpResult> PutNameTranslationsAsync(Guid formId, TestUser user, string? ifMatch, string nameSourceLanguage, params (string Language, string Name, string? Description)[] translations) =>
        Fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formId:D}/name-translations", Scenario.Token(user),
            new { nameSourceLanguage, translations = translations.Select(t => new { languageCode = t.Language, formDefinitionName = t.Name, formDefinitionDescription = t.Description }).ToArray() },
            Guid.NewGuid().ToString("N"), ifMatch);

    /// <summary>The ETag of a name translation map response (<c>"{nameTranslationsRevision}"</c>).</summary>
    public static string NameETag(HttpResult map) => "\"" + map.Root.GetProperty("nameTranslationsRevision").GetInt64().ToString(CultureInfo.InvariantCulture) + "\"";

    /// <summary>Sets the form-name translation map from the current revision (asserting success).</summary>
    public async Task<HttpResult> SetNameTranslationsAsync(Guid formId, string nameSourceLanguage, params (string Language, string Name, string? Description)[] translations)
    {
        var current = await GetNameTranslationsAsync(formId, Scenario.Designer);
        Assert.True(current.IsSuccess, current.Body);
        var saved = await PutNameTranslationsAsync(formId, Scenario.Designer, NameETag(current), nameSourceLanguage, translations);
        Assert.True(saved.IsSuccess, saved.Body);
        return saved;
    }

    // ------------------------------------------------------------------ evidence

    public string Business(string sql) => Fixture.Stack.AttackerSqlStdin(sql).Trim();

    public int BusinessCount(string sql) => int.Parse(Business(sql), CultureInfo.InvariantCulture);

    public string Authority(string sql) => Fixture.Stack.AuthorityObserverSql(sql).Trim();

    /// <summary>The layout digest (hex) the Authority registered for a published version of the form.</summary>
    public string AuthorityDigest(Guid formId, int versionNumber) =>
        Authority($"SELECT coalesce(encode(layout_digest, 'hex'), '') FROM published_form_versions WHERE organization_id = '{Scenario.OrganizationId:D}' AND form_definition_id = '{formId:D}' AND form_version_number = {versionNumber.ToString(CultureInfo.InvariantCulture)};");

    /// <summary>The field manifest the Authority registered for a published version (its search approvals bind to it).</summary>
    public string AuthorityFieldManifest(Guid formId, int versionNumber) =>
        Authority($"SELECT coalesce(field_manifest_json::jsonb::text, '') FROM published_form_versions WHERE organization_id = '{Scenario.OrganizationId:D}' AND form_definition_id = '{formId:D}' AND form_version_number = {versionNumber.ToString(CultureInfo.InvariantCulture)};");

    /// <summary>The stored business layout text of a version (PostgreSQL's <c>jsonb</c> text form).</summary>
    public string StoredLayout(Guid formVersionId) => Business($"SELECT layout_json::text FROM form_versions WHERE form_version_id = '{formVersionId:D}';");

    public static string Sha256Hex(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A text as a PostgreSQL dollar-quoted literal (the tag never occurs in layouts).</summary>
    public static string Dollar(string text) => text.Contains("$c14q$", StringComparison.Ordinal) ? throw new ArgumentException("tag collision", nameof(text)) : "$c14q$" + text + "$c14q$";

    /// <summary>Every property name and string value of a JSON document (unescaped), for disclosure assertions.</summary>
    public static HashSet<string> Strings(string json)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, value) in o)
                    {
                        result.Add(key);
                        Walk(value);
                    }

                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
                case JsonValue v when v.TryGetValue<string>(out var text):
                    result.Add(text);
                    break;
            }
        }

        Walk(JsonNode.Parse(json));
        return result;
    }

    /// <summary>Every language code used as a translation key anywhere in a layout (title, sections, elements, options).</summary>
    public static HashSet<string> TranslationLanguages(string layoutJson)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, value) in o)
                    {
                        if (key is "translations" or "titleTranslations" && value is JsonObject map)
                        {
                            result.UnionWith(map.Select(kv => kv.Key));
                        }

                        if (key == "optionTranslations" && value is JsonObject options)
                        {
                            result.UnionWith(options.SelectMany(kv => kv.Value!.AsObject().Select(l => l.Key)));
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

        Walk(JsonNode.Parse(layoutJson));
        return result;
    }

    /// <summary>The element of a layout with the given field or relationship id.</summary>
    public static JsonObject Element(string layoutJson, Guid id) =>
        JsonNode.Parse(layoutJson)!["sections"]!.AsArray().SelectMany(s => s!["elements"]!.AsArray())
            .Single(e => (string?)(e!["fieldDefinitionId"] ?? e["formRelationshipDefinitionId"]) == id.ToString("D"))!.AsObject();

    /// <summary>Asserts an RFC 9457 problem: status, code in <c>title</c>, reason sub-code (or none), a correlation id and no exception text.</summary>
    public static JsonElement AssertProblem(HttpResult result, HttpStatusCode status, string code, string? reason)
    {
        Assert.True(result.Status == status, $"expected {(int)status} {code}/{reason}, got {(int)result.Status}: {result.Body}");
        Assert.Equal(code, result.ErrorCode);
        var root = result.Root;
        if (reason is null)
        {
            Assert.False(root.TryGetProperty("reason", out var unexpected) && unexpected.ValueKind == JsonValueKind.String, "no reason expected: " + result.Body);
        }
        else
        {
            Assert.Equal(reason, root.GetProperty("reason").GetString());
        }

        AssertNoExceptionText(result.Body);
        return root.Clone();
    }

    /// <summary>A response body carries no exception type, stack frame or internal detail (C14 §3.3: never exception text).</summary>
    public static void AssertNoExceptionText(string body)
    {
        foreach (var marker in new[] { "Exception", "   at ", "System.", "Microsoft.", "Npgsql", "StackTrace", "stackTrace", "LineNumber", "BytePositionInLine", ".cs:line" })
        {
            Assert.DoesNotContain(marker, body, StringComparison.Ordinal);
        }
    }

    /// <summary>A typed reason parameter of a problem (<c>reason_parameters</c>).</summary>
    public static JsonElement ReasonParameter(JsonElement problem, string name) => problem.GetProperty("reason_parameters").GetProperty(name);
}
