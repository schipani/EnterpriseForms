import { languageDirection, type TextDirection } from "./language";

/** One text chosen for display, with the language it is actually in (CLAUDE.md §4F; Phase C14 §3.6, AC-C14-05/10/19). */
export type FallbackSelection = {
  text: string;
  /** The language the chosen text is written in (mark the element with `lang`); undefined only when the source language is unknown. */
  lang: string | undefined;
  /** Direction of that language (mark the element with `dir`); `auto` when the language is unknown. */
  dir: TextDirection | "auto";
  /** True when the text is not in the preferred language (English or the source text instead of it). */
  isFallback: boolean;
};

function primary(code: string): string {
  return (code.split("-")[0] ?? "").toLowerCase();
}

const present = (value: string | null | undefined): value is string => typeof value === "string" && value.trim() !== "";

/**
 * The §4F fallback chain for one form-content text (form names and descriptions, labels, help, option labels …):
 *
 *   `preference` exactly → a translation with the same primary subtag (base or regional match: `fr-CA` ↔ `fr`, `zh` ↔ `zh-Hans`)
 *   → English (`en`, else any `en-*`) → the source text.
 *
 * A translation counts only when its text is not blank. The source language is matched by primary subtag at every step, so the
 * source text is shown whenever the requested (or English) language is the source language, and a translation in the source
 * language itself is never shown. The result names the language actually shown (never the requested one). Pure; it performs no
 * translation of any kind.
 *
 * @param sourceText the text in the source language (always shown when nothing better exists)
 * @param sourceLanguage the source language (one of the ten); null/undefined when a response does not carry it
 * @param texts translations by language code (`{ "fr": "…", "ar": "…" }`)
 * @param preference the language to show (the user's resolved preference or the form display language); null = none
 */
export function selectByFallbackChain(
  sourceText: string,
  sourceLanguage: string | null | undefined,
  texts: Readonly<Record<string, string | null | undefined>> | null | undefined,
  preference: string | null | undefined,
): FallbackSelection {
  const sourcePrimary = sourceLanguage ? primary(sourceLanguage) : undefined;
  const source = (): FallbackSelection => ({
    text: sourceText,
    lang: sourceLanguage ?? undefined,
    dir: sourceLanguage ? languageDirection(sourceLanguage) : "auto",
    isFallback: !!preference && primary(preference) !== sourcePrimary,
  });
  const chosen = (lang: string, text: string, isFallback: boolean): FallbackSelection => ({ text, lang, dir: languageDirection(lang), isFallback });
  // Translations in the source language itself are never shown ("same as source").
  const entries = Object.entries(texts ?? {}).filter((entry): entry is [string, string] => present(entry[1]) && primary(entry[0]) !== sourcePrimary);
  const exact = (code: string) => entries.find(([lang]) => lang.toLowerCase() === code.toLowerCase());
  const byPrimary = (code: string) => entries.find(([lang]) => primary(lang) === primary(code));

  if (preference) {
    if (primary(preference) === sourcePrimary) {
      return source();
    }
    const match = exact(preference) ?? byPrimary(preference);
    if (match) {
      return chosen(match[0], match[1], false);
    }
  }
  if (sourcePrimary === "en") {
    return source();
  }
  const english = exact("en") ?? byPrimary("en");
  if (english) {
    return chosen(english[0], english[1], !!preference && primary(preference) !== "en");
  }
  return source();
}
