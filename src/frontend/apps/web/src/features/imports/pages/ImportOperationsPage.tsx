import { useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, DataTable, Dialog, LoadingBlock, PageHeader, StatusMessage, TextArea, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { importOperationsKey, useImportOperationsApi, type ImportOperatorApproval, type UnresolvedImportJob } from "../api/importOperationsApi";
import { useText } from "../i18n";
import { importErrorMessage, importStateLabel } from "../model/importText";

const MINIMUM_REASON = 10;
const MAXIMUM_REASON = 500;

/** A short, readable form of an identifier (the full value is in the accessible label). */
const shortId = (id: string) => id.slice(0, 8);

/**
 * Phase C16 (C13 WP-0 §18 R4 and R14; part of PG-076, `/app/imports/operations`): the import operator page of an organization's Security
 * Administrators and Organization Owners. It lists the ended imports that may still hold source keys (their results were not reconciled
 * from the Authority's evidence, or their reconciliation stopped on an integrity failure), the two-person operator approvals, and the
 * duplicate-detection key versions. Every action needs a reason and step-up, and a different person decides it: the Authority decides
 * who may act; a release is executed from the Authority's evidence only, and a rotation keeps every earlier key version. This page decides
 * nothing about permission; it shows the server's answer and refreshes it after each action.
 */
export function ImportOperationsPage() {
  const t = useText();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const operator = session.hasCapability("security.administer") || session.hasCapability("organization.manage");
  const api = useImportOperationsApi();
  const queryClient = useQueryClient();
  const query = useQuery({ queryKey: importOperationsKey(organizationId), queryFn: ({ signal }) => api.get(signal), enabled: operator });
  const refresh = () => queryClient.invalidateQueries({ queryKey: importOperationsKey(organizationId) });

  return (
    <>
      <PageHeader
        title={t("imports.operations.title")}
        lead={t("imports.operations.lead")}
        actions={
          <Link to="/app/imports/new">
            <Button variant="secondary">{t("imports.operations.importCentre")}</Button>
          </Link>
        }
      />
      {!operator ? (
        <StatusMessage tone="info" title={t("imports.operations.notOperatorTitle")}>
          {t("imports.operations.notOperatorText")}
        </StatusMessage>
      ) : query.isPending ? (
        <LoadingBlock label={t("imports.operations.loading")} />
      ) : query.isError ? (
        <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
      ) : (
        <div className="flex flex-col gap-4">
          <UnresolvedJobsCard jobs={query.data.unresolvedJobs} approvals={query.data.approvals} busy={query.isFetching} onRefresh={() => void query.refetch()} onChanged={refresh} />
          <ApprovalsCard approvals={query.data.approvals} onChanged={refresh} />
          <MacKeyCard current={Number(query.data.currentMacKeyVersion)} versions={query.data.macKeyVersions.map((version) => ({ ...version, macKeyVersion: Number(version.macKeyVersion) }))} approvals={query.data.approvals} onChanged={refresh} />
        </div>
      )}
    </>
  );
}

const isOpen = (approval: ImportOperatorApproval) => approval.approvalStatusName === "Requested" || approval.approvalStatusName === "Approved";

function UnresolvedJobsCard({ jobs, approvals, busy, onRefresh, onChanged }: { jobs: UnresolvedImportJob[]; approvals: ImportOperatorApproval[]; busy: boolean; onRefresh: () => void; onChanged: () => Promise<void> }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useImportOperationsApi();
  const [target, setTarget] = useState<UnresolvedImportJob | null>(null);
  const request = useMutation({
    mutationFn: ({ importJobId, reason, stepUp }: { importJobId: string; reason: string; stepUp: boolean }) => api.requestRelease(importJobId, reason, stepUp),
    onSuccess: async () => {
      setTarget(null);
      await onChanged();
    },
  });
  const pending = new Set(approvals.filter((a) => isOpen(a) && a.importJobId).map((a) => a.importJobId));
  return (
    <Card
      title={t("imports.operations.jobs.title", { count: jobs.length })}
      actions={
        <Button size="sm" variant="secondary" aria-label={t("imports.operations.refreshLabel")} busy={busy} onClick={onRefresh}>
          {t("imports.operations.refresh")}
        </Button>
      }
    >
      <p className="text-sm">{t("imports.operations.jobs.explanation")}</p>
      <DataTable
        caption={t("imports.operations.jobs.caption")}
        rowKey={(row) => row.importJobId}
        rows={jobs}
        emptyMessage={t("imports.operations.jobs.empty")}
        columns={[
          { key: "job", header: t("imports.operations.jobs.job"), isRowHeader: true, render: (row) => <span title={row.importJobId}>{shortId(row.importJobId)}</span> },
          { key: "state", header: t("imports.operations.jobs.state"), render: (row) => importStateLabel(row.importJobState) },
          { key: "ended", header: t("imports.operations.jobs.ended"), render: (row) => (row.terminalOn ? formatter.instant(row.terminalOn) : t("imports.operations.none")) },
          {
            key: "condition",
            header: t("imports.operations.jobs.condition"),
            render: (row) => (
              <span className="flex flex-wrap gap-1">
                {row.reconciliationStopped ? <Badge tone="danger">{t("imports.operations.jobs.stopped")}</Badge> : null}
                {row.ledgerUnreconciled ? <Badge tone="warning">{t("imports.operations.jobs.ledger")}</Badge> : null}
                {row.outcomesProvisional ? <Badge tone="neutral">{t("imports.operations.jobs.provisional")}</Badge> : null}
              </span>
            ),
          },
          { key: "keys", header: t("imports.operations.jobs.keys"), render: (row) => formatter.number(row.approvedKeyedItemCount ?? 0) },
          { key: "attempts", header: t("imports.operations.jobs.attempts"), render: (row) => formatter.number(row.evidenceReconciliationAttemptCount) },
          {
            key: "actions",
            header: t("imports.operations.actions"),
            isActions: true,
            render: (row) =>
              pending.has(row.importJobId) ? (
                <span className="text-sm text-muted">{t("imports.operations.jobs.pending")}</span>
              ) : (
                <Button size="sm" variant="secondary" aria-label={t("imports.operations.jobs.releaseLabel", { job: row.importJobId })} onClick={() => setTarget(row)}>
                  {t("imports.operations.jobs.release")}
                </Button>
              ),
          },
        ]}
      />
      <StatusMessage tone="info" title={t("imports.operations.jobs.aboutTitle")}>
        {t("imports.operations.jobs.aboutText")}
      </StatusMessage>
      {target ? (
        <ReasonDialog
          title={t("imports.operations.jobs.releaseTitle")}
          lead={t("imports.operations.jobs.releaseLead", { job: shortId(target.importJobId) })}
          submitLabel={t("imports.operations.request")}
          busy={request.isPending}
          error={request.isError ? request.error : null}
          onCancel={() => {
            request.reset();
            setTarget(null);
          }}
          onSubmit={(reason, stepUp) => request.mutate({ importJobId: target.importJobId, reason, stepUp })}
        />
      ) : null}
    </Card>
  );
}

function ApprovalsCard({ approvals, onChanged }: { approvals: ImportOperatorApproval[]; onChanged: () => Promise<void> }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useImportOperationsApi();
  const [stepUp, setStepUp] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const act = useMutation({
    mutationFn: ({ kind, id }: { kind: "approve" | "reject" | "withdraw" | "execute"; id: string }) =>
      kind === "approve" ? api.approve(id, stepUp) : kind === "reject" ? api.reject(id, stepUp) : kind === "withdraw" ? api.withdraw(id) : api.execute(id),
    onMutate: () => setDone(null),
    onSuccess: async (approval) => {
      setDone(statusText(approval.approvalStatusName));
      setStepUp(false);
      await onChanged();
    },
  });
  const statusText = (status: string) =>
    ({ Requested: t("imports.operations.status.Requested"), Approved: t("imports.operations.status.Approved"), Rejected: t("imports.operations.status.Rejected"), Withdrawn: t("imports.operations.status.Withdrawn"), Completed: t("imports.operations.status.Completed"), Expired: t("imports.operations.status.Expired") } as Record<string, string>)[status] ?? status;
  const actionText = (approval: ImportOperatorApproval) =>
    approval.operatorActionName === "ReleaseImportSourceKeys"
      ? t("imports.operations.action.release", { job: shortId(approval.importJobId ?? "") })
      : t("imports.operations.action.rotate", { version: approval.expectedMacKeyVersion ?? 0 });
  const failure = act.isError ? importErrorMessage(act.error) : null;
  return (
    <Card title={t("imports.operations.approvals.title", { count: approvals.length })}>
      <p className="text-sm">{t("imports.operations.approvals.explanation")}</p>
      <DataTable
        caption={t("imports.operations.approvals.caption")}
        rowKey={(row) => row.importOperatorApprovalId}
        rows={approvals}
        emptyMessage={t("imports.operations.approvals.empty")}
        columns={[
          { key: "action", header: t("imports.operations.approvals.action"), isRowHeader: true, render: (row) => actionText(row) },
          { key: "status", header: t("imports.operations.approvals.status"), render: (row) => <Badge tone={row.approvalStatusName === "Completed" ? "success" : isOpen(row) ? "warning" : "neutral"}>{statusText(row.approvalStatusName)}</Badge> },
          { key: "requester", header: t("imports.operations.approvals.requester"), render: (row) => row.requestedByDisplayName ?? t("imports.operations.unknownPerson") },
          { key: "reason", header: t("imports.operations.approvals.reason"), render: (row) => <span className="whitespace-pre-wrap break-words">{row.approvalRequestReason}</span> },
          { key: "expires", header: t("imports.operations.approvals.expires"), render: (row) => formatter.instant(row.approvalExpiresOn) },
          {
            key: "actions",
            header: t("imports.operations.actions"),
            isActions: true,
            render: (row) => (
              <span className="flex flex-wrap gap-2">
                {row.approvalStatusName === "Requested" && !row.isCallerRequester ? (
                  <>
                    <Button size="sm" disabled={!stepUp || act.isPending} busy={act.isPending && act.variables?.id === row.importOperatorApprovalId && act.variables.kind === "approve"} aria-label={t("imports.operations.approvals.approveLabel", { action: actionText(row) })} onClick={() => act.mutate({ kind: "approve", id: row.importOperatorApprovalId })}>
                      {t("imports.operations.approvals.approve")}
                    </Button>
                    <Button size="sm" variant="secondary" disabled={!stepUp || act.isPending} aria-label={t("imports.operations.approvals.rejectLabel", { action: actionText(row) })} onClick={() => act.mutate({ kind: "reject", id: row.importOperatorApprovalId })}>
                      {t("imports.operations.approvals.reject")}
                    </Button>
                  </>
                ) : null}
                {row.approvalStatusName === "Requested" && row.isCallerRequester ? <span className="text-sm text-muted">{t("imports.operations.approvals.awaitingOther")}</span> : null}
                {row.approvalStatusName === "Approved" ? (
                  <Button size="sm" variant="secondary" disabled={act.isPending} aria-label={t("imports.operations.approvals.executeLabel", { action: actionText(row) })} onClick={() => act.mutate({ kind: "execute", id: row.importOperatorApprovalId })}>
                    {t("imports.operations.approvals.execute")}
                  </Button>
                ) : null}
                {isOpen(row) && row.isCallerRequester ? (
                  <Button size="sm" variant="ghost" disabled={act.isPending} aria-label={t("imports.operations.approvals.withdrawLabel", { action: actionText(row) })} onClick={() => act.mutate({ kind: "withdraw", id: row.importOperatorApprovalId })}>
                    {t("imports.operations.approvals.withdraw")}
                  </Button>
                ) : null}
              </span>
            ),
          },
        ]}
      />
      <Checkbox label={t("imports.approve.stepUp")} checked={stepUp} onCheckedChange={setStepUp} helpText={t("imports.operations.stepUpHelp")} />
      {failure ? (
        <StatusMessage tone="danger" title={failure.title}>
          {failure.detail}
        </StatusMessage>
      ) : null}
      {done ? (
        <StatusMessage tone="success" title={t("imports.operations.approvals.changedTitle")}>
          {done}
        </StatusMessage>
      ) : null}
    </Card>
  );
}

function MacKeyCard({ current, versions, approvals, onChanged }: { current: number; versions: { macKeyVersion: number; macKeyCreatedOn: string; isCurrent: boolean }[]; approvals: ImportOperatorApproval[]; onChanged: () => Promise<void> }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useImportOperationsApi();
  const [open, setOpen] = useState(false);
  const request = useMutation({
    mutationFn: ({ reason, stepUp }: { reason: string; stepUp: boolean }) => api.requestRotation(reason, stepUp),
    onSuccess: async () => {
      setOpen(false);
      await onChanged();
    },
  });
  const pending = approvals.some((a) => isOpen(a) && a.operatorActionName === "RotateImportDuplicateMacKey");
  return (
    <Card title={t("imports.operations.keys.title")}>
      <p className="text-sm">{current > 0 ? t("imports.operations.keys.current", { version: current }) : t("imports.operations.keys.noneYet")}</p>
      <DataTable
        caption={t("imports.operations.keys.caption")}
        rowKey={(row) => String(row.macKeyVersion)}
        rows={versions}
        emptyMessage={t("imports.operations.keys.empty")}
        columns={[
          { key: "version", header: t("imports.operations.keys.version"), isRowHeader: true, render: (row) => formatter.number(row.macKeyVersion) },
          { key: "created", header: t("imports.operations.keys.created"), render: (row) => formatter.instant(row.macKeyCreatedOn) },
          { key: "current", header: t("imports.operations.keys.state"), render: (row) => (row.isCurrent ? <Badge tone="success">{t("imports.operations.keys.isCurrent")}</Badge> : t("imports.operations.keys.retained")) },
        ]}
      />
      <StatusMessage tone="info" title={t("imports.operations.keys.aboutTitle")}>
        {t("imports.operations.keys.aboutText")}
      </StatusMessage>
      <div>
        {pending ? (
          <p className="text-sm text-muted">{t("imports.operations.keys.pending")}</p>
        ) : (
          <Button size="sm" variant="secondary" onClick={() => setOpen(true)}>
            {t("imports.operations.keys.rotate")}
          </Button>
        )}
      </div>
      {open ? (
        <ReasonDialog
          title={t("imports.operations.keys.rotateTitle")}
          lead={t("imports.operations.keys.rotateLead")}
          submitLabel={t("imports.operations.request")}
          busy={request.isPending}
          error={request.isError ? request.error : null}
          onCancel={() => {
            request.reset();
            setOpen(false);
          }}
          onSubmit={(reason, stepUp) => request.mutate({ reason, stepUp })}
        />
      ) : null}
    </Card>
  );
}

function ReasonDialog({ title, lead, submitLabel, busy, error, onCancel, onSubmit }: { title: string; lead: string; submitLabel: string; busy: boolean; error: unknown; onCancel: () => void; onSubmit: (reason: string, stepUp: boolean) => void }) {
  const t = useText();
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const length = reason.trim().length;
  const valid = length >= MINIMUM_REASON && length <= MAXIMUM_REASON;
  const failure = error ? importErrorMessage(error) : null;
  return (
    <Dialog
      open
      onOpenChange={(next) => {
        if (!next) onCancel();
      }}
      title={title}
      description={lead}
      locked={busy}
      footer={
        <>
          <Button variant="secondary" onClick={onCancel}>
            {t("imports.operations.cancel")}
          </Button>
          <Button busy={busy} disabled={!valid || !stepUp || busy} onClick={() => onSubmit(reason.trim(), stepUp)}>
            {submitLabel}
          </Button>
        </>
      }
    >
      <TextArea
        label={t("imports.operations.reason")}
        required
        value={reason}
        maxLength={MAXIMUM_REASON}
        helpText={t("imports.operations.reasonHelp", { minimum: MINIMUM_REASON, maximum: MAXIMUM_REASON })}
        onChange={(event) => setReason(event.target.value)}
      />
      <Checkbox label={t("imports.approve.stepUp")} checked={stepUp} onCheckedChange={setStepUp} helpText={t("imports.operations.stepUpHelp")} />
      {failure ? (
        <StatusMessage tone="danger" title={failure.title}>
          {failure.detail}
        </StatusMessage>
      ) : null}
    </Dialog>
  );
}
