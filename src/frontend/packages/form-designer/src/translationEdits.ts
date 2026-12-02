import { canonicalDraft, sourceDigest, translatableTexts, type FieldElement, type FormLanguage, type FormLayout, type LayoutElement, type LayoutSection, type LayoutText, type LayoutTextMap, type TranslatableText } from "@enterpriseforms/form-renderer";

/**
 * Pure translation edits of a layout draft (Phase C14 §3.4, PG-036; unit-tested, no React). Translations travel on the element
 * they translate (layout v3), so every edit here only adds, replaces or removes a `{ text, sourceDigest }` entry; ids, source
 * texts, placements, rules and stored values are never touched. A new or edited translation records the SHA-256 of the current
 * NFC source text (`sourceDigest`) so a later change of the source is flagged as "source changed" without clearing anything.
 */

/** Translation state of one text in one language. `unverified`: translated, but without a digest to compare (written elsewhere). */
export type TranslationState = "missing" | "current" | "sourceChanged" | "unverified";

export function translationState(text: Pick<TranslatableText, "source" | "translations">, language: string): TranslationState {
  const translation = text.translations[language as FormLanguage];
  if (!translation) {
    return "missing";
  }
  if (!translation.sourceDigest) {
    return "unverified";
  }
  return translation.sourceDigest === sourceDigest(text.source) ? "current" : "sourceChanged";
}

/** Per-language completeness of a draft: translated texts (current, changed-source and unverified) of all translatable texts. */
export interface LanguageCompleteness {
  language: FormLanguage;
  translated: number;
  sourceChanged: number;
  /** Translated without a source digest (written elsewhere): not yet reviewed against the current source. */
  unverified: number;
  total: number;
}

export function languageCompleteness(texts: readonly TranslatableText[], language: FormLanguage): LanguageCompleteness {
  let translated = 0;
  let sourceChanged = 0;
  let unverified = 0;
  for (const text of texts) {
    const state = translationState(text, language);
    if (state !== "missing") {
      translated += 1;
    }
    if (state === "sourceChanged") {
      sourceChanged += 1;
    }
    if (state === "unverified") {
      unverified += 1;
    }
  }
  return { language, translated, sourceChanged, unverified, total: texts.length };
}

/** Identifies one translatable text (the `key` of `translatableTexts`). */
export type TranslationTarget = Pick<TranslatableText, "key" | "kind" | "sectionKey" | "element" | "fieldOptionId" | "source">;

function translationEntry(text: string, source: string): LayoutText {
  return { text: text.normalize("NFC"), sourceDigest: sourceDigest(source) };
}

/** Sets (or with `text === null` removes) one translation in a language → text map. */
function updateMap(map: LayoutTextMap | undefined, language: FormLanguage, entry: LayoutText | null): LayoutTextMap | undefined {
  const next: LayoutTextMap = { ...(map ?? {}) };
  if (entry) {
    next[language] = entry;
  } else {
    delete next[language];
  }
  return Object.keys(next).length === 0 ? undefined : next;
}

/** Sets (or removes) one named text of a per-language translation object. */
function updatePerLanguage<K extends string>(map: Partial<Record<FormLanguage, Partial<Record<K, LayoutText | undefined>>>> | undefined, language: FormLanguage, name: K, entry: LayoutText | null): Partial<Record<FormLanguage, Partial<Record<K, LayoutText | undefined>>>> | undefined {
  const next = { ...(map ?? {}) };
  const texts: Partial<Record<K, LayoutText | undefined>> = { ...(next[language] ?? {}) };
  if (entry) {
    texts[name] = entry;
  } else {
    delete texts[name];
  }
  if (Object.keys(texts).length === 0) {
    delete next[language];
  } else {
    next[language] = texts;
  }
  return Object.keys(next).length === 0 ? undefined : next;
}

function withOptional<T extends object>(target: T, key: string, value: unknown): T {
  const next: Record<string, unknown> = { ...(target as Record<string, unknown>) };
  if (value === undefined) {
    delete next[key];
  } else {
    next[key] = value;
  }
  return next as T;
}

function elementMatches(element: LayoutElement, target: LayoutElement): boolean {
  if (element.kind !== target.kind) {
    return false;
  }
  return element.kind === "relatedFormList" ? element.formRelationshipDefinitionId === (target as typeof element).formRelationshipDefinitionId : element.fieldDefinitionId === (target as typeof element).fieldDefinitionId;
}

/**
 * Sets the translation of one text in `language` (or removes it when `text` is null or blank). The source language cannot carry
 * a translation (refused: the layout is returned unchanged). The `sourceDigest` is the digest of the current source text.
 */
export function setTranslation(layout: FormLayout, target: TranslationTarget, language: FormLanguage, text: string | null): FormLayout {
  if (language === (layout.sourceLanguage ?? "en")) {
    return layout;
  }
  const entry = text !== null && text.trim().length > 0 ? translationEntry(text, target.source) : null;
  if (target.kind === "title") {
    return withOptional(layout, "titleTranslations", updateMap(layout.titleTranslations, language, entry));
  }
  const sections = layout.sections.map((section): LayoutSection => {
    if (section.sectionKey !== target.sectionKey) {
      return section;
    }
    if (target.kind === "sectionTitle" || target.kind === "sectionDescription") {
      return withOptional(section, "translations", updatePerLanguage(section.translations, language, target.kind === "sectionTitle" ? "title" : "description", entry));
    }
    return {
      ...section,
      elements: section.elements.map((element): LayoutElement => {
        if (!target.element || !elementMatches(element, target.element)) {
          return element;
        }
        if (target.kind === "option") {
          const field = element as FieldElement;
          const optionId = target.fieldOptionId!;
          // A draft keeps option translations only in `optionTranslations` (one source per text; the server refuses translations on
          // a draft's option snapshot entries, which a draft may carry). A snapshot entry's translations are moved there first.
          const snapshot = field.options?.find((option) => option.fieldOptionId === optionId);
          const map = { ...(field.optionTranslations ?? {}) };
          const updated = updateMap(map[optionId] ?? snapshot?.translations, language, entry);
          if (updated) {
            map[optionId] = updated;
          } else {
            delete map[optionId];
          }
          const options = snapshot?.translations ? field.options!.map((option) => (option.fieldOptionId === optionId ? withOptional(option, "translations", undefined) : option)) : field.options;
          return withOptional({ ...field, ...(options ? { options } : {}) }, "optionTranslations", Object.keys(map).length === 0 ? undefined : map);
        }
        const name = target.kind === "label" ? "label" : target.kind === "helpText" ? "helpText" : "placeholder";
        return withOptional(element, "translations", updatePerLanguage(element.translations as Partial<Record<FormLanguage, Partial<Record<string, LayoutText | undefined>>>> | undefined, language, name, entry));
      }),
    };
  });
  return { ...layout, sections };
}

/** Marks an existing translation as reviewed against the current source text (refreshes its `sourceDigest`; the text is kept). */
export function confirmTranslation(layout: FormLayout, target: TranslationTarget & Pick<TranslatableText, "translations">, language: FormLanguage): FormLayout {
  const existing = target.translations[language];
  return existing ? setTranslation(layout, target, language, existing.text) : layout;
}

/**
 * Changes the layout's source language (OD-C14-13 A). Translations in the new source language cannot exist (the server refuses
 * them), so they are removed; the result reports how many. The source texts themselves are not changed.
 */
export function changeSourceLanguage(layout: FormLayout, language: FormLanguage, draftOptions?: Parameters<typeof translatableTexts>[1]): { layout: FormLayout; removedTranslations: number } {
  if ((layout.sourceLanguage ?? "en") === language) {
    return { layout, removedTranslations: 0 };
  }
  const removedTranslations = translatableTexts(layout, draftOptions).filter((text) => text.translations[language] !== undefined).length;
  return { layout: canonicalDraft({ ...layout, sourceLanguage: language }), removedTranslations };
}

/**
 * Removes draft option translations for options that are no longer options of their field (the server refuses unknown option
 * ids on draft save). `optionIds(fieldDefinitionId)` lists the field's current catalog option ids.
 */
export function pruneOptionTranslations(layout: FormLayout, optionIds: (fieldDefinitionId: string) => ReadonlySet<string> | undefined): FormLayout {
  return {
    ...layout,
    sections: layout.sections.map((section) => ({
      ...section,
      elements: section.elements.map((element) => {
        if (element.kind !== "field" || !element.optionTranslations) {
          return element;
        }
        const known = optionIds(element.fieldDefinitionId);
        if (!known) {
          return element;
        }
        const kept = Object.fromEntries(Object.entries(element.optionTranslations).filter(([optionId]) => known.has(optionId)));
        return withOptional(element, "optionTranslations", Object.keys(kept).length === 0 ? undefined : kept);
      }),
    })),
  };
}
