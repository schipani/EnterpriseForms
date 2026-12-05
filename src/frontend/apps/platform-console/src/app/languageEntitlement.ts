/**
 * BL-LANG-01 (C-245): the rules of the permitted-language checklist, pure so both screens (new organization, organization details)
 * apply the same ones. English (the fallback language) and the organization's default language can never be withdrawn; the
 * Authority enforces the same rules again.
 */
export const FALLBACK_LANGUAGE = "en";

/** The languages that are always permitted: English and the default language (when one is chosen). */
export function forcedLanguages(defaultLanguageCode: string): string[] {
  return defaultLanguageCode && defaultLanguageCode !== FALLBACK_LANGUAGE ? [FALLBACK_LANGUAGE, defaultLanguageCode] : [FALLBACK_LANGUAGE];
}

/** Keeps the selection in the catalogue's order, always containing the forced languages, never an unknown code. */
export function normalizeSelection(order: readonly string[], selected: readonly string[], forced: readonly string[]): string[] {
  const wanted = new Set([...selected, ...forced]);
  return order.filter((code) => wanted.has(code));
}

/** The selection after one checkbox changed; a forced language stays selected. */
export function toggleLanguage(order: readonly string[], selected: readonly string[], forced: readonly string[], code: string, checked: boolean): string[] {
  const next = new Set(selected);
  if (checked) {
    next.add(code);
  } else if (!forced.includes(code)) {
    next.delete(code);
  }
  return normalizeSelection(order, [...next], forced);
}

export const sameSelection = (a: readonly string[], b: readonly string[]): boolean => a.length === b.length && a.every((code) => b.includes(code));
