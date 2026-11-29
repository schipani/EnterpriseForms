/**
 * How PG-015 and PG-016 hand a scope to PG-068 (WP-0 §3.2, §3.3). An explicit list travels in navigation state, never in the address
 * (up to 500 identifiers); a single record or a form travels in the query. The list is only what the person selected: the Authority
 * resolves the complete scope again and refuses the whole request with one answer if any id is not available.
 */
export type ExportScopeHandoff = { scopeKind: "RecordList"; formRecordIds: string[]; source: "search" | "record" };

/** The approved bound on an explicit list (WP-0 §3.3). */
export const MAXIMUM_EXPORT_RECORD_IDS = 500;

declare module "@tanstack/history" {
  interface HistoryState {
    /** Phase C12: an explicit record list for PG-068. */
    exportScope?: ExportScopeHandoff;
    /** Phase C12: the export PG-068 just created, so PG-026 can move focus to its card. */
    createdExportJobId?: string;
  }
}

export type NewExportSearch = { form?: string; record?: string };

/** `/app/exports/new?form=<id>` or `?record=<id>`; anything else is ignored. */
export function parseNewExportSearch(search: Record<string, unknown>): NewExportSearch {
  const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
  const form = typeof search["form"] === "string" && uuid.test(search["form"]) ? search["form"] : undefined;
  const record = typeof search["record"] === "string" && uuid.test(search["record"]) ? search["record"] : undefined;
  return { ...(form ? { form } : {}), ...(record && !form ? { record } : {}) };
}
