import { NavigationIcons, type NavigationIconComponent } from "@enterpriseforms/ui";
import { Link, useRouterState } from "@tanstack/react-router";
import { useId, type PropsWithChildren } from "react";

/** A link beneath an expandable item (BL-UX-02): text only, indented, with its own current-page state. */
export type SideNavChild = { to: string; label: string; exact?: boolean };
/**
 * `children` makes the item expandable: the item itself links to its first child (its default page), its sub list is open while the
 * current page is the item's own or any child's, and closed everywhere else. Items without `children` behave exactly as before.
 */
export type SideNavItem = { to: string; label: string; icon: NavigationIconComponent; exact?: boolean; children?: SideNavChild[] };
export type SideNavGroup = { id: string; title: string; icon: NavigationIconComponent; items: SideNavItem[] };

/**
 * The shared left-hand navigation of the Organization and User areas: labelled groups (heading with icon, items indented beneath),
 * a divider between groups, and the same sizes, spacing and semantics everywhere.
 *
 *  - Group headings are `h2` labels, not links; the list under each is named by its heading.
 *  - The active item is decided by the router (exact match only where `exact` is set, so Overview is not active on its sub pages).
 *    The router sets `aria-current="page"`; the style reads that attribute, so there is no separate selection state. The active
 *    item has a background, semibold text and a solid underline in the primary token under its label (not colour alone).
 *  - Icons are decorative (aria-hidden) beside visible text: 18px on headings, 16px on items, 2px stroke.
 *  - `label` names the navigation (translated by the caller); `navId` is a stable, language-independent id prefix.
 *  - The column is 18rem wide from `lg`; below it the groups stack above the content (no scrolling strip), links are 44px high.
 *  - An item with `children` is expandable (BL-UX-02): it links to its default child and shows `aria-expanded`; its sub list, indented
 *    under it with a rule on the start side and a chevron on the item, is open only while the current page is one of its children, so
 *    it stays open while a child is active and closes when another item is chosen. The active child is marked like any item.
 *  - Sticky from `lg` below the compact application header (4.5rem = 3.5rem header + 1rem gap).
 */
export function SideNavLayout({ label, navId, groups, children }: PropsWithChildren<{ label: string; navId?: string | undefined; groups: SideNavGroup[] }>) {
  // Element ids must not change with the interface language: callers pass a stable `navId`; the label is the legacy fallback.
  const idPrefix = navId ?? label.toLowerCase();
  return (
    <div className="grid min-w-0 grid-cols-1 gap-4 lg:grid-cols-[18rem_minmax(0,1fr)] lg:items-start">
      <nav aria-label={label} className="min-w-0 rounded-panel border border-line bg-surface p-3 lg:sticky lg:top-[4.5rem]">
        {groups.map((group, index) => {
          const GroupIcon = group.icon;
          return (
            <div key={group.id} className={index === 0 ? "" : "mt-3 border-t border-line pt-3"}>
              <h2 id={`${idPrefix}-nav-${group.id}`} className="m-0 flex min-h-9 items-center gap-2 px-3 text-base font-semibold text-body">
                <GroupIcon aria-hidden="true" focusable="false" size={18} strokeWidth={2} className="shrink-0" />
                <span>{group.title}</span>
              </h2>
              <ul aria-labelledby={`${idPrefix}-nav-${group.id}`} className="m-0 mt-1 flex list-none flex-col gap-1 p-0 pl-3">
                {group.items.map((item) => {
                  if (item.children && item.children.length > 0) {
                    return <ExpandableItem key={item.to} item={item} subItems={item.children} />;
                  }
                  const ItemIcon = item.icon;
                  return (
                    <li key={item.to}>
                      <Link
                        to={item.to}
                        activeOptions={{ exact: item.exact ?? false }}
                        activeProps={{ "aria-current": "page" }}
                        className="group flex min-h-11 w-full items-center gap-2 rounded-control px-3 text-base font-medium text-muted hover:bg-page hover:text-body aria-[current=page]:bg-page aria-[current=page]:font-semibold aria-[current=page]:text-body"
                      >
                        <ItemIcon aria-hidden="true" focusable="false" size={16} strokeWidth={2} className="shrink-0" />
                        <span className="min-w-0 border-b-[3px] border-transparent group-aria-[current=page]:border-primary">{item.label}</span>
                      </Link>
                    </li>
                  );
                })}
              </ul>
            </div>
          );
        })}
      </nav>
      <div className="min-w-0">{children}</div>
    </div>
  );
}

/** Whether `pathname` is `to` or beneath it (a path segment boundary, so `/a/b` does not contain `/a/bc`). */
function isWithin(pathname: string, to: string): boolean {
  const base = to.endsWith("/") ? to.slice(0, -1) : to;
  return pathname === base || pathname.startsWith(`${base}/`);
}

function ExpandableItem({ item, subItems }: { item: SideNavItem; subItems: SideNavChild[] }) {
  const pathname = useRouterState({ select: (state) => state.location.pathname });
  const listId = useId();
  const ItemIcon = item.icon;
  const expanded = subItems.some((child) => isWithin(pathname, child.to));
  const Chevron = expanded ? NavigationIcons.chevronDown : NavigationIcons.chevronRight;
  return (
    <li>
      <Link
        to={item.to}
        aria-expanded={expanded}
        aria-controls={expanded ? listId : undefined}
        data-section-active={expanded ? "" : undefined}
        className="group flex min-h-11 w-full items-center gap-2 rounded-control px-3 text-base font-medium text-muted hover:bg-page hover:text-body data-[section-active]:font-semibold data-[section-active]:text-body"
      >
        <ItemIcon aria-hidden="true" focusable="false" size={16} strokeWidth={2} className="shrink-0" />
        <span className="min-w-0 flex-1">{item.label}</span>
        <Chevron aria-hidden="true" focusable="false" size={16} strokeWidth={2} className="shrink-0" />
      </Link>
      {expanded ? (
        <ul id={listId} aria-label={item.label} className="m-0 ms-5 mt-1 grid list-none grid-cols-1 gap-0.5 border-s border-line p-0 ps-2 sm:grid-cols-2 lg:grid-cols-1" data-testid="side-nav-children">
          {subItems.map((child) => (
            <li key={child.to}>
              <Link
                to={child.to}
                activeOptions={{ exact: child.exact ?? false }}
                activeProps={{ "aria-current": "page" }}
                className="group flex min-h-11 w-full items-center rounded-control px-3 text-base font-medium text-muted hover:bg-page hover:text-body aria-[current=page]:bg-page aria-[current=page]:font-semibold aria-[current=page]:text-body"
              >
                <span className="min-w-0 border-b-[3px] border-transparent group-aria-[current=page]:border-primary">{child.label}</span>
              </Link>
            </li>
          ))}
        </ul>
      ) : null}
    </li>
  );
}
