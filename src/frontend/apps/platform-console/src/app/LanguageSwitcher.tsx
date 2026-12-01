import { langAttributes, useRenderedLanguage } from "@enterpriseforms/i18n";
import { useText } from "../i18n";
import { chooseConsoleLanguage, CONSOLE_LANGUAGES } from "../i18n/language";

/**
 * The Console language switcher (Phase C14 §3.1): two toggle buttons in the Console header, each language named in its own
 * language and marked with its own `lang`. The choice applies at once, is kept for this browser only and reaches the other open
 * Console tabs. Keyboard: Tab to the group, Enter or Space on a language.
 */
export function LanguageSwitcher() {
  const t = useText();
  const language = useRenderedLanguage();
  return (
    <div role="group" aria-label={t("console.language.label")} className="flex items-center gap-1" data-testid="console-language">
      {CONSOLE_LANGUAGES.map((option) => {
        const current = option.code === language;
        return (
          <button
            key={option.code}
            type="button"
            {...langAttributes(option.code)}
            aria-pressed={current}
            onClick={() => chooseConsoleLanguage(option.code)}
            className={`min-h-11 rounded-control px-3 text-control font-medium underline-offset-4 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-foreground ${current ? "bg-primary-foreground text-primary" : "hover:underline"}`}
          >
            {option.nativeName}
          </button>
        );
      })}
    </div>
  );
}
