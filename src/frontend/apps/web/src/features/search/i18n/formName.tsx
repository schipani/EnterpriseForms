import { getRenderedLanguage, langAttributes, useRenderedLanguage } from "@enterpriseforms/i18n";
import { Fragment, type ReactNode } from "react";

/**
 * Form-name display of the search feature (Phase C14 §3.5, AC-C14-05/AC-C14-19): the single switch point for every form name this
 * feature shows. It selects the translated name for the rendered interface language from `formNameTranslations` by the §4F chain
 * and marks it with the `lang`/`dir` of the text actually shown; absent fields render the stored name. Kept feature-local until a
 * shared helper exists (ADR-ARCH-001: no import of another feature's internals).
 */

/** The per-language form-name texts a read response carries (`formNameTranslations`; texts only). */
export type FormNameTranslations = Readonly<Record<string, { readonly formDefinitionName: string } | null | undefined>>;

/** A form name as a response carries it: the catalog name, its source language and its translations (both optional). */
export type FormNameSource = {
  readonly name: string;
  readonly sourceLanguage?: string | null | undefined;
  readonly translations?: FormNameTranslations | null | undefined;
};

/** The text shown and the language it is actually in (`null` when the response did not say). */
export type ShownFormName = { readonly text: string; readonly language: string | null };

function baseOf(code: string): string {
  return code.split("-")[0]!.toLowerCase();
}

/**
 * Selects the form-name text for an interface language by the §4F chain (C14 §3.5/§3.6): the interface language → a
 * base/regional match → `en` → the source name. The source name is used whenever the chain reaches the source language.
 * Without translations (older responses, surfaces not yet carrying them) the stored name is shown unchanged.
 */
export function selectFormName(source: FormNameSource, interfaceLanguage: string): ShownFormName {
  const sourceLanguage = source.sourceLanguage?.trim() ? source.sourceLanguage.trim() : null;
  const fallback: ShownFormName = { text: source.name, language: sourceLanguage };
  const translations = source.translations;
  if (!translations) {
    return fallback;
  }
  const pick = (code: string): ShownFormName | null => {
    if (sourceLanguage !== null && code === sourceLanguage) {
      return fallback;
    }
    const text = translations[code]?.formDefinitionName;
    return typeof text === "string" && text.trim() !== "" ? { text, language: code } : null;
  };
  const regional = Object.keys(translations)
    .filter((code) => code !== interfaceLanguage && baseOf(code) === baseOf(interfaceLanguage))
    .sort();
  const sourceRegional = sourceLanguage !== null && sourceLanguage !== interfaceLanguage && baseOf(sourceLanguage) === baseOf(interfaceLanguage) ? [sourceLanguage] : [];
  for (const code of [interfaceLanguage, ...sourceRegional, ...regional, "en"]) {
    const shown = pick(code);
    if (shown) {
      return shown;
    }
  }
  return fallback;
}

/**
 * A form name outside the form region: the text for the rendered interface language, marked with the `lang`/`dir` of the
 * language actually shown and bidi-isolated (`<bdi>`; `dir="auto"` when the language is unknown). Never translated by the
 * interface catalogs: the texts are the form's own (user-authored) name and its designer-entered translations.
 */
export function FormName({ name, sourceLanguage, translations }: { name: string; sourceLanguage?: string | null | undefined; translations?: FormNameTranslations | null | undefined }) {
  const shown = selectFormName({ name, sourceLanguage, translations }, useRenderedLanguage());
  return shown.language ? <bdi {...langAttributes(shown.language)}>{shown.text}</bdi> : <bdi dir="auto">{shown.text}</bdi>;
}

/**
 * The form name for string-only contexts (select option text, `aria-label`, document title, message parameters): the same
 * selection in the rendered interface language. Such contexts cannot carry `lang`; the text is the one shown elsewhere.
 */
export function formNameText(name: string, sourceLanguage?: string | null, translations?: FormNameTranslations | null): string {
  return selectFormName({ name, sourceLanguage, translations }, getRenderedLanguage()).text;
}

/**
 * Renders a translated message in which one placeholder is an element (a form name or a field label that needs its own
 * `<bdi>` / `lang` marking). Call `t(key, { form: "{form}", … })` so the placeholder survives interpolation, then pass the
 * resulting text here with the placeholder name and the element.
 */
export function withElement(text: string, placeholder: string, element: ReactNode): ReactNode {
  const token = `{${placeholder}}`;
  const index = text.indexOf(token);
  if (index < 0) {
    return text;
  }
  return (
    <>
      {text.slice(0, index)}
      <Fragment key="element">{element}</Fragment>
      {text.slice(index + token.length)}
    </>
  );
}
