import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { languageCompleteness, pruneOptionTranslations, translationState, type LanguageCompleteness, type TranslationState } from "@enterpriseforms/form-designer";
import { FORM_LANGUAGES, canonicalDraft, translatableTexts, translationTextProblem, type FieldElement, type FormLanguage, type FormLayout, type LayoutTextMap, type TranslatableText, type TranslationTextProblem } from "@enterpriseforms/form-renderer";

/**
 * PG-036 model (Phase C14 §3.4; pure, unit-tested). The designer's projection of the draft is the only input: rows are the
 * draft's translatable texts (title, sections, field labels/help/placeholders, related-list labels, document-collection
 * label/help and option labels), each with its translation in the chosen language and a state (missing, current, source
 * changed). No record data is involved. Saving uses the existing draft PUT with the draft revision.
 */

/**
 * The text an option-label translation is written against: the catalog `OptionDisplayText` with `<` and `>` removed, NFC —
 * exactly the label publishing puts on the option snapshot (server `SnapshotOptionLabel`), so `sourceDigest` values agree.
 */
export function snapshotOptionLabel(optionDisplayText: string): string {
  return optionDisplayText.replaceAll("<", "").replaceAll(">", "").normalize("NFC");
}

/** Catalog options of a dropdown field as draft option sources (inactive options included, as publishing includes them). */
export function draftOptionSource(fields: readonly FieldDefinitionResponse[]): (fieldDefinitionId: string) => Array<{ fieldOptionId: string; label: string }> | undefined {
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  return (fieldDefinitionId) => {
    const field = byId.get(fieldDefinitionId);
    if (!field || field.fieldDataType !== "Option") {
      return undefined;
    }
    return [...field.options].sort((a, b) => Number(a.optionSortOrder) - Number(b.optionSortOrder) || a.optionKey.localeCompare(b.optionKey)).map((option) => ({ fieldOptionId: option.fieldOptionId, label: snapshotOptionLabel(option.optionDisplayText) }));
  };
}

/**
 * A draft started from a published version (there is no draft yet): option translations move from the version's option
 * snapshot entries into the draft's `optionTranslations` (one source per text in a draft), exactly as the server's restore does.
 */
export function draftFromPublished(layout: FormLayout): FormLayout {
  return {
    ...layout,
    sections: layout.sections.map((section) => ({
      ...section,
      elements: section.elements.map((element) => {
        if (element.kind !== "field" || !element.options?.some((option) => option.translations)) {
          return element;
        }
        const optionTranslations: Record<string, LayoutTextMap> = { ...(element.optionTranslations ?? {}) };
        for (const option of element.options) {
          if (option.translations && !optionTranslations[option.fieldOptionId]) {
            optionTranslations[option.fieldOptionId] = option.translations;
          }
        }
        const next: FieldElement = {
          ...element,
          options: element.options.map((option) => {
            const { translations, ...rest } = option;
            void translations;
            return rest;
          }),
          optionTranslations,
        };
        return next;
      }),
    })),
  };
}

export type TranslationFilter = "all" | "missing" | "sourceChanged" | "unverified";

export interface TranslationRow {
  text: TranslatableText;
  state: TranslationState;
  /** The translation in the chosen language, as stored in the layout being edited. */
  value: string;
}

/** The draft's rows for one target language. */
export function translationRows(layout: FormLayout, fields: readonly FieldDefinitionResponse[], language: FormLanguage): TranslationRow[] {
  return translatableTexts(layout, draftOptionSource(fields)).map((text) => ({ text, state: translationState(text, language), value: text.translations[language]?.text ?? "" }));
}

export function filterRows(rows: readonly TranslationRow[], filter: TranslationFilter): TranslationRow[] {
  if (filter === "missing") {
    return rows.filter((row) => row.state === "missing");
  }
  if (filter === "sourceChanged") {
    return rows.filter((row) => row.state === "sourceChanged");
  }
  if (filter === "unverified") {
    return rows.filter((row) => row.state === "unverified");
  }
  return [...rows];
}

/** Completeness of every form language other than the source, in catalog order. */
export function completenessByLanguage(layout: FormLayout, fields: readonly FieldDefinitionResponse[]): LanguageCompleteness[] {
  const texts = translatableTexts(layout, draftOptionSource(fields));
  const source = layout.sourceLanguage ?? "en";
  return FORM_LANGUAGES.filter((language) => language !== source).map((language) => languageCompleteness(texts, language));
}

/** Problems of the translations in the rows, keyed by row key: the server's text rules, checked before saving. */
export function translationProblems(rows: readonly TranslationRow[]): Map<string, TranslationTextProblem> {
  const problems = new Map<string, TranslationTextProblem>();
  for (const row of rows) {
    if (row.value.trim().length === 0) {
      continue; // blank means "no translation"
    }
    // Title translations may contain `<` and `>` (R-BF-10, owner disposition 2026-12-01: preserve and escape).
    const problem = translationTextProblem(row.value.normalize("NFC"), row.text.maxLength, { allowAngleBrackets: row.text.kind === "title" || row.text.kind === "sectionTitle" });
    if (problem) {
      problems.set(row.text.key, problem);
    }
  }
  return problems;
}

/** Every language that has a translation breaking the text rules (checked before saving; the server refuses them too). */
export function languagesWithProblems(layout: FormLayout, fields: readonly FieldDefinitionResponse[]): FormLanguage[] {
  const source = layout.sourceLanguage ?? "en";
  return FORM_LANGUAGES.filter((language) => language !== source && translationProblems(translationRows(layout, fields, language)).size > 0);
}

/**
 * The layout to save: canonical v3 (NFC, translations of removed source texts pruned, maps sorted) with draft option
 * translations limited to the field's current catalog options (the server refuses unknown option ids).
 */
export function layoutToSave(layout: FormLayout, fields: readonly FieldDefinitionResponse[]): FormLayout {
  const optionIds = new Map(fields.map((field) => [field.fieldDefinitionId, new Set(field.options.map((option) => option.fieldOptionId))]));
  return canonicalDraft(pruneOptionTranslations(layout, (fieldDefinitionId) => optionIds.get(fieldDefinitionId)));
}
