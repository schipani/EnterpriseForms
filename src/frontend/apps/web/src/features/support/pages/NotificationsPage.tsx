import type { NotificationResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, buttonClass, EmptyState, LoadingBlock, PageHeader, RowList, Section, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../components/ErrorPanel";
import { has, useText } from "../i18n";
import { FormName, formNameOf } from "../i18n/formName";

/**
 * The notification kinds that have their own fixed sentence (no text is stored with a notification; WP-0 Section 3.2). The sentence
 * is the catalog message `support.notifications.kind.<kind>`, chosen by the kind code alone; an unknown kind reads as Unavailable.
 * Phase C12 (WP-0 §3.9, I-4): no scope, form or record name is stored with an export notification. Phase C13 (WP-0 §3.12): the
 * importer only; no form, file or value is stored with an import notification.
 */
export const NOTIFICATION_KINDS = [
  "ShareGranted",
  "ShareScopeChanged",
  "ShareRevoked",
  "OwnershipReceived",
  "UploadReady",
  "UploadRejected",
  "UploadFailed",
  "ExportReady",
  "ExportInvalidated",
  "ImportReviewRequired",
  "ImportCompleted",
  "ImportFailed",
  "Unavailable",
] as const;

type NotificationKindKey = `support.notifications.kind.${(typeof NOTIFICATION_KINDS)[number]}`;

/** The catalog key of a notification kind's sentence (by code; an uncatalogued kind uses the generic Unavailable sentence). */
export function notificationKindKey(kind: string): NotificationKindKey {
  const key = `support.notifications.kind.${kind}`;
  return has(key) && (NOTIFICATION_KINDS as readonly string[]).includes(kind) ? (key as NotificationKindKey) : "support.notifications.kind.Unavailable";
}

const IMPORT_KINDS = new Set(["ImportReviewRequired", "ImportCompleted", "ImportFailed"]);

function NotificationTarget({ item }: { item: NotificationResponse }) {
  const t = useText();
  if (!item.targetAvailable) {
    return null;
  }
  if (item.formRecordId) {
    return (
      <Link to="/app/records/$formRecordId" params={{ formRecordId: item.formRecordId }}>
        {item.formDefinitionName ? <FormName source={formNameOf({ ...item, formDefinitionName: item.formDefinitionName })} /> : t("support.notifications.openRecord")}
      </Link>
    );
  }
  if (item.uploadSessionId) {
    return <Link to="/app/uploads">{t("support.notifications.openUploads")}</Link>;
  }
  if (item.exportJobId) {
    return <Link to="/app/jobs">{t("support.notifications.openJobs")}</Link>;
  }
  // Phase C13: an import notification opens its own import in PG-076 (`?job=` reopens it at its current step; the server answers 404 for
  // anyone but the importer). Without an id the link falls back to PG-026, where every import has its own card.
  if (IMPORT_KINDS.has(item.notificationKindName)) {
    return item.importJobId ? (
      <Link to="/app/imports/new" search={{ job: item.importJobId }}>
        {t("support.notifications.openImport")}
      </Link>
    ) : (
      <Link to="/app/jobs">{t("support.notifications.openJobs")}</Link>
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
  const t = useText();
  const session = useSession();
  const canManageOrganization = session.hasCapability("organization.manage");
  const canAdministerSecurity = session.hasCapability("security.administer");
  return (
    <>
      <PageHeader title={t("support.notifications.pageTitle")} lead={t("support.notifications.pageLead")} />
      <div className="flex flex-col">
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
  const t = useText();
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
    <Section
      title={t("support.notifications.title")}
      actions={
        <Button size="sm" variant="secondary" busy={list.isFetching} onClick={() => void list.refetch()}>
          {t("support.notifications.refresh")}
        </Button>
      }
    >
      {list.isPending ? <LoadingBlock label={t("support.notifications.loading")} /> : null}
      {list.isError ? <ErrorPanel error={list.error} onRetry={() => void list.refetch()} /> : null}
      {list.data ? (
        <RowList
          items={list.data.items}
          rowKey={(item) => item.userNotificationId}
          label={t("support.notifications.list")}
          emptyState={<EmptyState title={t("support.notifications.emptyTitle")}>{t("support.notifications.emptyBody")}</EmptyState>}
          renderRow={(item) => (
            <>
              <div className="min-w-48 flex-1">
                <p className={item.isRead ? "text-body" : "font-semibold text-body"}>
                  {item.isRead ? null : <span className="sr-only">{t("support.notifications.unread")}</span>}
                  {t(notificationKindKey(item.notificationKindName))}
                </p>
                <p className="text-help text-muted">
                  {formatter.instant(item.notificationCreatedOn)} <NotificationTarget item={item} />
                </p>
              </div>
              <div className="flex gap-1">
                {item.isRead ? null : (
                  <Button size="sm" variant="ghost" onClick={() => markRead.mutate(item.userNotificationId)}>
                    {t("support.notifications.markRead")}
                  </Button>
                )}
                <Button size="sm" variant="ghost" onClick={() => dismiss.mutate(item.userNotificationId)}>
                  {t("support.notifications.dismiss")}
                </Button>
              </div>
            </>
          )}
        />
      ) : null}
      {list.data?.incomplete ? <p className="text-help text-muted">{t("support.notifications.incomplete")}</p> : null}
      {markRead.isError ? <ErrorPanel error={markRead.error} /> : null}
      {dismiss.isError ? <ErrorPanel error={dismiss.error} /> : null}
      {cursor || list.data?.nextCursor ? (
        <div className="flex gap-2">
          {cursor ? (
            <Button size="sm" variant="ghost" onClick={() => setCursor(undefined)}>
              {t("support.notifications.newest")}
            </Button>
          ) : null}
          {list.data?.nextCursor ? (
            <Button size="sm" variant="ghost" onClick={() => setCursor(list.data?.nextCursor ?? undefined)}>
              {t("support.notifications.older")}
            </Button>
          ) : null}
        </div>
      ) : null}
    </Section>
  );
}

function TaskCard({ title, query, children }: { title: string; query: { isPending: boolean; isError: boolean; error: unknown; isFetching: boolean; refetch: () => unknown }; children: React.ReactNode }) {
  const t = useText();
  return (
    <Section
      title={title}
      actions={
        <Button size="sm" variant="secondary" busy={query.isFetching} onClick={() => void query.refetch()}>
          {t("support.tasks.refresh")}
        </Button>
      }
    >
      {query.isPending ? <LoadingBlock label={t("support.tasks.loading", { title })} /> : null}
      {query.isError ? <ErrorPanel error={query.error} onRetry={() => void query.refetch()} /> : null}
      {!query.isPending && !query.isError ? children : null}
    </Section>
  );
}

function AccessRequestTasks() {
  const t = useText();
  const api = useApi();
  const query = useQuery({ queryKey: ["tasks", "access-requests"], queryFn: ({ signal }) => api.accessRequests.approvable(undefined, signal).then((r) => r.result) });
  const count = query.data?.items.length ?? 0;
  return (
    <TaskCard title={t("support.tasks.accessRequestsTitle")} query={query}>
      <p className="text-body-copy">{count === 0 ? t("support.tasks.accessRequestsNone") : query.data?.nextCursor ? t("support.tasks.accessRequestsWaitingMore", { count }) : t("support.tasks.accessRequestsWaiting", { count })}</p>
      <Link to="/app/access-requests" className={`self-start ${buttonClass("secondary", "sm")}`}>
        {t("support.tasks.openAccessRequests")}
      </Link>
    </TaskCard>
  );
}

function MembershipTasks() {
  const t = useText();
  const api = useApi();
  const requests = useQuery({ queryKey: ["tasks", "membership-requests"], queryFn: ({ signal }) => api.organization.membershipRequests({ status: "Pending", pageSize: 5 }, signal).then((r) => r.result) });
  const proposals = useQuery({ queryKey: ["tasks", "owner-proposals"], queryFn: ({ signal }) => api.organization.ownerProposals({ status: "Pending", pageSize: 5 }, signal).then((r) => r.result) });
  const requestCount = Number(requests.data?.totalCount ?? 0);
  const proposalCount = Number(proposals.data?.totalCount ?? 0);
  return (
    <>
      <TaskCard title={t("support.tasks.membershipRequestsTitle")} query={requests}>
        <p className="text-body-copy">{requestCount === 0 ? t("support.tasks.membershipRequestsNone") : t("support.tasks.pending", { count: requestCount })}</p>
        <Link to="/app/organization/users" className={`self-start ${buttonClass("secondary", "sm")}`}>
          {t("support.tasks.openPeopleAndApprovals")}
        </Link>
      </TaskCard>
      <TaskCard title={t("support.tasks.ownerProposalsTitle")} query={proposals}>
        <p className="text-body-copy">{proposalCount === 0 ? t("support.tasks.ownerProposalsNone") : t("support.tasks.pending", { count: proposalCount })}</p>
        <Link to="/app/organization/users" className={`self-start ${buttonClass("secondary", "sm")}`}>
          {t("support.tasks.openPeopleAndApprovals")}
        </Link>
      </TaskCard>
    </>
  );
}

function OwnerRecoveryTask() {
  const t = useText();
  const api = useApi();
  const query = useQuery({ queryKey: ["tasks", "owner-recovery"], queryFn: ({ signal }) => api.organization.ownerRecoveryNotice(signal).then((r) => r.result) });
  if (query.isSuccess && !query.data.case) {
    return null;
  }
  return (
    <TaskCard title={t("support.tasks.ownerRecoveryTitle")} query={query}>
      <p className="text-body-copy">{t("support.tasks.ownerRecoveryBody")}</p>
      <Link to="/app/organization" className={`self-start ${buttonClass("secondary", "sm")}`}>
        {t("support.tasks.openOrganizationOverview")}
      </Link>
    </TaskCard>
  );
}

function FieldSearchApprovalTask() {
  const t = useText();
  return (
    <Section title={t("support.tasks.fieldSearchTitle")}>
      <p className="text-body-copy">{t("support.tasks.fieldSearchBody")}</p>
      <Link to="/app/organization/search-approvals" className={`self-start ${buttonClass("secondary", "sm")}`}>
        {t("support.tasks.openFieldSearch")}
      </Link>
    </Section>
  );
}

function AssignedIncidentTasks() {
  const t = useText();
  const api = useApi();
  const open = useQuery({ queryKey: ["tasks", "incidents", "Open"], queryFn: ({ signal }) => api.security.incidents({ assignedToMe: true, status: "Open", pageSize: 5 }, signal).then((r) => r.result) });
  const investigating = useQuery({ queryKey: ["tasks", "incidents", "Investigating"], queryFn: ({ signal }) => api.security.incidents({ assignedToMe: true, status: "Investigating", pageSize: 5 }, signal).then((r) => r.result) });
  const total = Number(open.data?.totalCount ?? 0) + Number(investigating.data?.totalCount ?? 0);
  const combined = { isPending: open.isPending || investigating.isPending, isError: open.isError || investigating.isError, error: open.error ?? investigating.error, isFetching: open.isFetching || investigating.isFetching, refetch: () => Promise.all([open.refetch(), investigating.refetch()]) };
  return (
    <TaskCard title={t("support.tasks.incidentsTitle")} query={combined}>
      <p className="text-body-copy">{total === 0 ? t("support.tasks.incidentsNone") : t("support.tasks.incidentsOpen", { count: total })}</p>
      <Link to="/app/security/incidents" className={`self-start ${buttonClass("secondary", "sm")}`}>
        {t("support.tasks.openIncidents")}
      </Link>
    </TaskCard>
  );
}
