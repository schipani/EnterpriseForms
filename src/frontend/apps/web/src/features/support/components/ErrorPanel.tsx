import { detailLangProps, presentError } from "@enterpriseforms/app-runtime";
import { Button, StatusMessage } from "@enterpriseforms/ui";
import { Link } from "@tanstack/react-router";
import { useText } from "../i18n";

/**
 * One presentation for every failed request: access denied, not found, conflict, validation, degraded service.
 * Copy is derived from the Problem Details code only (`presentError` renders the code's and reason's catalog messages in the
 * interface language, C14 §3.3; an untranslated English diagnostic is marked lang="en"); correlation ids are shown so support can trace without leaking.
 */
export function ErrorPanel({ error, onRetry, retryLabel }: { error: unknown; onRetry?: (() => void) | undefined; retryLabel?: string }) {
  const t = useText();
  const presented = presentError(error);
  const tone = presented.kind === "validation" ? "warning" : presented.kind === "not-found" ? "info" : "danger";
  const actions =
    presented.kind === "access-denied" ? (
      <Link to="/app/dashboard" className="underline underline-offset-4">
        {t("support.error.backToDashboard")}
      </Link>
    ) : presented.kind === "session-expired" ? (
      <Link to="/login" className="underline underline-offset-4">
        {t("support.error.signInAgain")}
      </Link>
    ) : onRetry ? (
      <Button size="sm" variant="secondary" onClick={onRetry}>
        {retryLabel ?? t("support.error.tryAgain")}
      </Button>
    ) : undefined;
  return (
    <StatusMessage tone={tone} title={presented.title} actions={actions}>
      {presented.kind === "access-denied" ? <p>{t("support.error.accessDenied")}</p> : presented.detail ? <p {...detailLangProps(presented)}>{presented.detail}</p> : null}
      <p className="mt-1 text-xs">{presented.correlationId ? t("support.error.codeWithCorrelation", { code: presented.code, correlationId: presented.correlationId }) : t("support.error.code", { code: presented.code })}</p>
    </StatusMessage>
  );
}
