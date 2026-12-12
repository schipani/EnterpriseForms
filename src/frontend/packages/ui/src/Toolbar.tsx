import { uiText } from "@enterpriseforms/i18n";
import { useState, type ReactNode } from "react";
import { Button } from "./Button";

/**
 * A row of related actions that wraps on narrow widths: `start` on the left, `end` on the right, visible order equals DOM order.
 * Use `controlsOnly` (role="toolbar") only when every child is a control; otherwise it is a labelled group-less `div`.
 */
export function Toolbar({ label, start, end, controlsOnly = false }: { label: string; start?: ReactNode; end?: ReactNode; controlsOnly?: boolean }) {
  return (
    <div {...(controlsOnly ? { role: "toolbar", "aria-label": label } : { "aria-label": label, role: "group" })} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
      {start ? <div className="flex min-w-0 flex-wrap items-center gap-2">{start}</div> : null}
      {end ? <div className="flex min-w-0 flex-wrap items-center gap-2">{end}</div> : null}
    </div>
  );
}

/**
 * Search first, then filters, then Clear last. With a search the bar is a `search` landmark. The result text and the "Filters cleared"
 * confirmation are polite live regions, so changes are announced without moving focus.
 */
export function FilterBar({ label, search, filters, onClear, resultsText }: { label?: string; search?: ReactNode; filters?: ReactNode[]; onClear?: () => void; resultsText?: ReactNode }) {
  const t = uiText.useText();
  const [cleared, setCleared] = useState(false);
  const name = label ?? t("ui.filterBar.label");
  const body = (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-start gap-3">
        {search ? <div className="min-w-0 flex-1 basis-60">{search}</div> : null}
        {filters?.map((filter, index) => (
          <div key={index} className="min-w-0 basis-44">
            {filter}
          </div>
        ))}
        {onClear ? (
          <Button
            variant="ghost"
            onClick={() => {
              onClear();
              setCleared(true);
            }}
          >
            {t("ui.filterBar.clear")}
          </Button>
        ) : null}
      </div>
      {resultsText ? (
        <p className="text-help text-muted" aria-live="polite">
          {resultsText}
        </p>
      ) : null}
      <span className="sr-only" role="status" aria-live="polite">
        {cleared ? t("ui.filterBar.cleared") : ""}
      </span>
    </div>
  );
  return search ? (
    <div role="search" aria-label={name}>
      {body}
    </div>
  ) : (
    <div role="group" aria-label={name}>
      {body}
    </div>
  );
}
