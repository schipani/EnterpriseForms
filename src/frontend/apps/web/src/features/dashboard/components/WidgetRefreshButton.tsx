import { ActionIcons, IconButton } from "@enterpriseforms/ui";

/**
 * Per-widget refresh (owner decision 2026-12-12): an icon-only button in the widget's heading row that refetches only that
 * widget's queries. While a fetch is in flight, or while the widget cannot be refreshed (`unavailable`, for example an invalid
 * lookup that disables its query), the button is `aria-disabled` and activation is ignored, so a click cannot queue a duplicate
 * request; it is not natively disabled, so a keyboard user who activates it keeps focus (WCAG 2.4.3). The icon spins under
 * `motion-safe` only. Authorization is untouched: a refresh is a refetch and the server decides what the session sees.
 */
export function WidgetRefreshButton({ label, fetching, unavailable = false, onRefresh }: { label: string; fetching: boolean; unavailable?: boolean; onRefresh: () => void }) {
  const Icon = ActionIcons.refresh;
  const blocked = fetching || unavailable;
  return (
    <IconButton
      size="sm"
      label={label}
      aria-disabled={blocked || undefined}
      aria-busy={fetching || undefined}
      onClick={() => {
        if (!blocked) onRefresh();
      }}
    >
      <Icon aria-hidden="true" focusable="false" strokeWidth={2} className={`h-4 w-4 shrink-0 ${fetching ? "motion-safe:animate-spin" : ""}`} />
    </IconButton>
  );
}
