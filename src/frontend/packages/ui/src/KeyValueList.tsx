import type { ReactNode } from "react";

export interface KeyValueItem {
  term: ReactNode;
  detail: ReactNode;
  key?: string;
}

const columnClass = { 1: "", 2: "sm:grid-cols-2", 3: "sm:grid-cols-2 lg:grid-cols-3" } as const;

/**
 * Terms and details as a native `dl`: terms in label style, details in body copy. One column below 640px; `columns` applies from there up.
 */
export function KeyValueList({ items, columns = 1, dense = false, layout = "stacked" }: { items: KeyValueItem[]; columns?: 1 | 2 | 3; dense?: boolean; /** `inline` keeps the older two-column term | detail grid from 640px (what `DescriptionList` renders); one column only. */ layout?: "stacked" | "inline" }) {
  if (layout === "inline") {
    return (
      <dl className="grid grid-cols-1 gap-x-6 gap-y-2 sm:grid-cols-[max-content_1fr]">
        {items.map((item, index) => (
          <div key={item.key ?? (typeof item.term === "string" ? item.term : index)} className="contents">
            <dt className="text-sm font-medium text-muted">{item.term}</dt>
            <dd className="min-w-0 break-words">{item.detail}</dd>
          </div>
        ))}
      </dl>
    );
  }
  return (
    <dl className={`grid grid-cols-1 gap-x-6 ${dense ? "gap-y-2" : "gap-y-3"} ${columnClass[columns]}`}>
      {items.map((item, index) => (
        <div key={item.key ?? (typeof item.term === "string" ? item.term : index)} className="flex min-w-0 flex-col gap-0.5">
          <dt className="text-label font-medium text-muted">{item.term}</dt>
          <dd className="min-w-0 break-words text-body-copy">{item.detail}</dd>
        </div>
      ))}
    </dl>
  );
}
