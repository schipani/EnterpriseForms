import { Fragment, type ReactNode } from "react";
import type { LocalizedText } from "./format";
import { useText } from "../i18n";
import type { ErrorView } from "./errors";

/**
 * The body of a Console error: the catalog message, the safe correlation reference and — only for a code the Console does not
 * know — the server's English diagnostic detail as a labelled fallback marked `lang="en"` (never the primary message).
 */
export function ErrorText({ error }: { error: ErrorView }) {
  const t = useText();
  return (
    <>
      {error.message}
      {error.reference ? <> {t("console.error.reference", { reference: error.reference })}</> : null}
      {error.englishDetail ? (
        <span className="mt-1 block text-help">
          {t("console.error.englishDetail")} <EnglishText>{error.englishDetail}</EnglishText>
        </span>
      ) : null}
    </>
  );
}

/**
 * Text the Authority or the BFF supplies in English only (statement consequences, check warnings, unrecognised assurances): it is
 * shown as sent, marked with its actual language (WCAG 3.1.2) and isolated from the surrounding French or English text.
 */
export function EnglishText({ children, block = false }: { children: ReactNode; block?: boolean }) {
  return block ? (
    <span lang="en" dir="ltr" className="block">
      {children}
    </span>
  ) : (
    <bdi lang="en" dir="ltr">
      {children}
    </bdi>
  );
}

/**
 * Text from the Console catalog, or the server's English fallback marked with its actual language. Coded sentences with parts show
 * each free-text parameter value bidi-isolated (`<bdi dir="auto">`); every piece stays a React text node (escaped, never markup).
 */
export function LocalizedTextView({ value }: { value: LocalizedText }) {
  if (value.english) {
    return <EnglishText>{value.text}</EnglishText>;
  }
  if (!value.parts) {
    return <>{value.text}</>;
  }
  return (
    <>
      {value.parts.map((part, index) =>
        part.kind === "value" && part.isolate ? (
          <bdi key={index} dir="auto">
            {part.text}
          </bdi>
        ) : (
          <Fragment key={index}>{part.text}</Fragment>
        ),
      )}
    </>
  );
}
