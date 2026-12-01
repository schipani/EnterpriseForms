import { Badge, Button, Card, DataTable, EmptyState, LoadingBlock, Pager, Select, StatusMessage, TextInput, useDebouncedValue, type DataTableColumn } from "@enterpriseforms/ui";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { consoleApi, type RequestItem } from "../api/client";
import { describeError } from "../app/errors";
import { ErrorText } from "../app/ErrorText";
import { approvalChip, formatDateTime, identitySummary, STATUS_FILTERS, statusFilterOptions } from "../app/format";
import { RoleLabel } from "../app/labels";
import { navigate, reviewPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { useText } from "../i18n";

export const PAGE_SIZE = 15;

/** Below this width the queue is shown as cards instead of a table (no horizontal scrolling table on phones). */
export const CARD_BREAKPOINT = 768;
const narrowQuery = `(max-width: ${CARD_BREAKPOINT - 1}px)`;
export function useNarrowViewport(): boolean {
  return useSyncExternalStore(
    (notify) => {
      if (typeof window.matchMedia !== "function") return () => undefined;
      const media = window.matchMedia(narrowQuery);
      media.addEventListener("change", notify);
      return () => media.removeEventListener("change", notify);
    },
    () => (typeof window.matchMedia === "function" ? window.matchMedia(narrowQuery).matches : false),
    () => false,
  );
}

/** One request as a card: the same facts and the same Review details action as a table row, in reading order. */
function RequestCard({ r }: { r: RequestItem }) {
  const t = useText();
  const identity = identitySummary(r.target);
  const chip = approvalChip(r);
  return (
    <li>
      <Card as="article" aria-label={t("console.approvals.cardLabel", { person: r.displayNameHint, organization: r.organizationDisplayName })}>
        <div className="flex flex-wrap items-start justify-between gap-2">
          <div className="min-w-0">
            <p className="break-words font-semibold">{r.displayNameHint}</p>
            <p className="break-words text-help text-muted">
              {identity.subject}
              {identity.issuer ? ` · ${identity.issuer}` : ""}
            </p>
          </div>
          <Badge tone={chip.tone}>{chip.text}</Badge>
        </div>
        <dl className="grid grid-cols-[fit-content(50%)_minmax(0,1fr)] gap-x-4 gap-y-1 text-sm">
          <dt className="break-words text-muted">{t("console.common.organization")}</dt>
          <dd className="break-words">{r.organizationDisplayName}</dd>
          <dt className="break-words text-muted">{t("console.approvals.requestedRole")}</dt>
          <dd>
            <RoleLabel role={r.initialRoleName} />
          </dd>
          <dt className="break-words text-muted">{t("console.approvals.requested")}</dt>
          <dd>{formatDateTime(r.requestedOn)}</dd>
          <dt className="break-words text-muted">{t("console.common.expires")}</dt>
          <dd>{formatDateTime(r.expiresOn)}</dd>
        </dl>
        <Button
          variant="secondary"
          size="sm"
          className="self-start"
          aria-label={t("console.approvals.reviewDetailsFor", { person: r.displayNameHint, organization: r.organizationDisplayName })}
          onClick={() => navigate(reviewPath(r.organizationId, r.requestId))}
        >
          {t("console.approvals.reviewDetails")}
        </Button>
      </Card>
    </li>
  );
}

/** PG-070 Operator approvals: the cross-organization membership-request queue. Paging, search and filtering are the Authority's (server-side, cursor-based, newest first). */
export function ApprovalsPage() {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const initial = new URLSearchParams(window.location.search);
  const [search, setSearch] = useState(initial.get("q") ?? "");
  const [status, setStatus] = useState<string>((STATUS_FILTERS as readonly string[]).includes(initial.get("status") ?? "") ? initial.get("status")! : "needs_decision");
  // Cursor-based paging: `cursors[i]` is the cursor that fetched page i (page 0 has none), so Previous is a pop, not a client-side slice.
  const [cursors, setCursors] = useState<Array<string | undefined>>([undefined]);
  const q = useDebouncedValue(search.trim());
  const headingRef = useRef<HTMLHeadingElement>(null);
  const narrow = useNarrowViewport();

  useEffect(() => {
    const params = new URLSearchParams();
    if (q) params.set("q", q);
    if (status !== "needs_decision") params.set("status", status);
    window.history.replaceState(null, "", window.location.pathname + (params.size ? `?${params.toString()}` : ""));
    setCursors([undefined]);
  }, [q, status]);

  const cursor = cursors[cursors.length - 1];
  const queue = useQuery({
    queryKey: ["queue", q, status, cursor ?? ""],
    queryFn: () => consoleApi.queue({ q, status, cursor, limit: PAGE_SIZE }),
    placeholderData: keepPreviousData,
  });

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

  const columns: Array<DataTableColumn<RequestItem>> = [
    { key: "organization", header: t("console.common.organization"), isRowHeader: true, render: (r) => r.organizationDisplayName },
    {
      key: "person",
      header: t("console.approvals.requestedPerson"),
      render: (r) => {
        const identity = identitySummary(r.target);
        return (
          <div className="min-w-0">
            <p className="font-medium">{r.displayNameHint}</p>
            <p className="text-help text-muted">
              {identity.subject}
              {identity.issuer ? ` · ${identity.issuer}` : ""}
            </p>
          </div>
        );
      },
    },
    { key: "role", header: t("console.approvals.requestedRole"), render: (r) => <RoleLabel role={r.initialRoleName} /> },
    { key: "requested", header: t("console.approvals.requested"), render: (r) => formatDateTime(r.requestedOn) },
    { key: "expires", header: t("console.common.expires"), render: (r) => formatDateTime(r.expiresOn) },
    {
      key: "progress",
      header: t("console.approvals.approvalProgress"),
      render: (r) => {
        const chip = approvalChip(r);
        return <Badge tone={chip.tone}>{chip.text}</Badge>;
      },
    },
    {
      key: "actions",
      header: t("console.common.actions"),
      isActions: true,
      render: (r) => (
        <Button
          variant="secondary"
          size="sm"
          aria-label={t("console.approvals.reviewDetailsFor", { person: r.displayNameHint, organization: r.organizationDisplayName })}
          onClick={() => navigate(reviewPath(r.organizationId, r.requestId))}
        >
          {t("console.approvals.reviewDetails")}
        </Button>
      ),
    },
  ];

  const page = queue.data;
  const total = page ? Number(page.totalCount) : 0;
  const error = queue.isError ? describeError(queue.error) : null;
  const pageStart = (cursors.length - 1) * PAGE_SIZE + 1;
  const defaultView = status === "needs_decision" && !q;
  return (
    <div className="flex flex-col gap-4">
      <div>
        <h1 ref={headingRef} className="text-2xl font-semibold">
          {t("console.approvals.heading")}
        </h1>
        <p className="mt-1 text-sm text-muted">{t("console.approvals.intro")}</p>
      </div>
      <div className="grid gap-3 rounded-panel border border-line bg-surface p-4 sm:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <TextInput label={t("console.common.search")} type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder={t("console.approvals.searchPlaceholder")} maxLength={200} autoComplete="off" />
        <Select label={t("console.common.status")} value={status} onValueChange={setStatus} options={statusFilterOptions()} />
      </div>
      {error ? (
        <StatusMessage
          tone={error.tone}
          title={error.title}
          actions={
            error.retryable || error.reload ? (
              <Button variant="secondary" size="sm" onClick={() => void queue.refetch()}>
                {t("console.common.tryAgain")}
              </Button>
            ) : undefined
          }
        >
          <ErrorText error={error} />
        </StatusMessage>
      ) : null}
      {queue.isLoading ? <LoadingBlock label={t("console.approvals.loading")} /> : null}
      {page ? (
        <div className="flex flex-col gap-3" aria-busy={queue.isFetching}>
          {page.items.length === 0 ? (
            <EmptyState title={defaultView ? t("console.approvals.empty.noneTitle") : t("console.approvals.empty.noMatchTitle")}>
              {defaultView ? t("console.approvals.empty.noneHint") : t("console.common.changeSearchOrStatus")}
            </EmptyState>
          ) : narrow ? (
            <ul aria-label={t("console.approvals.listLabel")} className="flex list-none flex-col gap-3 p-0">
              {page.items.map((r) => (
                <RequestCard key={r.requestId} r={r} />
              ))}
            </ul>
          ) : (
            <DataTable caption={t("console.approvals.listLabel")} columns={columns} rows={page.items} rowKey={(r) => r.requestId} />
          )}
          <Pager
            label={t("console.approvals.pagerLabel")}
            noun={t("console.approvals.pagerNoun")}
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
