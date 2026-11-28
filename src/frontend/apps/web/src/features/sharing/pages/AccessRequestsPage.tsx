import type { AccessRequestResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, DataTable, Dialog, EmptyState, LoadingBlock, PageHeader, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { ApproveAccessRequestDialog, reasonDescription } from "../components/AccessRequestDialogs";

const STATUS_TONE: Record<string, "success" | "neutral" | "warning"> = { Submitted: "warning", Fulfilled: "success" };

function statusText(row: AccessRequestResponse): string {
  if (row.approvalPending) {
    return "Approval pending";
  }
  return row.requestStatusName === "Submitted" ? "Waiting for a decision" : row.requestStatusName;
}

function RecordCell({ row }: { row: AccessRequestResponse }) {
  if (!row.targetAvailable || !row.formRecordId) {
    return <span className="text-muted">Unavailable item</span>;
  }
  return (
    <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }}>
      {row.formDefinitionName ?? "Record"}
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
      <PageHeader title="Access requests" lead="Ask for more access to records you can see, and decide requests for records you manage" />
      <div className="flex flex-col gap-4">
        <Card title="My pending requests" actions={<Button size="sm" variant="secondary" busy={mine.isFetching} onClick={() => void mine.refetch()}>Refresh</Button>}>
          {mine.isPending ? <LoadingBlock label="Loading your requests" /> : null}
          {mine.isError ? <ErrorPanel error={mine.error} onRetry={() => void mine.refetch()} /> : null}
          {mine.data ? (
            pending.length === 0 ? (
              <EmptyState title="No pending requests">Use Request more access on a record to ask its owner for more.</EmptyState>
            ) : (
              <DataTable<AccessRequestResponse>
                caption="Your pending access requests"
                rowKey={(row) => row.recordAccessRequestId}
                rows={pending}
                columns={[
                  { key: "record", header: "Record", isRowHeader: true, render: (row) => <RecordCell row={row} /> },
                  { key: "role", header: "Requested access", render: (row) => row.requestedAccessRole },
                  { key: "reason", header: "Reason", render: (row) => reasonDescription(row.requestReasonCode) },
                  { key: "submitted", header: "Submitted", render: submitted },
                  { key: "status", header: "Status", render: (row) => <Badge tone="warning">{statusText(row)}</Badge> },
                  {
                    key: "actions",
                    header: "Actions",
                    isActions: true,
                    render: (row) => (row.approvalPending ? null : <Button size="sm" variant="ghost" busy={cancel.isPending} onClick={() => cancel.mutate(row)}>Cancel request</Button>),
                  },
                ]}
              />
            )
          ) : null}
          {cancel.isError ? <ErrorPanel error={cancel.error} /> : null}
        </Card>

        <Card title="Requests I may approve" actions={<Button size="sm" variant="secondary" busy={approvable.isFetching} onClick={() => void approvable.refetch()}>Refresh</Button>}>
          {approvable.isPending ? <LoadingBlock label="Loading requests to review" /> : null}
          {approvable.isError ? <ErrorPanel error={approvable.error} onRetry={() => void approvable.refetch()} /> : null}
          {approvable.data ? (
            approvable.data.items.length === 0 ? (
              <EmptyState title="Nothing to review">Requests for records you own or manage appear here.</EmptyState>
            ) : (
              <DataTable<AccessRequestResponse>
                caption="Access requests waiting for your decision"
                rowKey={(row) => row.recordAccessRequestId}
                rows={approvable.data.items}
                columns={[
                  { key: "requester", header: "Person", isRowHeader: true, render: (row) => row.requesterDisplayName ?? "Unknown person" },
                  { key: "record", header: "Record", render: (row) => <RecordCell row={row} /> },
                  { key: "role", header: "Requested access", render: (row) => row.requestedAccessRole },
                  { key: "reason", header: "Reason", render: (row) => reasonDescription(row.requestReasonCode) },
                  { key: "submitted", header: "Submitted", render: submitted },
                  {
                    key: "actions",
                    header: "Actions",
                    isActions: true,
                    render: (row) =>
                      row.approvalPending ? (
                        <Badge tone="neutral">Approval pending</Badge>
                      ) : (
                        <div className="flex gap-1">
                          <Button size="sm" onClick={() => setApproving(row)} aria-label={`Approve the request from ${row.requesterDisplayName ?? "this person"}`}>
                            Approve
                          </Button>
                          <Button size="sm" variant="ghost" onClick={() => setDeclining(row)} aria-label={`Decline the request from ${row.requesterDisplayName ?? "this person"}`}>
                            Decline
                          </Button>
                        </div>
                      ),
                  },
                ]}
              />
            )
          ) : null}
          {approvable.data?.incomplete ? <p className="mt-2 text-sm text-muted">This list may be incomplete: you have access to more records than could be checked at once.</p> : null}
        </Card>

        <Card title="Request history" actions={<Button size="sm" variant="secondary" busy={mine.isFetching} onClick={() => void mine.refetch()}>Refresh</Button>}>
          {mine.data ? (
            history.length === 0 ? (
              <p className="text-sm text-muted">No earlier requests in the last year.</p>
            ) : (
              <DataTable<AccessRequestResponse>
                caption="Your earlier access requests"
                rowKey={(row) => row.recordAccessRequestId}
                rows={history}
                columns={[
                  { key: "record", header: "Record", isRowHeader: true, render: (row) => <RecordCell row={row} /> },
                  { key: "role", header: "Requested access", render: (row) => row.requestedAccessRole },
                  { key: "submitted", header: "Submitted", render: submitted },
                  { key: "status", header: "Outcome", render: (row) => <Badge tone={STATUS_TONE[row.requestStatusName] ?? "neutral"}>{statusText(row)}</Badge> },
                ]}
              />
            )
          ) : mine.isPending ? <LoadingBlock label="Loading your request history" /> : null}
        </Card>
      </div>
      {approving ? <ApproveAccessRequestDialog request={approving} onClose={() => { setApproving(null); void invalidate(); }} /> : null}
      <Dialog
        open={declining !== null}
        onOpenChange={(next) => (next ? undefined : setDeclining(null))}
        title="Decline this request?"
        description="No access changes. The person sees that the request was declined, but not who declined it."
        locked={decline.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => setDeclining(null)} disabled={decline.isPending}>Keep</Button>
            <Button variant="danger" busy={decline.isPending} onClick={() => declining && decline.mutate(declining)}>Decline request</Button>
          </>
        }
      >
        {decline.isError ? <ErrorPanel error={decline.error} /> : null}
      </Dialog>
    </>
  );
}
