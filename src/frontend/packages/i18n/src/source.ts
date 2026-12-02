import { useSyncExternalStore } from "react";
import { matchSupportedLanguage, readBrowserLanguages, renderedInterfaceLanguage, type InterfaceLanguage } from "./language";

/**
 * Where the rendered interface language comes from (Phase C14 §3.1).
 *
 * There is exactly one language state per application, and it is not in this package: the web application binds the existing
 * formatting store of `packages/ui` (`formattingLanguageSource`, fed by the C8 M3 resolver from the user's preference mode,
 * the active organization's default and the browser), and the Platform Console binds its own Console language choice. This
 * module only relays that source's changes to subscribers and maps its resolved preference language to an interface language
 * (`fr` for `fr`/`fr-*`, else `en`). It stores no language of its own.
 *
 * Until an application binds a source (pre-sign-in rendering, isolated tests) the browser source is used: the first supported
 * browser language, else English (AC-C14-24).
 */
export type LanguageSource = {
  /** The resolved language preference (any BCP 47 tag; one of the ten supported languages in practice). */
  getLanguage(): string;
  subscribe(listener: () => void): () => void;
  /** Optional number formatter of the source (the shared formatter), used for plural `{count}` and numeric parameters. */
  formatNumber?(value: number): string;
  /** Optional instant formatter of the source (the shared formatter), used for ISO 8601 instant parameters of coded texts. */
  formatInstant?(value: string): string;
};

/** The browser's own languages, re-read on every call and on the `languagechange` event. */
export const browserLanguageSource: LanguageSource = {
  getLanguage: () => matchSupportedLanguage(readBrowserLanguages()),
  subscribe(listener) {
    if (typeof window === "undefined") {
      return () => undefined;
    }
    window.addEventListener("languagechange", listener);
    return () => window.removeEventListener("languagechange", listener);
  },
};

let source: LanguageSource = browserLanguageSource;
let detach: () => void = () => undefined;
const listeners = new Set<() => void>();

function notify(): void {
  for (const listener of [...listeners]) {
    listener();
  }
}

function attach(): void {
  detach();
  detach = listeners.size > 0 ? source.subscribe(notify) : () => undefined;
}

/**
 * Binds the application's language source (call once at application start). Rebinding detaches the previous source and
 * notifies every subscriber, so mounted components re-render in the new source's language.
 */
export function setLanguageSource(next: LanguageSource): void {
  if (next === source) {
    return;
  }
  source = next;
  attach();
  notify();
}

/** Restores the browser source (tests). */
export function resetLanguageSource(): void {
  setLanguageSource(browserLanguageSource);
}

export function getLanguageSource(): LanguageSource {
  return source;
}

/** The interface language currently rendered. */
export function getRenderedLanguage(): InterfaceLanguage {
  return renderedInterfaceLanguage(source.getLanguage());
}

/** Subscribes to changes of the rendered language (relayed from the bound source). */
export function subscribeRenderedLanguage(listener: () => void): () => void {
  listeners.add(listener);
  if (listeners.size === 1) {
    attach();
  }
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) {
      detach();
      detach = () => undefined;
    }
  };
}

/** React: the rendered interface language; re-renders when it changes. */
export function useRenderedLanguage(): InterfaceLanguage {
  return useSyncExternalStore(subscribeRenderedLanguage, getRenderedLanguage, getRenderedLanguage);
}

/** Formats a count with the bound source's number formatter (the shared formatter in the web app), else plainly. */
export function formatCount(value: number): string {
  return source.formatNumber ? source.formatNumber(value) : String(value);
}

/** Formats an ISO 8601 instant with the bound source's formatter (the shared formatter in the web app), else unchanged. */
export function formatInstant(value: string): string {
  return source.formatInstant ? source.formatInstant(value) : value;
}
