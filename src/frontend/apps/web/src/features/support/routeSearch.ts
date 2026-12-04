/** Route-search parser of the support pages (a separate entrypoint so the app shell validates URLs without loading the pages). */
export interface UnavailableSearch {
  /** The stable Problem Details code that led here; letters, digits and underscores only. */
  code?: string | undefined;
  /** The correlation identifier support can trace; a safe token only, never free text. */
  correlation?: string | undefined;
}

export interface ConflictSearch {
  record?: string | undefined;
}

const CODE = /^[A-Z][A-Z0-9_]{0,80}$/;
const TOKEN = /^[A-Za-z0-9._:-]{1,80}$/;
const GUID = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;

const text = (value: unknown) => (typeof value === "string" ? value : undefined);

export function parseUnavailableSearch(search: Record<string, unknown>): UnavailableSearch {
  const code = text(search.code);
  const correlation = text(search.correlation);
  return { ...(code && CODE.test(code) ? { code } : {}), ...(correlation && TOKEN.test(correlation) ? { correlation } : {}) };
}

export function parseConflictSearch(search: Record<string, unknown>): ConflictSearch {
  const record = text(search.record);
  return record && GUID.test(record) ? { record } : {};
}

/** Which explanation the unavailable page shows for a code: an integrity quarantine, a projection catching up, or a plain outage. */
export function unavailableVariant(code: string | undefined): "quarantine" | "catchingUp" | "degraded" {
  if (code && /QUARANTIN/.test(code)) {
    return "quarantine";
  }
  if (code === "AUTHORITY_NOT_READY" || code === "SEARCH_VERIFICATION_UNAVAILABLE") {
    return "catchingUp";
  }
  return "degraded";
}

/** True for the failures PG-062 explains: an outage (503/transport), an integrity quarantine or an Authority still catching up. */
export function isDegradedFailure(presented: { kind: string; code: string }): boolean {
  return presented.kind === "unavailable" || unavailableVariant(presented.code) !== "degraded";
}
