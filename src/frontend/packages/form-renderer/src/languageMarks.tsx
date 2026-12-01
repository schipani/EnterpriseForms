import { languageDirection, useRenderedLanguage } from "@enterpriseforms/i18n";
import { Fragment, createContext, useContext, type ReactNode } from "react";
import type { ShownText } from "./translations";

/**
 * Language marking inside a form content region (Phase C14 §3.4, §3.8; WCAG 3.1.2). The region carries the form display
 * language in `lang`/`dir`; a text in another language — a fallback fragment, a catalog name in the source language, or an
 * interface message in the interface language — is wrapped in an element with its own `lang` and `dir` (an element with `dir`
 * is bidi-isolated by the browser's default style).
 */

/** A form-content text as a node: plain when it is in the region's language, otherwise wrapped with its own `lang`/`dir`. */
export function contentNode(shown: ShownText | null | undefined, regionLanguage: string): ReactNode {
  if (!shown) {
    return null;
  }
  return shown.lang === regionLanguage ? shown.text : (
    <span lang={shown.lang} dir={shown.dir} data-form-text-fallback={shown.fallback ? "true" : undefined}>
      {shown.text}
    </span>
  );
}

/** An interface-language text inside the form region: wrapped with the interface language when it differs from the region's. */
export function interfaceNode(text: string, interfaceLanguage: string, regionLanguage: string): ReactNode {
  return interfaceLanguage === regionLanguage ? (
    text
  ) : (
    <span lang={interfaceLanguage} dir={languageDirection(interfaceLanguage)}>
      {text}
    </span>
  );
}

/** Splits a catalog message rendered with a sentinel for one parameter and puts `node` (a language-marked text) in its place. */
const SENTINEL = "\u0000";
export function sentinel(): string {
  return SENTINEL;
}
export function withFragment(message: string, node: ReactNode): ReactNode {
  const parts = message.split(SENTINEL);
  return parts.map((part, index) => (
    <Fragment key={index}>
      {part}
      {index < parts.length - 1 ? node : null}
    </Fragment>
  ));
}

/** The language of the enclosing form content region (provided by the FormRenderer root; null outside a form region). */
export const RegionLanguageContext = createContext<string | null>(null);

/** React: marks for the enclosing form region (outside one, the interface language is the region's and nothing is wrapped). */
export function useRegionMarks() {
  const region = useContext(RegionLanguageContext);
  const interfaceLanguage = useRenderedLanguage();
  return useLanguageMarks(region ?? interfaceLanguage);
}

/** React: helpers bound to the current interface language and a region language. */
export function useLanguageMarks(regionLanguage: string) {
  const interfaceLanguage = useRenderedLanguage();
  return {
    interfaceLanguage,
    content: (shown: ShownText | null | undefined) => contentNode(shown, regionLanguage),
    ui: (text: string) => interfaceNode(text, interfaceLanguage, regionLanguage),
    /** An interface message with one embedded form-content fragment, the whole message marked with the interface language. */
    uiWith: (message: string, shown: ShownText | null | undefined) => {
      const inner = withFragment(message, contentNode(shown, interfaceLanguage));
      return interfaceLanguage === regionLanguage ? (
        inner
      ) : (
        <span lang={interfaceLanguage} dir={languageDirection(interfaceLanguage)}>
          {inner}
        </span>
      );
    },
  };
}

/**
 * Text props of the shared `@enterpriseforms/ui` field controls are typed `string` today but rendered as React children. Until
 * those props accept `ReactNode` (requested from the owning lane, L-I18N), a language-marked node is passed through this one
 * adapter. It is used only for text props that the controls render as children (label, help text, note, error, option label),
 * never for attributes.
 */
export function asUiText(node: ReactNode): string {
  return node as unknown as string;
}
