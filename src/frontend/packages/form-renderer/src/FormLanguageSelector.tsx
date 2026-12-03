import { langAttributes, languageDirection, subscribeRenderedLanguage } from "@enterpriseforms/i18n";
import { helpTextClass, inputClass, fieldLabelClass } from "@enterpriseforms/ui";
import { useId, useMemo, useState, useSyncExternalStore } from "react";
import { useText } from "./i18n";
import type { FormLanguage, FormLayout } from "./layout";
import { NATIVE_LANGUAGE_NAMES, currentPreferenceLanguage, defaultFormDisplayLanguage, isFormLanguage, offeredFormLanguages, sourceLanguageOf } from "./translations";
import type { RendererField } from "./validation";

/** React: the viewer's resolved language preference (any of the ten); re-renders when it changes. */
export function usePreferenceLanguage(): string {
  return useSyncExternalStore(subscribeRenderedLanguage, currentPreferenceLanguage, currentPreferenceLanguage);
}

/** The form display language of one view and where it comes from (OD-C14-15 B). */
export interface FormDisplayLanguage {
  /** The language the form's texts are shown in. */
  language: string;
  /** The languages this view may offer: the source language plus those translated in the caller's authorized projection. */
  offered: FormLanguage[];
  /** The default for this viewer (preference if offered, base/regional match, `en`, else the source language). */
  defaultLanguage: string;
  sourceLanguage: FormLanguage;
  /** False when a requested language (e.g. a `formLang` URL value) was invalid or not offered and the default was used. */
  requestedHonoured: boolean;
}

/**
 * The form display language of a view (Phase C14 §3.6). Computed only from the layout the caller received — the authorized
 * projection — and the viewer's language preference; never persisted. `requested` is the view's own choice (the record
 * workspace keeps it in the URL as `formLang`); an invalid or unavailable value falls back to the default.
 */
export function useFormDisplayLanguage(layout: FormLayout | null | undefined, options: { fields?: readonly Pick<RendererField, "fieldDefinitionId">[] | undefined; requested?: string | null | undefined; enabledLanguages?: ReadonlySet<string> | undefined } = {}): FormDisplayLanguage {
  const preference = usePreferenceLanguage();
  const { fields, requested, enabledLanguages } = options;
  const offered = useMemo(() => (layout ? enabledFormLanguages(offeredFormLanguages(layout, fields), enabledLanguages, sourceLanguageOf(layout)) : []), [layout, fields, enabledLanguages]);
  const sourceLanguage = layout ? sourceLanguageOf(layout) : "en";
  const defaultLanguage = defaultFormDisplayLanguage(offered, preference, sourceLanguage);
  const requestedHonoured = requested === null || requested === undefined || requested === "" || offered.includes(requested as FormLanguage);
  const language = requested && offered.includes(requested as FormLanguage) ? requested : defaultLanguage;
  return { language, offered, defaultLanguage, sourceLanguage, requestedHonoured };
}

/**
 * OD-C14b-6 (WP-0 §3.10): a language the organization disabled disappears from new selections of the form display-language
 * selector. Existing translations are untouched and the form still renders through the §4F fallback chain; when every offered
 * language is disabled, the source language stays (the form must render in something). `enabled` undefined = no restriction.
 */
export function enabledFormLanguages(offered: readonly FormLanguage[], enabled: ReadonlySet<string> | undefined, sourceLanguage: FormLanguage): FormLanguage[] {
  if (!enabled) {
    return [...offered];
  }
  const kept = offered.filter((language) => enabled.has(language));
  return kept.length > 0 ? kept : [sourceLanguage];
}

/** `useFormDisplayLanguage` with the choice kept in component state (designer previews and other views without a URL parameter). */
export function useFormDisplayLanguageState(layout: FormLayout | null | undefined, fields?: readonly Pick<RendererField, "fieldDefinitionId">[], enabledLanguages?: ReadonlySet<string>): FormDisplayLanguage & { choose: (language: string | null) => void } {
  const [requested, setRequested] = useState<string | null>(null);
  const state = useFormDisplayLanguage(layout, { fields, requested, enabledLanguages });
  return { ...state, choose: setRequested };
}

/**
 * The form display language selector (OD-C14-15 B): a labelled native `<select>` offering only the given languages (the
 * projection's), each named by its native name in its own `lang`/`dir`. Choosing a language re-renders presentation only —
 * ids, stored values, rule outcomes, authorization and audit are unchanged. Nothing is rendered when there is nothing to choose.
 */
export function FormLanguageSelector({ offered, value, onChange, showDescription = false, className = "" }: { offered: readonly string[]; value: string; onChange: (language: string) => void; showDescription?: boolean; className?: string }) {
  const t = useText();
  const id = useId();
  const languages = offered.filter(isFormLanguage);
  if (languages.length < 2) {
    return null;
  }
  return (
    <div className={`flex min-w-0 flex-col gap-1 ${className}`} data-form-language-selector>
      <label htmlFor={id} className={fieldLabelClass}>
        {t("formRenderer.language.label")}
      </label>
      <select id={id} className={`${inputClass} w-auto max-w-full`} {...langAttributes(languages.includes(value as FormLanguage) ? value : languages[0]!)} value={languages.includes(value as FormLanguage) ? value : languages[0]} onChange={(event) => onChange(event.target.value)} aria-describedby={showDescription ? `${id}-description` : undefined}>
        {languages.map((code) => (
          <option key={code} value={code} lang={code} dir={languageDirection(code)}>
            {NATIVE_LANGUAGE_NAMES[code]}
          </option>
        ))}
      </select>
      {showDescription ? (
        <p id={`${id}-description`} className={helpTextClass}>
          {t("formRenderer.language.description")}
        </p>
      ) : null}
    </div>
  );
}
