import { SUPPORTED_LANGUAGES, langAttributes } from "@enterpriseforms/i18n";
import { Select } from "@enterpriseforms/ui";
import { enabledKeysOf, useCatalog } from "../../user-preferences";

export type LanguageChoice = { code: string; nativeName: string };

/** A language's own name from the browser's CLDR data (no service); the code itself when the browser has none. */
function browserNativeName(code: string): string {
  try {
    return new Intl.DisplayNames([code], { type: "language" }).of(code) ?? code;
  } catch {
    return code;
  }
}

/**
 * The ten form languages in the regional catalog's sort order, each with its native name (AC-C14-26). The regional catalog
 * (`NativeLanguageName`, `DisplaySortOrder`) is authoritative; until it has loaded, or if it cannot be read, the same ten codes in
 * the same order are offered with the browser's native names, so creating a form never depends on the catalog request.
 */
export function languageChoicesFrom(catalog: ReadonlyArray<{ languageCode: string; nativeLanguageName: string; displaySortOrder: number | string }> | undefined): LanguageChoice[] {
  const supported = new Set<string>(SUPPORTED_LANGUAGES);
  const fromCatalog = (catalog ?? [])
    .filter((entry) => supported.has(entry.languageCode))
    .sort((a, b) => Number(a.displaySortOrder) - Number(b.displaySortOrder))
    .map((entry) => ({ code: entry.languageCode, nativeName: entry.nativeLanguageName }));
  return fromCatalog.length === SUPPORTED_LANGUAGES.length ? fromCatalog : SUPPORTED_LANGUAGES.map((code) => ({ code, nativeName: browserNativeName(code) }));
}

/**
 * Picker of a form's source language (Phase C14 §3.4, §3.3 "Language pickers"). The shared Select: every option (and the closed
 * control) carries its own `lang`/`dir`; each language is listed by its native name, never translated.
 */
export function SourceLanguageSelect({ label, helpText, value, onChange }: { label: string; helpText?: string; value: string; onChange: (code: string) => void }) {
  // Review M-7: the one shared catalogue read (whole catalogue, organization in the key, finite freshness).
  const catalog = useCatalog("languages");
  // Phase C14b (M9): a source language cannot be SET to one the organization disabled; the current value is always kept.
  const enabled = enabledKeysOf(catalog.data);
  const choices = languageChoicesFrom(catalog.data?.languages).filter((choice) => enabled === undefined || enabled.has(choice.code) || choice.code === value);
  return <Select label={label} helpText={helpText} value={value} onValueChange={onChange} options={choices.map((choice) => ({ value: choice.code, label: choice.nativeName, ...langAttributes(choice.code) }))} />;
}
