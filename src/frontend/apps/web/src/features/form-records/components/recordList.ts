import { getActiveFormatter } from "@enterpriseforms/ui";
import { lookup } from "../i18n";
/** My Records URL state (filters and sort are shareable; the page cursor is not — it is bound to the session and expires). */
export interface RecordsSearch {
  form?: string | undefined;
  status?: string | undefined;
  children?: boolean | undefined;
  archived?: boolean | undefined;
  /** Exact search: a full record id or short reference (normalized); combined with the other filters. */
  q?: string | undefined;
  sort?: string | undefined;
  size?: number | undefined;
}

export const RECORD_STATUSES = ["Draft", "Submitted", "Archived"] as const;

/** The label of a record status code in the rendered interface language; an unknown code is shown as itself (Phase C14). */
export function recordStatusLabel(status: string): string {
  return lookup(`formRecords.status.${status}`) ?? status;
}

export interface SortChoice {
  key: string;
  sortBy: "modifiedOn" | "createdOn" | "formName" | "recordStatus";
  sortDirection: "asc" | "desc";
}

/** The first choice is the default (most recently changed first). */
export const SORT_CHOICES: readonly SortChoice[] = [
  { key: "modified-desc", sortBy: "modifiedOn", sortDirection: "desc" },
  { key: "modified-asc", sortBy: "modifiedOn", sortDirection: "asc" },
  { key: "created-desc", sortBy: "createdOn", sortDirection: "desc" },
  { key: "created-asc", sortBy: "createdOn", sortDirection: "asc" },
  { key: "form-asc", sortBy: "formName", sortDirection: "asc" },
  { key: "form-desc", sortBy: "formName", sortDirection: "desc" },
  { key: "status-asc", sortBy: "recordStatus", sortDirection: "asc" },
];

/** The label of a sort choice in the rendered interface language. */
export function sortChoiceLabel(choice: SortChoice): string {
  return lookup(`formRecords.sort.${choice.key}`) ?? choice.key;
}

export function sortChoiceFor(key: string | undefined): SortChoice {
  return SORT_CHOICES.find((choice) => choice.key === key) ?? SORT_CHOICES[0]!;
}

/** Parses untrusted URL search into a well-formed state; anything unknown is dropped. */
export function parseRecordsSearch(search: Record<string, unknown>): RecordsSearch {
  const result: RecordsSearch = {};
  if (typeof search["form"] === "string" && /^[0-9a-f-]{36}$/i.test(search["form"])) {
    result.form = search["form"];
  }
  if (typeof search["status"] === "string" && (RECORD_STATUSES as readonly string[]).includes(search["status"])) {
    result.status = search["status"];
  }
  if (search["children"] === true || search["children"] === "true") {
    result.children = true;
  }
  if (search["archived"] === true || search["archived"] === "true") {
    result.archived = true;
  }
  if (typeof search["q"] === "string") {
    const parsed = parseLookupInput(search["q"]);
    if (parsed) {
      result.q = parsed.value;
    }
  }
  if (typeof search["sort"] === "string" && SORT_CHOICES.some((choice) => choice.key === search["sort"])) {
    result.sort = search["sort"];
  }
  const size = Number(search["size"]);
  if ([10, 50, 100].includes(size)) {
    result.size = size;
  }
  return result;
}

export function formatDateTime(instant: string): string {
  const parsed = Date.parse(instant);
  return Number.isNaN(parsed) ? instant : getActiveFormatter().instant(parsed);
}

/** Same short reference the server derives from a record id (display only; the full id stays authoritative). */
export function referenceFor(formRecordId: string): string {
  return "REC-" + formRecordId.replace(/-/g, "").slice(-8).toUpperCase();
}

export type LookupInput = { kind: "RecordId"; value: string } | { kind: "Reference"; value: string };

/**
 * Quick lookup input, mirroring the server's rules: a full record id (hyphens and braces optional) or a short reference
 * REC-XXXXXXXX. Anything else is rejected before a request is made. The server validates again.
 */
export function parseLookupInput(text: string): LookupInput | null {
  const trimmed = text.trim();
  if (trimmed.length === 0 || trimmed.length > 64) {
    return null;
  }
  const unbraced = trimmed.startsWith("{") && trimmed.endsWith("}") ? trimmed.slice(1, -1) : trimmed;
  const hex = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(unbraced) ? unbraced.replace(/-/g, "") : /^[0-9a-f]{32}$/i.test(unbraced) ? unbraced : null;
  if (hex && !/^0+$/.test(hex)) {
    const lower = hex.toLowerCase();
    return { kind: "RecordId", value: `${lower.slice(0, 8)}-${lower.slice(8, 12)}-${lower.slice(12, 16)}-${lower.slice(16, 20)}-${lower.slice(20)}` };
  }
  if (/^REC-[0-9a-f]{8}$/i.test(trimmed)) {
    return { kind: "Reference", value: trimmed.toUpperCase() };
  }
  return null;
}
