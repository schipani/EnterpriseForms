import { Badge, Button, Card, Checkbox, DescriptionList, Dialog, LoadingBlock, StatusMessage, TextArea } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { consoleApi, ConsoleApiError, type RecoveryDecisionKind, type RecoveryDecisionResponse, type RecoveryDetail } from "../api/client";
import { refusalMessage } from "../app/errors";
import { formatDateTime, formatNumber, identitySummary } from "../app/format";
import { closureReasonNode, stateNode, Template, unavailabilityReasonNode, verificationMethodNode } from "../app/labels";
import { navigate, organizationPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { t as currentText, useText } from "../i18n";
import { AssuranceText, ErrorStatus, MAX_JUSTIFICATION, MIN_JUSTIFICATION, StatementCard, SuccessBanner, SyntheticDecisionNotice, useJustification } from "./DecisionParts";
import { recoveryStateTone } from "./RecoveryQueuePage";

type TextFn = ReturnType<typeof useText>;

const verbs = (t: TextFn): Record<RecoveryDecisionKind, { title: string; confirm: string; variant: "primary" | "danger" | "secondary" }> => ({
  approve: { title: t("console.recoveryDetail.dialog.approveTitle"), confirm: t("console.decision.recordMyApproval"), variant: "primary" },
  withdraw: { title: t("console.decision.withdrawTitle"), confirm: t("console.decision.withdrawMyApproval"), variant: "secondary" },
  cancel: { title: t("console.recoveryDetail.dialog.cancelTitle"), confirm: t("console.recoveryDetail.cancelCase"), variant: "danger" },
  execute: { title: t("console.recoveryDetail.dialog.executeTitle"), confirm: t("console.recoveryDetail.execute"), variant: "primary" },
});

/** What the Authority reported, in the words of the screen. Only a confirmed response produces a success message. */
export function recoverySuccessMessage(kind: RecoveryDecisionKind, response: RecoveryDecisionResponse, t: TextFn = currentText): string {
  const recorded = Number(response.approvalsRecorded);
  const required = Number(response.approvalsRequired);
  switch (kind) {
    case "approve":
      return recorded >= required
        ? t("console.recoveryDetail.success.approvalsComplete", { required: formatNumber(required) })
        : t("console.decision.success.approvalRecorded", { recorded: formatNumber(recorded), required: formatNumber(required) });
    case "withdraw":
      return t("console.decision.success.withdrawn");
    case "cancel":
      return t("console.recoveryDetail.success.cancelled");
    default:
      return response.displayState === "Recovered" ? t("console.recoveryDetail.success.recovered") : t("console.recoveryDetail.success.started");
  }
}

/** Whole seconds left, never negative. The server stays authoritative; this only paces the screen. */
export const secondsUntil = (iso: string, now: number): number => Math.max(0, Math.ceil((Date.parse(iso) - now) / 1000));

/** A countdown such as "1 h 2 min 5 s" (French: « 1 j 1 h 0 min »), in the rendered language. */
export function formatCountdown(totalSeconds: number, t: TextFn = currentText): string {
  const days = Math.floor(totalSeconds / 86400);
  const hours = Math.floor((totalSeconds % 86400) / 3600);
  const minutes = Math.floor((totalSeconds % 3600) / 60);
  const seconds = totalSeconds % 60;
  const n = (value: number) => formatNumber(value);
  if (days > 0) return t("console.recoveryDetail.countdown.days", { days: n(days), hours: n(hours), minutes: n(minutes) });
  if (hours > 0) return t("console.recoveryDetail.countdown.hours", { hours: n(hours), minutes: n(minutes), seconds: n(seconds) });
  if (minutes > 0) return t("console.recoveryDetail.countdown.minutes", { minutes: n(minutes), seconds: n(seconds) });
  return t("console.recoveryDetail.countdown.seconds", { seconds: n(seconds) });
}

/** PG-075 case details: the operator reads the Authority's current case and statement fingerprint, then decides through the BFF. */
export function RecoveryDetailPage({ caseId }: { caseId: string }) {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  // Every view is audited by the Authority: fetch once per visit, and again only on an explicit refresh, a decision or the end of the waiting period.
  const detail = useQuery({ queryKey: ["recovery-detail", caseId], queryFn: () => consoleApi.recoveryDetail(caseId), staleTime: Infinity, gcTime: 0 });
  const [justification, setJustification] = useState("");
  const [dialog, setDialog] = useState<RecoveryDecisionKind | null>(null);
  const [reviewed, setReviewed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [success, setSuccess] = useState<{ kind: RecoveryDecisionKind; response: RecoveryDecisionResponse } | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);

  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => {
    if (detail.isSuccess) {
      touch();
    }
  }, [detail.isSuccess, detail.dataUpdatedAt, touch]);
  useEffect(() => {
    if (detail.isError) {
      handleError(detail.error);
    }
  }, [detail.isError, detail.error, handleError]);

  const data = detail.data;
  const { trimmed, error: justificationError, ok: justificationOk, help } = useJustification(justification);

  const reload = async () => {
    setFailure(null);
    await detail.refetch();
  };

  // Countdown to the end of the waiting period; reloads the case once when it reaches zero so the Execute eligibility is the server's.
  const [now, setNow] = useState(() => Date.now());
  const waiting = data?.displayState === "WaitingPeriod";
  const endsOn = data?.waitingPeriodEndsOn;
  const reloadedAt = useRef<string | null>(null);
  useEffect(() => {
    if (!waiting) return undefined;
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, [waiting]);
  const remaining = endsOn ? secondsUntil(endsOn, now) : 0;
  useEffect(() => {
    if (waiting && endsOn && remaining === 0 && reloadedAt.current !== endsOn) {
      reloadedAt.current = endsOn;
      void detail.refetch();
    }
  }, [waiting, endsOn, remaining, detail]);

  const open = (kind: RecoveryDecisionKind) => {
    setFailure(null);
    setSuccess(null);
    setReviewed(false);
    setDialog(kind);
  };

  const submit = async () => {
    if (!dialog || !data) {
      return;
    }
    const kind = dialog;
    setBusy(true);
    setFailure(null);
    try {
      const response = await consoleApi.decideRecovery(kind, caseId, { expectedStatementSha256: data.statementSha256, justification: trimmed });
      touch();
      setDialog(null);
      setJustification("");
      setSuccess({ kind, response });
      await detail.refetch();
    } catch (error) {
      setDialog(null);
      if (!handleError(error)) {
        setFailure(error);
        if (error instanceof ConsoleApiError && error.status === 409) {
          // Changed, objected, expired, still waiting: show the current case, never the stale one.
          void detail.refetch();
        }
      }
    } finally {
      setBusy(false);
    }
  };

  const reloadAction = (view: { retryable: boolean; reload: boolean }) =>
    view.retryable || view.reload ? (
      <Button variant="secondary" size="sm" onClick={() => void reload()}>
        {t("console.recoveryDetail.reloadCase")}
      </Button>
    ) : undefined;
  const dialogVerbs = verbs(t);
  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={() => navigate("/platform/recovery")}>
          {t("console.recovery.back")}
        </Button>
        <h1 ref={headingRef} tabIndex={-1} className="mt-1 text-2xl font-semibold">
          {t("console.recoveryDetail.heading")}
        </h1>
      </div>
      {detail.isLoading ? <LoadingBlock label={t("console.recoveryDetail.loading")} /> : null}
      {detail.isError ? <ErrorStatus error={detail.error} action={reloadAction} /> : null}
      <div aria-live="polite">{success ? <SuccessBanner live={false}>{recoverySuccessMessage(success.kind, success.response, t)}</SuccessBanner> : null}</div>
      {failure ? <ErrorStatus error={failure} action={reloadAction} /> : null}
      {data ? (
        <DetailBody
          data={data}
          remaining={remaining}
          justification={justification}
          onJustification={setJustification}
          justificationError={justificationError}
          justificationHelp={help}
          justificationOk={justificationOk}
          onDecide={open}
          onReload={() => void reload()}
          reloading={detail.isFetching}
        />
      ) : null}
      {data && dialog ? (
        <Dialog
          open
          onOpenChange={(next) => !next && setDialog(null)}
          locked={busy}
          title={dialogVerbs[dialog].title}
          description={t("console.decision.dialogCheckCase")}
          footer={
            <>
              <Button variant="secondary" onClick={() => setDialog(null)} disabled={busy}>
                {t("console.common.goBack")}
              </Button>
              <Button variant={dialogVerbs[dialog].variant} busy={busy} disabled={!reviewed} onClick={() => void submit()}>
                {dialogVerbs[dialog].confirm}
              </Button>
            </>
          }
        >
          <DescriptionList
            items={[
              { term: t("console.common.organization"), detail: data.organizationDisplayName },
              { term: t("console.recovery.incident"), detail: data.incidentReference },
              { term: t("console.recoveryDetail.replacementOwners"), detail: formatNumber(data.subjects.filter((s) => s.role === "Replacement").length) },
              { term: t("console.recoveryDetail.caseFingerprint"), detail: <code className="break-all text-help">{data.statementSha256.slice(0, 16)}…</code> },
              { term: t("console.common.yourJustification"), detail: <span className="whitespace-pre-wrap">{trimmed}</span> },
            ]}
          />
          <SyntheticDecisionNotice />
          <Checkbox label={t("console.decision.reviewedCase")} checked={reviewed} onCheckedChange={setReviewed} />
        </Dialog>
      ) : null}
    </div>
  );
}

function DetailBody({
  data,
  remaining,
  justification,
  onJustification,
  justificationError,
  justificationHelp,
  justificationOk,
  onDecide,
  onReload,
  reloading,
}: {
  data: RecoveryDetail;
  remaining: number;
  justification: string;
  onJustification: (value: string) => void;
  justificationError: string | undefined;
  justificationHelp: string;
  justificationOk: boolean;
  onDecide: (kind: RecoveryDecisionKind) => void;
  onReload: () => void;
  reloading: boolean;
}) {
  const t = useText();
  const e = data.myEligibility;
  const display = data.displayState;
  const open = display === "AwaitingApprovals" || display === "WaitingPeriod" || display === "ReadyForRecovery" || display === "BlockedByObjection";
  const anyAction = e.canApprove || e.canWithdraw || e.canCancel || e.canExecute;
  const approveWhy = !e.canApprove && open ? (refusalMessage(e.approveRefusalCode) ?? t("console.recoveryDetail.reason.cannotApprove")) : null;
  const executeWhy = !e.canExecute && open ? (refusalMessage(e.executeRefusalCode) ?? t("console.recoveryDetail.reason.cannotExecute")) : null;
  const replacements = data.subjects.filter((s) => s.role === "Replacement");
  const declaredSubjects = data.subjects.filter((s) => s.role === "DeclaredUnavailable");
  const recorded = formatNumber(data.approvalsRecorded);
  const required = formatNumber(data.approvalsRequired);
  return (
    <>
      <Card
        title={t("console.common.status")}
        actions={
          <Button variant="secondary" size="sm" onClick={onReload} busy={reloading}>
            {t("console.common.refresh")}
          </Button>
        }
      >
        <p className="text-sm">
          {t("console.common.statusLabel")} <Badge tone={recoveryStateTone(display)}>{stateNode(display)}</Badge>
          {data.closureReason ? <span> · {closureReasonNode(data.closureReason)}</span> : null}
        </p>
        <p className="text-sm">
          {t("console.recoveryDetail.approvalsRecordedLabel")} <span data-testid="approval-progress">{t("console.common.countOf", { recorded, required })}</span>
        </p>
        {data.closureJustification ? <p className="whitespace-pre-wrap text-sm">{data.closureJustification}</p> : null}
        {display === "WaitingPeriod" ? (
          <p className="text-sm">
            {t("console.recoveryDetail.waitingPeriodLabel")}{" "}
            <strong data-testid="waiting-remaining">{remaining > 0 ? t("console.recoveryDetail.remaining", { time: formatCountdown(remaining, t) }) : t("console.recoveryDetail.waitingEnded")}</strong>{" "}
            {t("console.recoveryDetail.waitingEnds", { time: formatDateTime(data.waitingPeriodEndsOn) })}
          </p>
        ) : null}
        {display === "BlockedByObjection" || data.objection ? (
          <StatusMessage tone="danger" title={t("console.error.recoveryObjected.title")}>
            {data.objection ? (
              <>
                {t("console.recoveryDetail.objectionRecorded", { time: formatDateTime(data.objection.objectedOn), subject: data.objection.objectedBySubjectIdentifier })}
                <span className="mt-1 block whitespace-pre-wrap">{data.objection.reason}</span>
              </>
            ) : (
              t("console.recoveryDetail.blocked")
            )}
            <span className="mt-1 block">{t("console.recoveryDetail.objectionAdvice")}</span>
          </StatusMessage>
        ) : (
          <p className="text-sm text-muted">{t("console.recoveryDetail.noObjection")}</p>
        )}
        {data.lastExecutionFailureCode ? (
          <StatusMessage tone="warning" title={t("console.recoveryDetail.lastFailureTitle")}>
            {data.lastExecutionFailureOn
              ? t("console.recoveryDetail.lastFailureAt", { code: data.lastExecutionFailureCode, time: formatDateTime(data.lastExecutionFailureOn) })
              : t("console.recoveryDetail.lastFailure", { code: data.lastExecutionFailureCode })}
          </StatusMessage>
        ) : null}
        {display === "Recovered" ? (
          <p className="text-sm font-medium" role="status">
            {t("console.recoveryDetail.recoveredSummary", {
              time: data.recoveredOn ? formatDateTime(data.recoveredOn) : "",
              before: t("console.common.enabledOwnerCount", { count: Number(data.eligibleOwnersBefore) }),
              after: formatNumber(data.eligibleOwnersAfter),
            })}
          </p>
        ) : null}
      </Card>
      <div className="grid gap-4 lg:grid-cols-2">
        <Card title={t("console.recoveryDetail.caseCard")}>
          <DescriptionList
            items={[
              { term: t("console.common.organization"), detail: data.organizationDisplayName },
              { term: t("console.recovery.incident"), detail: <span className="break-words">{data.incidentReference}</span> },
              { term: t("console.recovery.openedBy"), detail: data.openedByOperatorDisplayName },
              { term: t("console.common.justification"), detail: <span className="whitespace-pre-wrap">{data.justification}</span> },
              { term: t("console.recovery.opened"), detail: formatDateTime(data.openedOn) },
              { term: t("console.recovery.waitingPeriodEnds"), detail: formatDateTime(data.waitingPeriodEndsOn) },
              { term: t("console.common.expires"), detail: formatDateTime(data.expiresOn) },
              ...(data.closedOn ? [{ term: t("console.recoveryDetail.closed"), detail: formatDateTime(data.closedOn) }] : []),
              { term: t("console.recoveryDetail.caseId"), detail: <code className="break-all text-help">{data.caseId}</code> },
            ]}
          />
          <Button variant="secondary" size="sm" className="self-start" onClick={() => navigate(organizationPath(data.organizationId))}>
            {t("console.common.viewOrganization")}
          </Button>
        </Card>
        <Card title={t("console.common.approvals")}>
          <p className="text-sm">{t("console.common.approvalsRecorded", { recorded, required })}</p>
          {data.approvals.length === 0 ? (
            <p className="text-sm text-muted">{t("console.common.noApprovalsYet")}</p>
          ) : (
            <ul aria-label={t("console.common.approvals")} className="flex list-none flex-col gap-3 p-0">
              {data.approvals.map((a) => {
                const inactive = a.state === "Withdrawn" || a.state === "Invalidated";
                return (
                  <li key={a.approvalId} className={`rounded-control border border-line p-3 ${inactive ? "bg-page text-muted" : ""}`}>
                    <p className="font-medium">
                      <span className={inactive ? "line-through" : ""}>{a.operatorDisplayName}</span> {a.isMine ? <Badge tone="info">{t("console.common.you")}</Badge> : null}{" "}
                      <Badge tone={inactive ? "neutral" : "success"}>{stateNode(a.state)}</Badge>
                    </p>
                    <p className="text-help text-muted">{formatDateTime(a.recordedOn)}</p>
                    <p className={`mt-1 whitespace-pre-wrap text-sm ${inactive ? "line-through" : ""}`}>{a.justification}</p>
                    {inactive && a.closureReason ? <p className="mt-1 text-help"><Template messageKey="console.common.reason" values={{ reason: closureReasonNode(a.closureReason) }} /></p> : null}
                  </li>
                );
              })}
            </ul>
          )}
        </Card>
      </div>
      <Card title={t("console.recovery.currentOwners")}>
        {data.currentOwners.length === 0 ? (
          <p className="text-sm text-muted">{t("console.common.noOwners")}</p>
        ) : (
          <ul aria-label={t("console.recovery.currentOwners")} className="flex list-none flex-col gap-2 p-0">
            {data.currentOwners.map((o) => {
              const identity = identitySummary(o);
              return (
                <li key={o.authorityUserId} className="flex flex-wrap items-center justify-between gap-2 rounded-control border border-line p-3">
                  <div className="min-w-0">
                    <p className="break-words font-medium">{identity.subject}</p>
                    <p className="break-words text-help text-muted">{identity.issuer}</p>
                  </div>
                  <div className="flex flex-wrap gap-2">
                    <Badge tone={o.enabled ? "success" : "neutral"}>{o.enabled ? t("console.common.enabled") : t("console.common.disabled")}</Badge>
                    {o.declaredUnavailable ? <Badge tone="warning">{t("console.recoveryDetail.declaredUnavailable")}</Badge> : null}
                    {o.activeSinceCaseOpened ? <Badge tone="danger">{t("console.recoveryDetail.signedInSinceOpened")}</Badge> : null}
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </Card>
      <Card title={t("console.recoveryDetail.proposedOwners")}>
        <ul aria-label={t("console.recoveryDetail.proposedOwners")} className="flex list-none flex-col gap-2 p-0">
          {replacements.map((s) => {
            const identity = identitySummary(s);
            return (
              <li key={s.authorityUserId} className="rounded-control border border-line p-3">
                <p className="break-words font-medium">
                  {s.displayNameHint} {s.isNewIdentity ? <Badge tone="info">{t("console.recovery.newIdentity")}</Badge> : <Badge tone="neutral">{t("console.recovery.existingMember")}</Badge>}
                </p>
                <p className="break-words text-help text-muted">
                  {identity.subject} · {identity.issuer}
                </p>
                <p className="text-help"><Template messageKey="console.common.verifiedBy" values={{ method: verificationMethodNode(s.verificationMethod), reference: s.verificationReference ?? "" }} /></p>
              </li>
            );
          })}
        </ul>
      </Card>
      {declaredSubjects.length > 0 ? (
        <Card title={t("console.recoveryDetail.declaredOwners")}>
          <ul aria-label={t("console.recoveryDetail.declaredOwners")} className="flex list-none flex-col gap-2 p-0">
            {declaredSubjects.map((s) => {
              const identity = identitySummary(s);
              return (
                <li key={s.authorityUserId} className="rounded-control border border-line p-3">
                  <p className="break-words font-medium">{identity.subject}</p>
                  <p className="break-words text-help text-muted">{identity.issuer}</p>
                  <p className="text-help"><Template messageKey="console.recoveryDetail.declaredReason" values={{ reason: unavailabilityReasonNode(s.unavailabilityReason), evidence: s.evidenceReference ?? "" }} /></p>
                  {s.evidenceSummary ? <p className="mt-1 whitespace-pre-wrap text-sm">{s.evidenceSummary}</p> : null}
                </li>
              );
            })}
          </ul>
        </Card>
      ) : null}
      {data.activation ? (
        <Card title={t("console.common.activation")}>
          <p className="text-sm" role="status">
            {data.activation.status === "Active" ? t("console.common.organizationActive") : t("console.recoveryDetail.applying")}
          </p>
          <DescriptionList
            items={[
              { term: t("console.common.status"), detail: <Badge tone={data.activation.status === "Active" ? "success" : "info"}>{stateNode(data.activation.status)}</Badge> },
              { term: t("console.common.authorizationRevision"), detail: String(data.activation.authorizationRevision) },
              { term: t("console.common.projectionAppliedRevision"), detail: String(data.activation.projectionAppliedRevision) },
            ]}
          />
        </Card>
      ) : null}
      <StatementCard statementSha256={data.statementSha256} statementJson={data.statementJson} />
      <Card title={t("console.decision.yourDecision")}>
        <AssuranceText mode={data.approvalAssuranceMode} value={data.approvalAssurance} />
        <TextArea
          label={t("console.common.yourJustification")}
          required
          rows={3}
          value={justification}
          maxLength={MAX_JUSTIFICATION + 100}
          onChange={(event) => onJustification(event.target.value)}
          error={justificationError}
          helpText={justificationHelp}
          disabled={!anyAction}
        />
        <div className="flex flex-wrap gap-2">
          {open ? (
            <>
              <Button variant="primary" disabled={!e.canApprove || !justificationOk} onClick={() => onDecide("approve")}>
                {t("console.decision.approve")}
              </Button>
              {e.canWithdraw ? (
                <Button variant="secondary" disabled={!justificationOk} onClick={() => onDecide("withdraw")}>
                  {t("console.decision.withdrawMyApproval")}
                </Button>
              ) : null}
              <Button variant="primary" disabled={!e.canExecute || !justificationOk} onClick={() => onDecide("execute")}>
                {t("console.recoveryDetail.execute")}
              </Button>
              <Button variant="danger" disabled={!e.canCancel || !justificationOk} onClick={() => onDecide("cancel")}>
                {t("console.recoveryDetail.cancelCase")}
              </Button>
            </>
          ) : null}
        </div>
        <ul className="space-y-1 text-help text-muted" aria-label={t("console.decision.whyUnavailable")}>
          {approveWhy ? <li>{t("console.decision.unavailable.approve", { reason: approveWhy })}</li> : null}
          {executeWhy ? <li>{t("console.recoveryDetail.unavailable.execute", { reason: executeWhy })}</li> : null}
          {anyAction && !justificationOk ? <li>{t("console.decision.enterJustification", { min: formatNumber(MIN_JUSTIFICATION), max: formatNumber(MAX_JUSTIFICATION) })}</li> : null}
          {!anyAction ? <li>{open ? t("console.recoveryDetail.noDecision") : t("console.recoveryDetail.noDecisionClosed")}</li> : null}
        </ul>
      </Card>
    </>
  );
}
