import { Badge, Button, Card, DataTable, EmptyState, LoadingBlock, Pager, Select, TextInput, useDebouncedValue, type DataTableColumn } from "@enterpriseforms/ui";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { consoleApi, type RecoveryItem } from "../api/client";
import { formatDateTime, formatNumber, type StateTone as StatusTone } from "../app/format";
import { stateNode } from "../app/labels";
import { navigate, organizationPath, recoveryPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { lookup, t as currentText, useText } from "../i18n";
import { PAGE_SIZE, useNarrowViewport } from "./ApprovalsPage";
import { ErrorStatus } from "./DecisionParts";

/** The recovery queue's status filters (values are the Authority's filter codes). */
export const RECOVERY_STATUS_FILTERS = ["all", "open", "awaiting_approvals", "waiting_period", "ready", "objected", "recovered", "closed"] as const;
const recoveryFilterOptions = (): Array<{ value: string; label: string }> => RECOVERY_STATUS_FILTERS.map((value) => ({ value, label: lookup(`console.recovery.filter.${value}`) ?? value }));

export const recoveryStateTone = (state: string): StatusTone =>
  state === "Recovered" ? "success" : state === "BlockedByObjection" ? "danger" : state === "Cancelled" || state === "Expired" || state === "Invalidated" ? "neutral" : state === "ReadyForRecovery" || state === "Recovering" ? "info" : "warning";

/** Progress in words from the Authority's own numbers; the colour only repeats it. */
export function recoveryChip(item: Pick<RecoveryItem, "displayState" | "approvalsRecorded" | "approvalsRequired" | "approvedByMe">): { text: ReactNode; tone: StatusTone } {
  if (item.displayState === "AwaitingApprovals") {
    const params = { recorded: formatNumber(item.approvalsRecorded), required: formatNumber(item.approvalsRequired) };
    return { text: item.approvedByMe ? currentText("console.common.approvalsChipYouApproved", params) : currentText("console.common.approvalsChip", params), tone: Number(item.approvalsRecorded) > 0 ? "warning" : "neutral" };
  }
  return { text: stateNode(item.displayState), tone: recoveryStateTone(item.displayState) };
}

function RecoveryCard({ r }: { r: RecoveryItem }) {
  const t = useText();
  const chip = recoveryChip(r);
  const name = t("console.recovery.caseName", { organization: r.organizationDisplayName, incident: r.incidentReference });
  return (
    <li>
      <Card as="article" aria-label={name}>
        <div className="flex flex-wrap items-start justify-between gap-2">
          <p className="min-w-0 break-words font-semibold">{r.organizationDisplayName}</p>
          <Badge tone={chip.tone}>{chip.text}</Badge>
        </div>
        <dl className="grid grid-cols-[fit-content(50%)_minmax(0,1fr)] gap-x-4 gap-y-1 text-sm">
          <dt className="break-words text-muted">{t("console.recovery.incident")}</dt>
          <dd className="break-words">{r.incidentReference}</dd>
          <dt className="break-words text-muted">{t("console.recovery.replacements")}</dt>
          <dd>{formatNumber(r.replacementCount)}</dd>
          <dt className="break-words text-muted">{t("console.recovery.openedBy")}</dt>
          <dd className="break-words">{r.openedByOperatorDisplayName}</dd>
          <dt className="break-words text-muted">{t("console.recovery.opened")}</dt>
          <dd>{formatDateTime(r.openedOn)}</dd>
          <dt className="break-words text-muted">{t("console.recovery.waitingPeriodEnds")}</dt>
          <dd>{formatDateTime(r.waitingPeriodEndsOn)}</dd>
        </dl>
        <Button variant="secondary" size="sm" className="self-start" aria-label={t("console.common.reviewItem", { name })} onClick={() => navigate(recoveryPath(r.caseId))}>
          {t("console.common.review")}
        </Button>
      </Card>
    </li>
  );
}

/** PG-075 Owner recovery: cases and the organizations that need one. Paging, search and filtering are the Authority's (server-side, cursor-based). */
export function RecoveryQueuePage() {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const initial = new URLSearchParams(window.location.search);
  const [search, setSearch] = useState(initial.get("q") ?? "");
  const [status, setStatus] = useState<string>((RECOVERY_STATUS_FILTERS as readonly string[]).includes(initial.get("status") ?? "") ? initial.get("status")! : "all");
  const [cursors, setCursors] = useState<Array<string | undefined>>([undefined]);
  const q = useDebouncedValue(search.trim());
  const headingRef = useRef<HTMLHeadingElement>(null);
  const narrow = useNarrowViewport();

  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => {
    const params = new URLSearchParams();
    if (q) params.set("q", q);
    if (status !== "all") params.set("status", status);
    window.history.replaceState(null, "", window.location.pathname + (params.size ? `?${params.toString()}` : ""));
    setCursors([undefined]);
  }, [q, status]);

  const cursor = cursors[cursors.length - 1];
  const queue = useQuery({
    queryKey: ["recovery", q, status, cursor ?? ""],
    queryFn: () => consoleApi.recoveryQueue({ q, status, cursor, limit: PAGE_SIZE }),
    placeholderData: keepPreviousData,
  });
  const needing = useQuery({ queryKey: ["recovery-needing"], queryFn: () => consoleApi.organizations({ q: "", filter: "needs_owners", limit: 10 }) });

  useEffect(() => {
    if (queue.isSuccess && !queue.isPlaceholderData) {
      touch();
    }
  }, [queue.isSuccess, queue.isPlaceholderData, queue.dataUpdatedAt, touch]);
  useEffect(() => {
    if (queue.isError) {
      handleError(queue.error);
    }
  }, [queue.isError, queue.error, handleError]);
  useEffect(() => {
    if (needing.isError) {
      handleError(needing.error);
    }
  }, [needing.isError, needing.error, handleError]);

  const columns: Array<DataTableColumn<RecoveryItem>> = [
    { key: "organization", header: t("console.common.organization"), isRowHeader: true, render: (r) => r.organizationDisplayName },
    { key: "incident", header: t("console.recovery.incident"), render: (r) => r.incidentReference },
    { key: "replacements", header: t("console.recovery.replacements"), render: (r) => formatNumber(r.replacementCount) },
    { key: "openedBy", header: t("console.recovery.openedBy"), render: (r) => r.openedByOperatorDisplayName },
    { key: "opened", header: t("console.recovery.opened"), render: (r) => formatDateTime(r.openedOn) },
    { key: "waiting", header: t("console.recovery.waitingPeriodEnds"), render: (r) => formatDateTime(r.waitingPeriodEndsOn) },
    {
      key: "progress",
      header: t("console.common.progress"),
      render: (r) => {
        const chip = recoveryChip(r);
        return <Badge tone={chip.tone}>{chip.text}</Badge>;
      },
    },
    {
      key: "actions",
      header: t("console.common.actions"),
      isActions: true,
      render: (r) => (
        <Button variant="secondary" size="sm" aria-label={t("console.common.reviewItem", { name: t("console.recovery.caseName", { organization: r.organizationDisplayName, incident: r.incidentReference }) })} onClick={() => navigate(recoveryPath(r.caseId))}>
          {t("console.common.review")}
        </Button>
      ),
    },
  ];

  const page = queue.data;
  const total = page ? Number(page.totalCount) : 0;
  const pageStart = (cursors.length - 1) * PAGE_SIZE + 1;
  return (
    <div className="flex flex-col gap-4">
      <div>
        <h1 ref={headingRef} tabIndex={-1} className="text-2xl font-semibold">
          {t("console.recovery.heading")}
        </h1>
        <p className="mt-1 text-sm text-muted">{t("console.recovery.intro")}</p>
      </div>
      <Card title={t("console.recovery.needingTitle")}>
        {needing.isLoading ? <LoadingBlock label={t("console.recovery.needingLoading")} /> : null}
        {needing.isError ? <ErrorStatus error={needing.error} /> : null}
        {needing.data ? (
          needing.data.items.length === 0 ? (
            <p className="text-sm text-muted">{t("console.recovery.needingNone")}</p>
          ) : (
            <ul aria-label={t("console.recovery.needingTitle")} className="flex list-none flex-col gap-2 p-0">
              {needing.data.items.map((o) => (
                <li key={o.organizationId} className="flex flex-wrap items-center justify-between gap-2 rounded-control border border-line p-3">
                  <div className="min-w-0">
                    <p className="break-words font-medium">{o.organizationDisplayName}</p>
                    <p className="text-help text-muted">
                      {t("console.common.enabledOwnerCount", { count: Number(o.enabledOwnerCount) })} · {t("console.common.memberCount", { count: Number(o.memberCount) })}
                    </p>
                  </div>
                  <div className="flex flex-wrap gap-2">
                    <Button variant="ghost" size="sm" aria-label={t("console.common.detailsFor", { name: o.organizationDisplayName })} onClick={() => navigate(organizationPath(o.organizationId))}>
                      {t("console.common.details")}
                    </Button>
                    <Button variant="secondary" size="sm" aria-label={t("console.recovery.createCaseFor", { name: o.organizationDisplayName })} onClick={() => navigate(`/platform/recovery/new?organizationId=${o.organizationId}`)}>
                      {t("console.recovery.createCase")}
                    </Button>
                  </div>
                </li>
              ))}
            </ul>
          )
        ) : null}
      </Card>
      <div className="grid gap-3 rounded-panel border border-line bg-surface p-4 sm:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <TextInput label={t("console.common.search")} type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder={t("console.recovery.searchPlaceholder")} maxLength={200} autoComplete="off" />
        <Select label={t("console.common.status")} value={status} onValueChange={setStatus} options={recoveryFilterOptions()} />
      </div>
      {queue.isError ? (
        <ErrorStatus
          error={queue.error}
          action={(view) =>
            view.retryable || view.reload ? (
              <Button variant="secondary" size="sm" onClick={() => void queue.refetch()}>
                {t("console.common.tryAgain")}
              </Button>
            ) : undefined
          }
        />
      ) : null}
      {queue.isLoading ? <LoadingBlock label={t("console.recovery.loading")} /> : null}
      {page ? (
        <div className="flex flex-col gap-3" aria-busy={queue.isFetching}>
          {page.items.length === 0 ? (
            <EmptyState title={t("console.recovery.empty.title")}>{status === "all" && !q ? t("console.recovery.empty.createHint") : t("console.common.changeSearchOrStatus")}</EmptyState>
          ) : narrow ? (
            <ul aria-label={t("console.recovery.listLabel")} className="flex list-none flex-col gap-3 p-0">
              {page.items.map((r) => (
                <RecoveryCard key={r.caseId} r={r} />
              ))}
            </ul>
          ) : (
            <DataTable caption={t("console.recovery.listLabel")} columns={columns} rows={page.items} rowKey={(r) => r.caseId} />
          )}
          <Pager
            label={t("console.recovery.pagerLabel")}
            noun={t("console.recovery.pagerNoun")}
            pageStart={page.items.length === 0 ? 0 : pageStart}
            itemCount={page.items.length}
            totalCount={total}
            pageSize={PAGE_SIZE}
            hasPrevious={cursors.length > 1}
            hasNext={Boolean(page.nextCursor)}
            busy={queue.isFetching}
            onPrevious={() => setCursors((c) => c.slice(0, -1))}
            onNext={() => setCursors((c) => (page.nextCursor ? [...c, page.nextCursor] : c))}
          />
        </div>
      ) : null}
    </div>
  );
}
