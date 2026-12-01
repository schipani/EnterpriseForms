import { NATIVE_LANGUAGE_NAMES, isFormLanguage } from "@enterpriseforms/form-renderer";
import { langAttributes } from "@enterpriseforms/i18n";
import { Fragment, type ReactNode } from "react";

/**
 * A language named by its native name (catalog `NativeLanguageName`; never translated), marked with its own `lang`/`dir`
 * (§3.3 language pickers, AC-C14-26). An unknown code is shown as the code itself.
 */
export function LanguageName({ code }: { code: string }) {
  if (!isFormLanguage(code)) {
    return <bdi>{code}</bdi>;
  }
  return <span {...langAttributes(code)}>{NATIVE_LANGUAGE_NAMES[code]}</span>;
}

/** The plain native name (for attributes and option text, which cannot carry markup). */
export function languageNameText(code: string): string {
  return isFormLanguage(code) ? NATIVE_LANGUAGE_NAMES[code] : code;
}

const MARK = "\u0001";

/** The value to give a catalog parameter that `fragments` later replaces with a node (a marked language name or form text). */
export function slot(name: string): string {
  return `${MARK}${name}${MARK}`;
}

/**
 * Renders a catalog message whose parameters were given as `slot(name)` markers, replacing each marker with the node of that
 * name, wherever the language puts it. The text around the markers is interface text.
 */
export function fragments(message: string, nodes: Readonly<Record<string, ReactNode>>): ReactNode {
  const parts = message.split(MARK);
  // Odd indexes are slot names.
  return parts.map((part, index) => <Fragment key={index}>{index % 2 === 1 ? (nodes[part] ?? null) : part}</Fragment>);
}
