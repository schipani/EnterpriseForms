/** Phase C16 FR-C6-06: search parameters of the version comparison route (no feature text, so the app shell can import it). */
/** `from`/`to` search values of the comparison route: positive integers, or undefined. */
export interface RecordCompareSearch {
  from?: number | undefined;
  to?: number | undefined;
}

export function parseRecordCompareSearch(search: Record<string, unknown>): RecordCompareSearch {
  const number = (value: unknown) => {
    const parsed = typeof value === "number" ? value : typeof value === "string" ? Number(value) : Number.NaN;
    return Number.isInteger(parsed) && parsed > 0 ? parsed : undefined;
  };
  return { from: number(search.from), to: number(search.to) };
}
