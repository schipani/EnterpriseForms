import { Badge, Button, Card, Checkbox, DataTable, DescriptionList, Dialog, LoadingBlock, Select, TextArea, TextInput, type DataTableColumn } from "@enterpriseforms/ui";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { consoleApi, ConsoleApiError } from "../api/client";
import {
  OFFBOARDING_STATUS_FILTERS,
  REEVALUATE_HOLDS_STAGE,
  TWO_PERSON_STAGES,
  type OffboardingCaseDetail,
  type OffboardingDecisionKind,
  type OffboardingDecisionResponse,
  type OffboardingListItem,
  type OffboardingStageInputs,
} from "../api/offboardingTypes";
import { formatDateTime, formatNumber, type StateTone } from "../app/format";
import { navigate, offboardingPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { lookup, useText } from "../i18n";
import { PAGE_SIZE } from "./ApprovalsPage";
import { ErrorStatus, StatementCard, SuccessBanner, SyntheticDecisionNotice, useJustification } from "./DecisionParts";
import { DestructionAcknowledgement, ExclusionInventoryCard, fidelityTone, inventoryOf, retainedEvidenceUnverified } from "./OffboardingInventory";

type TextFn = ReturnType<typeof useText>;

/** A state or stage name in words (server codes; the code itself is shown only when no text exists). */
export const offboardingStateText = (state: string): string => lookup(`console.offboarding.state.${state}`) ?? state;
export const offboardingStageText = (stage: string): string => lookup(`console.offboarding.stage.${stage}`) ?? stage;

export const offboardingTone = (state: string): StateTone =>
  state === "Completed" ? "success" : state === "Failed" ? "danger" : state === "Withdrawn" || state === "Cancelled" ? "neutral" : state === "Paused" ? "warning" : "info";

/** C17 offboarding queue: cases newest first, filtered and paged by the Authority. */
export function OffboardingQueuePage() {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const [status, setStatus] = useState<string>("All");
  const [cursors, setCursors] = useState<Array<string | undefined>>([undefined]);
  const headingRef = useRef<HTMLHeadingElement>(null);
  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => setCursors([undefined]), [status]);
  const cursor = cursors[cursors.length - 1];
  const queue = useQuery({ queryKey: ["offboarding", status, cursor ?? ""], queryFn: () => consoleApi.offboardingQueue({ status, cursor, limit: PAGE_SIZE }), placeholderData: keepPreviousData });
  useEffect(() => {
    if (queue.isSuccess) touch();
  }, [queue.isSuccess, queue.dataUpdatedAt, touch]);
  useEffect(() => {
    if (queue.isError) handleError(queue.error);
  }, [queue.isError, queue.error, handleError]);

  const columns: Array<DataTableColumn<OffboardingListItem>> = [
    { key: "organization", header: t("console.common.organization"), isRowHeader: true, render: (r) => r.organizationDisplayName },
    { key: "state", header: t("console.offboarding.stateColumn"), render: (r) => <Badge tone={offboardingTone(r.state)}>{offboardingStateText(r.state)}</Badge> },
    {
      key: "next",
      header: t("console.offboarding.nextStage"),
      render: (r) =>
        r.nextStage
          ? t("console.offboarding.nextStageProgress", { stage: offboardingStageText(r.nextStage), recorded: formatNumber(r.approvalsRecorded), required: formatNumber(r.approvalsRequired) })
          : t("console.offboarding.noOperatorStage"),
    },
    { key: "requested", header: t("console.offboarding.requestedOn"), render: (r) => formatDateTime(r.requestedOn) },
    {
      key: "actions",
      header: t("console.common.actions"),
      isActions: true,
      render: (r) => (
        <Button variant="secondary" size="sm" aria-label={t("console.common.reviewItem", { name: r.organizationDisplayName })} onClick={() => navigate(offboardingPath(r.caseId))}>
          {t("console.common.review")}
        </Button>
      ),
    },
  ];

  return (
    <div className="flex flex-col gap-4">
      <div>
        <h1 ref={headingRef} tabIndex={-1} className="text-2xl font-semibold">
          {t("console.offboarding.heading")}
        </h1>
        <p className="mt-1 text-sm text-muted">{t("console.offboarding.intro")}</p>
      </div>
      <Card
        title={t("console.offboarding.queueTitle")}
        actions={
          <Button variant="secondary" size="sm" busy={queue.isFetching} onClick={() => void queue.refetch()}>
            {t("console.offboarding.refresh")}
          </Button>
        }
      >
        <Select
          label={t("console.offboarding.statusFilter")}
          value={status}
          onValueChange={setStatus}
          options={OFFBOARDING_STATUS_FILTERS.map((value) => ({ value, label: value === "All" ? t("console.offboarding.filterAll") : offboardingStateText(value) }))}
        />
        {queue.isLoading ? <LoadingBlock label={t("console.offboarding.loading")} /> : null}
        {queue.isError ? <ErrorStatus error={queue.error} /> : null}
        {queue.data ? (
          <DataTable caption={t("console.offboarding.queueTitle")} columns={columns} rows={queue.data.items} rowKey={(r) => r.caseId} emptyMessage={t("console.offboarding.empty")} stickyActions />
        ) : null}
        <div className="flex flex-wrap gap-2">
          <Button variant="secondary" size="sm" disabled={cursors.length < 2} onClick={() => setCursors((c) => c.slice(0, -1))}>
            {t("console.offboarding.previous")}
          </Button>
          <Button variant="secondary" size="sm" disabled={!queue.data?.nextCursor} onClick={() => queue.data?.nextCursor && setCursors((c) => [...c, queue.data!.nextCursor!])}>
            {t("console.offboarding.next")}
          </Button>
        </div>
      </Card>
    </div>
  );
}

function successText(t: TextFn, response: OffboardingDecisionResponse): string {
  const invalidated = response.invalidatedApprovalIds?.length ?? 0;
  const base = successBase(t, response);
  return invalidated > 0 ? `${base} ${t("console.offboarding.success.invalidated", { count: invalidated })}` : base;
}

function successBase(t: TextFn, response: OffboardingDecisionResponse): string {
  switch (response.outcome) {
    case "ApprovalRecorded":
    case "CancelApprovalRecorded":
      return t("console.offboarding.success.approvalRecorded");
    case "StageCompleted":
      return t("console.offboarding.success.stageCompleted", { state: offboardingStateText(response.case?.case.state ?? "") });
    default:
      return t("console.offboarding.success.recorded");
  }
}

/** C17 offboarding case: the Authority's current case; each decision is previewed (exact statement), reviewed, then signed through the BFF. */
export function OffboardingDetailPage({ caseId }: { caseId: string }) {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  // Every view is recorded by the Authority: fetch once per visit, and again only on refresh or after a decision.
  const detail = useQuery({ queryKey: ["offboarding-detail", caseId], queryFn: () => consoleApi.offboardingDetail(caseId), staleTime: Infinity, gcTime: 0 });
  const [justification, setJustification] = useState("");
  const [inputs, setInputs] = useState<OffboardingStageInputs>({});
  const [dialog, setDialog] = useState<{ kind: OffboardingDecisionKind; preview: OffboardingDecisionResponse; reevaluate: boolean } | null>(null);
  const [reviewed, setReviewed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [success, setSuccess] = useState<OffboardingDecisionResponse | null>(null);
  // The inventory digest the operator acknowledged; it counts only while it equals the digest now shown, so a changed inventory clears it.
  const [ackDigest, setAckDigest] = useState<string | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const { trimmed, error: justificationError, ok: justificationOk, help } = useJustification(justification);
  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => {
    if (detail.isSuccess) touch();
  }, [detail.isSuccess, detail.dataUpdatedAt, touch]);
  useEffect(() => {
    if (detail.isError) handleError(detail.error);
  }, [detail.isError, detail.error, handleError]);

  const data = detail.data;
  const stage = data?.case.nextStage ?? null;
  const shown = data ? inventoryOf(data).inventory : null;
  const ackRequired = stage === "AuthorizeDisposition" && shown !== null && shown.destructionAcknowledgementRequired;
  const acknowledged = ackRequired && shown !== null && ackDigest === shown.inventorySha256;
  const stageInputs = (kind: OffboardingDecisionKind, reevaluate = false): OffboardingStageInputs =>
    kind === "approve"
      ? reevaluate
        ? { ...inputs, stage: REEVALUATE_HOLDS_STAGE }
        : { ...inputs, stage, placeHoldScope: null, placeHoldFormDefinitionId: null, placeHoldFormRecordId: null, ...(acknowledged && shown ? { acknowledgeDestructionWithoutTransfer: true, acknowledgedExclusionInventorySha256: shown.inventorySha256 } : {}) }
      : kind === "withdraw"
        ? { stage: data?.approvals.find((a) => a.isMine && a.state === "Valid")?.stage ?? null }
        : {};

  const open = async (kind: OffboardingDecisionKind, reevaluate = false) => {
    setFailure(null);
    setSuccess(null);
    setReviewed(false);
    setBusy(true);
    try {
      const preview = await consoleApi.previewOffboarding(caseId, kind, stageInputs(kind, reevaluate));
      touch();
      if (!preview.eligible) {
        setFailure(new ConsoleApiError(409, preview.refusalCode ?? "INVALID_REQUEST", preview.refusalDetail ?? "", false));
        return;
      }
      setDialog({ kind, preview, reevaluate });
    } catch (error) {
      if (!handleError(error)) setFailure(error);
    } finally {
      setBusy(false);
    }
  };

  const submit = async () => {
    if (!dialog) return;
    setBusy(true);
    try {
      const response = await consoleApi.decideOffboarding(caseId, dialog.kind, { ...stageInputs(dialog.kind, dialog.reevaluate), expectedStatementSha256: dialog.preview.statementSha256, justification: trimmed });
      touch();
      setDialog(null);
      setJustification("");
      setInputs({});
      setAckDigest(null);
      setSuccess(response);
      await detail.refetch();
    } catch (error) {
      setDialog(null);
      if (!handleError(error)) {
        setFailure(error);
        if (error instanceof ConsoleApiError && error.status === 409) void detail.refetch();
      }
    } finally {
      setBusy(false);
    }
  };

  // A review of the open stage answered with another inventory than the one the operator acknowledged: nothing may be signed on it.
  const ackStale = dialog !== null && dialog.kind === "approve" && ackRequired && dialog.preview.stageInventory != null && dialog.preview.stageInventory.inventorySha256 !== ackDigest;
  const decisionLabel = (kind: OffboardingDecisionKind): string => lookup(`console.offboarding.decision.${kind}`) ?? kind;
  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={() => navigate("/platform/offboarding")}>
          {t("console.offboarding.back")}
        </Button>
        <h1 ref={headingRef} tabIndex={-1} className="mt-1 text-2xl font-semibold">
          {t("console.offboarding.detailHeading")}
        </h1>
      </div>
      {detail.isLoading ? <LoadingBlock label={t("console.offboarding.loadingCase")} /> : null}
      {detail.isError ? <ErrorStatus error={detail.error} /> : null}
      <div aria-live="polite">{success ? <SuccessBanner live={false}>{successText(t, success)}</SuccessBanner> : null}</div>
      {failure ? <ErrorStatus error={failure} /> : null}
      {data ? (
        <CaseBody
          data={data}
          stage={stage}
          inputs={inputs}
          onInputs={setInputs}
          justification={justification}
          onJustification={setJustification}
          justificationError={justificationError}
          justificationHelp={help}
          canDecide={justificationOk && !busy}
          onDecide={(kind) => void open(kind)}
          onReevaluate={() => void open("approve", true)}
          onReload={() => void detail.refetch()}
          reloading={detail.isFetching}
          ackRequired={ackRequired}
          acknowledged={acknowledged}
          onAcknowledge={(value) => setAckDigest(value && shown ? shown.inventorySha256 : null)}
        />
      ) : null}
      {data && dialog ? (
        <Dialog
          open
          onOpenChange={(next) => !next && setDialog(null)}
          locked={busy}
          title={decisionLabel(dialog.kind)}
          description={t("console.decision.dialogCheckCase")}
          footer={
            <>
              <Button variant="secondary" onClick={() => setDialog(null)} disabled={busy}>
                {t("console.common.goBack")}
              </Button>
              <Button variant={dialog.kind === "cancel" || dialog.kind === "fail" ? "danger" : "primary"} busy={busy} disabled={!reviewed || ackStale} onClick={() => void submit()}>
                {decisionLabel(dialog.kind)}
              </Button>
            </>
          }
        >
          <DescriptionList
            items={[
              { term: t("console.common.organization"), detail: data.organizationDisplayName },
              { term: t("console.offboarding.stage"), detail: dialog.preview.stage ? offboardingStageText(dialog.preview.stage) : t("console.offboarding.noStage") },
              { term: t("console.common.yourJustification"), detail: <span className="whitespace-pre-wrap">{trimmed}</span> },
            ]}
          />
          {dialog.preview.stage && TWO_PERSON_STAGES.has(dialog.preview.stage) ? <p className="text-sm">{t("console.offboarding.twoPersonNotice")}</p> : null}
          {dialog.preview.stageInventory ? (
            <div className="flex flex-col gap-1 text-sm">
              <div className="flex flex-wrap gap-2">
                <Badge tone={fidelityTone(dialog.preview.stageInventory.exportFidelity)}>
                  {t("console.offboarding.inventory.fidelityLabel", { fidelity: lookup(`console.offboarding.inventory.fidelity.${dialog.preview.stageInventory.exportFidelity}`) ?? dialog.preview.stageInventory.exportFidelity })}
                </Badge>
                <Badge tone="neutral">{dialog.preview.stageInventory.inventoryKind === "VerificationPreview" ? t("console.offboarding.inventory.kind.VerificationPreview") : t("console.offboarding.inventory.kind.Binding")}</Badge>
              </div>
              <p className="m-0">{t("console.offboarding.inventory.dialogSummary", { destroyed: formatNumber(dialog.preview.stageInventory.destroyedWithoutTransferCount), withheld: formatNumber(dialog.preview.stageInventory.withheldProtectedDocumentCount), challenged: formatNumber(dialog.preview.stageInventory.excludedChallengedRecordCount) })}</p>
              <p className="m-0 break-all">{t("console.offboarding.inventory.digest")}: <code>{dialog.preview.stageInventory.inventorySha256}</code></p>
              {ackStale ? <p className="m-0 font-semibold" role="alert">{t("console.offboarding.ack.stale")}</p> : null}
            </div>
          ) : null}
          {dialog.kind === "approve" && ackRequired && acknowledged ? <p className="m-0 text-sm">{t("console.offboarding.ack.statement", { count: formatNumber(shown?.destroyedWithoutTransferCount ?? 0) })}</p> : null}
          <StatementCard statementSha256={dialog.preview.statementSha256} statementJson={dialog.preview.statementJson} />
          <SyntheticDecisionNotice />
          <Checkbox label={t("console.decision.reviewedCase")} checked={reviewed} onCheckedChange={setReviewed} />
        </Dialog>
      ) : null}
    </div>
  );
}

function CaseBody({
  data,
  stage,
  inputs,
  onInputs,
  justification,
  onJustification,
  justificationError,
  justificationHelp,
  canDecide,
  onDecide,
  onReevaluate,
  onReload,
  reloading,
  ackRequired,
  acknowledged,
  onAcknowledge,
}: {
  data: OffboardingCaseDetail;
  stage: string | null;
  inputs: OffboardingStageInputs;
  onInputs: (next: OffboardingStageInputs) => void;
  justification: string;
  onJustification: (value: string) => void;
  justificationError: string | undefined;
  justificationHelp: string;
  canDecide: boolean;
  onDecide: (kind: OffboardingDecisionKind) => void;
  onReevaluate: () => void;
  onReload: () => void;
  reloading: boolean;
  ackRequired: boolean;
  acknowledged: boolean;
  onAcknowledge: (value: boolean) => void;
}) {
  const t = useText();
  const c = data.case;
  const closed = c.state === "Completed" || c.state === "Withdrawn" || c.state === "Cancelled";
  const interrupted = c.state === "Paused" || c.state === "Failed";
  const revoked = c.revokedOn !== null;
  // C17 re-review R-4: two operators may re-evaluate the holds (and place one) until the disposition is reported.
  const canReevaluate = (c.state === "HoldsEvaluated" || c.state === "Revoked") && c.dispositionReportedOn === null;
  const holdScopes = ["None", "Organization", "Form", "Record"];
  const shown = inventoryOf(data).inventory;
  const evidenceBlocked = (stage === "Export" || stage === "Revoke" || stage === "AuthorizeDisposition") && retainedEvidenceUnverified(inventoryOf(data).inventory);
  const myPending = data.approvals.some((a) => a.isMine && a.state === "Valid");
  const times: Array<[string, string | null]> = [
    ["requestedOn", c.requestedOn],
    ["verifiedOn", c.verifiedOn],
    ["approvedOn", c.approvedOn],
    ["frozenOn", c.frozenOn],
    ["exportedOn", c.exportedOn],
    ["holdsEvaluatedOn", c.holdsEvaluatedOn],
    ["revokedOn", c.revokedOn],
    ["dispositionAuthorizedOn", c.dispositionAuthorizedOn],
    ["dispositionReportedOn", c.dispositionReportedOn],
    ["completedOn", c.completedOn],
    ["closedOn", c.closedOn],
  ];
  return (
    <>
      <Card
        title={data.organizationDisplayName}
        actions={
          <Button variant="secondary" size="sm" busy={reloading} onClick={onReload}>
            {t("console.offboarding.refresh")}
          </Button>
        }
      >
        <div className="flex flex-wrap gap-2">
          <Badge tone={offboardingTone(c.state)}>{offboardingStateText(c.state)}</Badge>
          {c.interruptedState ? <Badge tone="neutral">{t("console.offboarding.interruptedAt", { state: offboardingStateText(c.interruptedState) })}</Badge> : null}
          <Badge tone={data.organizationWriteFenceEnabled ? "warning" : "neutral"}>{data.organizationWriteFenceEnabled ? t("console.offboarding.fenceOn") : t("console.offboarding.fenceOff")}</Badge>
        </div>
        <DescriptionList
          items={[
            { term: t("console.offboarding.reason"), detail: <span className="whitespace-pre-wrap">{c.reason}</span> },
            {
              term: t("console.offboarding.nextStage"),
              detail: stage
                ? t("console.offboarding.nextStageProgress", { stage: offboardingStageText(stage), recorded: formatNumber(data.approvalsRecorded), required: formatNumber(data.approvalsRequired) })
                : t("console.offboarding.noOperatorStage"),
            },
            ...times.filter(([, value]) => value !== null).map(([key, value]) => ({ term: lookup(`console.offboarding.time.${key}`) ?? key, detail: formatDateTime(value!) })),
            ...(c.legalHoldDetermination ? [{ term: t("console.offboarding.legalHold"), detail: lookup(`console.offboarding.hold.${c.legalHoldDetermination}`) ?? c.legalHoldDetermination }] : []),
            ...(c.exportJobId ? [{ term: t("console.offboarding.exportJob"), detail: <code className="break-all">{c.exportJobId}</code> }] : []),
            ...(revoked
              ? [
                  { term: t("console.offboarding.removedRelationships"), detail: formatNumber(data.removedRelationshipCount ?? 0) },
                  { term: t("console.offboarding.revokedSessions"), detail: formatNumber(data.revokedSessionCount ?? 0) },
                  { term: t("console.offboarding.revokedUnlocks"), detail: formatNumber(data.revokedUnlockCount ?? 0) },
                  { term: t("console.offboarding.revokedExports"), detail: formatNumber(data.revokedExportAuthorizationCount ?? 0) },
                ]
              : []),
            ...(data.receiptSha256 ? [{ term: t("console.offboarding.receiptFingerprint"), detail: <code className="break-all">{data.receiptSha256}</code> }] : []),
          ]}
        />
      </Card>
      <ExclusionInventoryCard data={data} />
      <Card title={t("console.offboarding.approvalsTitle")}>
        {data.approvals.length === 0 ? (
          <p className="text-sm text-muted">{t("console.offboarding.noApprovals")}</p>
        ) : (
          <ul className="flex list-none flex-col gap-2 p-0">
            {data.approvals.map((a) => (
              <li key={a.approvalId} className="text-sm">
                {t("console.offboarding.approvalLine", { stage: offboardingStageText(a.stage), operator: a.operatorDisplayName, state: lookup(`console.offboarding.approvalState.${a.state}`) ?? a.state, when: formatDateTime(a.recordedOn) })}
                {a.destructionAcknowledged ? ` ${t("console.offboarding.approvalAcknowledged", { digest: a.acknowledgedExclusionInventorySha256 ? a.acknowledgedExclusionInventorySha256.slice(0, 12) : "—" })}` : ""}
              </li>
            ))}
          </ul>
        )}
      </Card>
      {closed ? null : (
        <Card title={t("console.offboarding.decideTitle")}>
          {stage === "Export" && !interrupted ? (
            <div className="grid gap-3 md:grid-cols-2">
              <TextInput label={t("console.offboarding.exportJobInput")} value={inputs.exportJobId ?? ""} onChange={(e) => onInputs({ ...inputs, exportJobId: e.target.value.trim() || null })} helpText={t("console.offboarding.exportJobHelp")} />
              <TextInput label={t("console.offboarding.manifestInput")} value={inputs.exportManifestSha256 ?? ""} onChange={(e) => onInputs({ ...inputs, exportManifestSha256: e.target.value.trim() || null })} helpText={t("console.offboarding.manifestHelp")} />
            </div>
          ) : null}
          {stage === "EvaluateHolds" && !interrupted ? (
            <div className="grid gap-3 md:grid-cols-2">
              <Select
                label={t("console.offboarding.legalHold")}
                value={inputs.legalHoldDetermination ?? undefined}
                placeholder={t("console.offboarding.holdPlaceholder")}
                onValueChange={(value) => onInputs({ ...inputs, legalHoldDetermination: value })}
                options={["NoHoldsKnown", "HoldsPresent"].map((value) => ({ value, label: lookup(`console.offboarding.hold.${value}`) ?? value }))}
                helpText={t("console.offboarding.holdHelp")}
              />
              <TextInput label={t("console.offboarding.holdReference")} value={inputs.legalHoldReference ?? ""} onChange={(e) => onInputs({ ...inputs, legalHoldReference: e.target.value || null })} />
            </div>
          ) : null}
          {ackRequired && shown ? <DestructionAcknowledgement inventory={shown} acknowledged={acknowledged} onChange={onAcknowledge} /> : null}
          {evidenceBlocked ? <p className="m-0 text-sm font-semibold">{t("console.offboarding.inventory.stageRefused")}</p> : null}
          <TextArea label={t("console.common.yourJustification")} value={justification} onChange={(e) => onJustification(e.target.value)} error={justificationError} helpText={justificationHelp} required />
          <div className="flex flex-wrap gap-2">
            {stage && !interrupted ? (
              <Button variant="primary" disabled={!canDecide || evidenceBlocked || (ackRequired && !acknowledged)} onClick={() => onDecide("approve")}>
                {t("console.offboarding.approveStage", { stage: offboardingStageText(stage) })}
              </Button>
            ) : null}
            {myPending ? (
              <Button variant="secondary" disabled={!canDecide} onClick={() => onDecide("withdraw")}>
                {t("console.offboarding.decision.withdraw")}
              </Button>
            ) : null}
            {interrupted ? (
              <Button variant="primary" disabled={!canDecide} onClick={() => onDecide("resume")}>
                {t("console.offboarding.decision.resume")}
              </Button>
            ) : (
              <Button variant="secondary" disabled={!canDecide} onClick={() => onDecide("pause")}>
                {t("console.offboarding.decision.pause")}
              </Button>
            )}
            {c.state !== "Failed" ? (
              <Button variant="danger" disabled={!canDecide} onClick={() => onDecide("fail")}>
                {t("console.offboarding.decision.fail")}
              </Button>
            ) : null}
            {!revoked ? (
              <Button variant="danger" disabled={!canDecide} onClick={() => onDecide("cancel")}>
                {t("console.offboarding.decision.cancel")}
              </Button>
            ) : null}
          </div>
          {revoked ? <p className="text-sm text-muted">{t("console.offboarding.irreversibleNotice")}</p> : null}
        </Card>
      )}
      {canReevaluate ? (
        <Card title={t("console.offboarding.reevaluate.title")}>
          <p className="m-0 text-sm">{t("console.offboarding.reevaluate.lead")}</p>
          <div className="grid gap-3 md:grid-cols-2">
            <Select
              label={t("console.offboarding.legalHold")}
              value={inputs.legalHoldDetermination ?? undefined}
              placeholder={t("console.offboarding.holdPlaceholder")}
              onValueChange={(value) => onInputs({ ...inputs, legalHoldDetermination: value })}
              options={["NoHoldsKnown", "HoldsPresent"].map((value) => ({ value, label: lookup(`console.offboarding.hold.${value}`) ?? value }))}
            />
            <TextInput label={t("console.offboarding.holdReference")} value={inputs.legalHoldReference ?? ""} onChange={(e) => onInputs({ ...inputs, legalHoldReference: e.target.value || null })} />
            <Select
              label={t("console.offboarding.reevaluate.placeHold")}
              value={inputs.placeHoldScope ?? "None"}
              onValueChange={(value) => onInputs({ ...inputs, placeHoldScope: value === "None" ? null : value, placeHoldFormDefinitionId: null, placeHoldFormRecordId: null })}
              options={holdScopes.map((value) => ({ value, label: lookup(`console.offboarding.reevaluate.scope.${value}`) ?? value }))}
              helpText={t("console.offboarding.reevaluate.placeHoldHelp")}
            />
            {inputs.placeHoldScope === "Form" ? (
              <TextInput label={t("console.offboarding.reevaluate.formId")} value={inputs.placeHoldFormDefinitionId ?? ""} onChange={(e) => onInputs({ ...inputs, placeHoldFormDefinitionId: e.target.value.trim() || null })} />
            ) : null}
            {inputs.placeHoldScope === "Record" ? (
              <TextInput label={t("console.offboarding.reevaluate.recordId")} value={inputs.placeHoldFormRecordId ?? ""} onChange={(e) => onInputs({ ...inputs, placeHoldFormRecordId: e.target.value.trim() || null })} />
            ) : null}
          </div>
          <p className="m-0 text-sm">{t("console.offboarding.twoPersonNotice")}</p>
          <div>
            <Button variant="secondary" disabled={!canDecide} onClick={onReevaluate}>
              {t("console.offboarding.reevaluate.action")}
            </Button>
          </div>
        </Card>
      ) : null}
    </>
  );
}
