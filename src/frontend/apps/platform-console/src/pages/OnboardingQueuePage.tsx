import { Badge, Button, Card, DataTable, EmptyState, LoadingBlock, Pager, Select, TextInput, useDebouncedValue, type DataTableColumn } from "@enterpriseforms/ui";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { consoleApi, type OnboardingItem } from "../api/client";
import { formatDateTime, formatNumber, type StateTone as StatusTone } from "../app/format";
import { stateNode } from "../app/labels";
import { navigate, onboardingPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { lookup, t as currentText, useText } from "../i18n";
import { PAGE_SIZE, useNarrowViewport } from "./ApprovalsPage";
import { ErrorStatus } from "./DecisionParts";

/** The onboarding queue's status filters (values are the Authority's filter codes). */
export const ONBOARDING_STATUS_FILTERS = ["all", "needs_approval", "awaiting_key_custody", "initialized", "closed"] as const;
const onboardingFilterOptions = (): Array<{ value: string; label: string }> => ONBOARDING_STATUS_FILTERS.map((value) => ({ value, label: lookup(`console.onboarding.filter.${value}`) ?? value }));

export const displayStateTone = (state: string): StatusTone =>
  state === "Active" ? "success" : state === "Rejected" ? "danger" : state === "Cancelled" || state === "Expired" ? "neutral" : state === "Activating" ? "info" : "warning";

/** Progress in words from the Authority's own numbers; the colour only repeats it. */
export function onboardingChip(item: Pick<OnboardingItem, "displayState" | "approvalsRecorded" | "approvalsRequired" | "approvedByMe">): { text: ReactNode; tone: StatusTone } {
  if (item.displayState === "AwaitingApproval") {
    const params = { recorded: formatNumber(item.approvalsRecorded), required: formatNumber(item.approvalsRequired) };
    return { text: item.approvedByMe ? currentText("console.common.approvalsChipYouApproved", params) : currentText("console.common.approvalsChip", params), tone: Number(item.approvalsRecorded) > 0 ? "warning" : "neutral" };
  }
  return { text: stateNode(item.displayState), tone: displayStateTone(item.displayState) };
}

function OnboardingCard({ r }: { r: OnboardingItem }) {
  const t = useText();
  const chip = onboardingChip(r);
  return (
    <li>
      <Card as="article" aria-label={r.organizationDisplayName}>
        <div className="flex flex-wrap items-start justify-between gap-2">
          <p className="min-w-0 break-words font-semibold">{r.organizationDisplayName}</p>
          <Badge tone={chip.tone}>{chip.text}</Badge>
        </div>
        <dl className="grid grid-cols-[fit-content(50%)_minmax(0,1fr)] gap-x-4 gap-y-1 text-sm">
          <dt className="break-words text-muted">{t("console.common.owners")}</dt>
          <dd>{formatNumber(r.ownerCount)}</dd>
          <dt className="break-words text-muted">{t("console.common.createdBy")}</dt>
          <dd className="break-words">{r.createdByOperatorDisplayName}</dd>
          <dt className="break-words text-muted">{t("console.common.created")}</dt>
          <dd>{formatDateTime(r.createdOn)}</dd>
          <dt className="break-words text-muted">{t("console.common.expires")}</dt>
          <dd>{formatDateTime(r.expiresOn)}</dd>
        </dl>
        <Button variant="secondary" size="sm" className="self-start" aria-label={t("console.common.reviewItem", { name: r.organizationDisplayName })} onClick={() => navigate(onboardingPath(r.requestId))}>
          {t("console.common.review")}
        </Button>
      </Card>
    </li>
  );
}

/** PG-074 Onboarding: organization onboarding requests. Paging, search and filtering are the Authority's (server-side, cursor-based). */
export function OnboardingQueuePage() {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const initial = new URLSearchParams(window.location.search);
  const [search, setSearch] = useState(initial.get("q") ?? "");
  const [status, setStatus] = useState<string>((ONBOARDING_STATUS_FILTERS as readonly string[]).includes(initial.get("status") ?? "") ? initial.get("status")! : "all");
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
    queryKey: ["onboarding", q, status, cursor ?? ""],
    queryFn: () => consoleApi.onboardingQueue({ q, status, cursor, limit: PAGE_SIZE }),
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

  const columns: Array<DataTableColumn<OnboardingItem>> = [
    { key: "organization", header: t("console.common.organization"), isRowHeader: true, render: (r) => r.organizationDisplayName },
    { key: "owners", header: t("console.common.owners"), render: (r) => formatNumber(r.ownerCount) },
    { key: "createdBy", header: t("console.common.createdBy"), render: (r) => r.createdByOperatorDisplayName },
    { key: "created", header: t("console.common.created"), render: (r) => formatDateTime(r.createdOn) },
    { key: "expires", header: t("console.common.expires"), render: (r) => formatDateTime(r.expiresOn) },
    {
      key: "progress",
      header: t("console.common.progress"),
      render: (r) => {
        const chip = onboardingChip(r);
        return <Badge tone={chip.tone}>{chip.text}</Badge>;
      },
    },
    {
      key: "actions",
      header: t("console.common.actions"),
      isActions: true,
      render: (r) => (
        <Button variant="secondary" size="sm" aria-label={t("console.common.reviewItem", { name: r.organizationDisplayName })} onClick={() => navigate(onboardingPath(r.requestId))}>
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
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 ref={headingRef} tabIndex={-1} className="text-2xl font-semibold">
            {t("console.onboarding.heading")}
          </h1>
          <p className="mt-1 text-sm text-muted">{t("console.onboarding.intro")}</p>
        </div>
        <Button variant="primary" onClick={() => navigate("/platform/onboarding/new")}>
          {t("console.onboarding.newOrganization")}
        </Button>
      </div>
      <div className="grid gap-3 rounded-panel border border-line bg-surface p-4 sm:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <TextInput label={t("console.common.search")} type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder={t("console.common.organizationName")} maxLength={200} autoComplete="off" />
        <Select label={t("console.common.status")} value={status} onValueChange={setStatus} options={onboardingFilterOptions()} />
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
      {queue.isLoading ? <LoadingBlock label={t("console.onboarding.loading")} /> : null}
      {page ? (
        <div className="flex flex-col gap-3" aria-busy={queue.isFetching}>
          {page.items.length === 0 ? (
            <EmptyState title={t("console.onboarding.empty.title")}>{status === "all" && !q ? t("console.onboarding.empty.createHint") : t("console.common.changeSearchOrStatus")}</EmptyState>
          ) : narrow ? (
            <ul aria-label={t("console.onboarding.listLabel")} className="flex list-none flex-col gap-3 p-0">
              {page.items.map((r) => (
                <OnboardingCard key={r.requestId} r={r} />
              ))}
            </ul>
          ) : (
            <DataTable caption={t("console.onboarding.listLabel")} columns={columns} rows={page.items} rowKey={(r) => r.requestId} />
          )}
          <Pager
            label={t("console.onboarding.pagerLabel")}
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
