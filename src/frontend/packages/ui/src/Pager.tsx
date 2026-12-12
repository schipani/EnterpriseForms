import { uiText } from "@enterpriseforms/i18n";
import type { ReactNode } from "react";
import { Button } from "./Button";
import { Select } from "./Select";

export interface PagerProps {
  /** 1-based position of the first row on this page (0 when empty), as returned by the server. */
  pageStart: number;
  itemCount: number;
  /** Total rows. Leave it out when the server does not know it (open-ended paging, D14): the pager never invents a total. */
  totalCount?: number | undefined;
  pageSize: number;
  hasPrevious: boolean;
  hasNext: boolean;
  onPrevious: () => void;
  onNext: () => void;
  busy?: boolean;
  /** Accessible name of the navigation landmark, e.g. "Upload activity pages". */
  label: string;
  /** Plural noun for the count, e.g. "uploads" (pass it in the interface language); defaults to the catalog's "results". */
  noun?: string;
  /**
   * The position text in the caller's own catalog (C14, R-CONSOLE-1): a language cannot always build this sentence by inserting a
   * noun into a template, so a caller with its own plural message renders the whole summary. Without it the shared catalog's
   * summary with `noun` is used.
   */
  summary?: ((range: PagerRange) => ReactNode) | undefined;
  /** Rows-per-page choices; used only when `onPageSizeChange` is given. */
  pageSizes?: number[] | undefined;
  onPageSizeChange?: ((size: number) => void) | undefined;
  /** Replaces the "Rows per page" label of the page-size select. */
  pageSizeLabel?: string | undefined;
}

/** The numbers a pager summary needs: first and last row shown (0 when empty), total rows and page count (0 and 1 when the total is unknown), current page. */
export interface PagerRange {
  first: number;
  last: number;
  total: number;
  page: number;
  pages: number;
}

const defaultPageSizes = [25, 50, 100];

/**
 * Independent server-side pagination for one list: position, totals, Previous/Next as real buttons (disabled at the ends, so they
 * keep their place in the DOM), an optional rows-per-page select. Without a total the summary is open-ended and never invents one.
 */
export function Pager({ pageStart, itemCount, totalCount, pageSize, hasPrevious, hasNext, onPrevious, onNext, busy = false, label, noun: nounProp, summary, pageSizes = defaultPageSizes, onPageSizeChange, pageSizeLabel }: PagerProps) {
  const t = uiText.useText();
  const noun = nounProp ?? t("ui.pager.results");
  const size = Math.max(1, pageSize);
  const known = totalCount !== undefined;
  const total = totalCount ?? 0;
  const pages = Math.max(1, Math.ceil(total / size));
  const page = known ? (total === 0 ? 1 : Math.min(pages, Math.floor((pageStart - 1) / size) + 1)) : Math.floor((Math.max(1, pageStart) - 1) / size) + 1;
  const empty = known ? total === 0 : itemCount === 0;
  const last = empty ? 0 : pageStart + itemCount - 1;
  const sizeOptions = (pageSizes.includes(pageSize) ? pageSizes : [...pageSizes, pageSize].sort((a, b) => a - b)).map((n) => ({ value: String(n), label: String(n) }));
  const buttons = (
    <div className="flex gap-2">
      <Button variant="secondary" size="sm" disabled={!hasPrevious || busy} onClick={onPrevious}>
        {t("ui.pager.previous")}
      </Button>
      <Button variant="secondary" size="sm" disabled={!hasNext || busy} onClick={onNext}>
        {t("ui.pager.next")}
      </Button>
    </div>
  );
  return (
    <nav aria-label={label} className="flex flex-wrap items-center justify-between gap-3">
      <p className="text-help text-muted" aria-live="polite">
        {summary ? (
          summary({ first: empty ? 0 : pageStart, last, total, page, pages })
        ) : known ? (
          <>
            {total === 0 ? t("ui.pager.none", { noun }) : t("ui.pager.showing", { first: pageStart, last, total, noun })}
            <span aria-hidden="true"> · </span>
            <span>{t("ui.pager.page", { page, pages })}</span>
          </>
        ) : (
          <>
            {empty ? t("ui.pager.none", { noun }) : t("ui.pager.showingOpen", { first: pageStart, last })}
            <span aria-hidden="true"> · </span>
            <span>{t("ui.pager.pageOpen", { page })}</span>
          </>
        )}
      </p>
      {onPageSizeChange ? (
        // The field's own actions slot keeps the buttons level with the control (form control layout standard: no items-end rows).
        <Select label={pageSizeLabel ?? t("ui.pager.pageSize")} value={String(pageSize)} onValueChange={(v) => onPageSizeChange(Number(v))} options={sizeOptions} actions={buttons} />
      ) : (
        buttons
      )}
    </nav>
  );
}
