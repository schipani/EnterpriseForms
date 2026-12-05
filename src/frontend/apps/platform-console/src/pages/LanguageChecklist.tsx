import { CheckboxGroup } from "@enterpriseforms/ui";
import { forcedLanguages, toggleLanguage } from "../app/languageEntitlement";
import { useText } from "../i18n";
import { getConsoleLanguage } from "../i18n/language";
import type { ReferenceName } from "../api/client";

/** One supported language as the reference catalogue names it (English and Canadian French names, native name). */
export interface LanguageChoice {
  languageCode: string;
  nativeName: string;
  name: ReferenceName;
}

/** The name of a language in the Console's interface language; the code when the reference does not list it. */
export function languageName(choices: readonly LanguageChoice[], code: string): string {
  const choice = choices.find((c) => c.languageCode === code);
  return choice ? (getConsoleLanguage() === "fr" ? choice.name.french : choice.name.english) : code;
}

/**
 * BL-LANG-01: "Languages available to this organization" — the shared CheckboxGroup listing the supported languages (the interface
 * language's name first, the native name beside it). English and the default language are selected and cannot be cleared; the
 * reason is stated beside each.
 */
export function LanguageChecklist({
  choices,
  selected,
  defaultLanguageCode,
  onChange,
  helpText,
  error,
  disabled,
}: {
  choices: readonly LanguageChoice[];
  selected: readonly string[];
  defaultLanguageCode: string;
  onChange: (next: string[]) => void;
  helpText: string;
  error?: string | undefined;
  disabled?: boolean | undefined;
}) {
  const t = useText();
  const order = choices.map((c) => c.languageCode);
  const forced = forcedLanguages(defaultLanguageCode);
  return (
    <CheckboxGroup
      legend={t("console.languages.legend")}
      helpText={helpText}
      error={error}
      options={choices.map((c) => {
        const isForced = forced.includes(c.languageCode);
        return {
          value: c.languageCode,
          label: languageName(choices, c.languageCode),
          secondary: c.nativeName === languageName(choices, c.languageCode) ? undefined : c.nativeName,
          checked: selected.includes(c.languageCode) || isForced,
          disabled: disabled || isForced,
          helpText: isForced ? (c.languageCode === "en" ? t("console.languages.forcedFallback") : t("console.languages.forcedDefault")) : undefined,
        };
      })}
      onCheckedChange={(code, checked) => onChange(toggleLanguage(order, selected, forced, code, checked))}
    />
  );
}
