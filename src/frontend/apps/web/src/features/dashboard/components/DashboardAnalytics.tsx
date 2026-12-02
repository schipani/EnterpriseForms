import { useApi } from "@enterpriseforms/app-runtime";
import { Card, ColumnChart, DonutChart, KpiTile, LoadingBlock, browserTimeZone, formatCalendarDate, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { t as text, useText } from "../i18n";

export type DashboardPeriod = 7 | 30 | 90;

const PERIODS: readonly DashboardPeriod[] = [7, 30, 90];

/** The period choices in the rendered interface language (the day count through the shared number formatter). */
export function usePeriodOptions(): Array<{ value: string; label: string }> {
  const t = useText();
  const formatter = useFormatter();
  return PERIODS.map((days) => ({ value: String(days), label: t("dashboard.period.label", { days: formatter.number(days) }) }));
}

/** Local midnight `days - 1` days ago: the start of a period that includes today (matches the server's calendar buckets). */
export function periodStart(days: DashboardPeriod, now = new Date()): string {
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  start.setDate(start.getDate() - (days - 1));
  return start.toISOString();
}

const count = (value: number | string | undefined) => (value === undefined ? "" : getActiveFormatter().number(value));

const bucketLabels = (buckets: ReadonlyArray<{ bucketStartDate: string; bucketDayCount: number | string }>) =>
  buckets.map((b) => ({
    key: b.bucketStartDate,
    label: formatCalendarDate(b.bucketStartDate),
    fullLabel: Number(b.bucketDayCount) > 1 ? text("dashboard.analytics.weekOf", { date: formatCalendarDate(b.bucketStartDate, "long") }) : formatCalendarDate(b.bucketStartDate, "long"),
  }));

/**
 * KPI row and charts. Four independent requests (records, uploads, forms, activity): each tile and chart shows its own
 * loading or failure, so one failing source never blanks the others. All numbers are the caller's own authorized data.
 */
export function DashboardAnalytics({ period }: { period: DashboardPeriod }) {
  const formatter = useFormatter();
  const t = useText();
  const api = useApi();
  const timeZone = browserTimeZone();
  const periodQuery = { periodDays: period, ...(timeZone ? { timeZone } : {}) };
  const records = useQuery({ queryKey: ["dashboard", "record-statistics", period, timeZone], queryFn: ({ signal }) => api.dashboard.recordStatistics(periodQuery, signal).then((r) => r.result) });
  const uploads = useQuery({ queryKey: ["dashboard", "upload-statistics", period, timeZone], queryFn: ({ signal }) => api.dashboard.uploadStatistics(periodQuery, signal).then((r) => r.result) });
  const forms = useQuery({ queryKey: ["dashboard", "forms-total"], queryFn: ({ signal }) => api.dashboard.forms({ pageSize: 1, access: "create", status: "published" }, signal).then((r) => r.result) });
  const from = periodStart(period);
  const activity = useQuery({ queryKey: ["dashboard", "activity-total", period], queryFn: ({ signal }) => api.dashboard.activity({ pageSize: 1, from }, signal).then((r) => r.result) });
  const periodLabel = t("dashboard.period.label", { days: formatter.number(period) });
  const periodInline = t("dashboard.period.inline", { days: formatter.number(period) });
  const r = records.data;
  const u = uploads.data;

  return (
    <section aria-label={t("dashboard.analytics.summary")} className="flex flex-col gap-4">
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4 xl:grid-cols-7">
        <KpiTile label={t("dashboard.analytics.accessibleRecords")} value={count(r?.accessibleRecordCount)} detail={r && Number(r.archivedRecordCount) > 0 ? t("dashboard.analytics.archivedCount", { count: Number(r.archivedRecordCount) }) : t("dashboard.analytics.topLevelRecords")} loading={records.isPending} failed={records.isError} />
        <KpiTile label={t("dashboard.analytics.draft")} value={count(r?.draftRecordCount)} loading={records.isPending} failed={records.isError} />
        <KpiTile label={t("dashboard.analytics.submitted")} value={count(r?.submittedRecordCount)} loading={records.isPending} failed={records.isError} />
        <KpiTile label={t("dashboard.analytics.permittedForms")} value={count(forms.data?.totalCount)} detail={t("dashboard.analytics.permittedFormsDetail")} loading={forms.isPending} failed={forms.isError} />
        <KpiTile label={t("dashboard.analytics.yourActivity")} value={count(activity.data?.totalCount)} detail={periodLabel} loading={activity.isPending} failed={activity.isError} />
        <KpiTile label={t("dashboard.analytics.uploads")} value={count(u?.totalUploadCount)} detail={periodLabel} loading={uploads.isPending} failed={uploads.isError} />
        <KpiTile label={t("dashboard.analytics.failedUploads")} value={count(u?.failedUploadCount)} detail={periodLabel} loading={uploads.isPending} failed={uploads.isError} />
      </div>
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-2 2xl:grid-cols-[minmax(0,2fr)_minmax(0,3fr)_minmax(0,3fr)]">
        <Card title={t("dashboard.analytics.recordsByStatus")}>
          {records.isPending ? <LoadingBlock label={t("dashboard.analytics.loadingRecordsByStatus")} /> : null}
          {records.isError ? <ErrorPanel error={records.error} onRetry={() => void records.refetch()} /> : null}
          {r ? (
            <>
              <DonutChart
                title={t("dashboard.analytics.recordsByStatus")}
                totalLabel={t("dashboard.analytics.recordsTotal")}
                emptyMessage={t("dashboard.analytics.noRecords")}
                slices={[
                  { key: "draft", label: t("dashboard.analytics.draft"), value: Number(r.draftRecordCount), color: "chart-1" },
                  { key: "submitted", label: t("dashboard.analytics.submitted"), value: Number(r.submittedRecordCount), color: "chart-2" },
                  { key: "archived", label: t("dashboard.analytics.archived"), value: Number(r.archivedRecordCount), color: "chart-3" },
                  ...(Number(r.otherStatusRecordCount) > 0 ? [{ key: "other", label: t("dashboard.analytics.other"), value: Number(r.otherStatusRecordCount), color: "chart-neutral" as const }] : []),
                ]}
              />
              {Number(r.unavailableRecordCount) > 0 ? <p className="text-help text-muted">{t("dashboard.analytics.unavailableRecords", { count: Number(r.unavailableRecordCount) })}</p> : null}
            </>
          ) : null}
        </Card>
        <Card title={t("dashboard.analytics.recordActivity")}>
          {records.isPending ? <LoadingBlock label={t("dashboard.analytics.loadingRecordActivity")} /> : null}
          {records.isError ? <ErrorPanel error={records.error} onRetry={() => void records.refetch()} /> : null}
          {r ? (
            <ColumnChart
              title={t("dashboard.analytics.recordActivityTitle", { period: periodInline })}
              valueNoun={t("dashboard.analytics.recordEvents")}
              buckets={bucketLabels(r.activity)}
              series={[
                { key: "created", label: t("dashboard.analytics.created"), color: "chart-1", values: r.activity.map((b) => Number(b.createdRecordCount)) },
                { key: "submitted", label: t("dashboard.analytics.submitted"), color: "chart-2", values: r.activity.map((b) => Number(b.submittedRecordCount)) },
              ]}
              emptyMessage={t("dashboard.analytics.noRecordActivity")}
            />
          ) : null}
        </Card>
        <Card title={t("dashboard.analytics.uploadActivity")} className="lg:col-span-2 2xl:col-span-1">
          {uploads.isPending ? <LoadingBlock label={t("dashboard.analytics.loadingUploadActivity")} /> : null}
          {uploads.isError ? <ErrorPanel error={uploads.error} onRetry={() => void uploads.refetch()} /> : null}
          {u ? (
            <ColumnChart
              title={t("dashboard.analytics.uploadsByOutcomeTitle", { period: periodInline })}
              valueNoun={t("dashboard.analytics.uploadsNoun")}
              stacked
              buckets={bucketLabels(u.activity)}
              series={[
                { key: "completed", label: t("dashboard.analytics.completed"), color: "chart-3", values: u.activity.map((b) => Number(b.completedUploadCount)) },
                { key: "in-progress", label: t("dashboard.analytics.inProgress"), color: "chart-1", values: u.activity.map((b) => Number(b.inProgressUploadCount)) },
                { key: "failed", label: t("dashboard.analytics.failed"), color: "chart-2", values: u.activity.map((b) => Number(b.failedUploadCount)) },
                { key: "cancelled", label: t("dashboard.analytics.cancelledOrExpired"), color: "chart-neutral", values: u.activity.map((b) => Number(b.cancelledUploadCount)) },
              ]}
              emptyMessage={t("dashboard.analytics.noUploadActivity")}
            />
          ) : null}
        </Card>
      </div>
      {/* The scope statement by its code (DASHBOARD_RECORD_SCOPE); an unknown or missing code shows the server's English sentence, marked. */}
      {r ? <p className="text-help text-muted">{r.scopeStatementCode === "DASHBOARD_RECORD_SCOPE" ? t("dashboard.analytics.recordScopeStatement") : <span lang="en">{r.scopeStatement}</span>}</p> : null}
    </section>
  );
}
