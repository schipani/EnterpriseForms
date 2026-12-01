import { Card, StatusMessage } from "@enterpriseforms/ui";
import type { ReactNode } from "react";
import { describeError } from "../app/errors";
import { ErrorText, LocalizedTextView } from "../app/ErrorText";
import { formatNumber, modeText } from "../app/format";
import { useText } from "../i18n";

/** Shared pieces of the three decision pages (membership review, onboarding request, recovery case). */

export const MIN_JUSTIFICATION = 10;
export const MAX_JUSTIFICATION = 500;

/** The justification field's validation message, or `undefined` while it is empty or valid. */
export function useJustification(justification: string): { trimmed: string; error: string | undefined; ok: boolean; help: string } {
  const t = useText();
  const trimmed = justification.trim();
  const ok = trimmed.length >= MIN_JUSTIFICATION && trimmed.length <= MAX_JUSTIFICATION;
  return {
    trimmed,
    ok,
    error: justification.length > 0 && !ok ? t("console.common.lengthRange", { min: formatNumber(MIN_JUSTIFICATION), max: formatNumber(MAX_JUSTIFICATION) }) : undefined,
    help: t("console.decision.justificationHelp", { length: formatNumber(trimmed.length), max: formatNumber(MAX_JUSTIFICATION) }),
  };
}

/** The Authority's exact statement and its SHA-256 fingerprint (technical values, never translated). */
export function StatementCard({ statementSha256, statementJson, full = false, actions }: { statementSha256: string; statementJson: string; full?: boolean; actions?: ReactNode }) {
  const t = useText();
  return (
    <Card title={t("console.decision.exactStatement")} actions={actions}>
      <p className="text-sm">
        {t("console.decision.fingerprintIntro")}{" "}
        <code className="break-all" data-testid="fingerprint">
          {statementSha256.slice(0, 16)}
        </code>
      </p>
      <details>
        <summary className="cursor-pointer text-sm font-medium">{full ? t("console.decision.showFullStatement") : t("console.decision.showStatement")}</summary>
        <p className="mt-2 break-all text-help">
          <code>{statementSha256}</code>
        </p>
        <pre tabIndex={0} aria-label={t("console.decision.statementLabel")} className="mt-2 max-h-72 overflow-auto rounded-control bg-page p-3 text-help">
          <code lang="en" dir="ltr">{prettyJson(statementJson)}</code>
        </pre>
      </details>
    </Card>
  );
}

/** A confirmed decision's outcome (only a confirmed Authority response produces one). */
export function SuccessBanner({ children, live = true }: { children: ReactNode; live?: boolean }) {
  return (
    <div role="status" aria-live={live ? "polite" : undefined} className="rounded-control border-l-4 border-[#166534] bg-[#f0fdf4] px-4 py-3 font-semibold text-[#14532d]">
      {children}
    </div>
  );
}

/** The Authority's assurance of the approval evidence: its mode code from the catalog, otherwise the Authority's English text (marked). */
export function AssuranceText({ mode, value }: { mode: string | null | undefined; value: string }) {
  return (
    <p className="text-sm text-muted">
      <LocalizedTextView value={modeText("assurance", mode, value)} />
    </p>
  );
}

/** An error stored in page state, rendered in the current language. */
export function ErrorStatus({ error, action }: { error: unknown; action?: (view: ReturnType<typeof describeError>) => ReactNode }) {
  const view = describeError(error);
  return (
    <StatusMessage tone={view.tone} title={view.title} actions={action?.(view)}>
      <ErrorText error={view} />
    </StatusMessage>
  );
}

/** The development-evidence notice shown in every decision dialog. */
export function SyntheticDecisionNotice() {
  const t = useText();
  return <p className="text-help text-muted">{t("console.decision.syntheticNotice")}</p>;
}

export function prettyJson(value: string): string {
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return value;
  }
}
