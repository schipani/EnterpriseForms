import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";

/**
 * The Documents section's list model (docs/ui/DOCUMENTS_SECTION_REDESIGN.md §6): client-side search, filter and sort over the documents the
 * record projection returned to this person. Nothing here widens what is shown: the projection is already the authorized set, and search,
 * filter and sort only narrow or order it. Search compares the stored file name only (never content, never a server query).
 */
export type DocumentFilter = "all" | "protected" | "attention";
export type DocumentSort = "newest" | "oldest" | "name" | "largest";
export const DOCUMENT_FILTERS: readonly DocumentFilter[] = ["all", "protected", "attention"];
export const DOCUMENT_SORTS: readonly DocumentSort[] = ["newest", "oldest", "name", "largest"];

/** A document that cannot simply be opened: not ready, not yet in the verified record content, or not clean by the scan. */
export function needsAttention(document: DocumentSummaryResponse): boolean {
  return document.attachmentLifecycleState !== "Ready" || !document.inAcceptedManifest || document.scanVerdict !== "Clean";
}

const fold = (value: string) => value.normalize("NFKC").toLocaleLowerCase();

export function matchesSearch(document: DocumentSummaryResponse, search: string): boolean {
  const term = fold(search.trim());
  return term === "" || fold(document.originalFileName).includes(term);
}

export function matchesFilter(document: DocumentSummaryResponse, filter: DocumentFilter): boolean {
  return filter === "all" || (filter === "protected" ? document.documentSecurityLevel === "Protected" : needsAttention(document));
}

const time = (document: DocumentSummaryResponse) => {
  const value = Date.parse(document.uploadedOn);
  return Number.isNaN(value) ? 0 : value;
};

export function compareDocuments(sort: DocumentSort, collator: Intl.Collator) {
  return (a: DocumentSummaryResponse, b: DocumentSummaryResponse): number => {
    const byName = collator.compare(a.originalFileName, b.originalFileName);
    switch (sort) {
      case "oldest":
        return time(a) - time(b) || byName;
      case "name":
        return byName || time(b) - time(a);
      case "largest":
        return Number(b.plaintextSizeBytes) - Number(a.plaintextSizeBytes) || byName;
      default:
        return time(b) - time(a) || byName;
    }
  };
}

/** The documents shown: active (not removed), matching the search and filter, in the chosen order. */
export function visibleDocuments(documents: readonly DocumentSummaryResponse[], search: string, filter: DocumentFilter, sort: DocumentSort, language: string): DocumentSummaryResponse[] {
  const collator = new Intl.Collator(language, { sensitivity: "base", numeric: true });
  return documents.filter((document) => matchesSearch(document, search) && matchesFilter(document, filter)).sort(compareDocuments(sort, collator));
}
