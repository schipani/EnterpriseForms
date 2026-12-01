import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Fragment, type ReactNode } from "react";
import { lookup, useText, type ConsoleTextKey } from "../i18n";

/**
 * Server codes displayed on their own (a badge, a table cell, a description value): the catalog word, or — for a code the Console
 * does not know — a localized generic label with the code itself as a technical identifier in `<code lang="en">` (never English
 * prose, never the bare code without framing).
 */
export function CodeLabel({ area, code }: { area: string; code: string }) {
  const t = useText();
  const known = lookup(`console.${area}.${code}`);
  if (known !== undefined) {
    return <>{known}</>;
  }
  return (
    <>
      {t("console.common.unknownValue")}{" "}
      <code lang="en" dir="ltr">
        {code}
      </code>
    </>
  );
}

export const stateNode = (state: string): ReactNode => <CodeLabel area="state" code={state} />;
export const closureReasonNode = (reason: string): ReactNode => <CodeLabel area="closureReason" code={reason} />;
export const verificationMethodNode = (method: string | null | undefined): ReactNode => (method ? <CodeLabel area="verificationMethod" code={method} /> : null);
export const unavailabilityReasonNode = (reason: string | null | undefined): ReactNode => (reason ? <CodeLabel area="unavailabilityReason" code={reason} /> : null);
/** Organization role names are codes (`Designer`, …); no role is a catalog word. */
export function RoleLabel({ role }: { role: string | null | undefined }) {
  const t = useText();
  return role ? <CodeLabel area="role" code={role} /> : <>{t("console.role.none")}</>;
}

/**
 * A catalog sentence whose placeholders are filled with React nodes (for example a `CodeLabel`): the message of the rendered
 * language is split at its `{name}` placeholders. A placeholder without a value stays visible as `{name}` (a programming error).
 */
export function Template({ messageKey, values }: { messageKey: ConsoleTextKey; values: Readonly<Record<string, ReactNode>> }) {
  useRenderedLanguage(); // re-render on a language change
  const template = lookup(messageKey);
  if (typeof template !== "string") {
    return null;
  }
  const pieces: ReactNode[] = [];
  let last = 0;
  for (const match of template.matchAll(/\{([A-Za-z_][A-Za-z0-9_]*)\}/g)) {
    if (match.index > last) {
      pieces.push(template.slice(last, match.index));
    }
    const name = match[1]!;
    pieces.push(Object.prototype.hasOwnProperty.call(values, name) ? values[name] : match[0]);
    last = match.index + match[0].length;
  }
  if (last < template.length) {
    pieces.push(template.slice(last));
  }
  return (
    <>
      {pieces.map((piece, index) => (
        <Fragment key={index}>{piece}</Fragment>
      ))}
    </>
  );
}
