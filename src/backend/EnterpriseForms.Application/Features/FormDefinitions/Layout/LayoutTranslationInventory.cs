using System.Text;

namespace EnterpriseForms.Application.Features.FormDefinitions.Layout;

/// <summary>One translatable source text of a layout and its translations (language → text).</summary>
/// <param name="Key">Stable identity of the text: target id plus aspect (and option id), never a label.</param>
public sealed record TranslatableText(string Key, string Source, IReadOnlyDictionary<string, LayoutText> Translations);

/// <summary>Per-language completeness of a layout's translations.</summary>
public sealed record TranslationCompleteness(string LanguageCode, int TranslatedTextCount, int TranslatableTextCount);

/// <summary>
/// Phase C14 (WP-0 §3.4, AC-C14-11): the translatable texts of a layout — the title, section titles and descriptions, element labels,
/// help texts and placeholders, and option snapshot labels — with their translations, identified by stable ids (sections by key, elements
/// by field or relationship id, options by option id). Pure; holds design metadata only.
/// </summary>
public static class LayoutTranslationInventory
{
    private static readonly IReadOnlyDictionary<string, LayoutText> None = new Dictionary<string, LayoutText>(StringComparer.Ordinal);

    public static IReadOnlyList<TranslatableText> Texts(FormLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var texts = new List<TranslatableText>();
        void Add(string key, string? source, IReadOnlyDictionary<string, LayoutText>? translations)
        {
            if (!string.IsNullOrWhiteSpace(source))
            {
                texts.Add(new TranslatableText(key, source, translations ?? None));
            }
        }

        Add("form|title", layout.Title, layout.TitleTranslations);
        foreach (var section in layout.Sections)
        {
            Add("section|" + section.SectionKey + "|title", section.Title, PerText(section.Translations, t => t.Title));
            Add("section|" + section.SectionKey + "|description", section.Description, PerText(section.Translations, t => t.Description));
            foreach (var element in section.Elements)
            {
                var id = (element.FieldDefinitionId ?? element.FormRelationshipDefinitionId)?.ToString("D") ?? string.Empty;
                Add("element|" + id + "|label", element.Label, PerText(element.Translations, t => t.Label));
                Add("element|" + id + "|helpText", element.HelpText, PerText(element.Translations, t => t.HelpText));
                if (element.Kind == LayoutElementKinds.Field)
                {
                    Add("element|" + id + "|placeholder", element.Placeholder, PerText(element.Translations, t => t.Placeholder));
                }

                foreach (var option in element.Options ?? [])
                {
                    Add("option|" + id + "|" + option.FieldOptionId.ToString("D"), option.Label, option.Translations ?? element.OptionTranslations?.GetValueOrDefault(option.FieldOptionId));
                }
            }
        }

        return texts;
    }

    /// <summary>For every language with at least one translation, how many of the translatable texts it covers (languages in catalog order).</summary>
    public static IReadOnlyList<TranslationCompleteness> Completeness(FormLayout layout)
    {
        var texts = Texts(layout);
        return Domain.Features.FormDefinitions.FormLanguages.All
            .Select(language => new TranslationCompleteness(language, texts.Count(t => t.Translations.ContainsKey(language)), texts.Count))
            .Where(c => c.TranslatedTextCount > 0)
            .ToList();
    }

    /// <summary>The languages that carry at least one translation, in catalog order.</summary>
    public static IReadOnlyList<string> Languages(FormLayout layout) => Completeness(layout).Select(c => c.LanguageCode).ToList();

    /// <summary>
    /// A deterministic description of the layout's source language and translated texts (texts only, never digests), so two layouts
    /// carry the same translations exactly when their fingerprints are equal. Used to decide whether a publish changed translations.
    /// </summary>
    public static string Fingerprint(FormLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var builder = new StringBuilder(layout.EffectiveSourceLanguage);
        foreach (var text in Texts(layout).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            foreach (var (language, value) in text.Translations.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                builder.Append('\u001f').Append(text.Key).Append('\u001e').Append(language).Append('\u001e').Append(value.Text);
            }
        }

        return builder.ToString();
    }

    /// <summary>How many translated texts differ (added, changed or removed) between two layouts.</summary>
    public static int ChangedTranslationCount(FormLayout? before, FormLayout after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var a = Flatten(before);
        var b = Flatten(after);
        return a.Keys.Union(b.Keys).Count(key => !string.Equals(a.GetValueOrDefault(key), b.GetValueOrDefault(key), StringComparison.Ordinal));
    }

    private static Dictionary<string, string> Flatten(FormLayout? layout) =>
        layout is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : Texts(layout).SelectMany(t => t.Translations.Select(kv => (Key: t.Key + "|" + kv.Key, kv.Value.Text))).ToDictionary(x => x.Key, x => x.Text, StringComparer.Ordinal);

    private static Dictionary<string, LayoutText>? PerText<T>(IReadOnlyDictionary<string, T>? map, Func<T, LayoutText?> text)
    {
        if (map is null)
        {
            return null;
        }

        var result = new Dictionary<string, LayoutText>(StringComparer.Ordinal);
        foreach (var (language, value) in map)
        {
            if (text(value) is { } item)
            {
                result[language] = item;
            }
        }

        return result;
    }
}
