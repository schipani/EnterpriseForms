import type { ReactNode } from "react";
import { OverflowMenu, type OverflowMenuGroup, type OverflowMenuItem } from "./Menu";
import { useText } from "./i18n";

export interface PageHeaderProps {
  /** The page's one h1. A node keeps a form or record name's own lang/dir mark (C14). */
  title: ReactNode;
  /** One sentence under the title (max 65ch). */
  lead?: ReactNode | undefined;
  /** Legacy slot: any actions, rendered in the action area. Prefer `primary`, `secondary`, `utilities` and `overflow`. */
  actions?: ReactNode | undefined;
  /** Decorative navigation icon beside the title (the page's own NavigationIcon). Rendered `aria-hidden`. */
  icon?: ReactNode | undefined;
  /** Short context line above the title (an organization or form name, a lifecycle badge). Not used with `breadcrumb`. */
  eyebrow?: ReactNode | undefined;
  /** A breadcrumb trail above the title: the caller renders the links; the header supplies the named `nav` landmark. */
  breadcrumb?: ReactNode | undefined;
  /** The one primary action of the page (standard section 6: one primary per view). */
  primary?: ReactNode | undefined;
  /** Secondary actions (outlined). */
  secondary?: ReactNode | undefined;
  /** Icon-only utilities with accessible names (refresh, copy, preview). */
  utilities?: ReactNode | undefined;
  /** Remaining actions in a "More actions" menu; destructive items last (the menu's `destructive` slot). */
  overflow?: OverflowMenuItem[] | undefined;
  overflowGroups?: OverflowMenuGroup[] | undefined;
  overflowDestructive?: OverflowMenuItem | undefined;
  /** Accessible name of the action group and of the overflow menu; defaults come from the catalogue. */
  actionsLabel?: string | undefined;
  overflowLabel?: string | undefined;
}

/**
 * The one page header (UX modernization P0, A2): one h1 per page with an optional icon, eyebrow or breadcrumb, a lead sentence and an
 * action area that keeps the approved hierarchy (one primary, outlined secondaries, icon-only utilities, the rest in a menu). The action
 * area is a named `group`; the breadcrumb is a named `nav`. The legacy `actions` slot keeps every existing page unchanged, and the h1 and
 * lead keep their pre-P0 classes until P1 adopts the title and body-copy type roles page by page (no visual change in P0).
 */
export function PageHeader({ title, lead, actions, icon, eyebrow, breadcrumb, primary, secondary, utilities, overflow, overflowGroups, overflowDestructive, actionsLabel, overflowLabel }: PageHeaderProps) {
  const t = useText();
  const hasMenu = (overflow?.length ?? 0) > 0 || (overflowGroups?.length ?? 0) > 0 || overflowDestructive !== undefined;
  const hasStructuredActions = primary != null || secondary != null || utilities != null || hasMenu;
  return (
    <div className="mb-4 flex flex-wrap items-end justify-between gap-3">
      <div className="min-w-0">
        {breadcrumb ? (
          <nav aria-label={t("uiShared.pageHeader.breadcrumb")} className="mb-1 text-label text-muted">
            {breadcrumb}
          </nav>
        ) : eyebrow ? (
          <p className="mb-1 flex flex-wrap items-center gap-2 text-label font-medium text-muted">{eyebrow}</p>
        ) : null}
        <h1 className="flex min-w-0 items-center gap-2 text-2xl font-semibold leading-tight">
          {icon ? (
            <span aria-hidden="true" className="flex h-6 w-6 shrink-0 items-center justify-center text-muted">
              {icon}
            </span>
          ) : null}
          <span className="min-w-0 break-words">{title}</span>
        </h1>
        {lead ? <p className="mt-1 max-w-prose text-muted">{lead}</p> : null}
      </div>
      {hasStructuredActions || actions ? (
        <div role="group" aria-label={actionsLabel ?? t("uiShared.pageHeader.actions")} className="flex flex-wrap items-center gap-2">
          {actions}
          {utilities}
          {secondary}
          {primary}
          {hasMenu ? <OverflowMenu label={overflowLabel ?? t("uiShared.pageHeader.moreActions")} items={overflow ?? []} groups={overflowGroups} destructive={overflowDestructive} /> : null}
        </div>
      ) : null}
    </div>
  );
}
