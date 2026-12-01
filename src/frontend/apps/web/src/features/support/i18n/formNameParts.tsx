import { currentPreferenceLanguage, usePreferenceLanguage } from "@enterpriseforms/form-renderer";
import { langAttributes } from "@enterpriseforms/i18n";
import { Fragment, type ReactNode } from "react";
import { selectFormName, type FormNameTranslations } from "./formName";

/**
 * The form-name API of the features that pass a form name as separate parts (`name`, `sourceLanguage`, `translations`): audit,
 * exports, imports, jobs, search and sharing re-export it from here. It has no selection logic of its own: every text is chosen by
 * {@link selectFormName} (the one §4F selection of the web application, Phase C14 §3.5, AC-C14-19).
 */

/** The text shown and the language it is actually in (`null` when the response did not say). */
export type ShownFormName = { readonly text: string; readonly language: string | null };

/** {@link selectFormName} with the parts' result shape (`language: null` when unknown). */
export function selectShownFormName(source: { name: string; sourceLanguage?: string | null | undefined; translations?: FormNameTranslations | null | undefined }, preferenceLanguage: string): ShownFormName {
  const selected = selectFormName(source, preferenceLanguage);
  return { text: selected.text, language: selected.language ?? null };
}

/**
 * A form name outside the form region: the text for the viewer's language preference (re-rendered when it changes), marked with
 * the `lang`/`dir` of the language actually shown and bidi-isolated (`dir="auto"` when the language is unknown).
 */
export function FormNameFromParts({ name, sourceLanguage, translations }: { name: string; sourceLanguage?: string | null | undefined; translations?: FormNameTranslations | null | undefined }) {
  const shown = selectShownFormName({ name, sourceLanguage, translations }, usePreferenceLanguage());
  return shown.language ? <bdi {...langAttributes(shown.language)}>{shown.text}</bdi> : <bdi dir="auto">{shown.text}</bdi>;
}

/**
 * Select-option props for a form name with its `lang`/`dir`. Pass the preference from `usePreferenceLanguage()` of the rendering
 * component so the option follows a language change; without it the current preference is read once.
 */
export function formNameOption(name: string, sourceLanguage?: string | null, translations?: FormNameTranslations | null, preferenceLanguage: string = currentPreferenceLanguage()): { label: string; textValue: string; lang?: string; dir?: "ltr" | "rtl" } {
  const shown = selectShownFormName({ name, sourceLanguage, translations }, preferenceLanguage);
  return shown.language ? { label: shown.text, textValue: shown.text, ...langAttributes(shown.language) } : { label: shown.text, textValue: shown.text };
}

/**
 * The form name for string-only contexts (`aria-label`, message parameters). Pass the preference from `usePreferenceLanguage()` of
 * the rendering component so the text follows a language change; without it the current preference is read once.
 */
export function formNameTextFromParts(name: string, sourceLanguage?: string | null, translations?: FormNameTranslations | null, preferenceLanguage: string = currentPreferenceLanguage()): string {
  return selectShownFormName({ name, sourceLanguage, translations }, preferenceLanguage).text;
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
