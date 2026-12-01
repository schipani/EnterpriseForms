import { Button, Card, LoadingBlock, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { consoleApi } from "../api/client";
import { describeError } from "../app/errors";
import { ErrorText, LocalizedTextView } from "../app/ErrorText";
import { environmentNoticeText, modeText } from "../app/format";
import { navigate } from "../app/router";
import { useConsoleSession, type SessionNotice } from "../app/session";
import { useText } from "../i18n";

/**
 * Development sign-in. The browser names one configured synthetic operator; the BFF asks the Authority whether that identity is an
 * active registered operator and binds the session to it. There is no password and no organization selector: operator access is
 * separate from any organization membership. Rendered before sign-in, so in the browser's language or the Console language choice.
 */
export function SignInPage({ notice }: { notice?: SessionNotice | undefined }) {
  const t = useText();
  const { signIn } = useConsoleSession();
  const operators = useQuery({ queryKey: ["development-operators"], queryFn: consoleApi.developmentOperators, staleTime: Infinity });
  const [pending, setPending] = useState<string | null>(null);
  const [failure, setFailure] = useState<unknown>(null);

  const choose = async (subjectIdentifier: string) => {
    setPending(subjectIdentifier);
    setFailure(null);
    try {
      await signIn(subjectIdentifier);
      navigate("/platform/approvals", true);
    } catch (error) {
      setFailure(error);
    } finally {
      setPending(null);
    }
  };

  const error = failure ? describeError(failure) : null;
  const loadError = operators.isError ? describeError(operators.error) : null;
  const authenticationMode = operators.data ? modeText("authenticationMode", operators.data.authenticationModeCode, operators.data.authenticationMode) : null;
  const environmentNotice = environmentNoticeText(operators.data?.environmentNoticeCode, operators.data?.environmentNotice);
  return (
    <div className="mx-auto flex w-full max-w-xl flex-col gap-4">
      <h1 className="text-2xl font-semibold">{t("console.signIn.heading")}</h1>
      <p className="text-sm text-muted">{t("console.signIn.intro")}</p>
      {notice ? (
        <StatusMessage tone="warning" title={t("console.signIn.signedOut")}>
          {notice.kind === "session-ended" ? t("console.signIn.notice.sessionEnded") : notice.kind === "access-ended" ? t("console.signIn.notice.accessEnded") : t("console.signIn.notice.unverified", { code: notice.code })}
        </StatusMessage>
      ) : null}
      {error ? (
        <StatusMessage tone={error.tone} title={error.title}>
          <ErrorText error={error} />
        </StatusMessage>
      ) : null}
      <Card title={t("console.signIn.operatorsTitle")}>
        <p className="mb-3 text-sm text-muted">
          <LocalizedTextView value={environmentNotice} />
        </p>
        {operators.isLoading ? <LoadingBlock label={t("console.signIn.loadingOperators")} /> : null}
        {loadError ? (
          <StatusMessage
            tone="danger"
            title={t("console.signIn.operatorsLoadFailed")}
            actions={
              <Button variant="secondary" size="sm" onClick={() => void operators.refetch()}>
                {t("console.common.tryAgain")}
              </Button>
            }
          >
            <ErrorText error={loadError} />
          </StatusMessage>
        ) : null}
        {operators.data ? (
          <ul className="flex flex-col gap-2" aria-label={t("console.signIn.operatorsTitle")}>
            {operators.data.operators.map((operator) => (
              <li key={operator.subjectIdentifier} className="flex flex-wrap items-center justify-between gap-3 rounded-control border border-line px-3 py-2">
                <div className="min-w-0">
                  <p className="font-medium">{operator.displayName}</p>
                  <p className="break-all text-help text-muted">{operator.subjectIdentifier}</p>
                </div>
                <Button
                  variant="primary"
                  size="sm"
                  busy={pending === operator.subjectIdentifier}
                  disabled={pending !== null}
                  onClick={() => void choose(operator.subjectIdentifier)}
                  aria-label={t("console.signIn.signInAs", { name: operator.displayName })}
                >
                  {t("console.signIn.signIn")}
                </Button>
              </li>
            ))}
          </ul>
        ) : null}
      </Card>
      <p className="text-help text-muted">
        {authenticationMode ? <LocalizedTextView value={authenticationMode} /> : t("console.authenticationMode.SyntheticDevelopment")}
      </p>
    </div>
  );
}
