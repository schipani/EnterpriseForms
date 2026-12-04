import { detailLangProps, presentError } from "@enterpriseforms/app-runtime";
import { Button, StatusMessage } from "@enterpriseforms/ui";
import { Link, useRouter } from "@tanstack/react-router";
import { createContext, useContext, type ComponentType, type ReactNode } from "react";
import { useText } from "../i18n";
import { isDegradedFailure } from "../routeSearch";

/**
 * Phase C15: a failure presentation the app shell may install in front of every `ErrorPanel` (the record passphrase challenge turns a
 * RECORD_CHALLENGE_REQUIRED failure into the record's locked state with its unlock action). It receives the ordinary presentation as
 * `fallback` and renders that for every failure it does not handle. Without a provider (tests, isolated components) nothing changes.
 */
export type ErrorPanelInterceptor = ComponentType<{ error: unknown; onRetry?: (() => void) | undefined; fallback: ReactNode }>;
export const ErrorPanelInterceptorContext = createContext<ErrorPanelInterceptor | null>(null);

/**
 * One presentation for every failed request: access denied, not found, conflict, validation, degraded service.
 * Copy is derived from the Problem Details code only (`presentError` renders the code's and reason's catalog messages in the
 * interface language, C14 §3.3; an untranslated English diagnostic is marked lang="en"); correlation ids are shown so support can trace without leaking.
 */
export function ErrorPanel({ error, onRetry, retryLabel }: { error: unknown; onRetry?: (() => void) | undefined; retryLabel?: string }) {
  const Interceptor = useContext(ErrorPanelInterceptorContext);
  const fallback = <DefaultErrorPanel error={error} onRetry={onRetry} {...(retryLabel !== undefined ? { retryLabel } : {})} />;
  return Interceptor ? <Interceptor error={error} onRetry={onRetry} fallback={fallback} /> : fallback;
}

function DefaultErrorPanel({ error, onRetry, retryLabel }: { error: unknown; onRetry?: (() => void) | undefined; retryLabel?: string }) {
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
      {/* PG-062: an outage, quarantine or catching-up Authority is explained on its own page; only the code and correlation id travel. */}
      {isDegradedFailure(presented) ? <WhatThisMeansLink code={presented.code} correlationId={presented.correlationId} /> : null}
      <p className="mt-1 text-xs">{presented.correlationId ? t("support.error.codeWithCorrelation", { code: presented.code, correlationId: presented.correlationId }) : t("support.error.code", { code: presented.code })}</p>
    </StatusMessage>
  );
}

/** The explanation link needs the router; a component rendered without one (an isolated test) simply omits it. */
function WhatThisMeansLink({ code, correlationId }: { code: string; correlationId: string | undefined }) {
  const t = useText();
  const router = useRouter({ warn: false });
  return router ? (
    <p className="mt-1 text-sm">
      <Link to="/app/unavailable" search={{ code, ...(correlationId ? { correlation: correlationId } : {}) }} className="underline underline-offset-4">
        {t("support.error.whatThisMeans")}
      </Link>
    </p>
  ) : null;
}
