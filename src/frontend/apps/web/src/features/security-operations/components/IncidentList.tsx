import { useApi } from "@enterpriseforms/app-runtime";
import type { SecurityIncidentListItemResponse, SecurityIncidentQuery } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, DataTable, EmptyState, LoadingBlock, Pager, Select, TextInput, getActiveFormatter, localDateRange, useDebouncedValue, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText, type SecurityOperationsText } from "../i18n";
import { INCIDENT_SEVERITIES, INCIDENT_STATUSES, INCIDENT_TYPES, formatInstant, incidentTypeLabel, parseIncidentSearch, severityOf, statusOf } from "./incidentModel";

const PAGE_SIZE = 15;

/**
 * Security incidents, searched and filtered on the server, 15 per page. Each instance keeps its own filter and page state;
 * any filter change returns to the first page. Record references appear only when the server says the viewer may
 * discover the record.
 */
export function IncidentList({ caption: captionProp, compact = false }: { caption?: string; compact?: boolean }) {
  useFormatter();
  const t = useText();
  const caption = captionProp ?? t("securityOperations.list.defaultCaption");
  const api = useApi();
  const [text, setText] = useState("");
  const [type, setType] = useState("all");
  const [severity, setSeverity] = useState("all");
  const [status, setStatus] = useState("all");
  const [fromDate, setFromDate] = useState("");
  const [toDate, setToDate] = useState("");
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const settledText = useDebouncedValue(text);
  const parsed = settledText.trim() === "" ? "" : parseIncidentSearch(settledText);
  const searchError = parsed === null ? t("securityOperations.list.searchError") : undefined;

  const query: SecurityIncidentQuery = {
    pageSize: PAGE_SIZE,
    ...(parsed ? { q: parsed } : {}),
    ...(type !== "all" ? { type } : {}),
    ...(severity !== "all" ? { severity } : {}),
    ...(status !== "all" ? { status } : {}),
    ...localDateRange(fromDate, toDate),
    ...(cursor ? { continuationToken: cursor } : {}),
  };
  const incidents = useQuery({
    queryKey: ["security", "incidents", { ...query }],
    queryFn: ({ signal }) => api.security.incidents(query, signal).then((r) => r.result),
    enabled: parsed !== null,
    placeholderData: (previous) => previous,
  });
  // Every filter change starts again at page 1 (the cursor belongs to the previous filters).
  const change = (apply: () => void) => {
    apply();
    setCursor(undefined);
  };
  const filtered = text !== "" || type !== "all" || severity !== "all" || status !== "all" || fromDate !== "" || toDate !== "";
  const clear = () =>
    change(() => {
      setText("");
      setType("all");
      setSeverity("all");
      setStatus("all");
      setFromDate("");
      setToDate("");
    });
  const data = incidents.data;
  return (
    <div className="flex flex-col gap-3">
      <div role="search" aria-label={t("securityOperations.list.searchRegion", { caption: caption.toLowerCase() })} className={`grid items-start gap-x-4 gap-y-3 ${compact ? "sm:grid-cols-2 xl:grid-cols-4" : "sm:grid-cols-2 lg:grid-cols-3"}`}>
        <TextInput label={t("securityOperations.list.search")} placeholder={t("securityOperations.list.searchPlaceholder")} value={text} autoComplete="off" spellCheck={false} error={searchError} onChange={(event) => change(() => setText(event.target.value))} />
        <Select label={t("securityOperations.list.type")} value={type} options={[{ value: "all", label: t("securityOperations.list.allTypes") }, ...INCIDENT_TYPES.map((code) => ({ value: code, label: incidentTypeLabel(code) }))]} onValueChange={(value) => change(() => setType(value))} />
        <Select label={t("securityOperations.list.severity")} value={severity} options={[{ value: "all", label: t("securityOperations.list.allSeverities") }, ...INCIDENT_SEVERITIES.map((s) => ({ value: s.value, label: severityOf(s.value).label }))]} onValueChange={(value) => change(() => setSeverity(value))} />
        <Select label={t("securityOperations.list.status")} value={status} options={[{ value: "all", label: t("securityOperations.list.allStatuses") }, ...INCIDENT_STATUSES.map((s) => ({ value: s.value, label: statusOf(s.value).label }))]} onValueChange={(value) => change(() => setStatus(value))} />
        <TextInput label={t("securityOperations.list.detectedFrom")} type="date" value={fromDate} max={toDate || undefined} onChange={(event) => change(() => setFromDate(event.target.value))} />
        <TextInput label={t("securityOperations.list.detectedTo")} type="date" value={toDate} min={fromDate || undefined} onChange={(event) => change(() => setToDate(event.target.value))} />
      </div>
      {filtered ? (
        <div>
          <Button variant="ghost" size="sm" icon={ActionIcons.reset} onClick={clear}>
            {t("securityOperations.list.clearFilters")}
          </Button>
        </div>
      ) : null}
      {incidents.isPending && parsed !== null ? <LoadingBlock label={t("securityOperations.list.loading")} /> : null}
      {incidents.isError ? <ErrorPanel error={incidents.error} onRetry={() => void incidents.refetch()} /> : null}
      {data && Number(data.totalCount) === 0 ? (
        filtered ? (
          <EmptyState title={t("securityOperations.list.noMatchTitle")}>{t("securityOperations.list.noMatchBody")}</EmptyState>
        ) : (
          <EmptyState title={t("securityOperations.list.emptyTitle")}>{t("securityOperations.list.emptyBody")}</EmptyState>
        )
      ) : null}
      {data && Number(data.totalCount) > 0 ? (
        <>
          <DataTable<SecurityIncidentListItemResponse> caption={caption} rows={[...data.items]} rowKey={(row) => row.securityIncidentId} stickyActions columns={incidentColumns(t)} />
          <Pager
            label={t("securityOperations.list.pagerLabel", { caption })}
            noun={t("securityOperations.list.noun")}
            pageStart={Number(data.pageStart)}
            itemCount={data.items.length}
            totalCount={Number(data.totalCount)}
            pageSize={Number(data.pageSize)}
            hasPrevious={Boolean(data.previousToken)}
            hasNext={Boolean(data.nextToken)}
            busy={incidents.isFetching}
            onPrevious={() => setCursor(data.previousToken ?? undefined)}
            onNext={() => setCursor(data.nextToken ?? undefined)}
          />
        </>
      ) : null}
    </div>
  );
}

function incidentColumns(t: SecurityOperationsText) {
  return [
    {
      key: "incident",
      header: t("securityOperations.list.incident"),
      isRowHeader: true,
      render: (row: SecurityIncidentListItemResponse) => (
        <Link to="/app/security/incidents/$securityIncidentId" params={{ securityIncidentId: row.securityIncidentId }} className="font-mono underline-offset-4 hover:underline">
          {row.incidentReference}
        </Link>
      ),
    },
    { key: "detected", header: t("securityOperations.list.lastDetected"), render: (row: SecurityIncidentListItemResponse) => <span className="whitespace-nowrap">{formatInstant(row.lastDetectedOn)}</span> },
    { key: "type", header: t("securityOperations.list.type"), render: (row: SecurityIncidentListItemResponse) => incidentTypeLabel(row.incidentTypeName) },
    {
      key: "severity",
      header: t("securityOperations.list.severity"),
      render: (row: SecurityIncidentListItemResponse) => {
        const severity = severityOf(row.incidentSeverityName);
        return <Badge tone={severity.tone}>{severity.label}</Badge>;
      },
    },
    {
      key: "record",
      header: t("securityOperations.list.record"),
      render: (row: SecurityIncidentListItemResponse) =>
        !row.recordScoped ? (
          <span className="text-muted">{t("securityOperations.list.notRecordSpecific")}</span>
        ) : row.recordWithheld || !row.recordReference ? (
          <span className="text-muted">{t("securityOperations.list.withheld")}</span>
        ) : (
          <span className="font-mono">{row.recordReference}</span>
        ),
    },
    {
      key: "status",
      header: t("securityOperations.list.status"),
      render: (row: SecurityIncidentListItemResponse) => {
        const status = statusOf(row.incidentStatusName);
        return <Badge tone={status.tone}>{status.label}</Badge>;
      },
    },
    { key: "assignee", header: t("securityOperations.list.investigator"), render: (row: SecurityIncidentListItemResponse) => row.assignedToDisplayName ?? <span className="text-muted">{t("securityOperations.common.unassigned")}</span> },
    { key: "occurrences", header: t("securityOperations.list.detections"), render: (row: SecurityIncidentListItemResponse) => <span className="tabular-nums">{getActiveFormatter().number(row.occurrenceCount)}</span> },
    {
      key: "actions",
      header: t("securityOperations.list.actions"),
      isActions: true,
      render: (row: SecurityIncidentListItemResponse) => (
        <Link to="/app/security/incidents/$securityIncidentId" params={{ securityIncidentId: row.securityIncidentId }} className="underline underline-offset-4" aria-label={t("securityOperations.list.openIncident", { reference: row.incidentReference })}>
          {t("securityOperations.list.open")}
        </Link>
      ),
    },
  ];
}
