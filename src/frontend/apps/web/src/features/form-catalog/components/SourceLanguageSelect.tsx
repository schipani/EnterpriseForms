import { SUPPORTED_LANGUAGES, langAttributes } from "@enterpriseforms/i18n";
import { fieldLabelClass, helpTextClass, inputClass } from "@enterpriseforms/ui";
import { useId } from "react";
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
 * Picker of a form's source language (Phase C14 §3.4, §3.3 "Language pickers"). A native `<select>`, so every option can carry
 * its own `lang`/`dir`: each language is listed by its native name, never translated.
 */
export function SourceLanguageSelect({ label, helpText, value, onChange }: { label: string; helpText?: string; value: string; onChange: (code: string) => void }) {
  const id = useId();
  // Review M-7: the one shared catalogue read (whole catalogue, organization in the key, finite freshness).
  const catalog = useCatalog("languages");
  // Phase C14b (M9): a source language cannot be SET to one the organization disabled; the current value is always kept.
  const enabled = enabledKeysOf(catalog.data);
  const choices = languageChoicesFrom(catalog.data?.languages).filter((choice) => enabled === undefined || enabled.has(choice.code) || choice.code === value);
  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={id} className={fieldLabelClass}>
        {label}
      </label>
      <select id={id} className={inputClass} value={value} onChange={(event) => onChange(event.target.value)} aria-describedby={helpText ? `${id}-help` : undefined}>
        {choices.map((choice) => (
          <option key={choice.code} value={choice.code} {...langAttributes(choice.code)}>
            {choice.nativeName}
          </option>
        ))}
      </select>
      {helpText ? (
        <p id={`${id}-help`} className={helpTextClass}>
          {helpText}
        </p>
      ) : null}
    </div>
  );
}
