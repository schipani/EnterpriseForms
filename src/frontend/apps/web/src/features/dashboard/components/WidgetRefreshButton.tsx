import { ActionIcons, IconButton } from "@enterpriseforms/ui";

/**
 * Per-widget refresh (owner decision 2026-12-12): an icon-only button in the widget's heading row that refetches only that
 * widget's queries. Disabled while a fetch is in flight so a click cannot queue a duplicate request; the icon spins under
 * `motion-safe` only. Authorization is untouched: a refresh is a refetch and the server decides what the session sees.
 */
export function WidgetRefreshButton({ label, fetching, onRefresh }: { label: string; fetching: boolean; onRefresh: () => void }) {
  const Icon = ActionIcons.refresh;
  return (
    <IconButton
      size="sm"
      label={label}
      disabled={fetching}
      aria-busy={fetching || undefined}
      onClick={() => {
        if (!fetching) onRefresh();
      }}
    >
      <Icon aria-hidden="true" focusable="false" strokeWidth={2} className={`h-4 w-4 shrink-0 ${fetching ? "motion-safe:animate-spin" : ""}`} />
    </IconButton>
  );
}
