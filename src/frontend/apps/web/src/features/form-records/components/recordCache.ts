import type { Query, QueryClient } from "@tanstack/react-query";

/** The editor's own projection of a record (PG-017): its values are this editing session's base and are never refreshed underneath it. */
export const recordEditQueryKey = (formRecordId: string) => ["records", "projection", formRecordId, "edit"] as const;

const isEditorProjection = (query: Query, formRecordId: string): boolean => {
  const [scope, kind, id, mode] = query.queryKey;
  return scope === "records" && kind === "projection" && id === formRecordId && mode === "edit";
};

/**
 * C12-VF1 F2: the editor has learned that the record has a newer saved revision than the one the other record views hold (a 409/412
 * conflict on save, or the latest version reloaded to reapply or discard changes). Mark every cached record read stale (the overview,
 * the list, history), exactly as a successful save does, so the next time one is shown it is fetched again and shows the authoritative
 * revision. Mounted reads refresh once now; nothing polls. The editor's own projection is left alone: its unsaved changes and the base
 * revision they are checked against (If-Match) stay as they are, and it reloads only when the user chooses to.
 */
export async function invalidateRecordReadsAfterNewerRevision(queryClient: QueryClient, formRecordId: string): Promise<void> {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: ["records"], predicate: (query) => !isEditorProjection(query, formRecordId) }),
    ...recordSideReads(formRecordId).map((queryKey) => queryClient.invalidateQueries({ queryKey })),
  ]);
}

/** Views outside ["records"] that show a record's saved state: its activity timeline and related-list summaries (C12-VF1 review m3). */
export const recordSideReads = (formRecordId: string): readonly (readonly unknown[])[] => [["audit", "record", formRecordId], ["related"]];
