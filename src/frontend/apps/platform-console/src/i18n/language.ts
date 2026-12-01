import {
  getRenderedLanguage,
  matchSupportedLanguage,
  openBroadcast,
  readBrowserLanguages,
  renderedInterfaceLanguage,
  setLanguageSource,
  type BroadcastHandle,
  type InterfaceLanguage,
  type LanguageSource,
} from "@enterpriseforms/i18n";
import { useEffect } from "react";

/**
 * The Platform Console language choice (Phase C14 §3.1, interpretation I-C14-8).
 *
 * Console operators have no preference record, so the Console's rendered interface language is
 * - the explicit Console language choice made with the switcher in the Console header, else
 * - the browser's language by the platform's one browser-matching rule (`matchSupportedLanguage`: the first supported browser
 *   language; `fr`/`fr-*` renders French, anything else — including a browser with no supported language — renders English).
 *
 * The choice is a non-sensitive code kept in `localStorage` under {@link CONSOLE_LANGUAGE_STORAGE_KEY}. It is read and written
 * inside `try`/`catch` and accepted only when it is exactly `en` or `fr`; anything else, or a storage failure, is ignored (the
 * browser language applies). It is per browser, not per operator, and is never sent to a server or persisted across devices.
 * This module is the only Console module allowed to touch `localStorage` (ESLint, `eslint.config.js`).
 *
 * Open Console tabs of the same browser follow a change through the Console-only `BroadcastChannel`
 * {@link CONSOLE_LANGUAGE_CHANNEL}; a message carries only the language code and has no organization scope.
 */

export const CONSOLE_LANGUAGE_STORAGE_KEY = "ef-console-language";
export const CONSOLE_LANGUAGE_CHANNEL = "ef-console-language";

/** The languages of the switcher, in display order. Language names are shown in their own language and are not catalog text. */
export const CONSOLE_LANGUAGES: ReadonlyArray<{ code: InterfaceLanguage; nativeName: string }> = [
  { code: "en", nativeName: "English" },
  { code: "fr", nativeName: "Français" },
];

/** Exactly `en` or `fr`, else `null` (never a prefix, a case variant or a regional tag). */
export function parseConsoleLanguage(value: unknown): InterfaceLanguage | null {
  return value === "en" || value === "fr" ? value : null;
}

/** The browser's language as a Console interface language (the platform's single browser-matching rule). */
export function browserConsoleLanguage(languages: readonly string[] = readBrowserLanguages()): InterfaceLanguage {
  return renderedInterfaceLanguage(matchSupportedLanguage(languages));
}

/** The stored choice, validated; `null` when absent, invalid or when storage cannot be read. */
export function readStoredConsoleLanguage(): InterfaceLanguage | null {
  try {
    return parseConsoleLanguage(window.localStorage.getItem(CONSOLE_LANGUAGE_STORAGE_KEY));
  } catch {
    return null;
  }
}

function writeStoredConsoleLanguage(language: InterfaceLanguage): void {
  try {
    window.localStorage.setItem(CONSOLE_LANGUAGE_STORAGE_KEY, language);
  } catch {
    // Storage blocked (private window, policy): the choice still applies to this tab for as long as it is open.
  }
}

/** `undefined`: not read yet. `null`: no explicit choice (the browser language applies). */
let choice: InterfaceLanguage | null | undefined;
const listeners = new Set<() => void>();
let channel: BroadcastHandle<InterfaceLanguage> | null = null;

function notify(): void {
  for (const listener of [...listeners]) {
    listener();
  }
}

function currentChoice(): InterfaceLanguage | null {
  if (choice === undefined) {
    choice = readStoredConsoleLanguage();
  }
  return choice;
}

/** The explicit Console language choice, or `null` when the browser language applies. */
export function getConsoleLanguageChoice(): InterfaceLanguage | null {
  return currentChoice();
}

/** The Console's rendered interface language. */
export function getConsoleLanguage(): InterfaceLanguage {
  return currentChoice() ?? browserConsoleLanguage();
}

/**
 * Records an explicit choice from the switcher: kept for this browser, applied to this tab at once and announced to the other
 * Console tabs. An invalid value is ignored.
 */
export function chooseConsoleLanguage(language: unknown): void {
  const valid = parseConsoleLanguage(language);
  if (!valid) {
    return;
  }
  writeStoredConsoleLanguage(valid);
  const changed = currentChoice() !== valid;
  choice = valid;
  channel?.post(valid);
  if (changed) {
    notify();
  }
}

/** Applies a choice announced by another Console tab (already stored by that tab). */
function receiveConsoleLanguage(language: InterfaceLanguage): void {
  if (currentChoice() !== language) {
    choice = language;
    notify();
  }
}

/** Forgets the in-memory state so the next read comes from storage again (tests; a fresh tab does this naturally). */
export function reloadConsoleLanguageChoice(): void {
  choice = undefined;
  notify();
}

/**
 * The locale used to format dates, times and numbers in the rendered language: the browser's own tag for that language when it
 * has one (keeps the operator's regional conventions, e.g. `fr-FR` or `en-GB`), else the Canadian default (`en-CA` / `fr-CA`).
 */
export function consoleLocale(language: InterfaceLanguage = getRenderedLanguage(), languages: readonly string[] = readBrowserLanguages()): string {
  // Called for every date and number on every render: resolve once per (language, browser languages).
  const key = `${language}|${languages.join(",")}`;
  let locale = localeCache.get(key);
  if (locale === undefined) {
    locale = resolveLocale(language, languages);
    localeCache.set(key, locale);
  }
  return locale;
}

const localeCache = new Map<string, string>();

function resolveLocale(language: InterfaceLanguage, languages: readonly string[]): string {
  for (const tag of languages) {
    if (typeof tag !== "string" || (tag.split("-")[0] ?? "").toLowerCase() !== language) {
      continue;
    }
    try {
      if (Intl.DateTimeFormat.supportedLocalesOf([tag]).length > 0) {
        return tag;
      }
    } catch {
      // not a valid BCP 47 tag: ignore it
    }
  }
  return language === "fr" ? "fr-CA" : "en-CA";
}

const numberFormats = new Map<string, Intl.NumberFormat>();

/** A number in the rendered language's conventions (also used for plural `{count}` insertion). */
export function formatConsoleNumber(value: number): string {
  const locale = consoleLocale();
  let format = numberFormats.get(locale);
  if (!format) {
    format = new Intl.NumberFormat(locale);
    numberFormats.set(locale, format);
  }
  return format.format(value);
}

/** The Console's language source for `@enterpriseforms/i18n` (one language state: this module). */
export const consoleLanguageSource: LanguageSource = {
  getLanguage: getConsoleLanguage,
  subscribe(listener) {
    listeners.add(listener);
    // Without an explicit choice the browser language applies, so a browser language change re-renders too.
    window.addEventListener("languagechange", listener);
    return () => {
      listeners.delete(listener);
      window.removeEventListener("languagechange", listener);
    };
  },
  formatNumber: formatConsoleNumber,
};

/** Binds the Console language source (once, at application start). */
export function bindConsoleLanguage(): void {
  setLanguageSource(consoleLanguageSource);
}

/** React (Console shell, mounted once): keeps the open Console tabs of this browser on the same language choice. */
export function useConsoleLanguageSync(): void {
  useEffect(() => {
    const opened = openBroadcast(CONSOLE_LANGUAGE_CHANNEL, (value): value is InterfaceLanguage => parseConsoleLanguage(value) !== null, receiveConsoleLanguage);
    channel = opened;
    return () => {
      opened?.close();
      if (channel === opened) {
        channel = null;
      }
    };
  }, []);
}
