import { uiText } from "@enterpriseforms/i18n";
import { useEffect, useState, type ReactNode } from "react";
import { Button } from "./Button";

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

export interface PagerProps {
  /** 1-based position of the first row on this page (0 when empty), as returned by the server. */
  pageStart: number;
  itemCount: number;
  totalCount: number;
  pageSize: number;
  hasPrevious: boolean;
  hasNext: boolean;
  onPrevious: () => void;
  onNext: () => void;
  busy?: boolean;
  /** Accessible name of the navigation landmark, e.g. "Upload activity pages". */
  label: string;
  /** Plural noun for the count, e.g. "uploads" (pass it in the interface language); defaults to the catalog's "results". */
  noun?: string;
  /**
   * The position text in the caller's own catalog (C14, R-CONSOLE-1): a language cannot always build this sentence by inserting a
   * noun into a template, so a caller with its own plural message renders the whole summary. Without it the shared catalog's
   * summary with `noun` is used.
   */
  summary?: ((range: PagerRange) => ReactNode) | undefined;
}

/** The numbers a pager summary needs: first and last row shown (0 when empty), total rows, current page and page count. */
export interface PagerRange {
  first: number;
  last: number;
  total: number;
  page: number;
  pages: number;
}

/** Independent server-side pagination for one list: position, totals, Previous/Next disabled at the ends. */
export function Pager({ pageStart, itemCount, totalCount, pageSize, hasPrevious, hasNext, onPrevious, onNext, busy = false, label, noun: nounProp, summary }: PagerProps) {
  const t = uiText.useText();
  const noun = nounProp ?? t("ui.pager.results");
  const pages = Math.max(1, Math.ceil(totalCount / Math.max(1, pageSize)));
  const page = totalCount === 0 ? 1 : Math.min(pages, Math.floor((pageStart - 1) / Math.max(1, pageSize)) + 1);
  const last = totalCount === 0 ? 0 : pageStart + itemCount - 1;
  return (
    <nav aria-label={label} className="flex flex-wrap items-center justify-between gap-3">
      <p className="text-help text-muted" aria-live="polite">
        {summary ? (
          summary({ first: totalCount === 0 ? 0 : pageStart, last, total: totalCount, page, pages })
        ) : (
          <>
            {totalCount === 0 ? t("ui.pager.none", { noun }) : t("ui.pager.showing", { first: pageStart, last, total: totalCount, noun })}
            <span aria-hidden="true"> · </span>
            <span>{t("ui.pager.page", { page, pages })}</span>
          </>
        )}
      </p>
      <div className="flex gap-2">
        <Button variant="secondary" size="sm" disabled={!hasPrevious || busy} onClick={onPrevious}>
          {t("ui.pager.previous")}
        </Button>
        <Button variant="secondary" size="sm" disabled={!hasNext || busy} onClick={onNext}>
          {t("ui.pager.next")}
        </Button>
      </div>
    </nav>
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
