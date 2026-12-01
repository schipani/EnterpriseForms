import { useApi, useSession } from "@enterpriseforms/app-runtime";
import type { AuditExplorerEventResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, Card, Checkbox, DataTable, EmptyState, LoadingBlock, PageHeader, Select, StatusMessage, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useSearch } from "@tanstack/react-router";
import { useState } from "react";
import { usePagingErrorFocus } from "../components/usePagingErrorFocus";
import { formatInstant } from "../components/auditExplorerModel";
import { ErrorPanel } from "../../support";
import { AuditViewTabs } from "../components/AuditViewTabs";
import { SecurityHomeHint, isGateClosed } from "../components/SecurityHomeHint";
import {
  AUDIT_CATEGORIES,
  AUDIT_OUTCOMES,
  EMPTY_AUDIT_FILTERS,
  FIRST_PAGE,
  currentCursor,
  filtersFromSearch,
  hasAuditFilters,
  nextPage,
  previousPage,
  shortId,
  toAuditQuery,
  validateAuditFilters,
  type AuditFilterState,
  type AuditPageTrail,
} from "../components/auditExplorerModel";
import { useText, type AuditText } from "../i18n";
import { AuditActionName, AuditActorName, AuditStatement, actorTypeLabel, auditActionText, categoryLabel, outcomeLabel } from "../i18n/auditCodes";
import { FormName } from "../i18n/formName";

/**
 * PG-054 audit explorer (C8 M4-2). Security Auditors only: navigation is a hint, and every page is authorized and recorded by
 * the Authorization Authority before the server reads any row, so a revoked auditor's next page is refused. Rows are the
 * application's audit projection, not independently verified, and show envelopes only (no record content, free text, field
 * keys or labels). Newest first by event time; this is not commit order.
 */
export function AuditExplorerPage() {
  const formatter = useFormatter();
  const t = useText();
  const session = useSession();
  const api = useApi();
  const search = useSearch({ strict: false }) as Record<string, unknown>;
  const [filters, setFilters] = useState<AuditFilterState>(() => filtersFromSearch(search));
  const [trail, setTrail] = useState<AuditPageTrail>(FIRST_PAGE);
  const errors = validateAuditFilters(filters);
  const valid = Object.keys(errors).length === 0;
  const query = toAuditQuery(filters, currentCursor(trail));
  const allowed = session.hasCapability("audit.view");
  const events = useQuery({
    queryKey: ["audit", "events", query],
    queryFn: ({ signal }) => api.audit.events(query, signal).then((r) => r.result),
    enabled: allowed && valid,
    placeholderData: (previous) => previous,
    staleTime: 0,
  });
  const paging = usePagingErrorFocus(events);

  if (!allowed) {
    return (
      <>
        <PageHeader title={t("audit.explorer.title")} />
        <StatusMessage tone="info" title={t("audit.common.noPermission")}>
          {t("audit.explorer.noPermission")}
        </StatusMessage>
        <SecurityHomeHint />
      </>
    );
  }

  // Every filter change starts again at the first page (a cursor belongs to the filters it was issued for).
  const change = (patch: Partial<AuditFilterState>) => {
    setFilters((current) => ({ ...current, ...patch }));
    setTrail(FIRST_PAGE);
  };
  const data = events.data;
  const pageNumber = trail.cursors.length;
  // Activation is ignored while a control is unavailable (aria-disabled): on the first or last page, or while a page loads.
  const goPrevious = () => {
    if (pageNumber > 1 && !events.isFetching) {
      paging.pageMoveStarted();
      setTrail((t) => previousPage(t));
    }
  };
  const goNext = () => {
    const cursor = data?.nextCursor;
    if (cursor && !events.isFetching) {
      paging.pageMoveStarted();
      setTrail((t) => nextPage(t, cursor));
    }
  };
  return (
    <>
      <PageHeader
        title={t("audit.explorer.title")}
        lead={t("audit.explorer.lead")}
        actions={
          // aria-disabled, not disabled, so a keyboard Refresh keeps its focus while the page reloads; activation is ignored meanwhile.
          <Button variant="secondary" size="sm" icon={ActionIcons.refresh} aria-disabled={events.isFetching || !valid} onClick={() => {
              if (!events.isFetching && valid) void events.refetch();
            }}
          >
            {t("audit.common.refresh")}
          </Button>
        }
      />
      <div className="flex flex-col gap-4">
        <AuditViewTabs current="events" />
        <StatusMessage tone="info" title={t("audit.explorer.limitsTitle")}>
          {t("audit.explorer.limitsBody")}
        </StatusMessage>
        <Card title={t("audit.common.filters")}>
          <div role="search" aria-label={t("audit.explorer.filterRegion")} className="grid items-start gap-x-4 gap-y-3 sm:grid-cols-2 lg:grid-cols-3">
            <TextInput label={t("audit.common.from")} type="date" value={filters.fromDate} max={filters.toDate || undefined} onChange={(event) => change({ fromDate: event.target.value })} />
            <TextInput label={t("audit.common.to")} type="date" value={filters.toDate} min={filters.fromDate || undefined} error={errors.toDate} onChange={(event) => change({ toDate: event.target.value })} />
            <Select label={t("audit.explorer.category")} value={filters.category} options={[{ value: "all", label: t("audit.category.all") }, ...AUDIT_CATEGORIES.map((c) => ({ value: c, label: categoryLabel(c) }))]} onValueChange={(value) => change({ category: value })} />
            <Select label={t("audit.explorer.outcome")} value={filters.outcome} options={[{ value: "all", label: t("audit.outcome.all") }, ...AUDIT_OUTCOMES.map((o) => ({ value: o, label: outcomeLabel(o) }))]} onValueChange={(value) => change({ outcome: value })} />
            <TextInput label={t("audit.explorer.actionCode")} placeholder="RECORD_VIEWED" value={filters.action} autoComplete="off" spellCheck={false} error={errors.action} onChange={(event) => change({ action: event.target.value })} />
            <TextInput label={t("audit.explorer.actor")} value={filters.actorUserId} autoComplete="off" spellCheck={false} error={errors.actorUserId} onChange={(event) => change({ actorUserId: event.target.value })} />
            <TextInput label={t("audit.explorer.recordId")} value={filters.formRecordId} autoComplete="off" spellCheck={false} error={errors.formRecordId} onChange={(event) => change({ formRecordId: event.target.value })} />
            <TextInput label={t("audit.explorer.entityType")} placeholder="form_record" value={filters.entityType} autoComplete="off" spellCheck={false} error={errors.entityType} onChange={(event) => change({ entityType: event.target.value })} />
            <TextInput label={t("audit.explorer.entityId")} value={filters.entityId} autoComplete="off" spellCheck={false} error={errors.entityId} onChange={(event) => change({ entityId: event.target.value })} />
            <TextInput label={t("audit.explorer.correlationId")} value={filters.correlationId} autoComplete="off" spellCheck={false} error={errors.correlationId} onChange={(event) => change({ correlationId: event.target.value })} />
            <div className="sm:col-span-2 lg:col-span-3">
              <Checkbox label={t("audit.explorer.hideOwnAccess")} checked={filters.excludeAuditAccess} onCheckedChange={(checked) => change({ excludeAuditAccess: checked })} />
            </div>
          </div>
          {hasAuditFilters(filters) ? (
            <div className="mt-3">
              <Button variant="ghost" size="sm" icon={ActionIcons.reset} onClick={() => change(EMPTY_AUDIT_FILTERS)}>
                {t("audit.common.clearFilters")}
              </Button>
            </div>
          ) : null}
        </Card>
        <Card title={t("audit.explorer.eventsCard")}>
          <div className="flex flex-col gap-3">
            {events.isPending && valid ? <LoadingBlock label={t("audit.explorer.loading")} /> : null}
            {/* A failed page move replaces the rows and the paging controls, so focus moves here (usePagingErrorFocus). */}
            {events.isError ? (
              <div ref={paging.errorTarget} tabIndex={-1}>
                <ErrorPanel
                  error={events.error}
                  onRetry={() => {
                    paging.retryStarted();
                    void events.refetch();
                  }}
                />
              </div>
            ) : null}
            {events.isError && isGateClosed(events.error) ? <SecurityHomeHint /> : null}
            {data && data.items.length === 0 ? (
              <EmptyState title={pageNumber > 1 ? t("audit.explorer.noMore") : t("audit.explorer.noMatch")}>{hasAuditFilters(filters) ? t("audit.common.widerPeriod") : t("audit.explorer.noneYet")}</EmptyState>
            ) : null}
            {data && data.items.length > 0 ? (
              <>
                <DataTable<AuditExplorerEventResponse> caption={t("audit.explorer.tableCaption")} rows={[...data.items]} rowKey={(row) => row.auditEventId} stickyActions columns={eventColumns(t)} />
                <nav ref={paging.pagingTarget} tabIndex={-1} aria-label={t("audit.explorer.pagesLabel")} className="flex flex-wrap items-center justify-between gap-3">
                  {/* While another page loads, the rows shown are still the previous page's, so the page number is announced only once
                      the requested page has arrived. */}
                  <p className="text-help text-muted" aria-live="polite">
                    {events.isPlaceholderData
                      ? t("audit.common.loadingPage", { page: formatter.number(pageNumber) })
                      : t("audit.explorer.pageStatus", { page: formatter.number(pageNumber), count: Number(data.pageSize), revision: String(data.accessEvidence.authorityJournalRevision) })}
                  </p>
                  {/* aria-disabled, not disabled: natively disabling the focused button (while the page loads, or on reaching the first or
                      last page) drops keyboard focus to the document body. Activation is ignored while unavailable, so a stale cursor
                      from the previous page shown during a load is never used. */}
                  <div className="flex gap-2">
                    <Button variant="secondary" size="sm" aria-disabled={pageNumber === 1 || events.isFetching} onClick={goPrevious}>
                      {t("audit.common.previous")}
                    </Button>
                    <Button variant="secondary" size="sm" aria-disabled={!data.nextCursor || events.isFetching} onClick={goNext}>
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

function eventColumns(t: AuditText) {
  return [
    {
      key: "when",
      header: t("audit.explorer.columnRecorded"),
      isRowHeader: true,
      render: (row: AuditExplorerEventResponse) => (
        <Link to="/app/security/audit/$auditEventId" params={{ auditEventId: row.auditEventId }} className="whitespace-nowrap underline-offset-4 hover:underline">
          {formatInstant(row.occurredOn)}
        </Link>
      ),
    },
    {
      key: "action",
      header: t("audit.explorer.columnAction"),
      render: (row: AuditExplorerEventResponse) => (
        <span className="flex flex-col">
          <span>
            <AuditActionName action={row.action} serverLabel={row.actionLabel} recognized={row.recognized} />
          </span>
          <span className="font-mono text-help text-muted">{row.action}</span>
          {!row.recognized ? <Badge tone="warning">{t("audit.explorer.notInCatalog")}</Badge> : null}
        </span>
      ),
    },
    { key: "outcome", header: t("audit.explorer.columnOutcome"), render: (row: AuditExplorerEventResponse) => <Badge tone={row.outcome === "Success" ? "success" : row.outcome === "Denied" ? "warning" : "neutral"}>{outcomeLabel(row.outcome)}</Badge> },
    { key: "actor", header: t("audit.explorer.columnActor"), render: (row: AuditExplorerEventResponse) => (row.actor.displayName || row.actor.displayNameKind === "FormerMember" ? <AuditActorName actor={row.actor} /> : <span className="text-muted">{actorTypeLabel(row.actor.actorType)}</span>) },
    { key: "form", header: t("audit.explorer.columnForm"), render: (row: AuditExplorerEventResponse) => (row.formDisplayName ? <FormName name={row.formDisplayName} sourceLanguage={row.formNameSourceLanguage} translations={row.formNameTranslations} /> : <span className="text-muted">—</span>) },
    { key: "record", header: t("audit.explorer.columnRecord"), render: (row: AuditExplorerEventResponse) => <span className="font-mono" title={row.formRecordId ?? undefined}>{shortId(row.formRecordId)}</span> },
    { key: "category", header: t("audit.explorer.columnCategory"), render: (row: AuditExplorerEventResponse) => categoryLabel(row.category) },
    {
      key: "actions",
      header: t("audit.explorer.columnActions"),
      isActions: true,
      render: (row: AuditExplorerEventResponse) => (
        <Link
          to="/app/security/audit/$auditEventId"
          params={{ auditEventId: row.auditEventId }}
          className="underline underline-offset-4"
          aria-label={t("audit.explorer.openEvent", { action: auditActionText(row.action, row.actionLabel, row.recognized), time: formatInstant(row.occurredOn) })}
        >
          {t("audit.common.open")}
        </Link>
      ),
    },
  ];
}
