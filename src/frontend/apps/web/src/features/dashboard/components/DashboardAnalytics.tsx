import { useApi } from "@enterpriseforms/app-runtime";
import { ChartPanel, ColumnChart, DonutChart, KpiStrip, browserTimeZone, formatCalendarDate, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useId } from "react";
import { ErrorPanel } from "../../support";
import { t as text, useText } from "../i18n";
import { WidgetRefreshButton } from "./WidgetRefreshButton";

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
 * KPI strip and charts (shared `KpiStrip` and `ChartPanel`). Four independent requests (records, uploads, forms, activity): each
 * cell and chart shows its own loading or failure, so one failing source never blanks the others. All numbers are the caller's
 * own authorized data. Each widget has its own refresh control (owner decision 2026-12-12): the strip refetches its four
 * queries; a chart panel refetches the one query it draws. The record charts draw the same `record-statistics` query as the
 * strip's record cells, so refreshing one of them also updates those cells (one cache entry, one request). The chart panels are
 * labelled regions for the two record charts; the upload chart panel is not, because the upload list section is already the
 * "Upload activity" landmark. The scope statement describes the strip (`aria-describedby`).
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
  const scopeId = `${useId()}-scope`;
  const summaryQueries = [records, uploads, forms, activity];
  const refreshLabel = (name: string) => t("dashboard.refresh.widget", { name });
  const refreshChartLabel = (name: string) => t("dashboard.refresh.chart", { name });

  return (
    <div className="flex flex-col gap-6">
      <KpiStrip
        label={t("dashboard.analytics.summary")}
        {...(r ? { describedBy: scopeId } : {})}
        actions={<WidgetRefreshButton label={refreshLabel(t("dashboard.analytics.summary"))} fetching={summaryQueries.some((query) => query.isFetching)} onRefresh={() => summaryQueries.forEach((query) => void query.refetch())} />}
        items={[
          { key: "accessible", label: t("dashboard.analytics.accessibleRecords"), value: count(r?.accessibleRecordCount), detail: r && Number(r.archivedRecordCount) > 0 ? t("dashboard.analytics.archivedCount", { count: Number(r.archivedRecordCount) }) : t("dashboard.analytics.topLevelRecords"), loading: records.isPending, failed: records.isError },
          { key: "draft", label: t("dashboard.analytics.draft"), value: count(r?.draftRecordCount), loading: records.isPending, failed: records.isError },
          { key: "submitted", label: t("dashboard.analytics.submitted"), value: count(r?.submittedRecordCount), loading: records.isPending, failed: records.isError },
          { key: "forms", label: t("dashboard.analytics.permittedForms"), value: count(forms.data?.totalCount), detail: t("dashboard.analytics.permittedFormsDetail"), loading: forms.isPending, failed: forms.isError },
          { key: "activity", label: t("dashboard.analytics.yourActivity"), value: count(activity.data?.totalCount), detail: periodLabel, loading: activity.isPending, failed: activity.isError },
          { key: "uploads", label: t("dashboard.analytics.uploads"), value: count(u?.totalUploadCount), detail: periodLabel, loading: uploads.isPending, failed: uploads.isError },
          { key: "failed", label: t("dashboard.analytics.failedUploads"), value: count(u?.failedUploadCount), detail: periodLabel, loading: uploads.isPending, failed: uploads.isError },
        ]}
      />
      <div className="grid grid-cols-1 gap-x-8 gap-y-6 border-t border-hairline pt-6 lg:grid-cols-2 2xl:grid-cols-[minmax(0,2fr)_minmax(0,3fr)_minmax(0,3fr)]">
        <ChartPanel
          title={t("dashboard.analytics.recordsByStatus")}
          region
          actions={<WidgetRefreshButton label={refreshChartLabel(t("dashboard.analytics.recordsByStatus"))} fetching={records.isFetching} onRefresh={() => void records.refetch()} />}
          loading={records.isPending}
          loadingLabel={t("dashboard.analytics.loadingRecordsByStatus")}
          error={records.isError ? <ErrorPanel error={records.error} onRetry={() => void records.refetch()} /> : undefined}
          busy={records.isFetching}
        >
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
        </ChartPanel>
        <ChartPanel
          title={t("dashboard.analytics.recordActivity")}
          region
          actions={<WidgetRefreshButton label={refreshChartLabel(t("dashboard.analytics.recordActivity"))} fetching={records.isFetching} onRefresh={() => void records.refetch()} />}
          loading={records.isPending}
          loadingLabel={t("dashboard.analytics.loadingRecordActivity")}
          error={records.isError ? <ErrorPanel error={records.error} onRetry={() => void records.refetch()} /> : undefined}
          busy={records.isFetching}
        >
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
        </ChartPanel>
        <div className="min-w-0 lg:col-span-2 2xl:col-span-1">
          <ChartPanel
            title={t("dashboard.analytics.uploadActivity")}
            actions={<WidgetRefreshButton label={refreshChartLabel(t("dashboard.analytics.uploadActivity"))} fetching={uploads.isFetching} onRefresh={() => void uploads.refetch()} />}
            loading={uploads.isPending}
            loadingLabel={t("dashboard.analytics.loadingUploadActivity")}
            error={uploads.isError ? <ErrorPanel error={uploads.error} onRetry={() => void uploads.refetch()} /> : undefined}
            busy={uploads.isFetching}
          >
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
          </ChartPanel>
        </div>
      </div>
      {/* The scope statement by its code (DASHBOARD_RECORD_SCOPE); an unknown or missing code shows the server's English sentence, marked. */}
      {r ? <p id={scopeId} className="text-help text-muted">{r.scopeStatementCode === "DASHBOARD_RECORD_SCOPE" ? t("dashboard.analytics.recordScopeStatement") : <span lang="en">{r.scopeStatement}</span>}</p> : null}
    </div>
  );
}
