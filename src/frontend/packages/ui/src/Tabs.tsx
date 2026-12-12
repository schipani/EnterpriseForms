import * as RadixTabs from "@radix-ui/react-tabs";
import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";

export interface TabItem {
  value: string;
  /** A plain string, or a short node (e.g. label plus an error badge) — a string still satisfies the accessible name. */
  label: ReactNode;
  content: ReactNode;
}

export type TabsOrientation = "horizontal" | "vertical";

/**
 * `orientation="vertical"` restyles the tab list as a left-hand navigation column (C1-UX §A toolbox zone) without
 * changing the underlying ARIA roles: tabs stay `role="tab"`/`role="tablist"` either way, so existing
 * `getByRole("tab", { name })` locators keep working. Vertical orientation also switches Radix's own keyboard
 * handling to Up/Down arrows per the WAI-ARIA tabs pattern.
 */
export function Tabs({ items, label, defaultValue, value, onValueChange, orientation = "horizontal", density = "default" }: { items: TabItem[]; label: string; defaultValue?: string; value?: string; onValueChange?: (value: string) => void; orientation?: TabsOrientation; density?: "default" | "compact" }) {
  const vertical = orientation === "vertical";
  const horizontalDefault = !vertical && density !== "compact";
  const listRef = useRef<HTMLDivElement>(null);
  const [overflowing, setOverflowing] = useState(false);
  const [edges, setEdges] = useState({ start: false, end: false });
  const measure = useCallback(() => {
    const list = listRef.current;
    if (!list) return;
    const over = list.scrollWidth > list.clientWidth + 1;
    setOverflowing(over);
    setEdges({ start: over && list.scrollLeft > 1, end: over && list.scrollLeft + list.clientWidth < list.scrollWidth - 1 });
  }, []);
  useEffect(() => {
    if (!horizontalDefault) return;
    measure();
    const list = listRef.current;
    if (!list || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(measure);
    observer.observe(list);
    return () => observer.disconnect();
  }, [horizontalDefault, measure, items.length]);
  const [current, setCurrent] = useState(defaultValue ?? items[0]?.value ?? "");
  const active = value ?? current;
  const firstRun = useRef(true);
  useEffect(() => {
    if (!horizontalDefault) return;
    const list = listRef.current;
    const selected = list?.querySelector<HTMLElement>('[role="tab"][data-state="active"]');
    // Bring the active tab into the visible part of the row by moving only the row's own scroll position. `scrollIntoView` is avoided: it also
    // scrolls the page and moves the browser's sequential focus starting point, which would change where the next Tab press lands.
    if (list && selected && !firstRun.current) {
      // Keep the active tab clear of the 1.5rem edge fades so its label and focus ring are never under the mask.
      const fade = 24;
      const left = selected.offsetLeft - list.offsetLeft;
      if (left - fade < list.scrollLeft) list.scrollLeft = Math.max(0, left - fade);
      else if (left + selected.offsetWidth + fade > list.scrollLeft + list.clientWidth) list.scrollLeft = left + selected.offsetWidth + fade - list.clientWidth;
    }
    firstRun.current = false;
    measure();
  }, [horizontalDefault, active, measure]);
  const compact = density === "compact";
  return (
    <RadixTabs.Root
      {...(value !== undefined ? { value } : { defaultValue: defaultValue ?? items[0]?.value ?? "" })}
      onValueChange={(next) => {
        setCurrent(next);
        onValueChange?.(next);
      }}
      orientation={orientation}
      className={vertical ? "flex flex-col gap-4 lg:flex-row lg:items-start" : "flex flex-col gap-3"}
    >
      <RadixTabs.List
        aria-label={label}
        {...(horizontalDefault ? { ref: listRef, onScroll: measure, "data-overflowing": overflowing, "data-fade-start": edges.start, "data-fade-end": edges.end } : {})}
        className={vertical ? "flex shrink-0 flex-row gap-1 overflow-x-auto border-b border-line pb-1 lg:w-56 lg:flex-col lg:border-b-0 lg:border-r lg:pb-0 lg:pr-2" : compact ? "flex flex-wrap items-end justify-between gap-x-1 border-b border-line" : "flex gap-1 overflow-x-auto border-b border-line [scrollbar-width:none] data-[overflowing=true]:[scrollbar-width:thin] data-[fade-start=true]:[mask-image:linear-gradient(to_right,transparent,black_1.5rem)] data-[fade-end=true]:[mask-image:linear-gradient(to_left,transparent,black_1.5rem)] data-[fade-start=true]:data-[fade-end=true]:[mask-image:linear-gradient(to_right,transparent,black_1.5rem,black_calc(100%_-_1.5rem),transparent)] forced-colors:[mask-image:none]!"}
      >
        {items.map((item) => (
          <RadixTabs.Trigger
            key={item.value}
            value={item.value}
            className={
              vertical
                ? "min-h-11 whitespace-nowrap rounded border-l-4 border-transparent px-3 py-2 text-left text-base font-medium text-muted data-[state=active]:border-primary data-[state=active]:bg-page data-[state=active]:text-body lg:whitespace-normal"
                : compact
                  ? // Narrow panels (designer inspector): same active-tab treatment — the primary theme token — at a smaller size; long labels wrap inside the tab instead of overflowing the panel.
                    "-mb-px min-h-11 max-w-[6rem] border-b-[3px] border-transparent px-0.5 py-1.5 text-center text-[0.8125rem] font-medium leading-tight text-muted hover:text-body data-[state=active]:border-primary data-[state=active]:font-semibold data-[state=active]:text-body"
                  : "min-h-11 shrink-0 whitespace-nowrap border-b-4 border-transparent px-3 py-2 text-base font-medium text-muted data-[state=active]:border-primary data-[state=active]:text-body"
            }
          >
            {item.label}
          </RadixTabs.Trigger>
        ))}
      </RadixTabs.List>
      {items.map((item) => (
        <RadixTabs.Content key={item.value} value={item.value} className={vertical ? "min-w-0 flex-1" : undefined}>
          {item.content}
        </RadixTabs.Content>
      ))}
    </RadixTabs.Root>
  );
}
