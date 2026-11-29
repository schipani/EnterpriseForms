/**
 * How PG-015 and PG-016 hand a scope to PG-068 (WP-0 §3.2, §3.3). An explicit list (one record from PG-016, or up to 500 verified search
 * results from PG-015) travels in navigation state, never in the address; only a form travels in the query. The list is only what the
 * person selected: the Authority resolves the complete scope again and refuses the whole request with one answer if any id is not
 * available. The handoff names the organization it was made in, and PG-068 ignores it in any other organization (a tenant switch
 * between the two pages, or a history entry restored in another sign-in).
 */
export type ExportScopeHandoff = { scopeKind: "RecordList"; formRecordIds: string[]; source: "search" | "record"; organizationId: string };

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

/** The navigation state PG-015 ("Export results") and PG-016 ("Export this record") pass to `/app/exports/new`. */
export function exportScopeState(organizationId: string, formRecordIds: readonly string[], source: "search" | "record"): { exportScope: ExportScopeHandoff } {
  return { exportScope: { scopeKind: "RecordList", formRecordIds: [...formRecordIds], source, organizationId } };
}

/** The handoff when it is well formed and was made in this organization; anything else is ignored (null). */
export function acceptExportScope(handoff: ExportScopeHandoff | undefined, organizationId: string | null): ExportScopeHandoff | null {
  if (!handoff || organizationId === null || handoff.organizationId !== organizationId) {
    return null;
  }
  if (handoff.scopeKind !== "RecordList" || !Array.isArray(handoff.formRecordIds) || handoff.formRecordIds.length === 0) {
    return null;
  }
  return handoff;
}

export type NewExportSearch = { form?: string };

/** `/app/exports/new?form=<id>`; anything else is ignored, including a record id (records travel in navigation state). */
export function parseNewExportSearch(search: Record<string, unknown>): NewExportSearch {
  const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
  const form = typeof search["form"] === "string" && uuid.test(search["form"]) ? search["form"] : undefined;
  return form ? { form } : {};
}
