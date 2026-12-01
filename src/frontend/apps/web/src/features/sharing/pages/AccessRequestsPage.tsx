import type { AccessRequestResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, DataTable, Dialog, EmptyState, LoadingBlock, PageHeader, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { ApproveAccessRequestDialog, reasonDescription } from "../components/AccessRequestDialogs";
import { codeText, t as text, useText } from "../i18n";
import { FormName } from "../i18n/formName";

const STATUS_TONE: Record<string, "success" | "neutral" | "warning"> = { Submitted: "warning", Fulfilled: "success" };

function statusText(row: AccessRequestResponse): string {
  if (row.approvalPending) {
    return text("sharing.requests.approvalPending");
  }
  return row.requestStatusName === "Submitted" ? text("sharing.requests.waiting") : codeText("sharing.requestStatus", row.requestStatusName);
}

function RecordCell({ row }: { row: AccessRequestResponse }) {
  const t = useText();
  if (!row.targetAvailable || !row.formRecordId) {
    return <span className="text-muted">{t("sharing.common.unavailableItem")}</span>;
  }
  return (
    <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }}>
      {row.formDefinitionName ? <FormName name={row.formDefinitionName} sourceLanguage={row.formNameSourceLanguage} translations={row.formNameTranslations} /> : t("sharing.common.record")}
    </Link>
  );
}

/**
 * PG-065 request or accept access (C11 WP1, WP-0 Sections 3.1 and 5): your pending requests, requests you may decide and your request history,
 * each loading and refreshing on its own. A request whose record you can no longer reach is shown only as "Unavailable item"; who decided is never
 * shown to the requester. Approval runs the C10 share command with the recipient fixed to the requester.
 */
export function AccessRequestsPage() {
  useFormatter();
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const formatter = getActiveFormatter();
  const mine = useQuery({ queryKey: ["access-requests", "mine"], queryFn: ({ signal }) => api.accessRequests.mine(undefined, signal).then((r) => r.result), refetchOnMount: "always" });
  const approvable = useQuery({ queryKey: ["access-requests", "approvable"], queryFn: ({ signal }) => api.accessRequests.approvable(undefined, signal).then((r) => r.result), refetchOnMount: "always" });
  const [approving, setApproving] = useState<AccessRequestResponse | null>(null);
  const [declining, setDeclining] = useState<AccessRequestResponse | null>(null);
  const invalidate = () => queryClient.invalidateQueries({ queryKey: ["access-requests"] });
  const decline = useMutation({ mutationFn: (row: AccessRequestResponse) => api.accessRequests.decline(row.recordAccessRequestId, Number(row.requestRevision)), onSuccess: async () => { setDeclining(null); await invalidate(); } });
  const cancel = useMutation({ mutationFn: (row: AccessRequestResponse) => api.accessRequests.cancel(row.recordAccessRequestId, Number(row.requestRevision)), onSuccess: invalidate });
  const pending = (mine.data?.items ?? []).filter((row) => row.requestStatusName === "Submitted");
  const history = (mine.data?.items ?? []).filter((row) => row.requestStatusName !== "Submitted");
  const submitted = (row: AccessRequestResponse) => formatter.instant(row.requestSubmittedOn);

  return (
    <>
      <PageHeader title={t("sharing.requests.title")} lead={t("sharing.requests.lead")} />
      <div className="flex flex-col gap-4">
        <Card title={t("sharing.requests.mineTitle")} actions={<Button size="sm" variant="secondary" busy={mine.isFetching} onClick={() => void mine.refetch()}>{t("sharing.common.refresh")}</Button>}>
          {mine.isPending ? <LoadingBlock label={t("sharing.requests.loadingMine")} /> : null}
          {mine.isError ? <ErrorPanel error={mine.error} onRetry={() => void mine.refetch()} /> : null}
          {mine.data ? (
            pending.length === 0 ? (
              <EmptyState title={t("sharing.requests.mineEmptyTitle")}>{t("sharing.requests.mineEmptyBody")}</EmptyState>
            ) : (
              <DataTable<AccessRequestResponse>
                caption={t("sharing.requests.mineCaption")}
                rowKey={(row) => row.recordAccessRequestId}
                rows={pending}
                columns={[
                  { key: "record", header: t("sharing.requests.columnRecord"), isRowHeader: true, render: (row) => <RecordCell row={row} /> },
                  { key: "role", header: t("sharing.requests.columnRequestedAccess"), render: (row) => codeText("sharing.role", row.requestedAccessRole) },
                  { key: "reason", header: t("sharing.requests.columnReason"), render: (row) => reasonDescription(row.requestReasonCode) },
                  { key: "submitted", header: t("sharing.requests.columnSubmitted"), render: submitted },
                  { key: "status", header: t("sharing.requests.columnStatus"), render: (row) => <Badge tone="warning">{statusText(row)}</Badge> },
                  {
                    key: "actions",
                    header: t("sharing.requests.columnActions"),
                    isActions: true,
                    render: (row) => (row.approvalPending ? null : <Button size="sm" variant="ghost" busy={cancel.isPending} onClick={() => cancel.mutate(row)}>{t("sharing.requests.cancelRequest")}</Button>),
                  },
                ]}
              />
            )
          ) : null}
          {cancel.isError ? <ErrorPanel error={cancel.error} /> : null}
        </Card>

        <Card title={t("sharing.requests.approvableTitle")} actions={<Button size="sm" variant="secondary" busy={approvable.isFetching} onClick={() => void approvable.refetch()}>{t("sharing.common.refresh")}</Button>}>
          {approvable.isPending ? <LoadingBlock label={t("sharing.requests.loadingApprovable")} /> : null}
          {approvable.isError ? <ErrorPanel error={approvable.error} onRetry={() => void approvable.refetch()} /> : null}
          {approvable.data ? (
            approvable.data.items.length === 0 ? (
              <EmptyState title={t("sharing.requests.approvableEmptyTitle")}>{t("sharing.requests.approvableEmptyBody")}</EmptyState>
            ) : (
              <DataTable<AccessRequestResponse>
                caption={t("sharing.requests.approvableCaption")}
                rowKey={(row) => row.recordAccessRequestId}
                rows={approvable.data.items}
                columns={[
                  { key: "requester", header: t("sharing.requests.columnPerson"), isRowHeader: true, render: (row) => row.requesterDisplayName ?? t("sharing.common.unknownPerson") },
                  { key: "record", header: t("sharing.requests.columnRecord"), render: (row) => <RecordCell row={row} /> },
                  { key: "role", header: t("sharing.requests.columnRequestedAccess"), render: (row) => codeText("sharing.role", row.requestedAccessRole) },
                  { key: "reason", header: t("sharing.requests.columnReason"), render: (row) => reasonDescription(row.requestReasonCode) },
                  { key: "submitted", header: t("sharing.requests.columnSubmitted"), render: submitted },
                  {
                    key: "actions",
                    header: t("sharing.requests.columnActions"),
                    isActions: true,
                    render: (row) =>
                      row.approvalPending ? (
                        <Badge tone="neutral">{t("sharing.requests.approvalPending")}</Badge>
                      ) : (
                        <div className="flex gap-1">
                          <Button size="sm" onClick={() => setApproving(row)} aria-label={row.requesterDisplayName ? t("sharing.requests.approveFrom", { name: row.requesterDisplayName }) : t("sharing.requests.approveFromUnnamed")}>
                            {t("sharing.requests.approve")}
                          </Button>
                          <Button size="sm" variant="ghost" onClick={() => setDeclining(row)} aria-label={row.requesterDisplayName ? t("sharing.requests.declineFrom", { name: row.requesterDisplayName }) : t("sharing.requests.declineFromUnnamed")}>
                            {t("sharing.requests.decline")}
                          </Button>
                        </div>
                      ),
                  },
                ]}
              />
            )
          ) : null}
          {approvable.data?.incomplete ? <p className="mt-2 text-sm text-muted">{t("sharing.requests.incomplete")}</p> : null}
        </Card>

        <Card title={t("sharing.requests.historyTitle")} actions={<Button size="sm" variant="secondary" busy={mine.isFetching} onClick={() => void mine.refetch()}>{t("sharing.common.refresh")}</Button>}>
          {mine.data ? (
            history.length === 0 ? (
              <p className="text-sm text-muted">{t("sharing.requests.historyEmpty")}</p>
            ) : (
              <DataTable<AccessRequestResponse>
                caption={t("sharing.requests.historyCaption")}
                rowKey={(row) => row.recordAccessRequestId}
                rows={history}
                columns={[
                  { key: "record", header: t("sharing.requests.columnRecord"), isRowHeader: true, render: (row) => <RecordCell row={row} /> },
                  { key: "role", header: t("sharing.requests.columnRequestedAccess"), render: (row) => codeText("sharing.role", row.requestedAccessRole) },
                  { key: "submitted", header: t("sharing.requests.columnSubmitted"), render: submitted },
                  { key: "status", header: t("sharing.requests.columnOutcome"), render: (row) => <Badge tone={STATUS_TONE[row.requestStatusName] ?? "neutral"}>{statusText(row)}</Badge> },
                ]}
              />
            )
          ) : mine.isPending ? <LoadingBlock label={t("sharing.requests.loadingHistory")} /> : null}
        </Card>
      </div>
      {approving ? <ApproveAccessRequestDialog request={approving} onClose={() => { setApproving(null); void invalidate(); }} /> : null}
      <Dialog
        open={declining !== null}
        onOpenChange={(next) => (next ? undefined : setDeclining(null))}
        title={t("sharing.requests.declineTitle")}
        description={t("sharing.requests.declineDescription")}
        locked={decline.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => setDeclining(null)} disabled={decline.isPending}>{t("sharing.common.keep")}</Button>
            <Button variant="danger" busy={decline.isPending} onClick={() => declining && decline.mutate(declining)}>{t("sharing.requests.declineConfirm")}</Button>
          </>
        }
      >
        {decline.isError ? <ErrorPanel error={decline.error} /> : null}
      </Dialog>
    </>
  );
}
