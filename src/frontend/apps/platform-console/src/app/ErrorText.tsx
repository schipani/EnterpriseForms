import type { ReactNode } from "react";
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

/** Text from the Console catalog, or the server's English fallback marked with its actual language. */
export function LocalizedTextView({ value }: { value: { text: string; english: boolean } }) {
  return value.english ? <EnglishText>{value.text}</EnglishText> : <>{value.text}</>;
}
