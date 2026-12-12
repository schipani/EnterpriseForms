import { uiText } from "@enterpriseforms/i18n";
import { useId, type ReactNode } from "react";
import { Skeleton } from "./Skeleton";

export interface ChartPanelProps {
  /** Visible heading of the panel (level 2 by default). */
  title: string;
  level?: 2 | 3;
  /** Optional help text under the heading. */
  summary?: ReactNode;
  /** Controls beside the heading (for example a refresh button); grouped and named after the title. */
  actions?: ReactNode;
  /**
   * When true the panel is a labelled `region`. Off by default: on a dashboard a chart often shares its title with a list section
   * that is already a landmark, and two regions of the same name would be a worse experience than one.
   */
  region?: boolean;
  /** Replaces the body with a skeleton (a polite status) while the first data loads. */
  loading?: boolean;
  /** Accessible text of the loading skeleton; defaults to the shared catalogue. */
  loadingLabel?: string;
  /** Replaces the body with the caller's error presentation (its own retry control); nothing is fetched here. */
  error?: ReactNode;
  /** True while the caller refreshes already-shown data: marks the body busy without hiding it. */
  busy?: boolean;
  /** The chart (for example `DonutChart` or `ColumnChart`) and any notes under it. */
  children?: ReactNode;
}

/**
 * A heading, an optional actions slot and a body frame for one chart: the open "widget head" of the UX modernization standard,
 * not a new chart. The body shows the skeleton while loading, otherwise the error node (if any) above the children, so data that is
 * already shown stays visible when a refresh fails; `busy` marks a refresh of visible data.
 */
export function ChartPanel({ title, level = 2, summary, actions, region = false, loading = false, loadingLabel, error, busy = false, children }: ChartPanelProps) {
  const t = uiText.useText();
  const headingId = `${useId()}-heading`;
  const Heading = level === 3 ? "h3" : "h2";
  return (
    <section {...(region ? { "aria-labelledby": headingId } : {})} className="flex min-w-0 flex-col gap-4">
      <header className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
        <div className="flex min-w-0 flex-col gap-1">
          <Heading id={headingId} className={`${level === 3 ? "text-body-copy" : "text-section"} font-semibold`}>
            {title}
          </Heading>
          {summary ? <p className="text-help text-muted">{summary}</p> : null}
        </div>
        {actions ? (
          <div role="group" aria-label={t("ui.section.actions", { title })} className="flex flex-wrap items-center gap-2">
            {actions}
          </div>
        ) : null}
      </header>
      <div aria-busy={busy || undefined} className="flex min-w-0 flex-col gap-4">
        {loading ? (
          <Skeleton lines={4} {...(loadingLabel ? { label: loadingLabel } : {})} />
        ) : (
          <>
            {error ?? null}
            {children}
          </>
        )}
      </div>
    </section>
  );
}
