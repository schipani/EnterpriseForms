import { useApi, useSession } from "@enterpriseforms/app-runtime";
import type { SecurityCommandTimelineItemResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, Card, DataTable, EmptyState, LoadingBlock, PageHeader, Select, StatusMessage, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Fragment, useState } from "react";
import { usePagingErrorFocus } from "../components/usePagingErrorFocus";
import { ErrorPanel } from "../../support";
import { AuditViewTabs } from "../components/AuditViewTabs";
import { SecurityHomeHint, isGateClosed } from "../components/SecurityHomeHint";
import { FIRST_PAGE, currentCursor, formatInstant, nextPage, previousPage, shortId, type AuditPageTrail } from "../components/auditExplorerModel";
import {
  EMPTY_TIMELINE_FILTERS,
  TIMELINE_AUDIT_KINDS,
  TIMELINE_COMMAND_KINDS,
  TIMELINE_STATES,
  formatDetail,
  hasTimelineFilters,
  stateLabel,
  toTimelineQuery,
  validateTimelineFilters,
  type TimelineFilterState,
} from "../components/securityCommandTimelineModel";
import { useText, type AuditText } from "../i18n";
import { AuditStatement, DirectoryName, TimelineDetailKey, archiveStateLabel, timelineKindLabel, timelineLabel, TimelineWithheldField } from "../i18n/auditCodes";

/**
 * Security-command timeline (C8 M4-3, AC-8.2; a tab of PG-054). Security Auditors only. Every page is read and served by the
 * Authorization Authority from its own database after it recorded the access; receipt by the browser is not attested. Envelopes
 * carry identifiers and codes only: free text, notes, step-up evidence, share scopes and counts are withheld (named, never shown).
 * A command item's fields are read from the Authority's command row, which is not cryptographically verified. "Journal-backed"
 * means a journal entry naming the command was found; the row's fields are not checked against it. "Command row only" items
 * (most rejected commands) have no such entry, which is expected and is not a sign of tampering.
 */
export function SecurityCommandTimelinePage() {
  const formatter = useFormatter();
  const t = useText();
  const session = useSession();
  const api = useApi();
  const [filters, setFilters] = useState<TimelineFilterState>(EMPTY_TIMELINE_FILTERS);
  const [trail, setTrail] = useState<AuditPageTrail>(FIRST_PAGE);
  const errors = validateTimelineFilters(filters);
  const valid = Object.keys(errors).length === 0;
  const query = toTimelineQuery(filters, currentCursor(trail));
  const allowed = session.hasCapability("audit.view");
  const timeline = useQuery({
    queryKey: ["audit", "security-commands", query],
    queryFn: ({ signal }) => api.audit.securityCommands(query, signal).then((r) => r.result),
    enabled: allowed && valid,
    placeholderData: (previous) => previous,
    staleTime: 0,
  });
  const paging = usePagingErrorFocus(timeline);

  if (!allowed) {
    return (
      <>
        <PageHeader title={t("audit.timeline.title")} />
        <StatusMessage tone="info" title={t("audit.common.noPermission")}>
          {t("audit.timeline.noPermission")}
        </StatusMessage>
        <SecurityHomeHint />
      </>
    );
  }

  const change = (patch: Partial<TimelineFilterState>) => {
    setFilters((current) => ({ ...current, ...patch }));
    setTrail(FIRST_PAGE);
  };
  const data = timeline.data;
  const pageNumber = trail.cursors.length;
  // Activation is ignored while a control is unavailable (aria-disabled): on the first or last page, or while a page loads.
  const goPrevious = () => {
    if (pageNumber > 1 && !timeline.isFetching) {
      paging.pageMoveStarted();
      setTrail((t) => previousPage(t));
    }
  };
  const goNext = () => {
    const cursor = data?.nextCursor;
    if (cursor && !timeline.isFetching) {
      paging.pageMoveStarted();
      setTrail((t) => nextPage(t, cursor));
    }
  };
  return (
    <>
      <PageHeader
        title={t("audit.timeline.title")}
        lead={t("audit.timeline.lead")}
        actions={
          // aria-disabled, not disabled, so a keyboard Refresh keeps its focus while the page reloads; activation is ignored meanwhile.
          <Button variant="secondary" size="sm" icon={ActionIcons.refresh} aria-disabled={timeline.isFetching || !valid} onClick={() => {
              if (!timeline.isFetching && valid) void timeline.refetch();
            }}
          >
            {t("audit.common.refresh")}
          </Button>
        }
      />
      <div className="flex flex-col gap-4">
        <AuditViewTabs current="commands" />
        <StatusMessage tone="info" title={t("audit.timeline.limitsTitle")}>
          {t("audit.timeline.limitsBody")}
        </StatusMessage>
        <Card title={t("audit.common.filters")}>
          <div role="search" aria-label={t("audit.timeline.filterRegion")} className="grid items-start gap-x-4 gap-y-3 sm:grid-cols-2 lg:grid-cols-4">
            <TextInput label={t("audit.common.from")} type="date" value={filters.fromDate} max={filters.toDate || undefined} onChange={(event) => change({ fromDate: event.target.value })} />
            <TextInput label={t("audit.common.to")} type="date" value={filters.toDate} min={filters.fromDate || undefined} error={errors.toDate} onChange={(event) => change({ toDate: event.target.value })} />
            <Select
              label={t("audit.timeline.kind")}
              value={filters.kind}
              options={[
                { value: "all", label: t("audit.timeline.allKinds") },
                ...TIMELINE_COMMAND_KINDS.map((k) => ({ value: k, label: t("audit.timeline.commandKindOption", { kind: timelineKindLabel(k) }) })),
                ...TIMELINE_AUDIT_KINDS.map((k) => ({ value: k, label: t("audit.timeline.auditKindOption", { kind: timelineKindLabel(k) }) })),
              ]}
              onValueChange={(value) => change({ kind: value })}
            />
            <Select label={t("audit.timeline.commandState")} value={filters.state} options={[{ value: "all", label: t("audit.timeline.allStates") }, ...TIMELINE_STATES.map((state) => ({ value: state, label: stateLabel(state) }))]} onValueChange={(value) => change({ state: value })} />
          </div>
          {filters.state !== "all" ? <p className="mt-2 text-help text-muted">{t("audit.timeline.stateFilterNote")}</p> : null}
          {hasTimelineFilters(filters) ? (
            <div className="mt-3">
              <Button variant="ghost" size="sm" icon={ActionIcons.reset} onClick={() => change(EMPTY_TIMELINE_FILTERS)}>
                {t("audit.common.clearFilters")}
              </Button>
            </div>
          ) : null}
        </Card>
        <Card title={t("audit.timeline.card")}>
          <div className="flex flex-col gap-3">
            {timeline.isPending && valid ? <LoadingBlock label={t("audit.timeline.loading")} /> : null}
            {/* A failed page move replaces the rows and the paging controls, so focus moves here (usePagingErrorFocus). */}
            {timeline.isError ? (
              <div ref={paging.errorTarget} tabIndex={-1}>
                <ErrorPanel
                  error={timeline.error}
                  onRetry={() => {
                    paging.retryStarted();
                    void timeline.refetch();
                  }}
                />
              </div>
            ) : null}
            {timeline.isError && isGateClosed(timeline.error) ? <SecurityHomeHint /> : null}
            {data && data.items.length === 0 ? (
              <EmptyState title={pageNumber > 1 ? t("audit.timeline.noMore") : t("audit.timeline.noMatch")}>{hasTimelineFilters(filters) ? t("audit.common.widerPeriod") : t("audit.timeline.noneYet")}</EmptyState>
            ) : null}
            {data && data.items.length > 0 ? (
              <>
                <DataTable<SecurityCommandTimelineItemResponse> caption={t("audit.timeline.tableCaption")} rows={[...data.items]} rowKey={rowKey} columns={timelineColumns(t)} />
                <nav ref={paging.pagingTarget} tabIndex={-1} aria-label={t("audit.timeline.pagesLabel")} className="flex flex-wrap items-center justify-between gap-3">
                  {/* While another page loads, the rows shown are still the previous page's, so the page number is announced only once
                      the requested page has arrived. */}
                  <p className="text-help text-muted" aria-live="polite">
                    {timeline.isPlaceholderData
                      ? t("audit.common.loadingPage", { page: formatter.number(pageNumber) })
                      : t("audit.timeline.pageStatus", { page: formatter.number(pageNumber), count: Number(data.pageSize), revision: String(data.accessEvidence.authorityJournalRevision) })}
                  </p>
                  {/* aria-disabled, not disabled: natively disabling the focused button (while the page loads, or on reaching the first or
                      last page) drops keyboard focus to the document body. Activation is ignored while unavailable, so a stale cursor
                      from the previous page shown during a load is never used. */}
                  <div className="flex gap-2">
                    <Button variant="secondary" size="sm" aria-disabled={pageNumber === 1 || timeline.isFetching} onClick={goPrevious}>
                      {t("audit.common.previous")}
                    </Button>
                    <Button variant="secondary" size="sm" aria-disabled={!data.nextCursor || timeline.isFetching} onClick={goNext}>
                      {t("audit.common.next")}
                    </Button>
                  </div>
                </nav>
              </>
            ) : null}
            {data?.orderingStatement ? (
              <p className="text-help text-muted">
                <AuditStatement code={data.orderingStatementCode} text={data.orderingStatement} />
              </p>
            ) : null}
          </div>
        </Card>
      </div>
    </>
  );
}

function rowKey(row: SecurityCommandTimelineItemResponse): string {
  return row.commandId ?? `${row.evidence?.stream ?? "audit"}:${String(row.evidence?.streamRevision ?? row.occurredOn)}`;
}

function timelineColumns(t: AuditText) {
  return [
    { key: "when", header: t("audit.timeline.columnTime"), isRowHeader: true, render: (row: SecurityCommandTimelineItemResponse) => <span className="whitespace-nowrap">{formatInstant(row.occurredOn)}</span> },
    {
      key: "kind",
      header: t("audit.timeline.columnKind"),
      render: (row: SecurityCommandTimelineItemResponse) => (
        <span className="flex flex-col">
          <span>{timelineKindLabel(row.kind)}</span>
          <span className="font-mono text-help text-muted">{row.kind}</span>
          <span className="text-help text-muted">{timelineLabel("source", row.source)}</span>
        </span>
      ),
    },
    {
      key: "state",
      header: t("audit.timeline.columnState"),
      render: (row: SecurityCommandTimelineItemResponse) =>
        row.commandState ? (
          <span className="flex flex-col gap-1">
            <Badge tone={row.commandState === "Effective" ? "success" : row.commandState === "Rejected" || row.commandState === "FailedReconciliation" ? "warning" : "neutral"}>{stateLabel(row.commandState)}</Badge>
            {row.rejectionCode ? <span className="font-mono text-help text-muted">{row.rejectionCode}</span> : null}
          </span>
        ) : (
          <span className="text-muted">—</span>
        ),
    },
    {
      key: "actor",
      header: t("audit.timeline.columnActor"),
      render: (row: SecurityCommandTimelineItemResponse) =>
        row.actorUserId ? <span title={row.actorUserId}>{row.actorDisplayName ? <DirectoryName name={row.actorDisplayName} /> : shortId(row.actorUserId)}</span> : <span className="text-muted">—</span>,
    },
    {
      key: "evidence",
      header: t("audit.timeline.columnEvidence"),
      render: (row: SecurityCommandTimelineItemResponse) => (
        <span className="flex flex-col gap-1">
          <Badge tone={row.evidenceBasis === "JournalBacked" ? "info" : "neutral"}>{timelineLabel("evidenceBasis", row.evidenceBasis)}</Badge>
          {row.evidence ? (
            <span className="text-help text-muted" title={row.evidence.entryDigestHex}>
              {t("audit.timeline.evidenceLine", { stream: row.evidence.stream, revision: String(row.evidence.streamRevision), archiveState: archiveStateLabel(row.evidence.archiveState) })}
            </span>
          ) : null}
          {row.reportedBy === "BusinessRuntime" ? <Badge tone="warning">{timelineLabel("reportedBy", row.reportedBy)}</Badge> : null}
        </span>
      ),
    },
    {
      key: "details",
      header: t("audit.timeline.columnDetails"),
      render: (row: SecurityCommandTimelineItemResponse) => (
        <span className="flex flex-col gap-1">
          {row.details.length > 0 ? (
            <dl className="grid grid-cols-[auto_1fr] gap-x-2 text-help">
              {row.details.map((detail) => {
                const shown = formatDetail(detail);
                return (
                  <div key={detail.key} className="contents">
                    <dt className="text-muted">
                      <TimelineDetailKey detailKey={detail.key} />
                    </dt>
                    <dd className="font-mono" title={shown.full}>
                      {shown.text}
                    </dd>
                  </div>
                );
              })}
            </dl>
          ) : (
            <span className="text-muted">—</span>
          )}
          {row.withheldFields.length > 0 ? (
            <span className="text-help text-muted">
              {row.withheldFields.map((field, index) => (
                <Fragment key={field}>
                  {index > 0 ? "; " : null}
                  <TimelineWithheldField field={field} />
                </Fragment>
              ))}
            </span>
          ) : null}
        </span>
      ),
    },
  ];
}
