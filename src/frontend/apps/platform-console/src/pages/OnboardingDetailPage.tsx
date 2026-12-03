import { Badge, Button, Card, Checkbox, DescriptionList, Dialog, LoadingBlock, StatusMessage, TextArea } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { consoleApi, ConsoleApiError, type OnboardingDecisionKind, type OnboardingDecisionResponse, type OnboardingDetail } from "../api/client";
import { refusalMessage } from "../app/errors";
import { LocalizedTextView } from "../app/ErrorText";
import { formatDateTime, formatNumber, identitySummary, keyCustodyDetail } from "../app/format";
import { closureReasonNode, stateNode, Template, verificationMethodNode } from "../app/labels";
import { navigate, organizationPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { t as currentText, useText } from "../i18n";
import { AssuranceText, ErrorStatus, MAX_JUSTIFICATION, MIN_JUSTIFICATION, StatementCard, SuccessBanner, SyntheticDecisionNotice, useJustification } from "./DecisionParts";
import { OnboardingRequestDefaults } from "./OnboardingRequestDefaults";
import { displayStateTone } from "./OnboardingQueuePage";

type TextFn = ReturnType<typeof useText>;

/** The development key-custody command (a technical command line, never translated). */
const PROVISION_KEY_COMMAND = "devstack.py onboarding provision-key";

const verbs = (t: TextFn): Record<OnboardingDecisionKind, { title: string; confirm: string; variant: "primary" | "danger" | "secondary" }> => ({
  approve: { title: t("console.onboardingDetail.dialog.approveTitle"), confirm: t("console.decision.recordMyApproval"), variant: "primary" },
  reject: { title: t("console.onboardingDetail.dialog.rejectTitle"), confirm: t("console.decision.rejectRequest"), variant: "danger" },
  withdraw: { title: t("console.decision.withdrawTitle"), confirm: t("console.decision.withdrawMyApproval"), variant: "secondary" },
  cancel: { title: t("console.onboardingDetail.dialog.cancelTitle"), confirm: t("console.onboardingDetail.cancelRequest"), variant: "danger" },
  initialize: { title: t("console.onboardingDetail.dialog.initializeTitle"), confirm: t("console.onboardingDetail.initialize"), variant: "primary" },
});

/** What the Authority reported, in the words of the screen. Only a confirmed response produces a success message. */
export function onboardingSuccessMessage(kind: OnboardingDecisionKind, response: OnboardingDecisionResponse, t: TextFn = currentText): string {
  const recorded = formatNumber(response.approvalsRecorded);
  const required = formatNumber(response.approvalsRequired);
  switch (kind) {
    case "approve":
      return response.outcome === "Approved" ? t("console.onboardingDetail.success.approved", { required }) : t("console.decision.success.approvalRecorded", { recorded, required });
    case "withdraw":
      return t("console.decision.success.withdrawn");
    case "reject":
      return t("console.decision.success.rejected");
    case "cancel":
      return t("console.onboardingDetail.success.cancelled");
    default:
      return t("console.onboardingDetail.success.initialized");
  }
}

const STEP_KEYS = ["console.onboardingDetail.step.awaitingApproval", "console.onboardingDetail.step.approved", "console.onboardingDetail.step.keyProvisioning", "console.onboardingDetail.step.initialized", "console.onboardingDetail.step.active"] as const;
/** Index of the step the request is on; terminal closures have none. */
const currentStep = (displayState: string): number => ({ AwaitingApproval: 0, AwaitingKeyProvisioning: 2, Activating: 3, Active: 4 })[displayState] ?? -1;

function Stepper({ displayState }: { displayState: string }) {
  const t = useText();
  const current = currentStep(displayState);
  return (
    <ol aria-label={t("console.onboardingDetail.progressLabel")} className="grid list-none gap-2 p-0 sm:grid-cols-5">
      {STEP_KEYS.map((key, index) => {
        const stateText =
          current < 0
            ? t("console.onboardingDetail.step.notReached")
            : index < current || (index === current && displayState === "Active")
              ? t("console.onboardingDetail.step.done")
              : index === current
                ? t("console.onboardingDetail.step.current")
                : t("console.onboardingDetail.step.upcoming");
        return (
          <li key={key} aria-current={index === current ? "step" : undefined} className={`rounded-control border p-3 text-sm ${index === current ? "border-2 border-primary font-semibold" : "border-line"}`}>
            <span className="block">{t(key)}</span>
            <span className="block text-help text-muted">{stateText}</span>
          </li>
        );
      })}
    </ol>
  );
}

/** PG-074 details: the operator reads the Authority's current request and statement fingerprint, then decides through the BFF. */
export function OnboardingDetailPage({ requestId }: { requestId: string }) {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  // Every view is audited by the Authority: fetch once per visit, and again only on an explicit refresh or after a decision.
  const detail = useQuery({ queryKey: ["onboarding-detail", requestId], queryFn: () => consoleApi.onboardingDetail(requestId), staleTime: Infinity, gcTime: 0 });
  const [justification, setJustification] = useState("");
  const [dialog, setDialog] = useState<OnboardingDecisionKind | null>(null);
  const [reviewed, setReviewed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [success, setSuccess] = useState<{ kind: OnboardingDecisionKind; response: OnboardingDecisionResponse } | null>(null);
  const [copied, setCopied] = useState(false);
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

  const open = (kind: OnboardingDecisionKind) => {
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
      const response = await consoleApi.decideOnboarding(kind, requestId, { expectedStatementSha256: data.statementSha256, justification: trimmed });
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
          // Changed, expired, not pending, key missing: show the current request, never the stale one.
          void detail.refetch();
        }
      }
    } finally {
      setBusy(false);
    }
  };

  const copyKeyName = async (keyName: string) => {
    try {
      await navigator.clipboard.writeText(keyName);
      setCopied(true);
    } catch {
      setCopied(false);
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
        <Button variant="ghost" size="sm" onClick={() => navigate("/platform/onboarding")}>
          {t("console.onboarding.back")}
        </Button>
        <h1 ref={headingRef} tabIndex={-1} className="mt-1 text-2xl font-semibold">
          {t("console.onboardingDetail.heading")}
        </h1>
      </div>
      {detail.isLoading ? <LoadingBlock label={t("console.common.loadingRequest")} /> : null}
      {detail.isError ? <ErrorStatus error={detail.error} action={reloadAction} /> : null}
      {success ? <SuccessBanner>{onboardingSuccessMessage(success.kind, success.response, t)}</SuccessBanner> : null}
      {failure ? <ErrorStatus error={failure} action={reloadAction} /> : null}
      {data ? (
        <DetailBody
          data={data}
          justification={justification}
          onJustification={setJustification}
          justificationError={justificationError}
          justificationHelp={help}
          justificationOk={justificationOk}
          onDecide={open}
          onReload={() => void reload()}
          reloading={detail.isFetching}
          copied={copied}
          onCopy={(name) => void copyKeyName(name)}
        />
      ) : null}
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
              { term: t("console.onboardingNew.initialOwners"), detail: formatNumber(data.owners.length) },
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

function DetailBody({
  data,
  justification,
  onJustification,
  justificationError,
  justificationHelp,
  justificationOk,
  onDecide,
  onReload,
  reloading,
  copied,
  onCopy,
}: {
  data: OnboardingDetail;
  justification: string;
  onJustification: (value: string) => void;
  justificationError: string | undefined;
  justificationHelp: string;
  justificationOk: boolean;
  onDecide: (kind: OnboardingDecisionKind) => void;
  onReload: () => void;
  reloading: boolean;
  copied: boolean;
  onCopy: (keyName: string) => void;
}) {
  const t = useText();
  const e = data.myEligibility;
  const stateTone = displayStateTone(data.displayState);
  const awaitingKey = data.state === "AwaitingKeyCustody" || data.displayState === "AwaitingKeyProvisioning";
  const pending = data.displayState === "AwaitingApproval";
  const anyAction = e.canApprove || e.canWithdraw || e.canReject || e.canCancel || e.canInitialize;
  const approveWhy = !e.canApprove && pending ? (refusalMessage(e.approveRefusalCode) ?? t("console.onboardingDetail.reason.cannotApprove")) : null;
  const initializeWhy = !e.canInitialize && awaitingKey ? (refusalMessage(e.initializeRefusalCode) ?? t("console.onboardingDetail.reason.cannotInitialize")) : null;
  const closed = currentStep(data.displayState) < 0;
  const custody = data.keyCustody;
  const custodyDetail = keyCustodyDetail(custody.detailCode, custody.detail);
  const refreshButton = (
    <Button variant="secondary" size="sm" onClick={onReload} busy={reloading}>
      {t("console.common.refresh")}
    </Button>
  );
  return (
    <>
      <Card title={t("console.common.progress")}>
        <Stepper displayState={data.displayState} />
        <p className="text-sm">
          {t("console.common.statusLabel")} <Badge tone={stateTone}>{stateNode(data.displayState)}</Badge>
          {closed && data.closureReason ? <span> · {closureReasonNode(data.closureReason)}</span> : null}
        </p>
        {closed && data.closureJustification ? <p className="whitespace-pre-wrap text-sm">{data.closureJustification}</p> : null}
        {data.lastInitializationFailureCode ? (
          <StatusMessage tone="warning" title={t("console.onboardingDetail.lastFailureTitle")}>
            {data.lastInitializationFailureOn
              ? t("console.onboardingDetail.lastFailureAt", { code: data.lastInitializationFailureCode, time: formatDateTime(data.lastInitializationFailureOn) })
              : t("console.onboardingDetail.lastFailure", { code: data.lastInitializationFailureCode })}
          </StatusMessage>
        ) : null}
      </Card>
      <div className="grid gap-4 lg:grid-cols-2">
        <Card title={t("console.review.requestCard")}>
          <DescriptionList
            items={[
              { term: t("console.common.organization"), detail: data.organizationDisplayName },
              { term: t("console.common.identityIssuer"), detail: <span className="break-all">{data.identityIssuerUri}</span> },
              { term: t("console.common.createdBy"), detail: data.createdByOperatorDisplayName },
              { term: t("console.common.justification"), detail: <span className="whitespace-pre-wrap">{data.justification}</span> },
              { term: t("console.common.created"), detail: formatDateTime(data.createdOn) },
              { term: t("console.common.expires"), detail: formatDateTime(data.expiresOn) },
              ...(data.approvedOn ? [{ term: t("console.onboardingDetail.approvedOn"), detail: formatDateTime(data.approvedOn) }] : []),
              ...(data.initializedOn ? [{ term: t("console.onboardingDetail.initializedOn"), detail: formatDateTime(data.initializedOn) }] : []),
              { term: t("console.review.requestId"), detail: <code className="break-all text-help">{data.requestId}</code> },
            ]}
          />
        </Card>
        <Card title={t("console.common.approvals")}>
          <p className="text-sm">{t("console.common.approvalsRecorded", { recorded: formatNumber(data.approvalsRecorded), required: formatNumber(data.approvalsRequired) })}</p>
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
      <Card title={t("console.onboardingNew.initialOwners")}>
        <ul aria-label={t("console.onboardingNew.initialOwners")} className="flex list-none flex-col gap-2 p-0">
          {data.owners.map((o) => {
            const identity = identitySummary(o);
            return (
              <li key={o.authorityUserId} className="rounded-control border border-line p-3">
                <p className="break-words font-medium">{o.displayNameHint}</p>
                <p className="break-words text-help text-muted">
                  {identity.subject} · {identity.issuer}
                </p>
                <p className="text-help"><Template messageKey="console.common.verifiedBy" values={{ method: verificationMethodNode(o.verificationMethod), reference: o.verificationReference }} /></p>
                {o.memberOfOtherOrganizations ? <p className="text-help">{t("console.onboardingDetail.memberElsewhere")}</p> : null}
              </li>
            );
          })}
        </ul>
      </Card>
      <OnboardingRequestDefaults statementJson={data.statementJson} />
      <StatementCard statementSha256={data.statementSha256} statementJson={data.statementJson} actions={refreshButton} />
      {awaitingKey ? (
        <Card title={t("console.onboardingDetail.keyCustody")}>
          <DescriptionList
            items={[
              { term: t("console.onboardingDetail.keyName"), detail: <code className="break-all">{custody.keyName}</code> },
              { term: t("console.onboardingDetail.keyStatus"), detail: <Badge tone={custody.status === "Ready" ? "success" : custody.status === "Missing" ? "warning" : "danger"}>{stateNode(custody.status)}</Badge> },
              ...(data.keyCustodyExpiresOn ? [{ term: t("console.onboardingDetail.custodyDeadline"), detail: formatDateTime(data.keyCustodyExpiresOn) }] : []),
            ]}
          />
          <div className="flex flex-wrap items-center gap-2">
            <Button variant="secondary" size="sm" onClick={() => onCopy(custody.keyName)}>
              {t("console.onboardingDetail.copyKeyName")}
            </Button>
            <span role="status" className="text-help text-muted">
              {copied ? t("console.onboardingDetail.keyNameCopied") : ""}
            </span>
          </div>
          {custody.status === "Missing" ? (
            <p className="text-sm">
              {t("console.onboardingDetail.waitingForCustody")} <code className="break-all">{PROVISION_KEY_COMMAND} {data.requestId}</code> {t("console.onboardingDetail.developmentOnly")}
            </p>
          ) : custody.status === "Ready" ? (
            <p className="text-sm font-medium">{t("console.onboardingDetail.keyReady")}</p>
          ) : (
            <p className="text-sm">
              {custody.status === "Invalid" ? t("console.onboardingDetail.keyInvalid") : t("console.onboardingDetail.keyUnavailable")}
              {custodyDetail ? (
                <span className="mt-1 block text-help">
                  {custodyDetail.english ? t("console.onboardingDetail.custodyDetail") : t("console.onboardingDetail.custodyDetailCoded")} <LocalizedTextView value={custodyDetail} />
                </span>
              ) : null}
            </p>
          )}
        </Card>
      ) : null}
      {data.activation ? (
        <Card title={t("console.common.activation")} actions={refreshButton}>
          <p className="text-sm" role="status">
            {data.activation.status === "Active"
              ? t("console.common.organizationActive")
              : data.activation.status === "Activating"
                ? t("console.onboardingDetail.activating")
                : t("console.onboardingDetail.quarantined")}
          </p>
          <DescriptionList
            items={[
              { term: t("console.common.status"), detail: <Badge tone={displayStateTone(data.activation.status)}>{stateNode(data.activation.status)}</Badge> },
              { term: t("console.common.authorizationRevision"), detail: String(data.activation.authorizationRevision) },
              { term: t("console.common.projectionAppliedRevision"), detail: String(data.activation.projectionAppliedRevision) },
            ]}
          />
          <Button variant="secondary" size="sm" className="self-start" onClick={() => navigate(organizationPath(data.organizationId))}>
            {t("console.common.viewOrganization")}
          </Button>
        </Card>
      ) : null}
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
          {pending ? (
            <>
              <Button variant="primary" disabled={!e.canApprove || !justificationOk} onClick={() => onDecide("approve")}>
                {t("console.decision.approve")}
              </Button>
              <Button variant="danger" disabled={!e.canReject || !justificationOk} onClick={() => onDecide("reject")}>
                {t("console.decision.reject")}
              </Button>
            </>
          ) : null}
          {e.canWithdraw ? (
            <Button variant="secondary" disabled={!justificationOk} onClick={() => onDecide("withdraw")}>
              {t("console.decision.withdrawMyApproval")}
            </Button>
          ) : null}
          {awaitingKey ? (
            <>
              <Button variant="primary" disabled={!e.canInitialize || !justificationOk} onClick={() => onDecide("initialize")}>
                {t("console.onboardingDetail.initialize")}
              </Button>
              <Button variant="danger" disabled={!e.canCancel || !justificationOk} onClick={() => onDecide("cancel")}>
                {t("console.onboardingDetail.cancelRequest")}
              </Button>
            </>
          ) : null}
        </div>
        <ul className="space-y-1 text-help text-muted" aria-label={t("console.decision.whyUnavailable")}>
          {approveWhy ? <li>{t("console.decision.unavailable.approve", { reason: approveWhy })}</li> : null}
          {initializeWhy ? <li>{t("console.onboardingDetail.unavailable.initialize", { reason: initializeWhy })}</li> : null}
          {anyAction && !justificationOk ? <li>{t("console.decision.enterJustification", { min: formatNumber(MIN_JUSTIFICATION), max: formatNumber(MAX_JUSTIFICATION) })}</li> : null}
          {!anyAction ? <li>{closed ? t("console.onboardingDetail.noDecisionClosed") : t("console.onboardingDetail.noDecision")}</li> : null}
        </ul>
      </Card>
    </>
  );
}
