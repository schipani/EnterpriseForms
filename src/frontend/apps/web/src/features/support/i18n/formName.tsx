import { languageDirection, selectByFallbackChain } from "@enterpriseforms/i18n";
import { useFormatter } from "@enterpriseforms/ui";

/**
 * Form names outside the form region (Phase C14 §3.5, AC-C14-05, AC-C14-19). A form name is the form's catalog identity,
 * authored in its name source language and optionally translated (`formNameTranslations`, language → name). It is never
 * translated by the interface catalogs. The text shown is chosen per form by the §4F chain, starting from the user's resolved
 * language preference (§3.5/§3.6: any of the ten languages, so it equals the interface language for English and French):
 *
 *   preference language → its base or regional match → `en` → the source name.
 *
 * The element carries the `lang` and `dir` of the language actually shown and is bidi-isolated (`<bdi>`). Responses that do
 * not (yet) carry the source language or translations are tolerated: the source name is shown, isolated with `dir="auto"` and
 * without a `lang` it cannot know. This is the one implementation; the dashboard and security-operations helpers re-export it.
 */
export type FormNameTranslations = Readonly<Record<string, { readonly formDefinitionName?: string | null } | null | undefined>>;

export type FormNameSource = {
  /** The name in the form's name source language (`formDefinitionName`, or `formDisplayName` where a response calls it so). */
  readonly name: string;
  readonly sourceLanguage?: string | null | undefined;
  readonly translations?: FormNameTranslations | null | undefined;
};

export type SelectedFormName = { readonly text: string; readonly language: string | undefined };

/** The usual response shape: `formDefinitionName` + `formNameSourceLanguage` + `formNameTranslations`. */
export function formNameOf(row: { formDefinitionName: string; formNameSourceLanguage?: string | null | undefined; formNameTranslations?: FormNameTranslations | null | undefined }): FormNameSource {
  return { name: row.formDefinitionName, sourceLanguage: row.formNameSourceLanguage, translations: row.formNameTranslations };
}

/** Selects the form name to show for a preference language (pure; delegates to the one §4F chain of `@enterpriseforms/i18n`). */
export function selectFormName(source: FormNameSource, preferenceLanguage: string): SelectedFormName {
  const texts: Record<string, string | null | undefined> = {};
  for (const [code, entry] of Object.entries(source.translations ?? {})) {
    texts[code] = entry?.formDefinitionName;
  }
  const selected = selectByFallbackChain(source.name, source.sourceLanguage, texts, preferenceLanguage);
  return { text: selected.text, language: selected.lang };
}

/** React: the form-name text for string-only contexts (accessible names, option labels, document titles). */
export function useFormNameText(): (source: FormNameSource) => string {
  const preference = useFormatter().settings.language;
  return (source) => selectFormName(source, preference).text;
}

/** A form name, marked with the language actually shown and bidi-isolated. */
export function FormName({ source }: { source: FormNameSource }) {
  const preference = useFormatter().settings.language;
  const selected = selectFormName(source, preference);
  return selected.language ? (
    <bdi lang={selected.language} dir={languageDirection(selected.language)}>
      {selected.text}
    </bdi>
  ) : (
    <bdi dir="auto">{selected.text}</bdi>
  );
}
