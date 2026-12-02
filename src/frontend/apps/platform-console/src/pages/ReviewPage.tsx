import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Badge, Button, Card, Checkbox, DescriptionList, Dialog, LoadingBlock, TextArea } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { consoleApi, ConsoleApiError, type DecisionKind, type DecisionResponse, type RequestDetail } from "../api/client";
import { refusalMessage } from "../app/errors";
import { LocalizedTextView } from "../app/ErrorText";
import { approvalChip, codedList, formatDateTime, formatNumber, identitySummary, stateLabel } from "../app/format";
import { RoleLabel, stateNode } from "../app/labels";
import { navigate } from "../app/router";
import { useConsoleSession } from "../app/session";
import { t as currentText, useText } from "../i18n";
import { AssuranceText, ErrorStatus, MAX_JUSTIFICATION, MIN_JUSTIFICATION, StatementCard, SuccessBanner, SyntheticDecisionNotice, useJustification } from "./DecisionParts";

type TextFn = ReturnType<typeof useText>;

const verbs = (t: TextFn): Record<DecisionKind, { title: string; confirm: string; variant: "primary" | "danger" | "secondary" }> => ({
  approve: { title: t("console.review.dialog.approveTitle"), confirm: t("console.decision.recordMyApproval"), variant: "primary" },
  reject: { title: t("console.review.dialog.rejectTitle"), confirm: t("console.decision.rejectRequest"), variant: "danger" },
  withdraw: { title: t("console.decision.withdrawTitle"), confirm: t("console.decision.withdrawMyApproval"), variant: "secondary" },
});

/** What the Authority reported, in the words of the screen. Only a confirmed response produces a success message. */
export function successMessage(kind: DecisionKind, response: DecisionResponse, t: TextFn = currentText): string {
  const recorded = formatNumber(response.approvalsRecorded);
  const required = formatNumber(response.approvalsRequired);
  if (kind === "approve") {
    return response.outcome === "Approved" ? t("console.review.success.approved", { required }) : t("console.decision.success.approvalRecorded", { recorded, required });
  }
  if (kind === "withdraw") {
    return t("console.decision.success.withdrawn");
  }
  return t("console.decision.success.rejected");
}

/** Review details: the operator reads the Authority's current request and statement fingerprint, then decides through the BFF. No evidence is built here. */
export function ReviewPage({ organizationId, requestId }: { organizationId: string; requestId: string }) {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  // Every view of the details is audited by the Authority, so the page fetches once per visit and again only on an explicit reload or after a decision.
  const detail = useQuery({ queryKey: ["detail", organizationId, requestId], queryFn: () => consoleApi.detail(organizationId, requestId), staleTime: Infinity, gcTime: 0 });
  const [justification, setJustification] = useState("");
  const [dialog, setDialog] = useState<DecisionKind | null>(null);
  const [reviewed, setReviewed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [success, setSuccess] = useState<{ kind: DecisionKind; response: DecisionResponse } | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);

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

  const open = (kind: DecisionKind) => {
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
      const response = await consoleApi.decide(kind, organizationId, requestId, { expectedStatementSha256: data.statementSha256, justification: trimmed });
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
          // Changed, expired, not pending: show the current request, never the stale one.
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
        {t("console.review.reloadRequest")}
      </Button>
    ) : undefined;
  const dialogVerbs = verbs(t);
  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={() => navigate("/platform/approvals")}>
          {t("console.review.back")}
        </Button>
        <h1 ref={headingRef} tabIndex={-1} className="mt-1 text-2xl font-semibold">
          {t("console.review.heading")}
        </h1>
      </div>
      {detail.isLoading ? <LoadingBlock label={t("console.common.loadingRequest")} /> : null}
      {detail.isError ? <ErrorStatus error={detail.error} action={reloadAction} /> : null}
      {success ? <SuccessBanner>{successMessage(success.kind, success.response, t)}</SuccessBanner> : null}
      {failure ? <ErrorStatus error={failure} action={reloadAction} /> : null}
      {data ? <ReviewBody data={data} justification={justification} onJustification={setJustification} justificationError={justificationError} justificationHelp={help} justificationOk={justificationOk} onDecide={open} onReload={() => void reload()} reloading={detail.isFetching} /> : null}
      {data && dialog ? (
        <Dialog
          open
          onOpenChange={(next) => !next && setDialog(null)}
          locked={busy}
          title={dialogVerbs[dialog].title}
          description={t("console.decision.dialogCheckRequest")}
          footer={
            <>
              <Button variant="secondary" onClick={() => setDialog(null)} disabled={busy}>
                {t("console.common.cancel")}
              </Button>
              <Button variant={dialogVerbs[dialog].variant} busy={busy} disabled={!reviewed} onClick={() => void submit()}>
                {dialogVerbs[dialog].confirm}
              </Button>
            </>
          }
        >
          <DescriptionList
            items={[
              { term: t("console.common.organization"), detail: data.request.organizationDisplayName },
              { term: t("console.review.requestedMember"), detail: t("console.review.memberWithIdentity", { name: data.request.displayNameHint, subject: identitySummary(data.request.target).subject }) },
              { term: t("console.approvals.requestedRole"), detail: <RoleLabel role={data.request.initialRoleName} /> },
              { term: t("console.decision.requestFingerprint"), detail: <code className="break-all text-help">{data.statementSha256.slice(0, 16)}…</code> },
              { term: t("console.common.yourJustification"), detail: <span className="whitespace-pre-wrap">{trimmed}</span> },
            ]}
          />
          <SyntheticDecisionNotice />
          <Checkbox label={t("console.decision.reviewedRequest")} checked={reviewed} onCheckedChange={setReviewed} />
        </Dialog>
      ) : null}
    </div>
  );
}

function ReviewBody({
  data,
  justification,
  onJustification,
  justificationError,
  justificationHelp,
  justificationOk,
  onDecide,
  onReload,
  reloading,
}: {
  data: RequestDetail;
  justification: string;
  onJustification: (value: string) => void;
  justificationError: string | undefined;
  justificationHelp: string;
  justificationOk: boolean;
  onDecide: (kind: DecisionKind) => void;
  onReload: () => void;
  reloading: boolean;
}) {
  const t = useText();
  const language = useRenderedLanguage();
  const { request } = data;
  const consequences = codedList("consequence", data.consequenceItems, data.consequences);
  const target = identitySummary(request.target);
  const requester = identitySummary(request.requestedBy);
  const chip = approvalChip(request);
  const expired = Date.parse(request.expiresOn) <= Date.now();
  const pending = request.requestState === "Pending" && !expired;
  const eligibility = data.myEligibility;
  const refusal = refusalMessage(eligibility.refusalCode);
  const reason = (allowed: boolean, fallback: string): string | null =>
    allowed ? null : !pending ? (expired ? t("console.review.reason.expired") : t("console.review.reason.state", { state: stateLabel(request.requestState) })) : (refusal ?? fallback);
  const approveWhy = reason(eligibility.canApprove, t("console.review.reason.cannotApprove"));
  const rejectWhy = reason(eligibility.canReject, t("console.review.reason.cannotReject"));
  const withdrawWhy = reason(eligibility.canWithdraw, t("console.review.reason.cannotWithdraw"));
  const canApprove = pending && eligibility.canApprove && justificationOk;
  const canReject = pending && eligibility.canReject && justificationOk;
  const canWithdraw = pending && eligibility.canWithdraw && justificationOk;

  return (
    <>
      <div className="grid gap-4 lg:grid-cols-2">
        <Card title={t("console.review.requestCard")}>
          <DescriptionList
            items={[
              { term: t("console.common.organization"), detail: request.organizationDisplayName },
              {
                term: t("console.review.requestedMember"),
                detail: (
                  <>
                    <span className="font-medium">{request.displayNameHint}</span>
                    <br />
                    <span className="text-help text-muted">
                      {t("console.review.verifiedIdentity", { subject: target.subject })}
                      {target.issuer ? ` · ${target.issuer}` : ""}
                    </span>
                  </>
                ),
              },
              { term: t("console.approvals.requestedRole"), detail: <RoleLabel role={request.initialRoleName} /> },
              {
                term: t("console.review.requestedBy"),
                detail: (
                  <span>
                    {requester.subject}
                    {requester.issuer ? <span className="text-help text-muted"> · {requester.issuer}</span> : null}
                  </span>
                ),
              },
              { term: t("console.review.ownerJustification"), detail: <span className="whitespace-pre-wrap">{data.requestReason}</span> },
              { term: t("console.review.submitted"), detail: formatDateTime(request.requestedOn) },
              { term: t("console.common.expires"), detail: formatDateTime(request.expiresOn) },
              { term: t("console.common.status"), detail: <Badge tone={chip.tone}>{request.requestState === "Pending" ? t("console.review.pendingStatus", { progress: chip.text }) : chip.text}</Badge> },
              { term: t("console.review.requestId"), detail: <code className="break-all text-help">{request.requestId}</code> },
            ]}
          />
          {data.replacesRequestId ? <p className="text-help text-muted">{t("console.review.replaces", { requestId: data.replacesRequestId })}</p> : null}
        </Card>
        <div className="flex flex-col gap-4">
          <Card title={t("console.review.consequencesTitle")}>
            {language !== "en" && consequences.some((c) => c.english) ? <p className="text-help text-muted">{t("console.review.consequencesSource")}</p> : null}
            <ul className="list-disc space-y-1 pl-5 text-sm">
              {consequences.map((c, index) => (
                <li key={`${index}-${c.text}`}>
                  <LocalizedTextView value={c} />
                </li>
              ))}
            </ul>
          </Card>
          <Card title={t("console.common.approvals")}>
            {data.approvals.length === 0 ? (
              <p className="text-sm text-muted">{t("console.review.noApprovals", { recorded: formatNumber(request.approvalStatus.recorded), required: formatNumber(request.approvalStatus.required) })}</p>
            ) : (
              <ul className="flex flex-col gap-3">
                {data.approvals.map((a) => (
                  <li key={a.approvalId} className="rounded-control border border-line p-3">
                    <p className="font-medium">
                      {a.operatorDisplayName} {a.isMine ? <Badge tone="info">{t("console.common.you")}</Badge> : null} <Badge tone={a.state === "Pending" ? "warning" : "neutral"}>{stateNode(a.state)}</Badge>
                    </p>
                    <p className="text-help text-muted">
                      {identitySummary(a.operatorIdentity).subject} · {formatDateTime(a.recordedOn)}
                    </p>
                    <p className="mt-1 whitespace-pre-wrap text-sm">{a.justification}</p>
                  </li>
                ))}
              </ul>
            )}
          </Card>
        </div>
      </div>
      <StatementCard
        statementSha256={data.statementSha256}
        statementJson={data.statementJson}
        full
        actions={
          <Button variant="secondary" size="sm" onClick={onReload} busy={reloading}>
            {t("console.review.reloadRequest")}
          </Button>
        }
      />
      <Card title={t("console.decision.yourDecision")}>
        <AssuranceText mode={data.evidenceAssuranceMode} value={data.evidenceAssurance} />
        <TextArea
          label={t("console.common.yourJustification")}
          required
          rows={3}
          value={justification}
          maxLength={MAX_JUSTIFICATION + 100}
          onChange={(event) => onJustification(event.target.value)}
          error={justificationError}
          helpText={justificationHelp}
          disabled={!pending}
        />
        <div className="flex flex-wrap gap-2">
          <Button variant="primary" disabled={!canApprove} onClick={() => onDecide("approve")}>
            {t("console.decision.approve")}
          </Button>
          <Button variant="danger" disabled={!canReject} onClick={() => onDecide("reject")}>
            {t("console.decision.reject")}
          </Button>
          {eligibility.canWithdraw ? (
            <Button variant="secondary" disabled={!canWithdraw} onClick={() => onDecide("withdraw")}>
              {t("console.decision.withdrawMyApproval")}
            </Button>
          ) : null}
        </div>
        <ul className="space-y-1 text-help text-muted" aria-label={t("console.decision.whyUnavailable")}>
          {approveWhy ? <li>{t("console.decision.unavailable.approve", { reason: approveWhy })}</li> : null}
          {rejectWhy ? <li>{t("console.decision.unavailable.reject", { reason: rejectWhy })}</li> : null}
          {pending && !justificationOk ? <li>{t("console.decision.enterJustification", { min: formatNumber(MIN_JUSTIFICATION), max: formatNumber(MAX_JUSTIFICATION) })}</li> : null}
          {eligibility.canWithdraw ? null : withdrawWhy && pending ? <li>{t("console.decision.unavailable.withdraw", { reason: withdrawWhy })}</li> : null}
        </ul>
      </Card>
    </>
  );
}
