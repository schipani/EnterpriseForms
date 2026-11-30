import type { NotificationResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, buttonClass, Card, EmptyState, LoadingBlock, PageHeader, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../components/ErrorPanel";

/** Fixed sentences per kind (no text is stored with a notification; WP-0 Section 3.2). */
export const NOTIFICATION_TEXT: Record<string, string> = {
  ShareGranted: "A record was shared with you",
  ShareScopeChanged: "Your access to a record changed",
  ShareRevoked: "Your access to a record was removed",
  OwnershipReceived: "You are now the owner of a record",
  UploadReady: "Your upload finished processing",
  UploadRejected: "Your upload was rejected",
  UploadFailed: "Your upload could not be processed",
  // Phase C12 (WP-0 §3.9, I-4): no scope, form or record name is stored with an export notification.
  ExportReady: "Your export is ready",
  ExportInvalidated: "Your export is no longer available",
  // Phase C13 (WP-0 §3.12): the importer only; no form, file or value is stored with an import notification.
  ImportReviewRequired: "Your import needs your review",
  ImportCompleted: "Your import finished",
  ImportFailed: "Your import stopped",
  Unavailable: "An item is no longer available",
};

const IMPORT_KINDS = new Set(["ImportReviewRequired", "ImportCompleted", "ImportFailed"]);

function NotificationTarget({ item }: { item: NotificationResponse }) {
  if (!item.targetAvailable) {
    return null;
  }
  if (item.formRecordId) {
    return (
      <Link to="/app/records/$formRecordId" params={{ formRecordId: item.formRecordId }}>
        {item.formDefinitionName ?? "Open record"}
      </Link>
    );
  }
  if (item.uploadSessionId) {
    return <Link to="/app/uploads">Open uploads</Link>;
  }
  if (item.exportJobId) {
    return <Link to="/app/jobs">Open my jobs</Link>;
  }
  // Phase C13: an import notification opens its own import in PG-076 (`?job=` reopens it at its current step; the server answers 404 for
  // anyone but the importer). Without an id the link falls back to PG-026, where every import has its own card.
  if (IMPORT_KINDS.has(item.notificationKindName)) {
    return item.importJobId ? (
      <Link to="/app/imports/new" search={{ job: item.importJobId }}>
        Open the import
      </Link>
    ) : (
      <Link to="/app/jobs">Open my jobs</Link>
    );
  }
  return null;
}

/**
 * PG-009 notifications and task inbox (C11 WP2, WP-0 Sections 3.2, 3.3, 4.3): the caller's own notifications, then task sections built from
 * existing endpoints. Each section is shown only with its capability and loads, refreshes and fails on its own (PB-07). Nothing here grants
 * access: every link opens a page that the server authorizes again.
 */
export function NotificationsPage() {
  useFormatter();
  const session = useSession();
  const canManageOrganization = session.hasCapability("organization.manage");
  const canAdministerSecurity = session.hasCapability("security.administer");
  return (
    <>
      <PageHeader title="Notifications and tasks" lead="Your notices and the work waiting for you" />
      <div className="flex flex-col gap-4">
        <NotificationsSection />
        {session.hasCapability("records.discover") ? <AccessRequestTasks /> : null}
        {canManageOrganization ? <MembershipTasks /> : null}
        {canManageOrganization ? <OwnerRecoveryTask /> : null}
        {canAdministerSecurity ? <FieldSearchApprovalTask /> : null}
        {canAdministerSecurity ? <AssignedIncidentTasks /> : null}
      </div>
    </>
  );
}

function NotificationsSection() {
  const api = useApi();
  const queryClient = useQueryClient();
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const list = useQuery({ queryKey: ["notifications", "list", cursor ?? ""], queryFn: ({ signal }) => api.notifications.list(cursor, signal).then((r) => r.result), refetchOnMount: "always" });
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: ["notifications"] });
  };
  const markRead = useMutation({ mutationFn: (id: string) => api.notifications.read(id), onSuccess: refresh });
  const dismiss = useMutation({ mutationFn: (id: string) => api.notifications.dismiss(id), onSuccess: refresh });
  const formatter = getActiveFormatter();
  return (
    <Card
      title="Notifications"
      actions={
        <Button size="sm" variant="secondary" busy={list.isFetching} onClick={() => void list.refetch()}>
          Refresh
        </Button>
      }
    >
      {list.isPending ? <LoadingBlock label="Loading notifications" /> : null}
      {list.isError ? <ErrorPanel error={list.error} onRetry={() => void list.refetch()} /> : null}
      {list.data ? (
        list.data.items.length === 0 ? (
          <EmptyState title="No notifications">Notices about shares, ownership and your uploads appear here for 90 days.</EmptyState>
        ) : (
          <ul className="flex flex-col divide-y divide-line" aria-label="Notifications">
            {list.data.items.map((item) => (
              <li key={item.userNotificationId} className="flex flex-wrap items-center gap-3 py-3">
                <div className="min-w-0 flex-1">
                  <p className={item.isRead ? "text-body" : "font-semibold text-body"}>
                    {item.isRead ? null : <span className="sr-only">Unread: </span>}
                    {NOTIFICATION_TEXT[item.notificationKindName] ?? NOTIFICATION_TEXT.Unavailable}
                  </p>
                  <p className="text-sm text-muted">
                    {formatter.instant(item.notificationCreatedOn)} <NotificationTarget item={item} />
                  </p>
                </div>
                <div className="flex gap-1">
                  {item.isRead ? null : (
                    <Button size="sm" variant="ghost" onClick={() => markRead.mutate(item.userNotificationId)}>
                      Mark as read
                    </Button>
                  )}
                  <Button size="sm" variant="ghost" onClick={() => dismiss.mutate(item.userNotificationId)}>
                    Dismiss
                  </Button>
                </div>
              </li>
            ))}
          </ul>
        )
      ) : null}
      {list.data?.incomplete ? <p className="mt-2 text-sm text-muted">Some items could not be checked against your current access and are shown as unavailable.</p> : null}
      {markRead.isError ? <ErrorPanel error={markRead.error} /> : null}
      {dismiss.isError ? <ErrorPanel error={dismiss.error} /> : null}
      <div className="mt-2 flex gap-2">
        {cursor ? (
          <Button size="sm" variant="ghost" onClick={() => setCursor(undefined)}>
            Newest
          </Button>
        ) : null}
        {list.data?.nextCursor ? (
          <Button size="sm" variant="ghost" onClick={() => setCursor(list.data?.nextCursor ?? undefined)}>
            Older
          </Button>
        ) : null}
      </div>
    </Card>
  );
}

function TaskCard({ title, query, children }: { title: string; query: { isPending: boolean; isError: boolean; error: unknown; isFetching: boolean; refetch: () => unknown }; children: React.ReactNode }) {
  return (
    <Card
      title={title}
      actions={
        <Button size="sm" variant="secondary" busy={query.isFetching} onClick={() => void query.refetch()}>
          Refresh
        </Button>
      }
    >
      {query.isPending ? <LoadingBlock label={`Loading ${title.toLowerCase()}`} /> : null}
      {query.isError ? <ErrorPanel error={query.error} onRetry={() => void query.refetch()} /> : null}
      {!query.isPending && !query.isError ? children : null}
    </Card>
  );
}

function AccessRequestTasks() {
  const api = useApi();
  const query = useQuery({ queryKey: ["tasks", "access-requests"], queryFn: ({ signal }) => api.accessRequests.approvable(undefined, signal).then((r) => r.result) });
  const count = query.data?.items.length ?? 0;
  return (
    <TaskCard title="Access requests to review" query={query}>
      <p className="text-sm">{count === 0 ? "No access requests are waiting for you." : `${count}${query.data?.nextCursor ? "+" : ""} waiting for your decision.`}</p>
      <Link to="/app/access-requests" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
        Open access requests
      </Link>
    </TaskCard>
  );
}

function MembershipTasks() {
  const api = useApi();
  const requests = useQuery({ queryKey: ["tasks", "membership-requests"], queryFn: ({ signal }) => api.organization.membershipRequests({ status: "Pending", pageSize: 5 }, signal).then((r) => r.result) });
  const proposals = useQuery({ queryKey: ["tasks", "owner-proposals"], queryFn: ({ signal }) => api.organization.ownerProposals({ status: "Pending", pageSize: 5 }, signal).then((r) => r.result) });
  return (
    <>
      <TaskCard title="Membership requests" query={requests}>
        <p className="text-sm">{(requests.data?.totalCount ?? 0) === 0 ? "No membership requests are pending." : `${requests.data?.totalCount} pending.`}</p>
        <Link to="/app/organization/users" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
          Open people and approvals
        </Link>
      </TaskCard>
      <TaskCard title="Owner change proposals" query={proposals}>
        <p className="text-sm">{(proposals.data?.totalCount ?? 0) === 0 ? "No owner change proposals are pending." : `${proposals.data?.totalCount} pending.`}</p>
        <Link to="/app/organization/users" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
          Open people and approvals
        </Link>
      </TaskCard>
    </>
  );
}

function OwnerRecoveryTask() {
  const api = useApi();
  const query = useQuery({ queryKey: ["tasks", "owner-recovery"], queryFn: ({ signal }) => api.organization.ownerRecoveryNotice(signal).then((r) => r.result) });
  if (query.isSuccess && !query.data.case) {
    return null;
  }
  return (
    <TaskCard title="Organization owner recovery" query={query}>
      <p className="text-sm">An organization owner recovery case is open. Review it on the organization overview.</p>
      <Link to="/app/organization" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
        Open organization overview
      </Link>
    </TaskCard>
  );
}

function FieldSearchApprovalTask() {
  return (
    <Card title="Field search approvals">
      <p className="text-sm">Review which fields may be searched in each form.</p>
      <Link to="/app/organization/search-approvals" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
        Open field search approvals
      </Link>
    </Card>
  );
}

function AssignedIncidentTasks() {
  const api = useApi();
  const open = useQuery({ queryKey: ["tasks", "incidents", "Open"], queryFn: ({ signal }) => api.security.incidents({ assignedToMe: true, status: "Open", pageSize: 5 }, signal).then((r) => r.result) });
  const investigating = useQuery({ queryKey: ["tasks", "incidents", "Investigating"], queryFn: ({ signal }) => api.security.incidents({ assignedToMe: true, status: "Investigating", pageSize: 5 }, signal).then((r) => r.result) });
  const total = Number(open.data?.totalCount ?? 0) + Number(investigating.data?.totalCount ?? 0);
  const combined = { isPending: open.isPending || investigating.isPending, isError: open.isError || investigating.isError, error: open.error ?? investigating.error, isFetching: open.isFetching || investigating.isFetching, refetch: () => Promise.all([open.refetch(), investigating.refetch()]) };
  return (
    <TaskCard title="Security incidents assigned to you" query={combined}>
      <p className="text-sm">{total === 0 ? "No open incidents are assigned to you." : `${total} open or under investigation.`}</p>
      <Link to="/app/security/incidents" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
        Open security incidents
      </Link>
    </TaskCard>
  );
}
