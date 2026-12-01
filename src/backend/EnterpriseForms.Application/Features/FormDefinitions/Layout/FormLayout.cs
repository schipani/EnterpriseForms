using System.Text.Json;
using System.Text.Json.Serialization;
using EnterpriseForms.Application.Common;

namespace EnterpriseForms.Application.Features.FormDefinitions.Layout;

/// <summary>
/// Layout schema v2 (CLAUDE.md §4, §4I, §4S): sections of elements on a four-column logical grid. Elements are
/// <c>field</c> (stable field id, control, validation), <c>relatedFormList</c> (stable relationship id) or
/// <c>documentCollection</c> (File field, upload limits). Deterministic serialization; validated at the application
/// boundary — JSONB storage is not the contract. No executable content of any kind is accepted.
/// </summary>
/// <remarks>
/// Schema v3 (Phase C14, WP-0 §3.4; OD-C14-4 A): <see cref="SourceLanguage"/> (one of the ten form languages; always written by v3, absent
/// before) and translations nested on the element they translate — root <see cref="TitleTranslations"/>, section and element
/// <c>Translations</c>, option snapshot <c>Translations</c> and, in drafts only, a dropdown's <see cref="LayoutElement.OptionTranslations"/>.
/// Removing an element removes its translations; every projection that removes an element removes them with it.
/// </remarks>
public sealed record FormLayout(int LayoutSchemaVersion, string Title, IReadOnlyList<LayoutSection> Sections, string? SourceLanguage = null, IReadOnlyDictionary<string, LayoutText>? TitleTranslations = null)
{
    public const int CurrentSchemaVersion = 2;

    /// <summary>The language of the source texts (<c>en</c> for v1/v2 layouts, which carry none).</summary>
    public string EffectiveSourceLanguage => SourceLanguage ?? Domain.Features.FormDefinitions.FormLanguages.English;

    public IEnumerable<LayoutElement> Elements => Sections.SelectMany(s => s.Elements);

    public IEnumerable<LayoutElement> FieldElements => Elements.Where(e => e.Kind is LayoutElementKinds.Field or LayoutElementKinds.DocumentCollection);
}

/// <summary>
/// A titled section ("row" in the designer, C1 designer rebuild) with its own four-column grid. <see cref="Description"/>
/// is optional presentation text, omitted from the serialized layout when absent so layouts written before it existed
/// serialize byte-for-byte as before.
/// </summary>
public sealed record LayoutSection(string SectionKey, string Title, int GridColumns, IReadOnlyList<LayoutElement> Elements, string? Description = null, LayoutRepeat? Repeat = null, IReadOnlyDictionary<string, SectionTranslation>? Translations = null);

/// <summary>
/// Schema v3: one translated text. <see cref="SourceDigest"/> (optional, lowercase hex) is the SHA-256 over the NFC UTF-8 bytes of the
/// source text when the translation was written (designer metadata, returned only to design authority; stripped from every other
/// projection by <see cref="FormLayoutCodec.SerializePresentation"/>).
/// </summary>
public sealed record LayoutText(string Text, string? SourceDigest = null);

/// <summary>Schema v3: a section's texts in one language (at least one present).</summary>
public sealed record SectionTranslation(LayoutText? Title, LayoutText? Description);

/// <summary>Schema v3: an element's texts in one language (at least one present; related lists translate the label only, document collections the label and help text).</summary>
public sealed record ElementTranslation(LayoutText? Label, LayoutText? HelpText, LayoutText? Placeholder);

/// <summary>
/// "Allow multiple entries" (Phase C3): the section is the placement of a repeating group. Every field placed in it belongs to
/// that group (permanently, <c>FieldDefinition.GroupDefinitionId</c>) and has one value per occurrence.
/// </summary>
public sealed record LayoutRepeat(Guid GroupDefinitionId, int MinOccurrences, int MaxOccurrences, bool AllowAdd, bool AllowRemove, bool AllowReorder)
{
    public const int CeilingOccurrences = 50;
}

/// <summary>
/// Dependent dropdown (Phase C3): the choices of this dropdown are filtered by the selected option(s) of another dropdown.
/// Keys are the immutable option keys of the two fields; a child option without an entry is available for every parent value.
/// </summary>
public sealed record LayoutOptionFilter(Guid ParentFieldDefinitionId, IReadOnlyDictionary<string, IReadOnlyList<string>> ParentOptionKeysByOption);

public static class LayoutElementKinds
{
    public const string Field = "field";
    public const string RelatedFormList = "relatedFormList";
    public const string DocumentCollection = "documentCollection";
}

/// <summary>
/// Placement on the four-column desktop grid. <see cref="ColumnStart"/> (FD-01, optional, additive to schema v2) pins the
/// element to an explicit desktop column so empty cells before it are preserved; it is omitted from the serialized layout
/// when absent, so layouts written before FD-01 serialize byte-for-byte as before and keep their ordered-flow packing.
/// Tablet and phone renderers ignore it (source-order reflow).
/// </summary>
public sealed record LayoutPlacement(int ColumnSpan, bool StartOnNewRow, int? ColumnStart = null);

/// <summary>Validation rules carried in the immutable version (subset for Stage B). Server-enforced on every write.</summary>
public sealed record LayoutValidation(bool Required, int? MinLength, int? MaxLength, string? Pattern, decimal? Minimum, decimal? Maximum, DateOnly? MinDate, DateOnly? MaxDate);

/// <summary>Published declaration of a field's classification and storage protection at publish time (ADR-PB-004: immutable per version; the catalog may only be strengthened afterwards).</summary>
public sealed record LayoutProtection(string Classification, string ProtectionMode);

public sealed record LayoutUploadPolicy(bool AllowMultiple, int MaxFiles, long MaxFileSizeBytes, IReadOnlyList<string> AllowedContentTypes);

/// <summary>Option as it was when the version was published (snapshot): stable id and key, the label and order shown then, and whether it was selectable.</summary>
/// <remarks>Schema v3: <see cref="Translations"/> of the label, copied at publish from the draft's <see cref="LayoutElement.OptionTranslations"/>.</remarks>
public sealed record LayoutOption(Guid FieldOptionId, string OptionKey, string Label, int SortOrder, bool IsActive, IReadOnlyDictionary<string, LayoutText>? Translations = null);

/// <summary>
/// One placed element. The trailing properties are Phase C2 additions and are omitted from the serialized layout when they
/// hold their default, so layouts written before they existed serialize byte-for-byte as before.
/// Schema v3 adds <see cref="Translations"/> (per language) and, on a dropdown in a draft, <see cref="OptionTranslations"/> (option
/// id → language → text; publishing copies them onto the option snapshot entries and drops this map).
/// <see cref="ShowInForm"/> is presentation only (never an authorization decision); <see cref="ReadOnly"/> is enforced by
/// the server on every user write; <see cref="VisibleWhen"/>/<see cref="RequiredWhen"/> are evaluated by the server
/// (authoritative) and the renderer; <see cref="ClearWhenHidden"/> is the explicit opt-in to clear a value that a
/// visibility rule hides (the default is to retain it).
/// </summary>
public sealed record LayoutElement(
    string Kind,
    Guid? FieldDefinitionId,
    Guid? FormRelationshipDefinitionId,
    string? Control,
    string Label,
    string? HelpText,
    LayoutPlacement Layout,
    LayoutValidation Validation,
    LayoutUploadPolicy? Upload,
    IReadOnlyList<string>? SummaryFieldKeys,
    LayoutProtection? Protection = null,
    string? Placeholder = null,
    IReadOnlyList<LayoutOption>? Options = null,
    IReadOnlyList<string>? DefaultOptionKeys = null,
    bool ShowInForm = true,
    bool ReadOnly = false,
    bool ClearWhenHidden = false,
    RuleCondition? VisibleWhen = null,
    RuleCondition? RequiredWhen = null,
    LayoutOptionFilter? OptionFilter = null,
    IReadOnlyDictionary<string, ElementTranslation>? Translations = null,
    IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, LayoutText>>? OptionTranslations = null);

public static class FormLayoutCodec
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly HashSet<string> Controls = new(StringComparer.Ordinal) { "text", "textarea", "number", "decimal", "date", "dateTime", "guid", "checkbox", "select", "multiselect", "fileUpload" };
    private static readonly HashSet<string> Spacing = new(StringComparer.Ordinal) { "none", "small", "medium", "large" };

    public static FormLayout Parse(string layoutJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutJson);
        if (layoutJson.Length > 1_000_000)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "layout exceeds 1 MB");
        }

        using var document = JsonDocument.Parse(layoutJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "layout must be an object");
        }

        var schemaVersion = root.TryGetProperty("layoutSchemaVersion", out var sv) && sv.ValueKind == JsonValueKind.Number ? sv.GetInt32() : 0;
        if (schemaVersion is not (1 or 2))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "layoutSchemaVersion must be 1 or 2");
        }

        var title = root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : string.Empty;
        var sections = new List<LayoutSection>();
        var sectionKeys = new HashSet<string>(StringComparer.Ordinal);
        var placedFields = new HashSet<Guid>();
        var placedRelationships = new HashSet<Guid>();
        if (!root.TryGetProperty("sections", out var sectionsElement) || sectionsElement.ValueKind != JsonValueKind.Array || sectionsElement.GetArrayLength() is 0 or > 50)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "1..50 sections are required");
        }

        foreach (var section in sectionsElement.EnumerateArray())
        {
            var key = RequiredString(section, "sectionKey", 64);
            if (!sectionKeys.Add(key))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, $"duplicate sectionKey '{key}'");
            }

            var gridColumns = section.TryGetProperty("gridColumns", out var gc) && gc.ValueKind == JsonValueKind.Number ? gc.GetInt32() : 4;
            if (gridColumns != 4)
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "gridColumns must be 4 (CLAUDE.md §4I)");
            }

            if (section.TryGetProperty("layout", out var sectionLayout) && sectionLayout.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "columnGap", "rowGap" })
                {
                    if (sectionLayout.TryGetProperty(name, out var gap) && (gap.ValueKind != JsonValueKind.String || !Spacing.Contains(gap.GetString()!)))
                    {
                        throw new BusinessException("LAYOUT_INVALID", 422, $"unknown spacing token for {name}");
                    }
                }
            }

            var elements = new List<LayoutElement>();
            if (section.TryGetProperty("elements", out var elementsElement) && elementsElement.ValueKind == JsonValueKind.Array)
            {
                if (elementsElement.GetArrayLength() > 250)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "a section may contain at most 250 elements");
                }

                foreach (var element in elementsElement.EnumerateArray())
                {
                    var parsed = ParseElement(element);
                    if (parsed.FieldDefinitionId is { } fieldId && !placedFields.Add(fieldId))
                    {
                        throw new BusinessException("LAYOUT_INVALID", 422, "a field may be placed only once");
                    }

                    if (parsed.FormRelationshipDefinitionId is { } relId && !placedRelationships.Add(relId))
                    {
                        throw new BusinessException("LAYOUT_INVALID", 422, "a related form list may be placed only once");
                    }

                    elements.Add(parsed);
                }
            }

            sections.Add(new LayoutSection(key, OptionalString(section, "title", 200) ?? key, gridColumns, elements, OptionalString(section, "description", 1000), ParseRepeat(section)));
        }

        return new FormLayout(schemaVersion, title, sections);
    }

    public static string Serialize(FormLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var model = new
        {
            layoutSchemaVersion = layout.LayoutSchemaVersion,
            title = layout.Title,
            sections = layout.Sections.Select(s => new
            {
                sectionKey = s.SectionKey,
                title = s.Title,
                description = s.Description,
                repeat = s.Repeat is null ? null : new { groupDefinitionId = s.Repeat.GroupDefinitionId, minOccurrences = s.Repeat.MinOccurrences, maxOccurrences = s.Repeat.MaxOccurrences, allowAdd = s.Repeat.AllowAdd, allowRemove = s.Repeat.AllowRemove, allowReorder = s.Repeat.AllowReorder },
                gridColumns = 4,
                elements = s.Elements.Select(e => new
                {
                    kind = e.Kind,
                    fieldDefinitionId = e.FieldDefinitionId,
                    formRelationshipDefinitionId = e.FormRelationshipDefinitionId,
                    control = e.Control,
                    label = e.Label,
                    helpText = e.HelpText,
                    placeholder = e.Placeholder,
                    layout = new { columnSpan = e.Layout.ColumnSpan, startOnNewRow = e.Layout.StartOnNewRow, columnStart = e.Layout.ColumnStart },
                    required = e.Validation.Required,
                    validation = new { minLength = e.Validation.MinLength, maxLength = e.Validation.MaxLength, pattern = e.Validation.Pattern, minimum = e.Validation.Minimum, maximum = e.Validation.Maximum, minDate = e.Validation.MinDate, maxDate = e.Validation.MaxDate },
                    upload = e.Upload is null ? null : new { allowMultiple = e.Upload.AllowMultiple, maxFiles = e.Upload.MaxFiles, maxFileSizeBytes = e.Upload.MaxFileSizeBytes, allowedContentTypes = e.Upload.AllowedContentTypes },
                    summaryFieldKeys = e.SummaryFieldKeys,
                    protection = e.Protection is null ? null : new { classification = e.Protection.Classification, protectionMode = e.Protection.ProtectionMode },
                    options = e.Options?.Select(o => new { fieldOptionId = o.FieldOptionId, optionKey = o.OptionKey, label = o.Label, sortOrder = o.SortOrder, isActive = o.IsActive }).ToArray(),
                    defaultOptionKeys = e.DefaultOptionKeys is { Count: > 0 } ? e.DefaultOptionKeys : null,
                    showInForm = e.ShowInForm ? (bool?)null : false,
                    readOnly = e.ReadOnly ? true : (bool?)null,
                    clearWhenHidden = e.ClearWhenHidden ? true : (bool?)null,
                    visibleWhen = e.VisibleWhen is null ? null : FormRulesCodec.ToJson(e.VisibleWhen),
                    requiredWhen = e.RequiredWhen is null ? null : FormRulesCodec.ToJson(e.RequiredWhen),
                    optionFilter = e.OptionFilter is null ? null : new { parentFieldDefinitionId = e.OptionFilter.ParentFieldDefinitionId, parentOptionKeysByOption = new SortedDictionary<string, string[]>(e.OptionFilter.ParentOptionKeysByOption.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(k => k, StringComparer.Ordinal).ToArray()), StringComparer.Ordinal) },
                }).ToArray(),
            }).ToArray(),
        };
        return JsonSerializer.Serialize(model, Json);
    }

    private static LayoutElement ParseElement(JsonElement element)
    {
        var kind = RequiredString(element, "kind", 40);
        var label = OptionalString(element, "label", 200) ?? string.Empty;
        var help = OptionalString(element, "helpText", 1000);
        var placement = ParsePlacement(element);
        var validation = ParseValidation(element);
        switch (kind)
        {
            case LayoutElementKinds.Field:
            {
                var fieldId = RequiredGuid(element, "fieldDefinitionId");
                var control = OptionalString(element, "control", 40) ?? "text";
                if (!Controls.Contains(control) || control == "fileUpload")
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, $"unknown control '{control}'");
                }

                return new LayoutElement(kind, fieldId, null, control, label, help, placement, validation, null, null, ParseProtection(element), OptionalString(element, "placeholder", 200),
                    ParseOptions(element), ParseDefaultOptionKeys(element), OptionalBool(element, "showInForm") ?? true, OptionalBool(element, "readOnly") ?? false, OptionalBool(element, "clearWhenHidden") ?? false,
                    ParseRule(element, "visibleWhen"), ParseRule(element, "requiredWhen"), ParseOptionFilter(element));
            }

            case LayoutElementKinds.DocumentCollection:
            {
                var fieldId = RequiredGuid(element, "fieldDefinitionId");
                var upload = ParseUpload(element);
                return new LayoutElement(kind, fieldId, null, "fileUpload", label, help, placement, validation, upload, null, ParseProtection(element));
            }

            case LayoutElementKinds.RelatedFormList:
            {
                var relationshipId = RequiredGuid(element, "formRelationshipDefinitionId");
                var summary = element.TryGetProperty("summaryFieldKeys", out var sf) && sf.ValueKind == JsonValueKind.Array
                    ? sf.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(6).ToList()
                    : [];
                return new LayoutElement(kind, null, relationshipId, null, label, help, placement, validation, null, summary);
            }

            default:
                throw new BusinessException("LAYOUT_INVALID", 422, $"unknown element kind '{kind}'");
        }
    }

    private static LayoutRepeat? ParseRepeat(JsonElement section)
    {
        if (!section.TryGetProperty("repeat", out var repeat) || repeat.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (repeat.ValueKind != JsonValueKind.Object)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "repeat must be an object");
        }

        var min = OptionalInt(repeat, "minOccurrences") ?? 0;
        var max = OptionalInt(repeat, "maxOccurrences") ?? 10;
        if (min < 0 || max < 1 || min > max || max > LayoutRepeat.CeilingOccurrences)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, $"a repeating section needs 0 <= minimum <= maximum <= {LayoutRepeat.CeilingOccurrences} entries");
        }

        var allowAdd = OptionalBool(repeat, "allowAdd") ?? true;
        if (!allowAdd && min == 0)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "when people cannot add entries, the section needs a minimum of at least one entry (that many are created with the record)");
        }

        return new LayoutRepeat(RequiredGuid(repeat, "groupDefinitionId"), min, max, allowAdd, OptionalBool(repeat, "allowRemove") ?? true, OptionalBool(repeat, "allowReorder") ?? true);
    }

    private static LayoutOptionFilter? ParseOptionFilter(JsonElement element)
    {
        if (!element.TryGetProperty("optionFilter", out var filter) || filter.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (filter.ValueKind != JsonValueKind.Object || !filter.TryGetProperty("parentOptionKeysByOption", out var map) || map.ValueKind != JsonValueKind.Object)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionFilter needs a parentFieldDefinitionId and a parentOptionKeysByOption map");
        }

        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var entry in map.EnumerateObject())
        {
            if (!KeyRegex.IsMatch(entry.Name) || entry.Value.ValueKind != JsonValueKind.Array || entry.Value.GetArrayLength() > 500
                || entry.Value.EnumerateArray().Any(k => k.ValueKind != JsonValueKind.String || !KeyRegex.IsMatch(k.GetString()!)))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "optionFilter maps option keys to lists of parent option keys");
            }

            result[entry.Name] = entry.Value.EnumerateArray().Select(k => k.GetString()!).Distinct(StringComparer.Ordinal).ToList();
        }

        if (result.Count > 500)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionFilter may map at most 500 options");
        }

        return new LayoutOptionFilter(RequiredGuid(filter, "parentFieldDefinitionId"), result);
    }

    private static readonly System.Text.RegularExpressions.Regex KeyRegex = new("^[a-z][a-z0-9_]{0,63}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool? OptionalBool(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw new BusinessException("LAYOUT_INVALID", 422, $"{name} must be true or false");
    }

    private static RuleCondition? ParseRule(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? FormRulesCodec.Parse(value) : null;

    private static List<string>? ParseDefaultOptionKeys(JsonElement element)
    {
        if (!element.TryGetProperty("defaultOptionKeys", out var keys) || keys.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (keys.ValueKind != JsonValueKind.Array || keys.GetArrayLength() > 100 || keys.EnumerateArray().Any(k => k.ValueKind != JsonValueKind.String || !System.Text.RegularExpressions.Regex.IsMatch(k.GetString()!, "^[a-z][a-z0-9_]{0,63}$")))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "defaultOptionKeys must be a list of option keys");
        }

        return keys.EnumerateArray().Select(k => k.GetString()!).Distinct(StringComparer.Ordinal).ToList();
    }

    private static List<LayoutOption>? ParseOptions(JsonElement element)
    {
        if (!element.TryGetProperty("options", out var options) || options.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (options.ValueKind != JsonValueKind.Array || options.GetArrayLength() > 500)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "options must be a list of at most 500 option snapshots");
        }

        var result = new List<LayoutOption>();
        foreach (var option in options.EnumerateArray())
        {
            var key = RequiredString(option, "optionKey", 64);
            var label = RequiredString(option, "label", 200);
            var sort = option.TryGetProperty("sortOrder", out var so) && so.ValueKind == JsonValueKind.Number && so.TryGetInt32(out var sortValue) ? sortValue : 0;
            var active = !option.TryGetProperty("isActive", out var ia) || ia.ValueKind != JsonValueKind.False;
            result.Add(new LayoutOption(RequiredGuid(option, "fieldOptionId"), key, label, sort, active));
        }

        return result;
    }

    private static LayoutPlacement ParsePlacement(JsonElement element)
    {
        var span = 4;
        var newRow = false;
        int? columnStart = null;
        if (element.TryGetProperty("layout", out var layout) && layout.ValueKind == JsonValueKind.Object)
        {
            if (layout.TryGetProperty("columnSpan", out var cs))
            {
                if (cs.ValueKind != JsonValueKind.Number || !cs.TryGetInt32(out span) || span is < 1 or > 4)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "columnSpan must be 1..4");
                }
            }

            if (layout.TryGetProperty("startOnNewRow", out var nr))
            {
                if (nr.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "startOnNewRow must be boolean");
                }

                newRow = nr.GetBoolean();
            }

            // FD-01: optional explicit desktop start column; together with the span it must stay inside the four-column grid.
            if (layout.TryGetProperty("columnStart", out var start) && start.ValueKind != JsonValueKind.Null)
            {
                if (start.ValueKind != JsonValueKind.Number || !start.TryGetInt32(out var value) || value is < 1 or > 4)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "columnStart must be 1..4");
                }

                if (value + span - 1 > 4)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "columnStart and columnSpan extend beyond the four-column grid");
                }

                columnStart = value;
            }
        }

        return new LayoutPlacement(span, newRow, columnStart);
    }

    private static LayoutProtection? ParseProtection(JsonElement element)
    {
        if (!element.TryGetProperty("protection", out var protection) || protection.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var classification = OptionalString(protection, "classification", 20) ?? string.Empty;
        var mode = OptionalString(protection, "protectionMode", 24) ?? string.Empty;
        if (classification is not ("Public" or "Internal" or "Confidential" or "Restricted") || mode is not ("Standard" or "ApplicationEncrypted"))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "protection must name a classification (Public, Internal, Confidential, Restricted) and a protectionMode (Standard, ApplicationEncrypted)");
        }

        if (classification is "Confidential" or "Restricted" && mode != "ApplicationEncrypted")
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "Confidential and Restricted fields must be ApplicationEncrypted");
        }

        return new LayoutProtection(classification, mode);
    }

    private static LayoutValidation ParseValidation(JsonElement element)
    {
        var required = element.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;
        int? minLength = null, maxLength = null;
        string? pattern = null;
        decimal? minimum = null, maximum = null;
        DateOnly? minDate = null, maxDate = null;
        if (element.TryGetProperty("validation", out var v) && v.ValueKind == JsonValueKind.Object)
        {
            minLength = OptionalInt(v, "minLength");
            maxLength = OptionalInt(v, "maxLength");
            pattern = OptionalString(v, "pattern", 200);
            minimum = OptionalDecimal(v, "minimum");
            maximum = OptionalDecimal(v, "maximum");
            minDate = OptionalDate(v, "minDate");
            maxDate = OptionalDate(v, "maxDate");
            if (pattern is not null)
            {
                try
                {
                    _ = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100));
                }
                catch (ArgumentException)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "pattern is not a valid regular expression");
                }
            }

            if ((minLength is < 0) || (maxLength is < 1 or > 4000) || (minLength > maxLength) || (minimum > maximum) || (minDate > maxDate))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "validation bounds are inconsistent");
            }
        }

        return new LayoutValidation(required, minLength, maxLength, pattern, minimum, maximum, minDate, maxDate);
    }

    private static LayoutUploadPolicy ParseUpload(JsonElement element)
    {
        var allowMultiple = true;
        var maxFiles = 100;
        long maxSize = 500L * 1024 * 1024;
        var types = new List<string> { "application/pdf", "image/png", "image/jpeg", "text/plain" };
        if (element.TryGetProperty("upload", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            if (u.TryGetProperty("allowMultiple", out var am) && am.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                allowMultiple = am.GetBoolean();
            }

            maxFiles = OptionalInt(u, "maxFiles") ?? maxFiles;
            if (u.TryGetProperty("maxFileSizeBytes", out var ms) && ms.ValueKind == JsonValueKind.Number)
            {
                maxSize = ms.GetInt64();
            }

            if (u.TryGetProperty("allowedContentTypes", out var ct) && ct.ValueKind == JsonValueKind.Array)
            {
                types = ct.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
            }
        }

        // System ceilings a designer cannot exceed (ADR-PB-009: 500 MB standard uploads, 100 documents per record).
        if (maxFiles is < 1 or > 100 || maxSize is < 1 or > 500L * 1024 * 1024 || types.Count == 0 || types.Any(x => x.Length > 127 || !x.Contains('/', StringComparison.Ordinal)))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "upload policy outside the permitted ceilings");
        }

        return new LayoutUploadPolicy(allowMultiple, allowMultiple ? maxFiles : 1, maxSize, types);
    }

    private static string RequiredString(JsonElement element, string name, int maxLength)
    {
        var value = OptionalString(element, name, maxLength);
        return string.IsNullOrWhiteSpace(value) ? throw new BusinessException("LAYOUT_INVALID", 422, $"{name} is required") : value;
    }

    private static string? OptionalString(JsonElement element, string name, int maxLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > maxLength || value.GetString()!.Contains('<', StringComparison.Ordinal))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, $"{name} must be a plain string (max {maxLength}, no markup)");
        }

        return value.GetString();
    }

    private static Guid RequiredGuid(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id : throw new BusinessException("LAYOUT_INVALID", 422, $"{name} must be a UUID");

    private static int? OptionalInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

    private static decimal? OptionalDecimal(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static DateOnly? OptionalDate(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date) ? date : null;
}
