using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormDefinitions.Layout;

/// <summary>
/// Phase C14 (WP-0 §3.4): per-parse text rules of the layout codec. For v1 and v2 every source text is read exactly as before C14
/// (<see cref="FormLayoutCodec.OptionalString"/>; no normalization) and translation properties are refused, except that a section title
/// may contain <c>&lt;</c> and <c>&gt;</c> at every version (R-BF-10; see <see cref="Title"/>). For v3:
/// <list type="bullet">
/// <item>every text (source and translation) is NFC — normalized when the layout is request input, refused otherwise (stored v3 text is
/// always written normalized, so non-NFC text can only come from a BusinessDb rewrite);</item>
/// <item>translations are keyed by one of the ten form languages, never the layout's source language, and obey the source limits;</item>
/// <item>a translated text is not empty or whitespace only and contains no <c>&lt;</c>, no control character (Cc) and no format
/// character (Cf: bidirectional controls and the like) except U+200C ZERO WIDTH NON-JOINER and U+200D ZERO WIDTH JOINER, which Arabic and
/// Devanagari text needs; direction comes from the language, never from embedded controls;</item>
/// <item>R-BF-10 (owner disposition 2026-12-01: preserve and escape): the layout root title, section titles and their translations may
/// contain <c>&lt;</c> and <c>&gt;</c> (a title is derived from the form name, which may contain them) and are kept verbatim; every other
/// rule applies to them unchanged. They are display text only, rendered as escaped text on every surface. Every other layout text (labels,
/// help, placeholders, descriptions, option labels) keeps the markup refusal;</item>
/// <item>new translation structures are strict: an unknown property is refused.</item>
/// </list>
/// Error reasons intended for the reason sub-code infrastructure are listed in <c>docs/architecture/c14-handoff/be-forms-codes.md</c>.
/// </summary>
internal sealed partial class LayoutReader(int schemaVersion, bool normalizeInput, string? sourceLanguage)
{
    /// <summary>At most this many options of one dropdown may carry translations in a draft.</summary>
    public const int MaximumOptionTranslations = 500;

    /// <summary>Section translation texts; the title may contain angle brackets (R-BF-10), the description may not.</summary>
    private static readonly (string Name, int MaxLength, bool IsTitle)[] SectionTexts = [("title", 200, true), ("description", 1000, false)];

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestPattern();

    public bool IsVersion3 => schemaVersion >= 3;

    public string SourceLanguage => sourceLanguage ?? FormLanguages.English;

    /// <summary>Translation properties exist only in v3; a v1/v2 layout carrying one is refused rather than silently dropped.</summary>
    public void RefuseBeforeVersion3(JsonElement element, params string[] names)
    {
        if (IsVersion3)
        {
            return;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
            {
                throw Invalid($"{name} requires layoutSchemaVersion 3", ErrorReason.Of("TRANSLATIONS_REQUIRE_SCHEMA_3").Key("property", name));
            }
        }
    }

    /// <summary>A source text: v1/v2 exactly as before C14; v3 NFC, then the same length and markup rules.</summary>
    public string? Text(JsonElement element, string name, int maxLength)
    {
        if (!IsVersion3)
        {
            return FormLayoutCodec.OptionalString(element, name, maxLength);
        }

        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} must be a plain string (max {maxLength}, no markup)", ErrorReason.Of("TEXT_INVALID").Key("property", name).Number("maxLength", maxLength));
        }

        var text = Normalized(value.GetString()!, name);
        return text.Length > maxLength || text.Contains('<', StringComparison.Ordinal) ? throw Invalid($"{name} must be a plain string (max {maxLength}, no markup)", ErrorReason.Of("TEXT_INVALID").Key("property", name).Number("maxLength", maxLength)) : text;
    }

    /// <summary>
    /// A section title (R-BF-10, owner disposition 2026-12-01: preserve and escape): a string of at most <paramref name="maxLength"/>
    /// characters in which <c>&lt;</c> and <c>&gt;</c> are kept verbatim, at every schema version. v1/v2 keep their pre-C14 reading
    /// otherwise (no normalization; only the markup refusal is lifted, so a Stage A version whose section title is a form name containing
    /// <c>&lt;</c> reads instead of failing closed; stored bytes are never rewritten). v3 adds NFC. The v3 root title uses the same rule
    /// (the caller reads a v1/v2 root title without any rule, as before C14). A refusal keeps the stable reason <c>TEXT_INVALID</c>.
    /// </summary>
    public string? Title(JsonElement element, string name, int maxLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} must be a string (max {maxLength})", ErrorReason.Of("TEXT_INVALID").Key("property", name).Number("maxLength", maxLength));
        }

        var text = IsVersion3 ? Normalized(value.GetString()!, name) : value.GetString()!;
        return text.Length > maxLength ? throw Invalid($"{name} must be a string (max {maxLength})", ErrorReason.Of("TEXT_INVALID").Key("property", name).Number("maxLength", maxLength)) : text;
    }

    /// <summary>
    /// A language → text map (root title, option snapshot entry), or null when absent or empty. <paramref name="isTitle"/>: the root title's
    /// translations, which may contain <c>&lt;</c> and <c>&gt;</c> (R-BF-10); option labels may not.
    /// </summary>
    public IReadOnlyDictionary<string, LayoutText>? TextMap(JsonElement element, string name, int maxLength, bool isTitle = false)
    {
        if (!IsVersion3 || !element.TryGetProperty(name, out var map) || map.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var result = new Dictionary<string, LayoutText>(StringComparer.Ordinal);
        foreach (var (language, value) in Languages(map, name))
        {
            result[language] = TranslationText(value, name, maxLength, isTitle);
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>Section translations: <c>{ "&lt;lang&gt;": { "title": text, "description": text } }</c>.</summary>
    public IReadOnlyDictionary<string, SectionTranslation>? SectionTranslations(JsonElement section)
    {
        if (!IsVersion3 || !section.TryGetProperty("translations", out var map) || map.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var result = new Dictionary<string, SectionTranslation>(StringComparer.Ordinal);
        foreach (var (language, value) in Languages(map, "translations"))
        {
            var texts = TranslationObject(value, "section translations", SectionTexts);
            result[language] = new SectionTranslation(texts.GetValueOrDefault("title"), texts.GetValueOrDefault("description"));
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>Element translations with the texts the element kind has (<paramref name="allowed"/>: label, helpText, placeholder).</summary>
    public IReadOnlyDictionary<string, ElementTranslation>? ElementTranslations(JsonElement element, params string[] allowed)
    {
        if (!IsVersion3 || !element.TryGetProperty("translations", out var map) || map.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var texts = allowed.Select(name => (name, name == "helpText" ? 1000 : 200, false)).ToArray();
        var result = new Dictionary<string, ElementTranslation>(StringComparer.Ordinal);
        foreach (var (language, value) in Languages(map, "translations"))
        {
            var entry = TranslationObject(value, "element translations", texts);
            result[language] = new ElementTranslation(entry.GetValueOrDefault("label"), entry.GetValueOrDefault("helpText"), entry.GetValueOrDefault("placeholder"));
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>A draft dropdown's option translations: <c>{ "&lt;fieldOptionId&gt;": { "&lt;lang&gt;": text } }</c> (membership is checked against the catalog by the designer).</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, LayoutText>>? OptionTranslations(JsonElement element)
    {
        if (!IsVersion3 || !element.TryGetProperty("optionTranslations", out var map) || map.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (map.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("optionTranslations must map option ids to translations", ErrorReason.Of("OPTION_TRANSLATION_KEY_INVALID"));
        }

        var result = new Dictionary<Guid, IReadOnlyDictionary<string, LayoutText>>();
        foreach (var entry in map.EnumerateObject())
        {
            if (!Guid.TryParse(entry.Name, out var optionId) || optionId == Guid.Empty)
            {
                throw Invalid("optionTranslations keys must be option ids", ErrorReason.Of("OPTION_TRANSLATION_KEY_INVALID"));
            }

            var texts = new Dictionary<string, LayoutText>(StringComparer.Ordinal);
            foreach (var (language, value) in Languages(entry.Value, "optionTranslations"))
            {
                texts[language] = TranslationText(value, "optionTranslations", 200, isTitle: false);
            }

            if (!result.TryAdd(optionId, texts))
            {
                throw Invalid("optionTranslations names an option twice", ErrorReason.Of("OPTION_TRANSLATION_DUPLICATE"));
            }

            if (result.Count > MaximumOptionTranslations)
            {
                throw Invalid($"optionTranslations may cover at most {MaximumOptionTranslations} options", ErrorReason.Of("OPTION_TRANSLATIONS_TOO_MANY").Number("maxCount", MaximumOptionTranslations));
            }
        }

        var present = result.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        return present.Count == 0 ? null : present;
    }

    private IEnumerable<(string Language, JsonElement Value)> Languages(JsonElement map, string name)
    {
        if (map.ValueKind != JsonValueKind.Object)
        {
            throw Invalid($"{name} must map language codes to translations", ErrorReason.Of("TRANSLATION_SHAPE_INVALID").Key("property", name));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in map.EnumerateObject())
        {
            if (!FormLanguages.IsSupported(entry.Name))
            {
                throw Invalid($"{name}: a translation language must be one of the ten form languages (" + string.Join(", ", FormLanguages.All) + ")", ErrorReason.Of("TRANSLATION_LANGUAGE_UNSUPPORTED").Key("property", name));
            }

            if (entry.Name == SourceLanguage)
            {
                throw Invalid($"{name}: a translation cannot be in the layout's source language ({SourceLanguage})", ErrorReason.Of("TRANSLATION_SAME_AS_SOURCE").Key("property", name).Code("languageCode", SourceLanguage));
            }

            if (!seen.Add(entry.Name))
            {
                throw Invalid($"{name}: a language appears twice", ErrorReason.Of("TRANSLATION_LANGUAGE_DUPLICATE").Key("property", name));
            }

            yield return (entry.Name, entry.Value);
        }
    }

    private Dictionary<string, LayoutText> TranslationObject(JsonElement value, string context, (string Name, int MaxLength, bool IsTitle)[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Invalid($"{context} must be objects of texts", ErrorReason.Of("TRANSLATION_SHAPE_INVALID").Key("property", "translations"));
        }

        var result = new Dictionary<string, LayoutText>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            var rule = allowed.FirstOrDefault(a => a.Name == property.Name);
            if (rule.Name is null)
            {
                throw Invalid($"{context}: '{(property.Name.Length <= 40 ? property.Name : property.Name[..40])}' cannot be translated here (allowed: {string.Join(", ", allowed.Select(a => a.Name))})", ErrorReason.Of("TRANSLATION_TEXT_NOT_ALLOWED").Key("property", property.Name));
            }

            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (!result.TryAdd(property.Name, TranslationText(property.Value, property.Name, rule.MaxLength, rule.IsTitle)))
            {
                throw Invalid($"{context}: '{property.Name}' appears twice", ErrorReason.Of("TRANSLATION_SHAPE_INVALID").Key("property", property.Name));
            }
        }

        return result.Count == 0 ? throw Invalid($"{context}: each language needs at least one text (omit the language instead)", ErrorReason.Of("TRANSLATION_LANGUAGE_EMPTY").Key("property", "translations")) : result;
    }

    /// <summary>One translated text <c>{ "text": "…", "sourceDigest": "&lt;hex&gt;" }</c>; <paramref name="isTitle"/>: a title translation (R-BF-10).</summary>
    private LayoutText TranslationText(JsonElement value, string name, int maxLength, bool isTitle)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Invalid($"{name}: a translation is an object with a text", ErrorReason.Of("TRANSLATION_SHAPE_INVALID").Key("property", name));
        }

        string? text = null;
        string? digest = null;
        foreach (var property in value.EnumerateObject())
        {
            switch (property.Name)
            {
                case "text" when property.Value.ValueKind == JsonValueKind.String && text is null:
                    text = property.Value.GetString();
                    break;
                case "sourceDigest" when property.Value.ValueKind == JsonValueKind.Null && digest is null:
                    break;
                case "sourceDigest" when property.Value.ValueKind == JsonValueKind.String && digest is null:
                    digest = property.Value.GetString();
                    if (!DigestPattern().IsMatch(digest!))
                    {
                        throw Invalid($"{name}: sourceDigest must be 64 lowercase hexadecimal characters", ErrorReason.Of("TRANSLATION_SOURCE_DIGEST_INVALID").Key("property", name));
                    }

                    break;
                default:
                    throw Invalid($"{name}: a translation has only a text and an optional sourceDigest", ErrorReason.Of("TRANSLATION_SHAPE_INVALID").Key("property", name));
            }
        }

        if (text is null)
        {
            throw Invalid($"{name}: a translation needs a text", ErrorReason.Of("TRANSLATION_SHAPE_INVALID").Key("property", name));
        }

        text = Normalized(text, name);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw Invalid($"{name}: a translation cannot be empty (omit it instead)", ErrorReason.Of("TRANSLATION_EMPTY").Key("property", name));
        }

        if (text.Length > maxLength)
        {
            throw Invalid($"{name}: a translation may have at most {maxLength} characters", ErrorReason.Of("TRANSLATION_TOO_LONG").Key("property", name).Number("maxLength", maxLength));
        }

        RequirePlainText(text, name, allowAngleBrackets: isTitle);
        return new LayoutText(text, digest);
    }

    /// <summary>
    /// Refuses <c>&lt;</c> (unless <paramref name="allowAngleBrackets"/>: a title translation, R-BF-10), control characters, unpaired
    /// surrogates and every Unicode format character except ZWNJ and ZWJ (WP-0 §3.4).
    /// </summary>
    internal static void RequirePlainText(string text, string name, bool allowAngleBrackets = false)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '<' && !allowAngleBrackets)
            {
                throw Invalid($"{name}: a translation cannot contain markup ('<')", ErrorReason.Of("TRANSLATION_MARKUP").Key("property", name));
            }

            if (!Rune.TryGetRuneAt(text, i, out var rune))
            {
                throw Invalid($"{name}: a translation is not valid Unicode", ErrorReason.Of("TEXT_INVALID_UNICODE"));
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Control || (category == UnicodeCategory.Format && rune.Value is not (0x200C or 0x200D)))
            {
                throw Invalid($"{name}: a translation cannot contain control, bidirectional or other invisible format characters (U+{rune.Value:X4})", ErrorReason.Of("TRANSLATION_FORMAT_CHARACTER").Key("property", name).Number("codePoint", rune.Value));
            }

            if (rune.IsBmp)
            {
                continue;
            }

            i++; // the low surrogate of a supplementary character
        }
    }

    private string Normalized(string text, string name)
    {
        if (normalizeInput)
        {
            return FormLayoutCodec.Nfc(text);
        }

        bool normalized;
        try
        {
            normalized = text.IsNormalized(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            normalized = false;
        }

        return normalized ? text : throw Invalid($"{name} is not in Unicode normalization form C", ErrorReason.Of("TEXT_NOT_NFC").Key("property", name));
    }

    private static BusinessException Invalid(string detail, ErrorReason reason) => new("LAYOUT_INVALID", 422, detail) { Reason = reason };
}
