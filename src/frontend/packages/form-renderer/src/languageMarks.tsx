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

/** `lang`/`dir` of the interface language for an element inside a form region in another language (nothing when they agree). */
export function interfaceAttributes(interfaceLanguage: string, regionLanguage: string): { lang?: string; dir?: "ltr" | "rtl" } {
  return interfaceLanguage === regionLanguage ? {} : { lang: interfaceLanguage, dir: languageDirection(interfaceLanguage) };
}

/**
 * A hidden accessible name (referenced with `aria-labelledby`) whose wording is interface text in the interface language and
 * whose embedded form text (a section title, a field label) keeps its own language. An `aria-label` attribute cannot carry two
 * languages; a hidden labelling element can (accessible-name computation reads hidden referenced elements).
 */
export function InterfaceLabel({ id, message, fragment, interfaceLanguage }: { id: string; message: string; fragment?: ShownText | null | undefined; interfaceLanguage: string }) {
  return (
    <span id={id} hidden lang={interfaceLanguage} dir={languageDirection(interfaceLanguage)}>
      {fragment ? withFragment(message, contentNode(fragment, interfaceLanguage)) : message}
    </span>
  );
}

/**
 * A user-entered (or otherwise unknown-language) value: `lang=""` (language unknown — it is not the form's language, CLAUDE.md
 * §4F: values are never translated) and bidi-isolated. Use it wherever a stored value is displayed: the renderer's read-only
 * view, record history, restore and conflict screens (M2). Inputs and text areas take `lang=""` and `dir="auto"` directly.
 */
export function UserValue({ children, className }: { children: ReactNode; className?: string | undefined }) {
  return (
    <bdi lang="" className={className}>
      {children}
    </bdi>
  );
}

/** Attributes for an input or text area holding user-entered text: language unknown, direction from the text itself. */
export const USER_TEXT_ATTRIBUTES = { lang: "", dir: "auto" } as const;

/**
 * A list of nodes joined by the interface language's list format (`Intl.ListFormat`, conjunction), each node keeping its own
 * marking (m7). Falls back to ", " where `Intl.ListFormat` is unavailable.
 */
export function listNode(items: readonly ReactNode[], interfaceLanguage: string): ReactNode {
  const placeholders = items.map((_, index) => `\u0002${index}\u0002`);
  let parts: Array<{ type: string; value: string }>;
  try {
    parts = new Intl.ListFormat(interfaceLanguage, { style: "long", type: "conjunction" }).formatToParts(placeholders);
  } catch {
    parts = placeholders.flatMap((value, index) => (index === 0 ? [{ type: "element", value }] : [{ type: "literal", value: ", " }, { type: "element", value }]));
  }
  return parts.map((part, index) => {
    const match = /^\u0002(\d+)\u0002$/.exec(part.value);
    return <Fragment key={index}>{part.type === "element" && match ? items[Number(match[1])] : part.value}</Fragment>;
  });
}

/** React: helpers bound to the current interface language and a region language. */
export function useLanguageMarks(regionLanguage: string) {
  const interfaceLanguage = useRenderedLanguage();
  return {
    interfaceLanguage,
    regionLanguage,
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
 * A language-marked node for a text prop of the shared `@enterpriseforms/ui` field controls (label, help text, note, error,
 * option label), which accept `ReactNode` since C14 (R-PG036-2). Kept as the single named place where marked form content is
 * handed to those controls; never used for attributes.
 */
export function asUiText(node: ReactNode): ReactNode {
  return node;
}
