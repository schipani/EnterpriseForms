import { uiText } from "@enterpriseforms/i18n";
import type { ReactNode } from "react";
import { Skeleton } from "./Skeleton";

export interface RowListProps<T> {
  items: T[];
  rowKey: (item: T) => string;
  renderRow: (item: T) => ReactNode;
  /** Accessible name of the list. */
  label: string;
  /** Header strip above the rows, label-style text. */
  header?: ReactNode;
  emptyState: ReactNode;
  loading?: boolean;
  /** Rows become buttons: the chosen one is `aria-pressed` and keeps a visible text marker. */
  selectable?: { selectedKey: string | undefined; onSelect: (key: string) => void };
}

/**
 * A semantic `ul` of rows separated by hairlines, for lists that do not need table columns. Rows wrap (no horizontal overflow at 320px).
 * Selectable rows are real buttons in DOM order; selection is shown by a background and the "Selected" text, never by colour alone.
 */
export function RowList<T>({ items, rowKey, renderRow, label, header, emptyState, loading = false, selectable }: RowListProps<T>) {
  const t = uiText.useText();
  if (loading) return <Skeleton lines={4} />;
  if (items.length === 0) return <>{emptyState}</>;
  return (
    <div className="flex min-w-0 flex-col">
      {header ? <div className="border-b border-hairline px-3 py-2 text-label font-medium text-muted">{header}</div> : null}
      <ul aria-label={label} className="m-0 flex list-none flex-col p-0">
        {items.map((item) => {
          const key = rowKey(item);
          const selected = selectable?.selectedKey === key;
          return (
            <li key={key} className="min-w-0 border-b border-hairline last:border-b-0">
              {selectable ? (
                <button type="button" aria-pressed={selected} onClick={() => selectable.onSelect(key)} className={`flex min-h-control w-full min-w-0 flex-wrap items-center gap-x-3 gap-y-1 px-3 py-2.5 text-start text-body-copy text-body hover:bg-hover ${selected ? "bg-selected forced-colors:border-s-4 forced-colors:border-[Highlight]" : ""}`}>
                  <span className="min-w-0 flex-1 break-words">{renderRow(item)}</span>
                  {selected ? <span className="text-help font-medium text-muted">{t("ui.rowList.selected")}</span> : null}
                </button>
              ) : (
                <div className="flex min-w-0 flex-wrap items-center gap-x-3 gap-y-1 px-3 py-2.5 text-body-copy">{renderRow(item)}</div>
              )}
            </li>
          );
        })}
      </ul>
    </div>
  );
}
