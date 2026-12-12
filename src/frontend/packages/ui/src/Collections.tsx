import { uiText } from "@enterpriseforms/i18n";
import { useEffect, useState, type ReactNode } from "react";

/**
 * Summary metric (dashboard KPI). The value is plain text in body ink; loading and failure are explicit so a missing
 * number is never shown as zero.
 */
export function KpiTile({ label, value, detail, loading = false, failed = false, icon }: { label: string; value: ReactNode; detail?: ReactNode; loading?: boolean; failed?: boolean; icon?: ReactNode }) {
  const t = uiText.useText();
  return (
    <div className="flex min-w-0 flex-col gap-1 rounded-panel border border-line bg-surface p-4" aria-busy={loading || undefined}>
      <p className="flex items-center gap-2 text-label font-medium text-muted">
        {icon ? <span aria-hidden="true" className="text-muted">{icon}</span> : null}
        <span className="min-w-0">{label}</span>
      </p>
      {loading ? (
        <p className="h-8 w-16 animate-pulse rounded-control bg-page" aria-label={t("ui.kpi.loading", { label })} />
      ) : failed ? (
        <p className="text-control text-muted">{t("ui.kpi.unavailable")}</p>
      ) : (
        <p className="text-2xl font-semibold leading-tight tabular-nums text-body">{value}</p>
      )}
      {detail && !loading && !failed ? <p className="text-help text-muted">{detail}</p> : null}
    </div>
  );
}

/** The value after it has stopped changing for `delayMilliseconds` (free-text filters: one request per pause, not per keystroke). */
export function useDebouncedValue<T>(value: T, delayMilliseconds = 350): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setSettled(value), delayMilliseconds);
    return () => clearTimeout(timer);
  }, [value, delayMilliseconds]);
  return settled;
}

export { Pager, type PagerProps, type PagerRange } from "./Pager";
