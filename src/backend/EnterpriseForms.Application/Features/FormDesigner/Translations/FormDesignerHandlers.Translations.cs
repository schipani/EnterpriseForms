using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormDesigner;

/// <summary>
/// Phase C14 (WP-0 §3.4): layout v3 translation handling in the designer — canonical v3 writes, draft option translations, the publish
/// freeze and restore round trip, and the publish audit. Translations are presentation metadata under the form's design authority
/// (OD-C14-7 A); they never enter the Authority's registered field entries (OD-C14-10 A), so a translation-only publish registers the same
/// field entries and keeps field search approvals.
/// </summary>
public sealed partial class FormDesignerHandlers
{
    /// <summary>
    /// The canonical serialization of a v3 layout about to be stored, proven readable by the strict reader (NFC, limits, translation
    /// rules), so no stored draft or version can be one the reader later refuses.
    /// </summary>
    internal static string CanonicalCurrent(FormLayout layout)
    {
        var canonical = FormLayoutCodec.Serialize(layout);
        return FormLayoutCodec.Serialize(FormLayoutCodec.Parse(canonical)) == canonical
            ? canonical
            : throw new BusinessException("LAYOUT_INVALID", 422, "the layout does not serialize deterministically") { Reason = ErrorReason.Of("LAYOUT_NOT_DETERMINISTIC") };
    }

    /// <summary>
    /// R-BF-10: a new form's first draft. Its root and section titles are derived from the form name with <c>&lt;</c>/<c>&gt;</c> removed
    /// (<see cref="FormLayoutCodec.DerivedTitle"/>; the name itself may keep them); when nothing is left, the section title falls back to its
    /// key (<c>main</c>, as for a section without a title) and the root title to the section title.
    /// </summary>
    internal static FormLayout FirstDraftLayout(string formDefinitionName)
    {
        const string sectionKey = "main";
        var sectionTitle = FormLayoutCodec.DerivedTitle(formDefinitionName, sectionKey);
        return new FormLayout(FormLayout.CurrentSchemaVersion, FormLayoutCodec.DerivedTitle(formDefinitionName, sectionTitle), [new LayoutSection(sectionKey, sectionTitle, 4, [])]);
    }

    /// <summary>
    /// Whether the would-be canonical v3 layout equals the stored version, compared as v3 (a v1/v2 version is lifted to v3 for the
    /// comparison only; the stored version is never rewritten). Before C14 the bytes were compared directly.
    /// </summary>
    internal static bool SameAsPublished(FormVersion version, string canonical)
    {
        var stored = FormLayoutCodec.Parse(version.LayoutJson);
        return FormLayoutCodec.Serialize(stored.LayoutSchemaVersion >= FormLayout.CurrentSchemaVersion ? stored : FormLayoutCodec.ToCurrentVersion(stored)) == canonical;
    }

    /// <summary>Restore: each option snapshot entry's translations move into the draft's <c>optionTranslations</c> (one source per text in the draft).</summary>
    internal static FormLayout RestoreOptionTranslations(FormLayout version) => version with
    {
        Sections = version.Sections.Select(section => section with
        {
            Elements = section.Elements.Select(element => element.Options is not { Count: > 0 } options || options.All(o => o.Translations is not { Count: > 0 })
                ? element
                : element with
                {
                    OptionTranslations = options.Where(o => o.Translations is { Count: > 0 }).GroupBy(o => o.FieldOptionId).ToDictionary(g => g.Key, g => g.First().Translations!),
                    Options = options.Select(o => o with { Translations = null }).ToList(),
                }).ToList(),
        }).ToList(),
    };

    /// <summary>The published option label: the catalog text without <c>&lt;</c>/<c>&gt;</c>, NFC (the text an option translation's sourceDigest is computed over).</summary>
    internal static string SnapshotOptionLabel(string optionDisplayText) =>
        FormLayoutCodec.Nfc(optionDisplayText.Replace("<", string.Empty, StringComparison.Ordinal).Replace(">", string.Empty, StringComparison.Ordinal));

    /// <summary>
    /// Option translations belong to dropdowns and name options of that field. A draft save refuses an unknown option id and translations
    /// on draft option snapshot entries; publishing tolerates option ids that left the catalog (they are dropped from the snapshot).
    /// </summary>
    private static void ValidateOptionTranslations(LayoutElement element, FieldDefinition field, List<FieldOption> options, bool draftSave)
    {
        if (element.OptionTranslations is { Count: > 0 } map)
        {
            if (field.FieldDataType != FieldDataTypes.Option)
            {
                throw new BusinessException("LAYOUT_INVALID", 422, $"'{field.FieldKey}': option translations apply to dropdown fields only") { Reason = ErrorReason.Of("OPTION_TRANSLATIONS_NOT_DROPDOWN").Key("fieldKey", field.FieldKey) };
            }

            if (draftSave && map.Keys.Any(id => options.All(o => o.FieldOptionId != id)))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, $"'{field.FieldKey}': option translations name an option this field does not have") { Reason = ErrorReason.Of("OPTION_TRANSLATION_UNKNOWN_OPTION").Key("fieldKey", field.FieldKey) };
            }
        }

        if (draftSave && element.Options?.Any(o => o.Translations is { Count: > 0 }) == true)
        {
            throw new BusinessException("LAYOUT_INVALID", 422, $"'{field.FieldKey}': a draft keeps option translations in optionTranslations, not on option snapshot entries") { Reason = ErrorReason.Of("OPTION_TRANSLATIONS_ON_SNAPSHOT").Key("fieldKey", field.FieldKey) };
        }
    }

    /// <summary>
    /// FORM_TRANSLATIONS_PUBLISHED (WP-0 §3.4): recorded in the publish transaction when the version's translations or source language
    /// differ from the previous version's (or the first version carries translations). Languages and counts only, never text.
    /// </summary>
    private void RecordTranslationsPublished(IBusinessScope scope, RequestContext context, Guid formDefinitionId, FormVersion version, FormLayout? previous, FormLayout published)
    {
        var completeness = LayoutTranslationInventory.Completeness(published);
        var changed = previous is null
            ? completeness.Count > 0
            : !string.Equals(LayoutTranslationInventory.Fingerprint(previous), LayoutTranslationInventory.Fingerprint(published), StringComparison.Ordinal);
        if (!changed)
        {
            return;
        }

        AuditRecorder.Record(scope, context, clock, AuditCategories.Form, AuditActions.FormTranslationsPublished, "form translations published with the version (languages and counts only)",
            formDefinitionId: formDefinitionId, targetEntityType: "form_version", targetEntityId: version.FormVersionId,
            metadata: new
            {
                versionNumber = version.VersionNumber,
                sourceLanguage = published.EffectiveSourceLanguage,
                previousSourceLanguage = previous is not null && previous.EffectiveSourceLanguage != published.EffectiveSourceLanguage ? previous.EffectiveSourceLanguage : null,
                // Null (not "") when the version carries no translation (all removed, or only the source language changed): an empty
                // string is not a language-code list, and the audit catalog would withhold it as a value in an unexpected form.
                translationLanguages = completeness.Count == 0 ? null : string.Join(",", completeness.Select(c => c.LanguageCode)),
                translationLanguageCount = completeness.Count,
                translatedTextCount = completeness.Sum(c => c.TranslatedTextCount),
                translatableTextCount = LayoutTranslationInventory.Texts(published).Count,
                changedTranslationCount = LayoutTranslationInventory.ChangedTranslationCount(previous, published),
            });
    }
}
