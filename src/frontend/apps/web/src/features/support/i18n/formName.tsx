import { languageDirection } from "@enterpriseforms/i18n";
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

const primary = (code: string) => (code.split("-")[0] ?? "").toLowerCase();

function translated(translations: FormNameTranslations | null | undefined, code: string): string | undefined {
  const entry = translations && Object.prototype.hasOwnProperty.call(translations, code) ? translations[code] : undefined;
  const text = entry?.formDefinitionName;
  return typeof text === "string" && text.trim() !== "" ? text : undefined;
}

/** Selects the form name to show for a preference language (pure; exported for tests). */
export function selectFormName(source: FormNameSource, preferenceLanguage: string): SelectedFormName {
  const translations = source.translations;
  const sourceLanguage = source.sourceLanguage ?? undefined;
  const candidates: string[] = [preferenceLanguage];
  if (translations) {
    const base = primary(preferenceLanguage);
    for (const code of Object.keys(translations)) {
      if (code !== preferenceLanguage && primary(code) === base) {
        candidates.push(code);
      }
    }
  }
  candidates.push("en");
  for (const code of candidates) {
    // A translation in the source language itself is never shown ("same as source", §3.5): the source text is.
    if (sourceLanguage && primary(code) === primary(sourceLanguage)) {
      return { text: source.name, language: sourceLanguage };
    }
    const text = translated(translations, code);
    if (text !== undefined) {
      return { text, language: code };
    }
  }
  return { text: source.name, language: sourceLanguage };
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
