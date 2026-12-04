import type { HTMLAttributes, ReactNode } from "react";

export type FieldRowColumns = 1 | 2 | 3 | 4;

// Static class names (Tailwind only generates classes it can see in the source).
const COLUMN_CLASSES: Record<FieldRowColumns, string> = {
  1: "",
  2: "sm:grid-cols-2",
  3: "sm:grid-cols-3",
  4: "sm:grid-cols-2 lg:grid-cols-4",
};

export interface FieldRowProps extends HTMLAttributes<HTMLDivElement> {
  /** Columns from the `sm` breakpoint up (four columns from `lg`); one column on a phone. */
  columns?: FieldRowColumns | undefined;
  children: ReactNode;
}

/**
 * The standard row of fields (docs/ui/FORM_CONTROL_LAYOUT_STANDARD.md §3): one grid, top-aligned (`items-start`), so every label
 * starts on one line and every control on the next, whatever help text or error a neighbour has. One column on a phone. Use it
 * instead of ad-hoc flex rows of fields; a button that belongs to a field goes in that field's `actions` slot, not in the row.
 */
export function FieldRow({ columns = 2, className = "", children, ...rest }: FieldRowProps) {
  return (
    <div className={`grid min-w-0 grid-cols-1 items-start gap-4 ${COLUMN_CLASSES[columns]} ${className}`} data-field-row="" {...rest}>
      {children}
    </div>
  );
}
