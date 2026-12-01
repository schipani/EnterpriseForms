/**
 * Language codes, matching and `lang`/`dir` metadata (Phase C14 §3.1, §3.6, §3.8).
 *
 * Two different sets live here and must not be confused:
 * - the ten **supported languages** (CLAUDE.md §4F): what a user may choose as a language preference and what a form may be
 *   written or translated in;
 * - the two **interface languages** (English and French): what the application interface is rendered in. A preference for any
 *   of the other eight languages renders the English interface (§4F fallback chain; interpretation I-C14-2).
 */

/** The ten supported languages in the regional catalog's database sort order (C8 M3 `RegionalCatalog`, version 2026.11.1). */
export const SUPPORTED_LANGUAGES = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"] as const;
export type SupportedLanguage = (typeof SUPPORTED_LANGUAGES)[number];

/** The languages the interface text catalogs exist in. `en` is the catalog source. */
export const INTERFACE_LANGUAGES = ["en", "fr"] as const;
export type InterfaceLanguage = (typeof INTERFACE_LANGUAGES)[number];

export const SOURCE_INTERFACE_LANGUAGE: InterfaceLanguage = "en";

export type TextDirection = "ltr" | "rtl";

/** Right-to-left scripts among the supported languages (technical default: `ar` → `rtl`). */
const RIGHT_TO_LEFT_PRIMARY_SUBTAGS: ReadonlySet<string> = new Set(["ar"]);

export function isSupportedLanguage(code: string | null | undefined): code is SupportedLanguage {
  return typeof code === "string" && (SUPPORTED_LANGUAGES as readonly string[]).includes(code);
}

export function isInterfaceLanguage(code: string | null | undefined): code is InterfaceLanguage {
  return code === "en" || code === "fr";
}

function primarySubtag(code: string): string {
  return (code.split("-")[0] ?? "").toLowerCase();
}

/**
 * The first browser language that is one of the ten supported languages (any `zh-*` maps to `zh-Hans`; other tags match on
 * their primary subtag), else `en`. An empty list, or a list with no supported language (e.g. only `ja`), yields `en`
 * (AC-C14-24). This is the one browser-matching rule: the formatting resolver uses it for BrowserDefault.
 */
export function matchSupportedLanguage(languages: readonly string[] | null | undefined): SupportedLanguage {
  for (const tag of languages ?? []) {
    if (typeof tag !== "string" || tag.length === 0) {
      continue;
    }
    const primary = primarySubtag(tag);
    if (primary === "zh") {
      return "zh-Hans";
    }
    const match = SUPPORTED_LANGUAGES.find((code) => code.toLowerCase() === primary);
    if (match) {
      return match;
    }
  }
  return "en";
}

/**
 * The interface language a resolved language preference renders: `fr` for `fr` and any `fr-*` tag, else `en`. Every other
 * supported language (and anything unknown) renders the English interface.
 */
export function renderedInterfaceLanguage(preferenceLanguage: string | null | undefined): InterfaceLanguage {
  return typeof preferenceLanguage === "string" && primarySubtag(preferenceLanguage) === "fr" ? "fr" : "en";
}

/** Writing direction of a language tag (`rtl` for Arabic, else `ltr`). */
export function languageDirection(code: string | null | undefined): TextDirection {
  return typeof code === "string" && RIGHT_TO_LEFT_PRIMARY_SUBTAGS.has(primarySubtag(code)) ? "rtl" : "ltr";
}

/** `lang` and `dir` attributes for an element whose text is in `code` (WCAG 3.1.1 / 3.1.2). Spread onto the element. */
export function langAttributes(code: string): { lang: string; dir: TextDirection } {
  return { lang: code, dir: languageDirection(code) };
}

/** What the browser reports (never persisted). Isolated so tests can stub `navigator`. */
export function readBrowserLanguages(): readonly string[] {
  if (typeof navigator === "undefined") {
    return [];
  }
  if (navigator.languages && navigator.languages.length > 0) {
    return navigator.languages;
  }
  return navigator.language ? [navigator.language] : [];
}

/**
 * Each supported language's own name (AC-C14-26): shown in language pickers in the catalog's sort order, never translated, and
 * marked with its own `lang`/`dir`. These are the same native names as the regional catalog's `NativeLanguageName`.
 */
export const NATIVE_LANGUAGE_NAMES: Readonly<Record<SupportedLanguage, string>> = {
  en: "English",
  fr: "Français",
  es: "Español",
  it: "Italiano",
  "zh-Hans": "中文（简体）",
  de: "Deutsch",
  pt: "Português",
  ar: "العربية",
  hi: "हिन्दी",
  ru: "Русский",
};

export type LanguageChoice = { code: SupportedLanguage; nativeName: string; lang: string; dir: TextDirection };

/** The supported languages (or the given subset) in catalog sort order, each with its native name and `lang`/`dir`. */
export function languageChoices(codes?: readonly string[]): LanguageChoice[] {
  const allowed = codes ? new Set(codes) : null;
  return SUPPORTED_LANGUAGES.filter((code) => !allowed || allowed.has(code)).map((code) => ({ code, nativeName: NATIVE_LANGUAGE_NAMES[code], ...langAttributes(code) }));
}
