import { getLanguageSource, languageDirection, subscribeRenderedLanguage, type TextDirection } from "@enterpriseforms/i18n";
import { useSyncExternalStore, type JSX } from "react";

/**
 * Phase C14 §3.5 / §3.6 (AC-C14-05, AC-C14-19): a form's catalog name and description outside the form region.
 *
 * The server sends the authoritative source text (`formDefinitionName`, `formDefinitionDescription`) with its language
 * (`formNameSourceLanguage`) and, only where the caller may see the form name, the translations (`formNameTranslations`). The
 * text shown is chosen per text by the §4F chain, starting from the user's resolved language preference (any of the ten
 * languages; for English and French it is the rendered interface language): that language → a base/regional match → `en` →
 * the source text. The text actually shown carries its own `lang`/`dir` and is bidi-isolated (`<bdi>`), whether or not it is a
 * fallback. Nothing here decides what a person may see: unauthorized forms and translations are never sent by the server.
 *
 * Reuse: other features import `FormName`, `formNameText`, `useFormNameText`, `resolveFormName`, `resolveFormDescription` and
 * `childFormNameSource` from the `form-catalog` public entry (`features/form-catalog/index.ts`).
 */

/** One translation of a form's name (and optionally its description). Texts only; never a digest. */
export type FormNameTranslation = { readonly formDefinitionName: string; readonly formDefinitionDescription?: string | null | undefined };

/**
 * Anything that carries a form's catalog name: `FormDefinitionSummaryResponse`, a record list item, a projection, … The two
 * translation properties are optional so surfaces whose response does not carry them yet still render the source text.
 */
export type FormNameSource = {
  readonly formDefinitionName: string;
  readonly formDefinitionDescription?: string | null | undefined;
  readonly formNameSourceLanguage?: string | null | undefined;
  readonly formNameTranslations?: Readonly<Record<string, FormNameTranslation>> | null | undefined;
};

/** A relationship definition's child form name (`RelationshipDefinitionResponse`). */
export type ChildFormNameCarrier = {
  readonly childFormDefinitionName: string;
  readonly childFormNameSourceLanguage?: string | null | undefined;
  readonly childFormNameTranslations?: Readonly<Record<string, FormNameTranslation>> | null | undefined;
};

/** The text shown and the language it is actually in (`null`: the source language is not known to this response). */
export type ShownFormText = {
  readonly text: string;
  readonly language: string | null;
  readonly dir: TextDirection | "auto";
  /** True when the text is not in the preferred language (a fallback down the §4F chain). */
  readonly fallback: boolean;
};

const primary = (code: string): string => (code.split("-")[0] ?? "").toLowerCase();
const sameLanguage = (a: string, b: string): boolean => a.toLowerCase() === b.toLowerCase();

/** Adapts a relationship definition's child form name to a {@link FormNameSource}. */
export function childFormNameSource(relationship: ChildFormNameCarrier): FormNameSource {
  return { formDefinitionName: relationship.childFormDefinitionName, formNameSourceLanguage: relationship.childFormNameSourceLanguage ?? null, formNameTranslations: relationship.childFormNameTranslations ?? null };
}

/**
 * The languages to try, in §4F order, for a text whose translations exist in `available`: the preference, any other language
 * with the same primary subtag (a base or regional match), then `en`. The source text is the last resort and is not listed.
 */
export function fallbackChain(preference: string, available: readonly string[]): string[] {
  const chain: string[] = [];
  const push = (code: string) => {
    if (!chain.some((existing) => sameLanguage(existing, code))) {
      chain.push(code);
    }
  };
  if (preference) {
    push(preference);
    for (const code of available) {
      if (primary(code) === primary(preference)) {
        push(code);
      }
    }
  }
  push("en");
  return chain;
}

function shown(text: string, language: string | null, preference: string): ShownFormText {
  return { text, language, dir: language ? languageDirection(language) : "auto", fallback: language === null ? false : primary(language) !== primary(preference) };
}

function resolve(form: FormNameSource, preference: string, pick: (translation: FormNameTranslation) => string | null | undefined, sourceText: string): ShownFormText | null {
  const sourceLanguage = form.formNameSourceLanguage ?? null;
  const translations = form.formNameTranslations ?? {};
  // A row in the source language is "same as source" and never shown (§3.5): the source text is.
  const available = Object.keys(translations).filter((code) => !(sourceLanguage && sameLanguage(code, sourceLanguage)));
  for (const language of fallbackChain(preference, available)) {
    if (sourceLanguage && sameLanguage(language, sourceLanguage)) {
      return sourceText.trim() === "" ? null : shown(sourceText, sourceLanguage, preference);
    }
    const match = available.find((code) => sameLanguage(code, language));
    const text = match ? pick(translations[match]!) : null;
    if (match && typeof text === "string" && text.trim() !== "") {
      return shown(text, match, preference);
    }
  }
  return sourceText.trim() === "" ? null : shown(sourceText, sourceLanguage, preference);
}

/** The form name to show for `preferenceLanguage` (never empty: the source name is the last resort). */
export function resolveFormName(form: FormNameSource, preferenceLanguage: string): ShownFormText {
  return resolve(form, preferenceLanguage, (translation) => translation.formDefinitionName, form.formDefinitionName) ?? shown(form.formDefinitionName, form.formNameSourceLanguage ?? null, preferenceLanguage);
}

/** The form description to show, chosen per text by the same chain; `null` when the form has no description. */
export function resolveFormDescription(form: FormNameSource, preferenceLanguage: string): ShownFormText | null {
  return resolve(form, preferenceLanguage, (translation) => translation.formDefinitionDescription, form.formDefinitionDescription ?? "");
}

/** The user's resolved language preference (one of the ten languages), re-rendering when it changes. */
export function usePreferenceLanguage(): string {
  return useSyncExternalStore(subscribeRenderedLanguage, () => getLanguageSource().getLanguage(), () => getLanguageSource().getLanguage());
}

/** React: the form name shown right now. */
export function useFormNameText(form: FormNameSource): ShownFormText {
  return resolveFormName(form, usePreferenceLanguage());
}

/**
 * Plain text of the form name for places that cannot carry `lang`/`dir` (the document title, an `aria-label`, a string-only
 * prop). Reads the current preference; in a component prefer `useFormNameText(form).text` so it re-renders on a change.
 */
export function formNameText(form: FormNameSource, preferenceLanguage: string = getLanguageSource().getLanguage()): string {
  return resolveFormName(form, preferenceLanguage).text;
}

/** `lang`/`dir` attributes of a shown text (spread onto its own element). An unknown language gets `dir="auto"` only. */
export function shownTextAttributes(text: ShownFormText): { lang?: string; dir: TextDirection | "auto" } {
  return text.language ? { lang: text.language, dir: text.dir } : { dir: "auto" };
}

/**
 * Renders a form's name (or, with `description`, its description) bidi-isolated in `<bdi>` with the `lang`/`dir` of the text
 * actually shown. Renders nothing for an absent description.
 */
export function FormName({ form, description = false, className }: { form: FormNameSource; description?: boolean; className?: string }): JSX.Element | null {
  const preference = usePreferenceLanguage();
  const text = description ? resolveFormDescription(form, preference) : resolveFormName(form, preference);
  if (!text) {
    return null;
  }
  return (
    <bdi {...shownTextAttributes(text)} {...(className ? { className } : {})} data-form-text={description ? "description" : "name"}>
      {text.text}
    </bdi>
  );
}

/**
 * Where a form name goes inside an interface message: pass `FORM_NAME_SLOT` as the message's name parameter, then render the
 * message with {@link FormNameMessage}, which puts the bidi-isolated name element in that place. The message itself stays one
 * catalog entry in the interface language; only the name carries the form name's own `lang`/`dir`.
 */
export const FORM_NAME_SLOT = "\u0000";

/** Renders `message` with the form name (as {@link FormName}) in place of {@link FORM_NAME_SLOT}. */
export function FormNameMessage({ message, form }: { message: string; form: FormNameSource }): JSX.Element {
  const [before, ...rest] = message.split(FORM_NAME_SLOT);
  return (
    <>
      {before}
      {rest.length > 0 ? <FormName form={form} /> : null}
      {rest.join("")}
    </>
  );
}
