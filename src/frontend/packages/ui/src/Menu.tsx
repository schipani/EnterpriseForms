import * as RadixDropdownMenu from "@radix-ui/react-dropdown-menu";
import { Check } from "lucide-react";
import type { ReactNode } from "react";
import { Button } from "./Button";
import { useText } from "./i18n";

/**
 * Shared dropdown-menu styling (row actions, the account menu, the designer's menus): one look for every menu. The content never grows
 * past the room Radix measures between the trigger and the viewport edge; a longer menu scrolls inside itself, so at 400% zoom (a 320x256
 * CSS px viewport) every item, including the account menu's Sign out, stays reachable by pointer as well as keyboard (C12-VF1 F1, WCAG
 * 2.2 1.4.10). Arrow keys still move focus item by item and the focused item is scrolled into view.
 */
export const menuContentClass =
  "z-50 min-w-48 max-h-[var(--radix-dropdown-menu-content-available-height)] overflow-y-auto overflow-x-hidden overscroll-contain rounded-control border border-input bg-surface p-1.5 shadow-lg";
export const menuItemClass = "flex min-h-10 w-full cursor-default items-center rounded-control px-3 text-left text-control outline-none data-[highlighted]:bg-primary data-[highlighted]:text-primary-foreground";
const itemClass = menuItemClass;
/** The destructive item: danger text at rest, the primary highlight when focused so the highlight never relies on red alone. */
const destructiveItemClass = `${menuItemClass} text-danger`;
const groupLabelClass = "px-3 pb-1 pt-2 text-help font-medium uppercase tracking-wide text-muted";
const separatorClass = "my-1 h-px bg-hairline";

export interface OverflowMenuItem {
  key: string;
  /** Rendered as the menu item's content; pass a Button/Link so existing onClick/href behavior is preserved. */
  content: ReactNode;
  /**
   * Set on every item of a choice menu (filter, sort): the item becomes a checkable menu item (`menuitemcheckbox`, `aria-checked`) and the
   * chosen one shows a check mark, so the current choice is announced and visible without relying on colour.
   */
  checked?: boolean | undefined;
  /** For a checkable item: what choosing it does (its `content` is then plain text). */
  onSelect?: (() => void) | undefined;
}

/** A labelled group of items (UX modernization P0, standard section 6): groups are separated by a rule; the destructive item comes last. */
export interface OverflowMenuGroup {
  key: string;
  /** Visible group label (`aria-label` on the Radix group); omit for an unlabelled group. */
  label?: ReactNode | undefined;
  items: OverflowMenuItem[];
}

function MenuItems({ items }: { items: OverflowMenuItem[] }) {
  return (
    <>
      {items.map((item) =>
        item.checked === undefined ? (
          <RadixDropdownMenu.Item key={item.key} asChild className={itemClass}>
            {item.content}
          </RadixDropdownMenu.Item>
        ) : (
          <RadixDropdownMenu.CheckboxItem key={item.key} checked={item.checked} onSelect={() => item.onSelect?.()} className={`${itemClass} gap-2`}>
            <Check aria-hidden="true" focusable="false" strokeWidth={2.25} className={`h-4 w-4 shrink-0 ${item.checked ? "" : "invisible"}`} />
            {item.content}
          </RadixDropdownMenu.CheckboxItem>
        ),
      )}
    </>
  );
}

/**
 * Accessible "more actions" (…) overflow menu (Radix dropdown): roving tabindex, Escape to close, typeahead. Pass
 * `trigger` (a single button whose visible text names the menu) to use it as a labelled menu button instead of "…".
 * `groups` renders labelled groups separated by rules and `destructive` renders one danger item last, after a rule
 * (standard section 6); `items` alone keeps the original flat menu.
 */
export function OverflowMenu({ label, items = [], groups, destructive, trigger }: { label: string; items?: OverflowMenuItem[]; groups?: OverflowMenuGroup[] | undefined; destructive?: OverflowMenuItem | undefined; trigger?: ReactNode }) {
  const t = useText();
  const populatedGroups = (groups ?? []).filter((group) => group.items.length > 0);
  if (items.length === 0 && populatedGroups.length === 0 && !destructive) {
    return null;
  }
  return (
    <RadixDropdownMenu.Root>
      <RadixDropdownMenu.Trigger asChild>
        {trigger ?? (
          <Button variant="secondary" size="sm" aria-label={label}>
            <span aria-hidden="true">&hellip;</span>
          </Button>
        )}
      </RadixDropdownMenu.Trigger>
      <RadixDropdownMenu.Portal>
        <RadixDropdownMenu.Content align="end" sideOffset={6} className={menuContentClass}>
          <MenuItems items={items} />
          {populatedGroups.map((group, index) => (
            <RadixDropdownMenu.Group key={group.key} aria-label={typeof group.label === "string" ? group.label : undefined}>
              {index > 0 || items.length > 0 ? <RadixDropdownMenu.Separator className={separatorClass} /> : null}
              {group.label ? <RadixDropdownMenu.Label className={groupLabelClass}>{group.label}</RadixDropdownMenu.Label> : null}
              <MenuItems items={group.items} />
            </RadixDropdownMenu.Group>
          ))}
          {destructive ? (
            <>
              {items.length > 0 || populatedGroups.length > 0 ? <RadixDropdownMenu.Separator className={separatorClass} /> : null}
              <RadixDropdownMenu.Item asChild className={destructiveItemClass} aria-description={t("uiShared.menu.destructive")}>
                {destructive.content}
              </RadixDropdownMenu.Item>
            </>
          ) : null}
        </RadixDropdownMenu.Content>
      </RadixDropdownMenu.Portal>
    </RadixDropdownMenu.Root>
  );
}

/**
 * Standard row-actions cell content (C1-UX §D): one visible primary action, plus a consistent "…" overflow menu for
 * the rest. Use inside a {@link DataTableColumn} marked `isActions: true`. Omitting `primary` or passing an empty
 * `overflow` array is fine — the container still right-aligns whatever is present.
 */
export function RowActions({ primary, overflow, overflowLabel }: { primary?: ReactNode; overflow?: OverflowMenuItem[]; overflowLabel: string }) {
  return (
    <div className="flex flex-wrap items-center justify-end gap-1">
      {primary}
      <OverflowMenu label={overflowLabel} items={overflow ?? []} />
    </div>
  );
}
