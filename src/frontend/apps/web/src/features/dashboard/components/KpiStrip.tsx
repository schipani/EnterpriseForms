import { Skeleton } from "@enterpriseforms/ui";
import type { ReactNode } from "react";
import { useText } from "../i18n";

export interface KpiStripItem {
  key: string;
  label: string;
  value: ReactNode;
  detail?: ReactNode;
  loading: boolean;
  failed: boolean;
}

/**
 * The dashboard's numbers as one open strip (hairlines above, below and between cells) instead of a row of bordered cards.
 * Each cell keeps its own loading and failed state, so one failing source never blanks the others.
 */
export function KpiStrip({ label, items }: { label: string; items: KpiStripItem[] }) {
  const t = useText();
  return (
    <section aria-label={label} className="overflow-hidden border-y border-hairline">
      <div className="-ms-px -mt-px grid grid-cols-2 md:grid-cols-4 xl:grid-cols-7">
        {items.map((item) => (
          <div key={item.key} aria-busy={item.loading || undefined} className="flex min-w-0 flex-col gap-1 border-s border-t border-hairline px-4 py-3">
            <p className="text-label font-medium text-muted">{item.label}</p>
            {item.loading ? (
              <Skeleton lines={1} width="third" label={t("dashboard.analytics.kpiLoading", { label: item.label })} />
            ) : item.failed ? (
              <p className="text-control text-muted">{t("dashboard.analytics.kpiUnavailable")}</p>
            ) : (
              <p className="text-2xl font-semibold leading-tight tabular-nums text-body">{item.value}</p>
            )}
            {item.detail && !item.loading && !item.failed ? <p className="text-help text-muted">{item.detail}</p> : null}
          </div>
        ))}
      </div>
    </section>
  );
}
