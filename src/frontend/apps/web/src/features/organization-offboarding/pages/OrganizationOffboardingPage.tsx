import { Badge, Button, Checkbox, DataTable, Section, StatusMessage, TextArea, useFormatter, type DataTableColumn } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { OrganizationLayout } from "../../organizations";
import { ErrorPanel } from "../../support";
import { offboardingQueryKey, useOffboardingApi, type OrganizationOffboardingCaseResponse, type OrganizationOffboardingReceiptClassResponse } from "../api/offboardingApi";
import { lookup, useText } from "../i18n";

const REASON_MIN = 10;
const REASON_MAX = 500;

type Tone = "info" | "success" | "warning" | "danger" | "neutral";
const tone = (state: string): Tone => (state === "Completed" ? "success" : state === "Failed" ? "danger" : state === "Withdrawn" || state === "Cancelled" ? "neutral" : state === "Paused" ? "warning" : "info");

/** A server code in words (states, stages, holds, receipt statuses); the code itself only when no text exists. */
const codeText = (prefix: string, code: string): string => lookup(`offboarding.${prefix}.${code}`) ?? code;

/** The explanation form shared by the request and the withdrawal (10 to 500 characters and the step-up confirmation). */
function ReasonForm({ label, submit, busy, error, onSubmit }: { label: string; submit: string; busy: boolean; error: unknown; onSubmit: (reason: string, stepUp: boolean) => void }) {
  const t = useText();
  const formatter = useFormatter();
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const trimmed = reason.trim();
  const valid = trimmed.length >= REASON_MIN && trimmed.length <= REASON_MAX;
  return (
    <form
      className="flex flex-col gap-3"
      noValidate
      onSubmit={(event) => {
        event.preventDefault();
        if (valid && stepUp) onSubmit(trimmed, stepUp);
      }}
    >
      <TextArea
        label={label}
        required
        rows={3}
        value={reason}
        maxLength={REASON_MAX + 100}
        onChange={(event) => setReason(event.target.value)}
        error={reason.length > 0 && !valid ? t("offboarding.request.reasonLength", { minimum: formatter.number(REASON_MIN), maximum: formatter.number(REASON_MAX) }) : undefined}
        helpText={t("offboarding.request.reasonHelp", { count: formatter.number(trimmed.length), maximum: formatter.number(REASON_MAX) })}
      />
      <Checkbox label={t("offboarding.request.stepUp")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("offboarding.request.stepUpHelp")} />
      {error ? <ErrorPanel error={error} /> : null}
      <Button type="submit" variant="danger" className="self-start" busy={busy} disabled={!valid || !stepUp}>
        {submit}
      </Button>
    </form>
  );
}

function Receipt({ caseId }: { caseId: string }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useOffboardingApi();
  const receipt = useQuery({ queryKey: [...offboardingQueryKey, "receipt", caseId], queryFn: ({ signal }) => api.receipt(caseId, signal), staleTime: Infinity });
  const columns: Array<DataTableColumn<OrganizationOffboardingReceiptClassResponse>> = [
    { key: "class", header: t("offboarding.receipt.class"), isRowHeader: true, render: (c) => <code className="break-all">{c.className}</code> },
    { key: "status", header: t("offboarding.receipt.status"), render: (c) => codeText("receiptStatus", c.status) },
    { key: "scheduled", header: t("offboarding.receipt.scheduled"), render: (c) => (c.scheduledDeletionOn ? formatter.instant(c.scheduledDeletionOn) : t("offboarding.receipt.notScheduled")) },
    { key: "counts", header: t("offboarding.receipt.counts"), render: (c) => (c.deletedCount === null && c.retainedCount === null ? "—" : `${formatter.number(Number(c.deletedCount ?? 0))} / ${formatter.number(Number(c.retainedCount ?? 0))}`) },
  ];
  if (receipt.isLoading) return <p className="m-0 text-body-copy">{t("offboarding.receipt.loading")}</p>;
  if (receipt.isError) return <ErrorPanel error={receipt.error} onRetry={() => void receipt.refetch()} />;
  const data = receipt.data;
  if (!data) return null;
  return (
    <div className="flex flex-col gap-3">
      <p className="m-0 text-body-copy">
        {t("offboarding.receipt.fingerprint")}: <code className="break-all">{data.receiptSha256}</code>
      </p>
      <p className="m-0 text-body-copy">{t("offboarding.receipt.attestations", { count: formatter.number(data.attestations.length) })}</p>
      <DataTable caption={t("offboarding.receipt.title")} columns={columns} rows={data.classes} rowKey={(c) => c.className} />
    </div>
  );
}

function CaseDetails({ c }: { c: OrganizationOffboardingCaseResponse }) {
  const t = useText();
  const formatter = useFormatter();
  const times: Array<[string, string | null]> = [
    ["requestedOn", c.requestedOn],
    ["verifiedOn", c.verifiedOn],
    ["approvedOn", c.approvedOn],
    ["frozenOn", c.frozenOn],
    ["exportedOn", c.exportedOn],
    ["holdsEvaluatedOn", c.holdsEvaluatedOn],
    ["revokedOn", c.revokedOn],
    ["dispositionReportedOn", c.dispositionReportedOn],
    ["completedOn", c.completedOn],
    ["closedOn", c.closedOn],
  ];
  return (
    <>
      <div className="flex flex-wrap gap-2">
        <Badge tone={tone(c.state)}>{codeText("state", c.state)}</Badge>
        {c.interruptedState ? <Badge tone="neutral">{t("offboarding.status.interrupted", { state: codeText("state", c.interruptedState) })}</Badge> : null}
      </div>
      <dl className="m-0 grid grid-cols-[max-content_minmax(0,1fr)] gap-x-4 gap-y-1 text-body-copy">
        <dt className="text-muted">{t("offboarding.status.nextStage")}</dt>
        <dd className="m-0">{c.nextStage ? codeText("stage", c.nextStage) : t("offboarding.status.noNextStage")}</dd>
        <dt className="text-muted">{t("offboarding.status.requestedBy")}</dt>
        <dd className="m-0 break-words">
          <bdi dir="auto">{c.requestedByDisplayName}</bdi>
        </dd>
        <dt className="text-muted">{t("offboarding.status.reason")}</dt>
        <dd className="m-0 whitespace-pre-wrap break-words" dir="auto">
          {c.reason}
        </dd>
        {c.legalHoldDetermination ? (
          <>
            <dt className="text-muted">{t("offboarding.status.legalHold")}</dt>
            <dd className="m-0">{codeText("hold", c.legalHoldDetermination)}</dd>
          </>
        ) : null}
        {times
          .filter(([, value]) => value !== null)
          .map(([key, value]) => (
            <div key={key} className="contents">
              <dt className="text-muted">{codeText("time", key)}</dt>
              <dd className="m-0">{formatter.instant(value!)}</dd>
            </div>
          ))}
      </dl>
      {c.revokedOn ? (
        <StatusMessage tone="info" title={codeText("state", "Revoked")}>
          {t("offboarding.status.revokedNotice")}
        </StatusMessage>
      ) : c.frozenOn && c.state !== "Cancelled" ? (
        <StatusMessage tone="warning" title={codeText("state", "Frozen")}>
          {t("offboarding.status.frozenNotice")}
        </StatusMessage>
      ) : null}
    </>
  );
}

/**
 * C17 organization offboarding (PB-13): the owner's page. Every state is the Authority's (a business-database flag can never show a case
 * as frozen, revoked or completed); the page renders only what the server returns, refreshes on demand and confirms a request or a
 * withdrawal only after the server recorded it. There is no instant delete: operators approve every stage, two of them for destructive ones.
 */
export function OrganizationOffboardingPage() {
  const t = useText();
  const api = useOffboardingApi();
  const queryClient = useQueryClient();
  const status = useQuery({ queryKey: offboardingQueryKey, queryFn: ({ signal }) => api.get(signal) });
  const [confirmation, setConfirmation] = useState<string | null>(null);
  const [showReceipt, setShowReceipt] = useState(false);
  const done = async (message: string) => {
    setConfirmation(message);
    await queryClient.invalidateQueries({ queryKey: offboardingQueryKey });
  };
  const request = useMutation({ mutationFn: ({ reason, stepUp }: { reason: string; stepUp: boolean }) => api.request(reason, stepUp), onSuccess: () => done(t("offboarding.request.recorded")) });
  const withdraw = useMutation({
    mutationFn: ({ caseId, reason, stepUp }: { caseId: string; reason: string; stepUp: boolean }) => api.withdraw(caseId, reason, stepUp),
    onSuccess: () => done(t("offboarding.withdraw.recorded")),
  });

  const data = status.data;
  const current = data?.case ?? null;
  const closed = current !== null && (current.state === "Withdrawn" || current.state === "Cancelled");
  return (
    <OrganizationLayout title={t("offboarding.page.title")} lead={t("offboarding.page.lead")}>
      {/* P1 (G0 row 15): the stacked grouping cards are sections on the open frame; every workflow step, message and the danger-toned request stay as they were. */}
      <Section
        title={t("offboarding.status.title")}
        actions={
          <Button variant="secondary" size="sm" busy={status.isFetching} onClick={() => void status.refetch()}>
            {t("offboarding.status.refresh")}
          </Button>
        }
      >
        <div aria-live="polite">{confirmation ? <StatusMessage tone="success" title={confirmation} /> : null}</div>
        {status.isLoading ? <p className="m-0 text-body-copy">{t("offboarding.status.loading")}</p> : null}
        {status.isError ? <ErrorPanel error={status.error} onRetry={() => void status.refetch()} /> : null}
        {data && !current ? <p className="m-0 text-body-copy">{data.canRequest ? t("offboarding.status.none") : t("offboarding.status.notOwner")}</p> : null}
        {current ? <CaseDetails c={current} /> : null}
      </Section>
      {current?.receiptAvailable ? (
        <Section title={t("offboarding.receipt.title")}>
          {showReceipt ? (
            <Receipt caseId={current.caseId} />
          ) : (
            <Button variant="secondary" className="self-start" onClick={() => setShowReceipt(true)}>
              {t("offboarding.receipt.show")}
            </Button>
          )}
        </Section>
      ) : null}
      {current?.canWithdraw ? (
        <Section title={t("offboarding.withdraw.title")}>
          <ReasonForm
            label={t("offboarding.withdraw.reasonLabel")}
            submit={t("offboarding.withdraw.submit")}
            busy={withdraw.isPending}
            error={withdraw.error}
            onSubmit={(reason, stepUp) => withdraw.mutate({ caseId: current.caseId, reason, stepUp })}
          />
        </Section>
      ) : null}
      {data?.canRequest && (current === null || closed) ? (
        <Section title={t("offboarding.request.title")}>
          <p className="m-0 text-body-copy">{t("offboarding.request.intro")}</p>
          <ReasonForm label={t("offboarding.request.reasonLabel")} submit={t("offboarding.request.submit")} busy={request.isPending} error={request.error} onSubmit={(reason, stepUp) => request.mutate({ reason, stepUp })} />
        </Section>
      ) : null}
    </OrganizationLayout>
  );
}
