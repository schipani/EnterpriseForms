using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Domain.Features.FormDefinitions;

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
/// Phase C14b (additive to v3, OD-C14b-3 A): a dropdown field may carry <see cref="LayoutElement.OptionDependency"/> (catalogue-dependent
/// selector); absent from every layout that does not use it, so existing layouts serialize byte-for-byte as before.
/// </remarks>
public sealed record FormLayout(int LayoutSchemaVersion, string Title, IReadOnlyList<LayoutSection> Sections, string? SourceLanguage = null, IReadOnlyDictionary<string, LayoutText>? TitleTranslations = null)
{
    public const int CurrentSchemaVersion = 3;

    /// <summary>The language of the source texts (<c>en</c> for v1/v2 layouts, which carry none).</summary>
    public string EffectiveSourceLanguage => SourceLanguage ?? FormLanguages.English;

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
/// <para>Phase C16 (additive, null-omitted so earlier layouts serialize byte for byte as before): <c>ParentGroupDefinitionId</c> —
/// the section repeats inside each entry of the section that places that group (nested repeating sections, at most
/// <see cref="GroupNesting.MaxDepth"/> levels). It mirrors the group definition's permanent parent; bounds apply per parent entry.</para>
/// </summary>
public sealed record LayoutRepeat(Guid GroupDefinitionId, int MinOccurrences, int MaxOccurrences, bool AllowAdd, bool AllowRemove, bool AllowReorder, Guid? ParentGroupDefinitionId = null)
{
    public const int CeilingOccurrences = 50;
}

/// <summary>
/// Dependent dropdown (Phase C3): the choices of this dropdown are filtered by the selected option(s) of another dropdown.
/// Keys are the immutable option keys of the two fields; a child option without an entry is available for every parent value.
/// </summary>
public sealed record LayoutOptionFilter(Guid ParentFieldDefinitionId, IReadOnlyDictionary<string, IReadOnlyList<string>> ParentOptionKeysByOption);

/// <summary>
/// Catalogue-dependent dropdown (Phase C14b, WP-0 §3.4, OD-C14b-3 A; additive to layout schema v3): this list-bound dropdown's choices are the
/// children, in the relational list dependencies (global plus the organization's own, minus disabled ones), of the option selected in
/// <see cref="ParentFieldDefinitionId"/> (in the same repeating entry, or an ancestor entry). Only the shape is checked by the codec (an object
/// with a field id other than the element's own, on a v3 field element); the binding semantics (parent bound to the parent list, child to a
/// list with dependencies from it, group placement) are validated at publish. Omitted from the serialized layout when absent.
/// </summary>
public sealed record LayoutOptionDependency(Guid ParentFieldDefinitionId);

/// <summary>BL-DOCSEC-01 DS-1: the document security levels a layout may name (Secured &lt; Protected; Sealed is not authorized and refused).</summary>
public static class LayoutDocumentSecurityLevels
{
    public const string Secured = "Secured";
    public const string Protected = "Protected";

    public static int Rank(string? level) => level switch
    {
        Secured => 0,
        Protected => 1,
        _ => -1,
    };

    public static bool IsSelectable(string? level) => Rank(level) >= 0;
}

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

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.4): a File field's document-security settings (optional, additive; omitted from the serialized layout when
/// absent, so layouts written before the feature serialize byte-for-byte as before and keep the pre-feature default: permitted Secured and
/// Protected, minimum Secured, default Secured). They are published with the version and registered with the Authority, which alone
/// computes the effective settings with the organization policy; the business never decides a level from them.
/// </summary>
public sealed record LayoutDocumentSecurity(IReadOnlyList<string> PermittedDocumentSecurityLevels, string MinimumDocumentSecurityLevel, string DefaultDocumentSecurityLevel);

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
    IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, LayoutText>>? OptionTranslations = null,
    LayoutOptionDependency? OptionDependency = null,
    LayoutDocumentSecurity? DocumentSecurity = null);

public static class FormLayoutCodec
{
    /// <summary>
    /// Phase C14 (WP-0 §3.4): the encoder is pinned explicitly to <see cref="JavaScriptEncoder.Default"/> - the encoder the serializer used
    /// implicitly before C14 (every non-ASCII character and the HTML-sensitive ASCII characters escaped as <c>\uXXXX</c>) - so the
    /// registered layout digest of every v1, v2 and v3 layout stays deterministic and unchanged.
    /// </summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.Default };
    private static readonly HashSet<string> Controls = new(StringComparer.Ordinal) { "text", "textarea", "number", "decimal", "date", "dateTime", "guid", "checkbox", "select", "multiselect", "fileUpload" };
    private static readonly HashSet<string> Spacing = new(StringComparer.Ordinal) { "none", "small", "medium", "large" };

    /// <summary>
    /// The strict reader of stored layouts (v1, v2, v3). v1/v2 are read exactly as before C14 (no normalization). A v3 layout whose texts
    /// are not NFC is refused: stored v3 text is always written normalized, so non-NFC text can only come from a BusinessDb rewrite.
    /// </summary>
    public static FormLayout Parse(string layoutJson) => Parse(layoutJson, normalizeInput: false);

    /// <summary>
    /// Reader of a layout submitted in a request (draft save): v3 texts - source texts and translations - are normalized to NFC before
    /// validation, storage and serialization (WP-0 §3.4). v1/v2 input is read as before.
    /// </summary>
    public static FormLayout ParseInput(string layoutJson) => Parse(layoutJson, normalizeInput: true);

    private static FormLayout Parse(string layoutJson, bool normalizeInput)
    {
        try
        {
            return ParseDocument(layoutJson, normalizeInput);
        }
        catch (InvalidOperationException)
        {
            // System.Text.Json refuses to materialize a string holding an escaped unpaired surrogate.
            throw new BusinessException("LAYOUT_INVALID", 422, "layout text is not valid Unicode") { Reason = ErrorReason.Of("TEXT_INVALID_UNICODE") };
        }
    }

    private static FormLayout ParseDocument(string layoutJson, bool normalizeInput)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutJson);
        if (layoutJson.Length > 1_000_000)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "layout exceeds 1 MB") { Reason = ErrorReason.Of("LAYOUT_TOO_LARGE").Number("maxBytes", 1_000_000) };
        }

        using var document = JsonDocument.Parse(layoutJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "layout must be an object") { Reason = ErrorReason.Of("LAYOUT_NOT_AN_OBJECT") };
        }

        var schemaVersion = root.TryGetProperty("layoutSchemaVersion", out var sv) && sv.ValueKind == JsonValueKind.Number ? sv.GetInt32() : 0;
        if (schemaVersion is not (1 or 2 or 3))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "layoutSchemaVersion must be 1, 2 or 3") { Reason = ErrorReason.Of("LAYOUT_SCHEMA_VERSION_UNSUPPORTED") };
        }

        var reader = new LayoutReader(schemaVersion, normalizeInput, ParseSourceLanguage(root, schemaVersion));
        reader.RefuseBeforeVersion3(root, "sourceLanguage", "titleTranslations");
        // v1/v2: the title is read exactly as before (no limit, no normalization); v3: an NFC text of at most 200 characters that may contain
        // '<' and '>' (R-BF-10: preserved verbatim, rendered as escaped text), as may its translations.
        var title = schemaVersion < 3
            ? root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : string.Empty
            : reader.Title(root, "title", 200) ?? string.Empty;
        var titleTranslations = reader.TextMap(root, "titleTranslations", 200, isTitle: true);
        var sections = new List<LayoutSection>();
        var sectionKeys = new HashSet<string>(StringComparer.Ordinal);
        var placedFields = new HashSet<Guid>();
        var placedRelationships = new HashSet<Guid>();
        if (!root.TryGetProperty("sections", out var sectionsElement) || sectionsElement.ValueKind != JsonValueKind.Array || sectionsElement.GetArrayLength() is 0 or > 50)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "1..50 sections are required") { Reason = ErrorReason.Of("SECTION_COUNT_INVALID").Number("maxCount", 50) };
        }

        foreach (var section in sectionsElement.EnumerateArray())
        {
            var key = RequiredString(section, "sectionKey", 64);
            if (!sectionKeys.Add(key))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, $"duplicate sectionKey '{key}'") { Reason = ErrorReason.Of("SECTION_KEY_DUPLICATE").Key("sectionKey", key) };
            }

            var gridColumns = section.TryGetProperty("gridColumns", out var gc) && gc.ValueKind == JsonValueKind.Number ? gc.GetInt32() : 4;
            if (gridColumns != 4)
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "gridColumns must be 4 (CLAUDE.md §4I)") { Reason = ErrorReason.Of("GRID_COLUMNS_INVALID") };
            }

            if (section.TryGetProperty("layout", out var sectionLayout) && sectionLayout.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "columnGap", "rowGap" })
                {
                    if (sectionLayout.TryGetProperty(name, out var gap) && (gap.ValueKind != JsonValueKind.String || !Spacing.Contains(gap.GetString()!)))
                    {
                        throw new BusinessException("LAYOUT_INVALID", 422, $"unknown spacing token for {name}") { Reason = ErrorReason.Of("SPACING_TOKEN_UNKNOWN").Key("property", name) };
                    }
                }
            }

            var elements = new List<LayoutElement>();
            if (section.TryGetProperty("elements", out var elementsElement) && elementsElement.ValueKind == JsonValueKind.Array)
            {
                if (elementsElement.GetArrayLength() > 250)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "a section may contain at most 250 elements") { Reason = ErrorReason.Of("SECTION_ELEMENT_COUNT_EXCEEDED").Number("maxCount", 250) };
                }

                foreach (var element in elementsElement.EnumerateArray())
                {
                    var parsed = ParseElement(element, reader);
                    if (parsed.FieldDefinitionId is { } fieldId && !placedFields.Add(fieldId))
                    {
                        throw new BusinessException("LAYOUT_INVALID", 422, "a field may be placed only once") { Reason = ErrorReason.Of("FIELD_PLACED_TWICE") };
                    }

                    if (parsed.FormRelationshipDefinitionId is { } relId && !placedRelationships.Add(relId))
                    {
                        throw new BusinessException("LAYOUT_INVALID", 422, "a related form list may be placed only once") { Reason = ErrorReason.Of("RELATED_LIST_PLACED_TWICE") };
                    }

                    elements.Add(parsed);
                }
            }

            reader.RefuseBeforeVersion3(section, "translations");
            sections.Add(new LayoutSection(key, reader.Title(section, "title", 200) ?? key, gridColumns, elements, reader.Text(section, "description", 1000), ParseRepeat(section), reader.SectionTranslations(section)));
        }

        return new FormLayout(schemaVersion, title, sections, schemaVersion >= 3 ? reader.SourceLanguage : null, titleTranslations);
    }

    private static string? ParseSourceLanguage(JsonElement root, int schemaVersion)
    {
        if (schemaVersion < 3)
        {
            return null;
        }

        if (!root.TryGetProperty("sourceLanguage", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return FormLanguages.English;
        }

        return value.ValueKind == JsonValueKind.String && FormLanguages.IsSupported(value.GetString())
            ? value.GetString()!
            : throw new BusinessException("LAYOUT_INVALID", 422, "sourceLanguage must be one of the ten form languages (" + string.Join(", ", FormLanguages.All) + ")") { Reason = ErrorReason.Of("SOURCE_LANGUAGE_UNSUPPORTED") };
    }

    /// <summary>
    /// The layout as a current (v3) layout: stamped v3, the source language set (<paramref name="sourceLanguage"/>, else the layout's, else
    /// <c>en</c>) and every text normalized to NFC. Used where a layout is written as v3 that was not read from v3 input (a new form's first
    /// draft, a restored v1/v2 version, the publish snapshot). Never applied to the re-serialization of a stored v1/v2 layout.
    /// R-BF-10 (owner disposition 2026-12-01: preserve and escape): the root title is kept verbatim (NFC only), including any <c>&lt;</c> or
    /// <c>&gt;</c> a v1/v2 root title carried, which v3 accepts in titles; the lift is deterministic, so a restored draft and the lifted
    /// current version compare equal.
    /// </summary>
    public static FormLayout ToCurrentVersion(FormLayout layout, string? sourceLanguage = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var language = sourceLanguage ?? layout.SourceLanguage ?? FormLanguages.English;
        if (!FormLanguages.IsSupported(language))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "sourceLanguage must be one of the ten form languages") { Reason = ErrorReason.Of("SOURCE_LANGUAGE_UNSUPPORTED") };
        }

        return MapTexts(layout with { LayoutSchemaVersion = FormLayout.CurrentSchemaVersion, SourceLanguage = language }, Nfc, t => t with { Text = Nfc(t.Text) });
    }

    /// <summary>
    /// The serialization for every non-designer projection (record view and edit, history, sharing, user previews, exports, search
    /// builder): identical to <see cref="Serialize"/> except that no <c>sourceDigest</c> is written (designer metadata, WP-0 §3.6, §4).
    /// </summary>
    public static string SerializePresentation(FormLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Serialize(WithoutSourceDigests(layout));
    }

    /// <summary>The layout without any <c>sourceDigest</c> (texts and languages unchanged).</summary>
    public static FormLayout WithoutSourceDigests(FormLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return layout.LayoutSchemaVersion < 3 ? layout : MapTexts(layout, s => s, t => t.SourceDigest is null ? t : t with { SourceDigest = null });
    }

    /// <summary>Applies <paramref name="source"/> to every source text and <paramref name="translation"/> to every translated text.</summary>
    private static FormLayout MapTexts(FormLayout layout, Func<string, string> source, Func<LayoutText, LayoutText> translation)
    {
        IReadOnlyDictionary<string, LayoutText>? Map(IReadOnlyDictionary<string, LayoutText>? map) => map?.ToDictionary(kv => kv.Key, kv => translation(kv.Value), StringComparer.Ordinal);
        LayoutText? One(LayoutText? text) => text is null ? null : translation(text);
        string? Optional(string? text) => text is null ? null : source(text);
        return layout with
        {
            Title = source(layout.Title),
            TitleTranslations = Map(layout.TitleTranslations),
            Sections = layout.Sections.Select(section => section with
            {
                Title = source(section.Title),
                Description = Optional(section.Description),
                Translations = section.Translations?.ToDictionary(kv => kv.Key, kv => new SectionTranslation(One(kv.Value.Title), One(kv.Value.Description)), StringComparer.Ordinal),
                Elements = section.Elements.Select(element => element with
                {
                    Label = source(element.Label),
                    HelpText = Optional(element.HelpText),
                    Placeholder = Optional(element.Placeholder),
                    Options = element.Options?.Select(o => o with { Label = source(o.Label), Translations = Map(o.Translations) }).ToList(),
                    Translations = element.Translations?.ToDictionary(kv => kv.Key, kv => new ElementTranslation(One(kv.Value.Label), One(kv.Value.HelpText), One(kv.Value.Placeholder)), StringComparer.Ordinal),
                    OptionTranslations = element.OptionTranslations?.ToDictionary(kv => kv.Key, kv => Map(kv.Value)!),
                }).ToList(),
            }).ToList(),
        };
    }

    /// <summary>NFC normalization; text that is not valid UTF-16 (an unpaired surrogate) is refused.</summary>
    internal static string Nfc(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return text.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "layout text is not valid Unicode") { Reason = ErrorReason.Of("TEXT_INVALID_UNICODE") };
        }
    }

    public static string Serialize(FormLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var v3 = layout.LayoutSchemaVersion >= 3;
        var model = new
        {
            layoutSchemaVersion = layout.LayoutSchemaVersion,
            sourceLanguage = v3 ? layout.EffectiveSourceLanguage : null,
            title = layout.Title,
            titleTranslations = v3 ? TextMapModel(layout.TitleTranslations) : null,
            sections = layout.Sections.Select(s => new
            {
                sectionKey = s.SectionKey,
                title = s.Title,
                description = s.Description,
                translations = v3 ? Sorted(s.Translations, t => new { title = TextModel(t.Title), description = TextModel(t.Description) }) : null,
                repeat = s.Repeat is null ? null : new { groupDefinitionId = s.Repeat.GroupDefinitionId, minOccurrences = s.Repeat.MinOccurrences, maxOccurrences = s.Repeat.MaxOccurrences, allowAdd = s.Repeat.AllowAdd, allowRemove = s.Repeat.AllowRemove, allowReorder = s.Repeat.AllowReorder, parentGroupDefinitionId = s.Repeat.ParentGroupDefinitionId },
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
                    options = e.Options?.Select(o => new { fieldOptionId = o.FieldOptionId, optionKey = o.OptionKey, label = o.Label, sortOrder = o.SortOrder, isActive = o.IsActive, translations = v3 ? TextMapModel(o.Translations) : null }).ToArray(),
                    defaultOptionKeys = e.DefaultOptionKeys is { Count: > 0 } ? e.DefaultOptionKeys : null,
                    showInForm = e.ShowInForm ? (bool?)null : false,
                    readOnly = e.ReadOnly ? true : (bool?)null,
                    clearWhenHidden = e.ClearWhenHidden ? true : (bool?)null,
                    visibleWhen = e.VisibleWhen is null ? null : FormRulesCodec.ToJson(e.VisibleWhen),
                    requiredWhen = e.RequiredWhen is null ? null : FormRulesCodec.ToJson(e.RequiredWhen),
                    optionFilter = e.OptionFilter is null ? null : new { parentFieldDefinitionId = e.OptionFilter.ParentFieldDefinitionId, parentOptionKeysByOption = new SortedDictionary<string, string[]>(e.OptionFilter.ParentOptionKeysByOption.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(k => k, StringComparer.Ordinal).ToArray()), StringComparer.Ordinal) },
                    translations = v3 ? Sorted(e.Translations, t => new { label = TextModel(t.Label), helpText = TextModel(t.HelpText), placeholder = TextModel(t.Placeholder) }) : null,
                    optionTranslations = v3 && e.OptionTranslations is { Count: > 0 } optionMap && optionMap.Any(kv => kv.Value.Count > 0)
                        ? new SortedDictionary<string, object>(optionMap.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key.ToString("D"), kv => (object)TextMapModel(kv.Value)!, StringComparer.Ordinal), StringComparer.Ordinal)
                        : null,
                    optionDependency = e.OptionDependency is null ? null : new { parentFieldDefinitionId = e.OptionDependency.ParentFieldDefinitionId },
                    documentSecurity = e.DocumentSecurity is null ? null : new { permittedDocumentSecurityLevels = e.DocumentSecurity.PermittedDocumentSecurityLevels, minimumDocumentSecurityLevel = e.DocumentSecurity.MinimumDocumentSecurityLevel, defaultDocumentSecurityLevel = e.DocumentSecurity.DefaultDocumentSecurityLevel },
                }).ToArray(),
            }).ToArray(),
        };
        return JsonSerializer.Serialize(model, Json);
    }

    private static object? TextModel(LayoutText? text) => text is null ? null : new { text = text.Text, sourceDigest = text.SourceDigest };

    /// <summary>A language -> text map with ordinal-sorted keys (deterministic bytes); null when absent or empty.</summary>
    private static SortedDictionary<string, object>? TextMapModel(IReadOnlyDictionary<string, LayoutText>? map) => Sorted(map, TextModel);

    private static SortedDictionary<string, object>? Sorted<T>(IReadOnlyDictionary<string, T>? map, Func<T, object?> model) =>
        map is not { Count: > 0 } ? null : new SortedDictionary<string, object>(map.ToDictionary(kv => kv.Key, kv => model(kv.Value)!, StringComparer.Ordinal), StringComparer.Ordinal);

    private static LayoutElement ParseElement(JsonElement element, LayoutReader reader)
    {
        var kind = RequiredString(element, "kind", 40);
        var label = reader.Text(element, "label", 200) ?? string.Empty;
        var help = reader.Text(element, "helpText", 1000);
        reader.RefuseBeforeVersion3(element, "translations", "optionTranslations");
        if (kind != LayoutElementKinds.Field && element.TryGetProperty("optionTranslations", out var stray) && stray.ValueKind != JsonValueKind.Null)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionTranslations apply to dropdown fields only") { Reason = ErrorReason.Of("OPTION_TRANSLATIONS_NOT_FIELD").Code("kind", kind) };
        }

        if (kind != LayoutElementKinds.DocumentCollection && element.TryGetProperty("documentSecurity", out var strayDocumentSecurity) && strayDocumentSecurity.ValueKind != JsonValueKind.Null)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "documentSecurity applies to document collections only") { Reason = ErrorReason.Of("DOCUMENT_SECURITY_SETTINGS_INVALID") };
        }

        if (kind != LayoutElementKinds.Field && element.TryGetProperty("optionDependency", out var strayDependency) && strayDependency.ValueKind != JsonValueKind.Null)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionDependency applies to dropdown fields only") { Reason = ErrorReason.Of("OPTION_DEPENDENCY_INVALID") };
        }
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
                    throw new BusinessException("LAYOUT_INVALID", 422, $"unknown control '{control}'") { Reason = ErrorReason.Of("CONTROL_UNKNOWN").Code("control", control) };
                }

                return new LayoutElement(kind, fieldId, null, control, label, help, placement, validation, null, null, ParseProtection(element), reader.Text(element, "placeholder", 200),
                    ParseOptions(element, reader), ParseDefaultOptionKeys(element), OptionalBool(element, "showInForm") ?? true, OptionalBool(element, "readOnly") ?? false, OptionalBool(element, "clearWhenHidden") ?? false,
                    ParseRule(element, "visibleWhen"), ParseRule(element, "requiredWhen"), ParseOptionFilter(element),
                    reader.ElementTranslations(element, "label", "helpText", "placeholder"), reader.OptionTranslations(element), ParseOptionDependency(element, reader, fieldId));
            }

            case LayoutElementKinds.DocumentCollection:
            {
                var fieldId = RequiredGuid(element, "fieldDefinitionId");
                var upload = ParseUpload(element);
                return new LayoutElement(kind, fieldId, null, "fileUpload", label, help, placement, validation, upload, null, ParseProtection(element), Translations: reader.ElementTranslations(element, "label", "helpText"), DocumentSecurity: ParseDocumentSecurity(element));
            }

            case LayoutElementKinds.RelatedFormList:
            {
                var relationshipId = RequiredGuid(element, "formRelationshipDefinitionId");
                var summary = element.TryGetProperty("summaryFieldKeys", out var sf) && sf.ValueKind == JsonValueKind.Array
                    ? sf.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(6).ToList()
                    : [];
                return new LayoutElement(kind, null, relationshipId, null, label, help, placement, validation, null, summary, Translations: reader.ElementTranslations(element, "label"));
            }

            default:
                throw new BusinessException("LAYOUT_INVALID", 422, $"unknown element kind '{kind}'") { Reason = ErrorReason.Of("ELEMENT_KIND_UNKNOWN").Code("kind", kind) };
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
            throw new BusinessException("LAYOUT_INVALID", 422, "repeat must be an object") { Reason = ErrorReason.Of("REPEAT_INVALID") };
        }

        var min = OptionalInt(repeat, "minOccurrences") ?? 0;
        var max = OptionalInt(repeat, "maxOccurrences") ?? 10;
        if (min < 0 || max < 1 || min > max || max > LayoutRepeat.CeilingOccurrences)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, $"a repeating section needs 0 <= minimum <= maximum <= {LayoutRepeat.CeilingOccurrences} entries") { Reason = ErrorReason.Of("REPEAT_LIMITS_INVALID").Number("maxCount", LayoutRepeat.CeilingOccurrences) };
        }

        var allowAdd = OptionalBool(repeat, "allowAdd") ?? true;
        if (!allowAdd && min == 0)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "when people cannot add entries, the section needs a minimum of at least one entry (that many are created with the record)") { Reason = ErrorReason.Of("REPEAT_MINIMUM_REQUIRED") };
        }

        Guid? parent = repeat.TryGetProperty("parentGroupDefinitionId", out var parentElement) && parentElement.ValueKind != JsonValueKind.Null ? RequiredGuid(repeat, "parentGroupDefinitionId") : null;
        return new LayoutRepeat(RequiredGuid(repeat, "groupDefinitionId"), min, max, allowAdd, OptionalBool(repeat, "allowRemove") ?? true, OptionalBool(repeat, "allowReorder") ?? true, parent);
    }

    /// <summary>Phase C14b: the shape of a field's <c>optionDependency</c> (v3 only; semantics are validated at publish).</summary>
    private static LayoutOptionDependency? ParseOptionDependency(JsonElement element, LayoutReader reader, Guid fieldId)
    {
        if (!element.TryGetProperty("optionDependency", out var dependency) || dependency.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (!reader.IsVersion3)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionDependency requires layoutSchemaVersion 3") { Reason = ErrorReason.Of("OPTION_DEPENDENCY_REQUIRES_SCHEMA_3") };
        }

        if (dependency.ValueKind != JsonValueKind.Object || dependency.EnumerateObject().Any(p => p.Name != "parentFieldDefinitionId")
            || !dependency.TryGetProperty("parentFieldDefinitionId", out var parent) || parent.ValueKind != JsonValueKind.String || !parent.TryGetGuid(out var parentId)
            || parentId == Guid.Empty || parentId == fieldId)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionDependency needs exactly a parentFieldDefinitionId naming another field") { Reason = ErrorReason.Of("OPTION_DEPENDENCY_INVALID") };
        }

        return new LayoutOptionDependency(parentId);
    }

    private static LayoutOptionFilter? ParseOptionFilter(JsonElement element)
    {
        if (!element.TryGetProperty("optionFilter", out var filter) || filter.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (filter.ValueKind != JsonValueKind.Object || !filter.TryGetProperty("parentOptionKeysByOption", out var map) || map.ValueKind != JsonValueKind.Object)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionFilter needs a parentFieldDefinitionId and a parentOptionKeysByOption map") { Reason = ErrorReason.Of("OPTION_FILTER_INVALID") };
        }

        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var entry in map.EnumerateObject())
        {
            if (!KeyRegex.IsMatch(entry.Name) || entry.Value.ValueKind != JsonValueKind.Array || entry.Value.GetArrayLength() > 500
                || entry.Value.EnumerateArray().Any(k => k.ValueKind != JsonValueKind.String || !KeyRegex.IsMatch(k.GetString()!)))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "optionFilter maps option keys to lists of parent option keys") { Reason = ErrorReason.Of("OPTION_FILTER_INVALID") };
            }

            result[entry.Name] = entry.Value.EnumerateArray().Select(k => k.GetString()!).Distinct(StringComparer.Ordinal).ToList();
        }

        if (result.Count > 500)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "optionFilter may map at most 500 options") { Reason = ErrorReason.Of("OPTION_FILTER_TOO_LARGE").Number("maxCount", 500) };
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

        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw new BusinessException("LAYOUT_INVALID", 422, $"{name} must be true or false") { Reason = ErrorReason.Of("BOOLEAN_EXPECTED").Key("property", name) };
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
            throw new BusinessException("LAYOUT_INVALID", 422, "defaultOptionKeys must be a list of option keys") { Reason = ErrorReason.Of("DEFAULT_OPTION_KEYS_INVALID") };
        }

        return keys.EnumerateArray().Select(k => k.GetString()!).Distinct(StringComparer.Ordinal).ToList();
    }

    private static List<LayoutOption>? ParseOptions(JsonElement element, LayoutReader reader)
    {
        if (!element.TryGetProperty("options", out var options) || options.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (options.ValueKind != JsonValueKind.Array || options.GetArrayLength() > 500)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "options must be a list of at most 500 option snapshots") { Reason = ErrorReason.Of("OPTION_SNAPSHOT_INVALID").Number("maxCount", 500) };
        }

        var result = new List<LayoutOption>();
        foreach (var option in options.EnumerateArray())
        {
            var key = RequiredString(option, "optionKey", 64);
            var label = reader.Text(option, "label", 200);
            if (string.IsNullOrWhiteSpace(label))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "label is required") { Reason = ErrorReason.Of("TEXT_REQUIRED").Key("property", "label") };
            }

            var sort = option.TryGetProperty("sortOrder", out var so) && so.ValueKind == JsonValueKind.Number && so.TryGetInt32(out var sortValue) ? sortValue : 0;
            var active = !option.TryGetProperty("isActive", out var ia) || ia.ValueKind != JsonValueKind.False;
            reader.RefuseBeforeVersion3(option, "translations");
            result.Add(new LayoutOption(RequiredGuid(option, "fieldOptionId"), key, label, sort, active, reader.TextMap(option, "translations", 200)));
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
                    throw new BusinessException("LAYOUT_INVALID", 422, "columnSpan must be 1..4") { Reason = ErrorReason.Of("COLUMN_SPAN_INVALID") };
                }
            }

            if (layout.TryGetProperty("startOnNewRow", out var nr))
            {
                if (nr.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "startOnNewRow must be boolean") { Reason = ErrorReason.Of("BOOLEAN_EXPECTED").Key("property", "startOnNewRow") };
                }

                newRow = nr.GetBoolean();
            }

            // FD-01: optional explicit desktop start column; together with the span it must stay inside the four-column grid.
            if (layout.TryGetProperty("columnStart", out var start) && start.ValueKind != JsonValueKind.Null)
            {
                if (start.ValueKind != JsonValueKind.Number || !start.TryGetInt32(out var value) || value is < 1 or > 4)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "columnStart must be 1..4") { Reason = ErrorReason.Of("COLUMN_START_INVALID") };
                }

                if (value + span - 1 > 4)
                {
                    throw new BusinessException("LAYOUT_INVALID", 422, "columnStart and columnSpan extend beyond the four-column grid") { Reason = ErrorReason.Of("COLUMN_PLACEMENT_OUTSIDE_GRID") };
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
            throw new BusinessException("LAYOUT_INVALID", 422, "protection must name a classification (Public, Internal, Confidential, Restricted) and a protectionMode (Standard, ApplicationEncrypted)") { Reason = ErrorReason.Of("PROTECTION_INVALID") };
        }

        if (classification is "Confidential" or "Restricted" && mode != "ApplicationEncrypted")
        {
            throw new BusinessException("LAYOUT_INVALID", 422, "Confidential and Restricted fields must be ApplicationEncrypted") { Reason = ErrorReason.Of("PROTECTION_BELOW_CLASSIFICATION") };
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
                    throw new BusinessException("LAYOUT_INVALID", 422, "pattern is not a valid regular expression") { Reason = ErrorReason.Of("PATTERN_INVALID") };
                }
            }

            if ((minLength is < 0) || (maxLength is < 1 or > 4000) || (minLength > maxLength) || (minimum > maximum) || (minDate > maxDate))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "validation bounds are inconsistent") { Reason = ErrorReason.Of("VALIDATION_BOUNDS_INCONSISTENT") };
            }
        }

        return new LayoutValidation(required, minLength, maxLength, pattern, minimum, maximum, minDate, maxDate);
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-1 (§9.4): the shape of a document collection's <c>documentSecurity</c> settings, mirroring the Authority's publication
    /// validation (a non-empty set of known levels without duplicates, a known minimum, no permitted level below the minimum, the default
    /// permitted). Sealed is refused anywhere (the Sealed track is not authorized). The minimum may be lower than the lowest permitted level
    /// (§9.4: it governs existing documents). Absent means the pre-feature default. The Authority re-validates at Prepare and at Register.
    /// </summary>
    internal static LayoutDocumentSecurity? ParseDocumentSecurity(JsonElement element)
    {
        if (!element.TryGetProperty("documentSecurity", out var settings) || settings.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        static BusinessException Invalid(string message) => new("LAYOUT_INVALID", 422, message) { Reason = ErrorReason.Of("DOCUMENT_SECURITY_SETTINGS_INVALID") };
        if (settings.ValueKind != JsonValueKind.Object || !settings.TryGetProperty("permittedDocumentSecurityLevels", out var permittedElement) || permittedElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("documentSecurity needs permittedDocumentSecurityLevels");
        }

        var permitted = new List<string>();
        foreach (var level in permittedElement.EnumerateArray())
        {
            permitted.Add(level.ValueKind == JsonValueKind.String ? level.GetString()! : string.Empty);
        }

        var minimum = OptionalString(settings, "minimumDocumentSecurityLevel", 20);
        var defaultLevel = OptionalString(settings, "defaultDocumentSecurityLevel", 20);
        if (permitted.Count == 0)
        {
            throw Invalid("at least one document security level must be permitted");
        }

        if (permitted.Any(l => !LayoutDocumentSecurityLevels.IsSelectable(l)) || !LayoutDocumentSecurityLevels.IsSelectable(minimum) || !LayoutDocumentSecurityLevels.IsSelectable(defaultLevel))
        {
            throw Invalid("unknown or unavailable document security level (Secured or Protected)");
        }

        if (permitted.Distinct(StringComparer.Ordinal).Count() != permitted.Count)
        {
            throw Invalid("a permitted document security level is repeated");
        }

        if (permitted.Any(l => LayoutDocumentSecurityLevels.Rank(l) < LayoutDocumentSecurityLevels.Rank(minimum)))
        {
            throw Invalid("a permitted document security level is below the minimum");
        }

        if (!permitted.Contains(defaultLevel!, StringComparer.Ordinal))
        {
            throw Invalid("the default document security level is not permitted");
        }

        return new LayoutDocumentSecurity([.. permitted.OrderBy(LayoutDocumentSecurityLevels.Rank)], minimum!, defaultLevel!);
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
            throw new BusinessException("LAYOUT_INVALID", 422, "upload policy outside the permitted ceilings") { Reason = ErrorReason.Of("UPLOAD_POLICY_OUTSIDE_CEILINGS").Number("maxCount", 100).Number("maxBytes", 500L * 1024 * 1024) };
        }

        return new LayoutUploadPolicy(allowMultiple, allowMultiple ? maxFiles : 1, maxSize, types);
    }

    private static string RequiredString(JsonElement element, string name, int maxLength)
    {
        var value = OptionalString(element, name, maxLength);
        return string.IsNullOrWhiteSpace(value) ? throw new BusinessException("LAYOUT_INVALID", 422, $"{name} is required") { Reason = ErrorReason.Of("TEXT_REQUIRED").Key("property", name) } : value;
    }

    internal static string? OptionalString(JsonElement element, string name, int maxLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > maxLength || value.GetString()!.Contains('<', StringComparison.Ordinal))
        {
            throw new BusinessException("LAYOUT_INVALID", 422, $"{name} must be a plain string (max {maxLength}, no markup)") { Reason = ErrorReason.Of("TEXT_INVALID").Key("property", name).Number("maxLength", maxLength) };
        }

        return value.GetString();
    }

    private static Guid RequiredGuid(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id : throw new BusinessException("LAYOUT_INVALID", 422, $"{name} must be a UUID") { Reason = ErrorReason.Of("UUID_EXPECTED").Key("property", name) };

    private static int? OptionalInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

    private static decimal? OptionalDecimal(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static DateOnly? OptionalDate(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date) ? date : null;
}
