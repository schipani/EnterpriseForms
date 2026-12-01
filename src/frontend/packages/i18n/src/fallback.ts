import { languageDirection, type TextDirection } from "./language";

/** One text chosen for display, with the language it is actually in (CLAUDE.md §4F; Phase C14 §3.6, AC-C14-05/10/19). */
export type FallbackSelection = {
  text: string;
  /** The language the chosen text is written in: mark the element with it (`lang`). */
  lang: string;
  /** Direction of that language: mark the element with it (`dir`). */
  dir: TextDirection;
  /** True when the text is not in the preferred language (a regional/base match, English or the source text). */
  isFallback: boolean;
};

function primary(code: string): string {
  return (code.split("-")[0] ?? "").toLowerCase();
}

const present = (value: string | null | undefined): value is string => typeof value === "string" && value.trim() !== "";

/**
 * The §4F fallback chain for one form-content text (form names and descriptions, labels, help, option labels …):
 * `preference` exactly → a translation with the same primary subtag (base or regional match, e.g. `fr-CA` ↔ `fr`, `zh` ↔ `zh-Hans`)
 * → English (`en`, or any `en-*`) → the source text. A translation counts only when its text is not blank. The source language
 * itself is matched by primary subtag at every step, so a French-source form shown in `fr-CA` returns the source text, not a
 * fallback. The result always names the language actually shown, never the requested one; it never returns a key or an empty
 * label while the source text exists.
 *
 * Pure and synchronous; it performs no translation of any kind.
 */
export function selectByFallbackChain(
  sourceText: string,
  sourceLanguage: string,
  texts: Readonly<Record<string, string | null | undefined>> | null | undefined,
  preference: string | null | undefined,
): FallbackSelection {
  const source = (): FallbackSelection => ({ text: sourceText, lang: sourceLanguage, dir: languageDirection(sourceLanguage), isFallback: !!preference && primary(preference) !== primary(sourceLanguage) });
  const chosen = (lang: string, text: string, isFallback: boolean): FallbackSelection => ({ text, lang, dir: languageDirection(lang), isFallback });
  const entries = Object.entries(texts ?? {}).filter((entry): entry is [string, string] => present(entry[1]));
  const exact = (code: string) => entries.find(([lang]) => lang.toLowerCase() === code.toLowerCase());
  const byPrimary = (code: string) => entries.find(([lang]) => primary(lang) === primary(code));

  if (preference) {
    if (preference.toLowerCase() === sourceLanguage.toLowerCase()) {
      return source();
    }
    const match = exact(preference);
    if (match) {
      return chosen(match[0], match[1], false);
    }
    if (primary(preference) === primary(sourceLanguage)) {
      return source();
    }
    const regional = byPrimary(preference);
    if (regional) {
      return chosen(regional[0], regional[1], false);
    }
  }
  if (primary(sourceLanguage) === "en") {
    return source();
  }
  const english = exact("en") ?? byPrimary("en");
  if (english) {
    return chosen(english[0], english[1], !!preference && primary(preference) !== "en");
  }
  return source();
}
