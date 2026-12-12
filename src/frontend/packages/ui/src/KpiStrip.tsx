import { uiText } from "@enterpriseforms/i18n";
import type { ReactNode } from "react";

/** One metric of a {@link KpiStrip}: label above, value, optional detail below; its own loading and failed state. */
export interface KpiStripItem {
  key: string;
  label: string;
  value: ReactNode;
  detail?: ReactNode;
  loading?: boolean;
  failed?: boolean;
}

export interface KpiStripProps {
  /** Accessible name of the strip (it is a labelled region without a visible heading). */
  label: string;
  items: KpiStripItem[];
  /** Controls placed above the strip, right-aligned (for example a refresh button); grouped and named after the strip. */
  actions?: ReactNode;
  /** Text of the strip's single polite status while any item loads; defaults to the shared catalogue. */
  loadingLabel?: string;
  /** Text shown in a failed cell instead of a number; defaults to the shared catalogue. */
  unavailableLabel?: string;
  /** Shown under the strip when the caller has an error to explain (an error panel with its own retry); never fetched here. */
  error?: ReactNode;
  /** Shown instead of the cells when there are no items. */
  empty?: ReactNode;
  /** Id of a caller element that describes the strip (for example a scope statement), set as `aria-describedby`. */
  describedBy?: string;
}

const BASE_COLUMNS = 2;
const TABLET_COLUMNS = 4;
const DESKTOP_MAX_COLUMNS = 7;

const baseSpan: Record<number, string> = { 2: "col-span-2", 3: "col-span-3", 4: "col-span-4", 6: "col-span-6", 12: "col-span-12" };
const tabletSpan: Record<number, string> = { 2: "md:col-span-2", 3: "md:col-span-3", 4: "md:col-span-4", 6: "md:col-span-6", 12: "md:col-span-12" };
const desktopSpan: Record<number, string> = { 1: "xl:col-span-1", 2: "xl:col-span-2", 3: "xl:col-span-3", 4: "xl:col-span-4", 6: "xl:col-span-6", 12: "xl:col-span-12" };
const desktopGrid: Record<number, string> = { 1: "xl:grid-cols-1", 2: "xl:grid-cols-2", 3: "xl:grid-cols-3", 4: "xl:grid-cols-4", 5: "xl:grid-cols-5", 6: "xl:grid-cols-6", 7: "xl:grid-cols-7" };

/**
 * Span (in twelfths) of item `index` on a twelve-track grid showing `columns` cells per row: a full row uses `12 / columns`; the cells
 * of a short last row share the row equally when twelve divides evenly, so no row ends with empty space and no cell starts a row with
 * a dangling separator.
 */
function twelfths(index: number, count: number, columns: number): number {
  const remainder = count % columns;
  const inLastRow = remainder !== 0 && index >= count - remainder;
  return inLastRow && 12 % remainder === 0 ? 12 / remainder : 12 / columns;
}

/** Grid classes for a strip of `count` metrics: the container's columns and each cell's spans at phone, tablet and desktop widths. */
export function kpiStripLayout(count: number): { grid: string; cells: string[] } {
  const desktopColumns = count <= DESKTOP_MAX_COLUMNS ? count : 6;
  const desktopGridClass = count <= DESKTOP_MAX_COLUMNS ? desktopGrid[Math.max(1, count)]! : "xl:grid-cols-12";
  const cells = Array.from({ length: count }, (_, index) => {
    const base = baseSpan[twelfths(index, count, BASE_COLUMNS)]!;
    const tablet = tabletSpan[twelfths(index, count, TABLET_COLUMNS)]!;
    const desktop = count <= DESKTOP_MAX_COLUMNS ? desktopSpan[1]! : desktopSpan[twelfths(index, count, desktopColumns)]!;
    return `${base} ${tablet} ${desktop}`;
  });
  return { grid: `grid-cols-12 ${desktopGridClass}`, cells };
}

/**
 * Summary metrics as one open strip: hairlines above, below and between cells, no cards (UX modernization standard, section 5). Two
 * cells per row on a phone, four on a tablet, every metric on one row on a desktop (up to seven); a short last row is shared equally
 * by its cells. Each cell keeps its own loading and failed state so one failing source never blanks the others, and the strip has
 * one polite status with `aria-busy` while any cell loads (the cell placeholders are decorative). Nothing here fetches: the caller
 * passes values, states, an optional error node and optional actions.
 */
export function KpiStrip({ label, items, actions, loadingLabel, unavailableLabel, error, empty, describedBy }: KpiStripProps) {
  const t = uiText.useText();
  const anyLoading = items.some((item) => item.loading);
  const layout = kpiStripLayout(items.length);
  return (
    <section aria-label={label} {...(describedBy ? { "aria-describedby": describedBy } : {})} aria-busy={anyLoading || undefined} className="flex min-w-0 flex-col gap-2">
      {actions ? (
        <div role="group" aria-label={t("ui.section.actions", { title: label })} className="flex flex-wrap items-center justify-end gap-2">
          {actions}
        </div>
      ) : null}
      {anyLoading ? (
        <span role="status" className="sr-only">
          {loadingLabel ?? t("ui.kpi.loadingAll")}
        </span>
      ) : null}
      {items.length === 0 ? (
        empty ?? null
      ) : (
        <div className="overflow-hidden border-y border-hairline">
          <div className={`-ms-px -mt-px grid ${layout.grid}`}>
            {items.map((item, index) => (
              <div key={item.key} aria-busy={item.loading || undefined} className={`flex min-w-0 flex-col gap-1 border-s border-t border-hairline px-4 py-3 ${layout.cells[index]}`}>
                <p className="text-label font-medium text-muted">{item.label}</p>
                {item.loading ? (
                  <span aria-hidden="true" className="block h-8 w-1/3 rounded-control bg-hover motion-safe:animate-pulse forced-colors:border forced-colors:border-[CanvasText]" />
                ) : item.failed ? (
                  <p className="text-control text-muted">{unavailableLabel ?? t("ui.kpi.unavailable")}</p>
                ) : (
                  <p className="text-kpi font-semibold leading-tight tabular-nums text-body">{item.value}</p>
                )}
                {item.detail && !item.loading && !item.failed ? <p className="text-help text-muted">{item.detail}</p> : null}
              </div>
            ))}
          </div>
        </div>
      )}
      {error ?? null}
    </section>
  );
}
