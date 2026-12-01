import { getLanguageSource, languageDirection, selectByFallbackChain, type TextDirection } from "@enterpriseforms/i18n";
import { FORM_LANGUAGES, type DocumentElement, type FieldElement, type FormLanguage, type FormLayout, type LayoutElement, type LayoutSection, type LayoutText, type LayoutTextMap, type RelatedElement } from "./layout";
import type { RendererField } from "./validation";

/**
 * Multilingual form content (Phase C14 §3.4, §3.6; CLAUDE.md §4F). Pure functions: which languages a projected layout offers,
 * which display language a viewer gets by default, and — per text — which language is actually shown by the §4F fallback chain
 * (display language → base/regional match → `en` → the source text). Every shown text carries the `lang` and `dir` of the
 * language it is really in, so a fallback fragment is marked correctly (WCAG 3.1.2). Translated text is presentation only: ids,
 * stored values, option keys, rules, search and authorization never depend on it, and user-entered values are never translated.
 */

/** Native names of the ten form languages (catalog `RegionalCatalog` 2026.11.1 `NativeLanguageName`; technical data, not interface text). */
export const NATIVE_LANGUAGE_NAMES: Readonly<Record<FormLanguage, string>> = {
  en: "English",
  fr: "Français",
  es: "Español",
  it: "Italiano",
  "zh-Hans": "简体中文",
  de: "Deutsch",
  pt: "Português",
  ar: "العربية",
  hi: "हिन्दी",
  ru: "Русский",
};

export function isFormLanguage(code: string | null | undefined): code is FormLanguage {
  return typeof code === "string" && (FORM_LANGUAGES as readonly string[]).includes(code);
}

/** The language of every source text of a layout (`en` for v1/v2 layouts and when absent). */
export function sourceLanguageOf(layout: Pick<FormLayout, "sourceLanguage">): FormLanguage {
  return layout.sourceLanguage ?? "en";
}

/** A text as shown: the text, the language it is actually in (with its direction), and whether that differs from the display language. */
export interface ShownText {
  text: string;
  lang: string;
  dir: TextDirection;
  /** True when the text is not in the requested display language (a fallback fragment, marked with its own `lang`/`dir`). */
  fallback: boolean;
}

const primary = (code: string) => (code.split("-")[0] ?? "").toLowerCase();

/**
 * The §4F chain for one display language: the display language, then the base or regional matches among the ten (same primary
 * subtag), then `en`, then the source language. Duplicates removed; order significant.
 */
export function fallbackChain(displayLanguage: string, sourceLanguage: string): string[] {
  const chain = [displayLanguage, ...FORM_LANGUAGES.filter((code) => code !== displayLanguage && primary(code) === primary(displayLanguage)), "en", sourceLanguage];
  return chain.filter((code, index) => chain.indexOf(code) === index);
}

/**
 * Selects one text by the §4F chain, delegating to the platform's one selection rule (`selectByFallbackChain`,
 * `@enterpriseforms/i18n`): the display language exactly, then a translation with the same primary subtag, then English, then
 * the source text. A blank translation does not count, the source language is matched by primary subtag, and a translation in
 * the source's own language is never shown. Ends at the source text, never an empty label, a key or another element's text.
 */
export function pickText(sourceText: string, translations: LayoutTextMap | undefined, displayLanguage: string, sourceLanguage: string): ShownText {
  const texts: Record<string, string> = {};
  for (const [language, translation] of Object.entries(translations ?? {}) as Array<[string, LayoutText | undefined]>) {
    if (translation) {
      texts[language] = translation.text;
    }
  }
  const selected = selectByFallbackChain(sourceText, sourceLanguage, texts, displayLanguage);
  const lang = selected.lang ?? sourceLanguage;
  return { text: selected.text, lang, dir: selected.dir === "auto" ? languageDirection(lang) : selected.dir, fallback: selected.isFallback };
}

function shown(text: string, lang: string, displayLanguage: string): ShownText {
  return { text, lang, dir: languageDirection(lang), fallback: lang !== displayLanguage };
}

type PerLanguage<K extends string> = Partial<Record<FormLanguage, Partial<Record<K, LayoutText | undefined>>>> | undefined;

/** One named text of a per-language translation object, as a language → text map. */
function column<K extends string>(map: PerLanguage<K>, name: K): LayoutTextMap {
  const result: LayoutTextMap = {};
  for (const [language, texts] of Object.entries(map ?? {}) as Array<[FormLanguage, Partial<Record<K, LayoutText | undefined>> | undefined]>) {
    const text = texts?.[name];
    if (text) {
      result[language] = text;
    }
  }
  return result;
}

/** Translations of one option label: the published snapshot entry's, else the draft's `optionTranslations` (designer previews). */
export function optionTranslationsOf(element: Partial<Pick<FieldElement, "options" | "optionTranslations">> | undefined, fieldOptionId: string | undefined): LayoutTextMap | undefined {
  if (!element || !fieldOptionId) {
    return undefined;
  }
  return element.options?.find((option) => option.fieldOptionId === fieldOptionId)?.translations ?? element.optionTranslations?.[fieldOptionId];
}

/**
 * The texts of one layout in one display language. A field whose layout label is empty shows its catalog name, which is in the
 * form's source language (§3.5) and is marked so.
 */
export interface FormTextResolver {
  readonly displayLanguage: string;
  readonly sourceLanguage: FormLanguage;
  /** `lang`/`dir` of the form content region (the display language). */
  readonly region: { lang: string; dir: TextDirection };
  title(): ShownText | null;
  sectionTitle(section: LayoutSection): ShownText | null;
  sectionDescription(section: LayoutSection): ShownText | null;
  /** The element's label; for a field with an empty label, `catalogName` in the source language. */
  label(element: LayoutElement, catalogName?: string): ShownText | null;
  helpText(element: LayoutElement): ShownText | null;
  placeholder(element: FieldElement): ShownText | null;
  /** An option label (snapshot or catalog text) by the chain over the option's translations. */
  option(element: Partial<Pick<FieldElement, "options" | "optionTranslations">> | undefined, fieldOptionId: string | undefined, sourceLabel: string): ShownText;
  /** The label of the field placed in this layout (by stable id), else its catalog name in the source language. */
  fieldLabel(fieldDefinitionId: string, catalogName: string): ShownText;
  /** A text that exists only in the source language (catalog names, keys). */
  source(text: string): ShownText;
}

export function createFormText(layout: FormLayout, displayLanguage: string): FormTextResolver {
  const sourceLanguage = sourceLanguageOf(layout);
  const pick = (text: string | undefined, map: LayoutTextMap | undefined): ShownText | null => (text === undefined || text.trim().length === 0 ? null : pickText(text, map, displayLanguage, sourceLanguage));
  let placed: Map<string, LayoutElement> | null = null;
  const elementOf = (fieldDefinitionId: string) => {
    placed ??= new Map(layout.sections.flatMap((section) => section.elements.flatMap((element) => (element.kind === "relatedFormList" ? [] : [[element.fieldDefinitionId, element] as const]))));
    return placed.get(fieldDefinitionId);
  };
  const resolver: FormTextResolver = {
    displayLanguage,
    sourceLanguage,
    region: { lang: displayLanguage, dir: languageDirection(displayLanguage) },
    title: () => pick(layout.title, layout.titleTranslations),
    sectionTitle: (section) => pick(section.title, column(section.translations, "title")),
    sectionDescription: (section) => pick(section.description, column(section.translations, "description")),
    label(element, catalogName) {
      const own = pick(element.label, column(element.translations as PerLanguage<"label">, "label"));
      if (own) {
        return own;
      }
      return catalogName && catalogName.trim().length > 0 ? shown(catalogName, sourceLanguage, displayLanguage) : null;
    },
    helpText: (element) => pick(element.helpText, column(element.translations as PerLanguage<"helpText">, "helpText")),
    placeholder: (element) => pick(element.placeholder, column(element.translations, "placeholder")),
    option: (element, fieldOptionId, sourceLabel) => pickText(sourceLabel, optionTranslationsOf(element, fieldOptionId), displayLanguage, sourceLanguage),
    fieldLabel(fieldDefinitionId, catalogName) {
      const element = elementOf(fieldDefinitionId);
      return (element ? resolver.label(element, catalogName) : null) ?? shown(catalogName, sourceLanguage, displayLanguage);
    },
    source: (text) => shown(text, sourceLanguage, displayLanguage),
  };
  return resolver;
}

/** The resolved language preference of the viewer (any of the ten; the application's bound language source). */
export function currentPreferenceLanguage(): string {
  return getLanguageSource().getLanguage();
}

/** The viewer's default display language for a layout (offered languages of the projection + the preference rule). */
export function defaultDisplayLanguageFor(layout: FormLayout, fields?: readonly Pick<RendererField, "fieldDefinitionId">[]): string {
  return defaultFormDisplayLanguage(offeredFormLanguages(layout, fields), currentPreferenceLanguage(), sourceLanguageOf(layout));
}

/** Languages (other than the source) that carry at least one translated text in a translation map or per-language object. */
function languagesIn(map: object | undefined, into: Set<string>) {
  for (const [language, value] of Object.entries(map ?? {})) {
    if (value !== undefined && value !== null) {
      into.add(language);
    }
  }
}

function elementIsShown(element: LayoutElement, fieldIds: ReadonlySet<string> | undefined): boolean {
  return element.kind === "relatedFormList" || element.kind === "documentCollection" || fieldIds === undefined || fieldIds.has(element.fieldDefinitionId);
}

/**
 * The form display languages a layout offers (OD-C14-15 B): its source language plus every language with at least one
 * translated text in **this** layout — the caller's authorized projection — in catalog order. When `fields` is given, field
 * elements the viewer has no definition for (and so never sees) do not contribute, so a language present only on an element
 * the viewer cannot see is never revealed (AC-C14-09). Nothing else (preferences, browser, other versions) is consulted.
 */
export function offeredFormLanguages(layout: FormLayout, fields?: readonly Pick<RendererField, "fieldDefinitionId">[]): FormLanguage[] {
  const fieldIds = fields ? new Set(fields.map((field) => field.fieldDefinitionId)) : undefined;
  const found = new Set<string>([sourceLanguageOf(layout)]);
  languagesIn(layout.titleTranslations, found);
  for (const section of layout.sections) {
    const shownElements = section.elements.filter((element) => elementIsShown(element, fieldIds));
    if (section.elements.length > 0 && shownElements.length === 0) {
      continue; // a section none of whose elements the viewer sees is not drawn: its texts are not offered
    }
    languagesIn(section.translations, found);
    for (const element of shownElements) {
      languagesIn(element.translations, found);
      if (element.kind === "field") {
        for (const option of element.options ?? []) {
          languagesIn(option.translations, found);
        }
        for (const map of Object.values(element.optionTranslations ?? {})) {
          languagesIn(map, found);
        }
      }
    }
  }
  return FORM_LANGUAGES.filter((code) => found.has(code));
}

/**
 * The default form display language (interpretation I-C14-7): the user's resolved language preference (any of the ten) when the
 * form offers it, else a base or regional match, else `en` when offered, else the source language.
 */
export function defaultFormDisplayLanguage(offered: readonly string[], preferenceLanguage: string | null | undefined, sourceLanguage: string): string {
  if (preferenceLanguage) {
    if (offered.includes(preferenceLanguage)) {
      return preferenceLanguage;
    }
    const match = offered.find((code) => primary(code) === primary(preferenceLanguage));
    if (match) {
      return match;
    }
  }
  return offered.includes("en") ? "en" : sourceLanguage;
}

/**
 * The display language for a view: the requested one (e.g. the `formLang` URL value) when the layout offers it, otherwise the
 * default rule. An invalid or unavailable request falls back to the default (never an error, never a hidden language).
 */
export function resolveFormDisplayLanguage(offered: readonly string[], requested: string | null | undefined, preferenceLanguage: string | null | undefined, sourceLanguage: string): string {
  return requested && offered.includes(requested) ? requested : defaultFormDisplayLanguage(offered, preferenceLanguage, sourceLanguage);
}

/** Kinds of translatable text (PG-036 rows and comparison aspects). */
export type TranslatableTextKind = "title" | "sectionTitle" | "sectionDescription" | "label" | "helpText" | "placeholder" | "option";

/** One translatable source text of a layout and its translations (designer inventory; mirror of the server's LayoutTranslationInventory). */
export interface TranslatableText {
  /** Stable key: `form|title`, `section|<key>|title`, `element|<id>|label`, `option|<fieldId>|<optionId>`. */
  key: string;
  kind: TranslatableTextKind;
  sectionKey?: string;
  element?: FieldElement | DocumentElement | RelatedElement;
  fieldOptionId?: string;
  source: string;
  maxLength: number;
  translations: LayoutTextMap;
}

function elementId(element: LayoutElement): string {
  return element.kind === "relatedFormList" ? element.formRelationshipDefinitionId : element.fieldDefinitionId;
}

/**
 * Every translatable source text of a layout, in document order: title, section titles and descriptions, element labels, help
 * texts, placeholders, and option labels — from the published snapshot, or for a draft (which carries no snapshot) from the
 * catalog options supplied by `draftOptions` (`fieldDefinitionId` → options with the snapshot text, i.e. without `<`/`>`, NFC).
 * Blank source texts are not translatable (as on the server).
 */
export function translatableTexts(layout: FormLayout, draftOptions?: (fieldDefinitionId: string) => ReadonlyArray<{ fieldOptionId: string; label: string }> | undefined): TranslatableText[] {
  const texts: TranslatableText[] = [];
  const add = (text: Omit<TranslatableText, "source"> & { source: string | undefined }) => {
    if (text.source !== undefined && text.source.trim().length > 0) {
      texts.push(text as TranslatableText);
    }
  };
  add({ key: "form|title", kind: "title", source: layout.title, maxLength: 200, translations: layout.titleTranslations ?? {} });
  for (const section of layout.sections) {
    add({ key: `section|${section.sectionKey}|title`, kind: "sectionTitle", sectionKey: section.sectionKey, source: section.title, maxLength: 200, translations: column(section.translations, "title") });
    add({ key: `section|${section.sectionKey}|description`, kind: "sectionDescription", sectionKey: section.sectionKey, source: section.description, maxLength: 1000, translations: column(section.translations, "description") });
    for (const element of section.elements) {
      const id = elementId(element);
      add({ key: `element|${id}|label`, kind: "label", sectionKey: section.sectionKey, element, source: element.label, maxLength: 200, translations: column(element.translations as PerLanguage<"label">, "label") });
      if (element.kind !== "relatedFormList") {
        add({ key: `element|${id}|helpText`, kind: "helpText", sectionKey: section.sectionKey, element, source: element.helpText, maxLength: 1000, translations: column(element.translations as PerLanguage<"helpText">, "helpText") });
      }
      if (element.kind === "field") {
        add({ key: `element|${id}|placeholder`, kind: "placeholder", sectionKey: section.sectionKey, element, source: element.placeholder, maxLength: 200, translations: column(element.translations, "placeholder") });
        const options = element.options?.map((option) => ({ fieldOptionId: option.fieldOptionId, label: option.label })) ?? (element.control === "select" ? draftOptions?.(element.fieldDefinitionId) : undefined) ?? [];
        for (const option of options) {
          add({ key: `option|${id}|${option.fieldOptionId}`, kind: "option", sectionKey: section.sectionKey, element, fieldOptionId: option.fieldOptionId, source: option.label, maxLength: 200, translations: optionTranslationsOf(element, option.fieldOptionId) ?? {} });
        }
      }
    }
  }
  return texts;
}

/** Per-language completeness of a set of translatable texts: how many have a translation in `language`. */
export function completeness(texts: readonly TranslatableText[], language: string): { translated: number; total: number } {
  return { translated: texts.filter((text) => text.translations[language as FormLanguage] !== undefined).length, total: texts.length };
}
