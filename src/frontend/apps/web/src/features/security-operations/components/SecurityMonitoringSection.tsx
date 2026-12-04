import { useApi } from "@enterpriseforms/app-runtime";
import { Card, ColumnChart, DonutChart, KpiTile, LoadingBlock, Select, browserTimeZone, formatCalendarDate, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { IncidentList } from "./IncidentList";
import { Statement } from "./Statement";

const PERIOD_VALUES = ["7", "30", "90"] as const;

/**
 * Security monitoring for Security Administrators (shown only with the security.administer capability; every request is
 * authorized again by the server, which answers 403 to anyone else). Summary, charts and the incident list load
 * independently. An empty list is never presented as proof that the data is verified or secure.
 */
export function SecurityMonitoringSection() {
  useFormatter();
  const t = useText();
  const periodLabel = (value: string) => (value === "7" ? t("securityOperations.monitoring.period7") : value === "90" ? t("securityOperations.monitoring.period90") : t("securityOperations.monitoring.period30"));
  const periods = PERIOD_VALUES.map((value) => ({ value, label: periodLabel(value) }));
  const api = useApi();
  const [period, setPeriod] = useState<"7" | "30" | "90">("30");
  const timeZone = browserTimeZone();
  const summary = useQuery({
    queryKey: ["security", "incident-summary", period, timeZone],
    queryFn: ({ signal }) => api.security.incidentSummary({ periodDays: Number(period) as 7 | 30 | 90, ...(timeZone ? { timeZone } : {}) }, signal).then((r) => r.result),
  });
  const data = summary.data;
  const kpi = (value: number | string | undefined) => (value === undefined ? "" : getActiveFormatter().number(value));
  return (
    <section aria-labelledby="security-monitoring-heading" className="flex flex-col gap-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0">
          <h2 id="security-monitoring-heading" className="text-lg font-semibold">
            {t("securityOperations.monitoring.title")}
          </h2>
          <p className="text-help text-muted">{t("securityOperations.monitoring.lead")}</p>
        </div>
        {/* The link belongs to the period control's row: the actions slot keeps it at control height beside the trigger. */}
        <div className="w-full sm:w-auto sm:min-w-[22rem]">
          <Select
            label={t("securityOperations.monitoring.period")}
            value={period}
            options={periods}
            onValueChange={(value) => setPeriod(value as "7" | "30" | "90")}
            actions={
              <Link to="/app/security/incidents" className="inline-flex min-h-control items-center underline underline-offset-4">
                {t("securityOperations.common.allIncidents")}
              </Link>
            }
          />
        </div>
      </div>
      {summary.isError ? <ErrorPanel error={summary.error} onRetry={() => void summary.refetch()} /> : null}
      <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-5">
        <KpiTile label={t("securityOperations.monitoring.openIncidents")} value={kpi(data?.openIncidentCount)} loading={summary.isPending} failed={summary.isError} />
        <KpiTile label={t("securityOperations.monitoring.confirmedFailures")} value={kpi(data?.confirmedIntegrityFailureCount)} detail={t("securityOperations.monitoring.allTime")} loading={summary.isPending} failed={summary.isError} />
        <KpiTile label={t("securityOperations.monitoring.investigating")} value={kpi(data?.investigatingIncidentCount)} loading={summary.isPending} failed={summary.isError} />
        <KpiTile label={t("securityOperations.monitoring.resolved")} value={kpi(data?.resolvedIncidentCount)} detail={data ? t("securityOperations.monitoring.falsePositives", { count: Number(data.falsePositiveIncidentCount) }) : undefined} loading={summary.isPending} failed={summary.isError} />
        <KpiTile label={t("securityOperations.monitoring.detectedInPeriod")} value={kpi(data?.recentIncidentCount)} detail={periodLabel(period)} loading={summary.isPending} failed={summary.isError} />
      </div>
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-[minmax(0,2fr)_minmax(0,3fr)]">
        <Card title={t("securityOperations.monitoring.byStatus")}>
          {summary.isPending ? (
            <LoadingBlock label={t("securityOperations.monitoring.loadingStatus")} />
          ) : data ? (
            <DonutChart
              title={t("securityOperations.monitoring.byStatus")}
              totalLabel={t("securityOperations.monitoring.incidentsNoun")}
              emptyMessage={t("securityOperations.monitoring.noIncidents")}
              slices={[
                { key: "open", label: t("securityOperations.status.Open"), value: Number(data.openIncidentCount), color: "chart-2" },
                { key: "investigating", label: t("securityOperations.status.Investigating"), value: Number(data.investigatingIncidentCount), color: "chart-1" },
                { key: "resolved", label: t("securityOperations.status.Resolved"), value: Number(data.resolvedIncidentCount), color: "chart-3" },
                { key: "false-positive", label: t("securityOperations.status.FalsePositive"), value: Number(data.falsePositiveIncidentCount), color: "chart-neutral" },
              ]}
            />
          ) : null}
        </Card>
        <Card title={t("securityOperations.monitoring.overTime")}>
          {summary.isPending ? (
            <LoadingBlock label={t("securityOperations.monitoring.loadingDetections")} />
          ) : data ? (
            <ColumnChart
              title={t("securityOperations.monitoring.overTime")}
              valueNoun={t("securityOperations.monitoring.incidentsNoun")}
              stacked
              emptyMessage={t("securityOperations.monitoring.noDetections")}
              buckets={data.detections.map((b) => ({ key: b.bucketStartDate, label: formatCalendarDate(b.bucketStartDate), fullLabel: Number(b.bucketDayCount) > 1 ? t("securityOperations.monitoring.weekOf", { date: formatCalendarDate(b.bucketStartDate, "long") }) : formatCalendarDate(b.bucketStartDate, "long") }))}
              series={[
                { key: "integrity", label: t("securityOperations.monitoring.integrity"), color: "chart-2", values: data.detections.map((b) => Number(b.integrityIncidentCount)) },
                { key: "operational", label: t("securityOperations.monitoring.operational"), color: "chart-1", values: data.detections.map((b) => Number(b.operationalIncidentCount)) },
              ]}
            />
          ) : null}
        </Card>
      </div>
      {data ? <p className="text-help text-muted"><Statement code={data.coverageStatementCode} fallback={data.coverageStatement} /></p> : null}
      <Card title={t("securityOperations.monitoring.incidentsCard")}>
        <IncidentList caption={t("securityOperations.list.pageCaption")} compact />
      </Card>
    </section>
  );
}
