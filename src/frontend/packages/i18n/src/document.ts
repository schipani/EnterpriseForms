import { useLayoutEffect } from "react";
import { languageDirection, type InterfaceLanguage } from "./language";
import { useRenderedLanguage } from "./source";

/**
 * `<html lang dir>` is the rendered interface language (WCAG 3.1.1; Phase C14 §3.1). The interface is always left-to-right;
 * right-to-left applies only to form content regions, which carry their own `lang`/`dir`.
 */
export function applyDocumentLanguage(language: InterfaceLanguage, root: HTMLElement | null = typeof document === "undefined" ? null : document.documentElement): void {
  if (!root) {
    return;
  }
  root.lang = language;
  root.dir = languageDirection(language);
}

/** React: keeps `<html lang dir>` equal to the rendered interface language (before paint). Mount once in an application shell. */
export function useDocumentLanguage(): InterfaceLanguage {
  const language = useRenderedLanguage();
  useLayoutEffect(() => {
    applyDocumentLanguage(language);
  }, [language]);
  return language;
}
