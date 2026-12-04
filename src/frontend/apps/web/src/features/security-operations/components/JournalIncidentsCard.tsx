import { ActionIcons, Badge, Button, Card, DataTable, LoadingBlock, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useSecurityOperationsApi } from "../api/securityOperationsApi";
import { lookup, useText } from "../i18n";
import { formatInstant } from "./incidentModel";

const PAGE_SIZE = 15;

/**
 * Phase C16 (SD-1): the Authorization Authority's journaled integrity failures (hash-chained and archived), so this application's
 * triage list can be cross-checked against independent evidence. Census and index-build detections appear here even when nobody
 * opened the record. Record references only for records the viewer may discover; never record content. Refreshes on its own.
 */
export function JournalIncidentsCard() {
  useFormatter();
  const t = useText();
  const api = useSecurityOperationsApi();
  const [pages, setPages] = useState<number[]>([]);
  const before = pages.length === 0 ? undefined : pages[pages.length - 1];
  const query = useQuery({
    queryKey: ["security", "journal-incidents", before ?? null],
    queryFn: ({ signal }) => api.journalIncidents({ ...(before ? { before } : {}), pageSize: PAGE_SIZE }, signal),
    staleTime: 0,
  });
  const data = query.data;
  return (
    <Card
      title={t("securityOperations.journal.title")}
      aria-busy={query.isFetching || undefined}
      actions={
        <Button variant="secondary" size="sm" icon={ActionIcons.refresh} disabled={query.isFetching} aria-label={t("securityOperations.home.refreshSection", { section: t("securityOperations.journal.sectionName") })} onClick={() => void query.refetch()}>
          {t("securityOperations.common.refresh")}
        </Button>
      }
    >
      <p className="text-help text-muted">{t("securityOperations.journal.help")}</p>
      {query.isPending ? (
        <LoadingBlock label={t("securityOperations.home.loadingSection", { section: t("securityOperations.journal.sectionName") })} />
      ) : query.isError ? (
        <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
      ) : (
        <div className="flex flex-col gap-3">
          <p className="text-sm">{t("securityOperations.journal.total", { count: Number(data!.totalIncidentCount) })}</p>
          <DataTable
            caption={t("securityOperations.journal.caption")}
            rows={[...data!.items]}
            rowKey={(row) => String(row.journalStreamRevision)}
            emptyMessage={t("securityOperations.journal.empty")}
            columns={[
              { key: "when", header: t("securityOperations.incident.when"), isRowHeader: true, render: (row) => <span className="whitespace-nowrap">{formatInstant(row.journalCreatedOn)}</span> },
              { key: "code", header: t("securityOperations.incident.code"), render: (row) => <code>{row.failureReasonCode}</code> },
              { key: "record", header: t("securityOperations.incident.record"), render: (row) => (row.recordWithheld || !row.recordReference ? <span className="text-muted">{t("securityOperations.incident.withheld")}</span> : <span className="font-mono">{row.recordReference}</span>) },
              { key: "revision", header: t("securityOperations.incident.revision"), render: (row) => String(row.committedContentRevision) },
              { key: "observer", header: t("securityOperations.journal.observer"), render: (row) => (row.observerKind === "workload" ? t("securityOperations.journal.observerWorkload", { name: row.observedByWorkloadName ?? "—" }) : t("securityOperations.journal.observerUser")) },
              {
                key: "triage",
                header: t("securityOperations.journal.triage"),
                render: (row) =>
                  row.triageIncidentId && row.triageIncidentReference ? (
                    <Link to="/app/security/incidents/$securityIncidentId" params={{ securityIncidentId: row.triageIncidentId }} className="font-mono underline underline-offset-4">
                      {row.triageIncidentReference}
                    </Link>
                  ) : (
                    <Badge tone="warning">{t("securityOperations.journal.noTriage")}</Badge>
                  ),
              },
              { key: "journal", header: t("securityOperations.dispositions.journalEntry"), render: (row) => <code className="break-all text-help">{`#${row.journalStreamRevision} · ${row.journalEntryDigestHex.slice(0, 12)}…`}</code> },
              { key: "archive", header: t("securityOperations.journal.archive"), render: (row) => lookup(`securityOperations.journal.archiveState.${row.archiveDeliveryState}`) ?? row.archiveDeliveryState },
            ]}
          />
          <div className="flex flex-wrap gap-2">
            {pages.length > 0 ? (
              <Button variant="secondary" size="sm" onClick={() => setPages((p) => p.slice(0, -1))}>
                {t("securityOperations.journal.newer")}
              </Button>
            ) : null}
            {data!.nextBeforeStreamRevision ? (
              <Button variant="secondary" size="sm" onClick={() => setPages((p) => [...p, Number(data!.nextBeforeStreamRevision)])}>
                {t("securityOperations.journal.older")}
              </Button>
            ) : null}
          </div>
        </div>
      )}
    </Card>
  );
}
