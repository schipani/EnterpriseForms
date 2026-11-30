/**
 * Phase C13 local source preview (WP-0 §3.2 step 3). The server never sends source headers or keys back (they could be data), so the mapping
 * step reads them from the file the importer chose, in this tab only: nothing read here is stored, logged or sent, except the mapping
 * itself (column indexes, target field keys and the source keys the importer marks Do not import). The server's dry run decides what the
 * source actually holds; these helpers only prepare the importer's explicit choices.
 */

/** How much of a file is read to find the CSV header row (a header longer than this is refused locally). */
export const HEADER_READ_BYTES = 1024 * 1024;
/** JSON sources up to this size are read whole for key discovery; larger ones list their keys by hand. */
export const JSON_DISCOVERY_BYTES = 20 * 1024 * 1024;

export type CsvHeaderResult = { ok: true; headers: string[] } | { ok: false; reason: "empty" | "too-long" | "malformed" };

/** Reads text from a Blob (FileReader fallback for engines without Blob.text, such as jsdom). */
export function readText(blob: Blob): Promise<string> {
  if (typeof blob.text === "function") {
    return blob.text();
  }
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(reader.error ?? new Error("read failed"));
    reader.onload = () => resolve(String(reader.result ?? ""));
    reader.readAsText(blob);
  });
}

/**
 * The first record of an RFC 4180 CSV text: fields separated by commas, a quoted field may hold commas, line breaks and doubled quotes.
 * A leading UTF-8 byte order mark is ignored. The header must end within the text given.
 */
export function parseCsvHeader(text: string): CsvHeaderResult {
  const input = text.startsWith("\uFEFF") ? text.slice(1) : text;
  if (input.length === 0) {
    return { ok: false, reason: "empty" };
  }
  const fields: string[] = [];
  let field = "";
  let quoted = false;
  let fieldStart = true;
  for (let i = 0; i < input.length; i++) {
    const char = input[i]!;
    if (quoted) {
      if (char === '"') {
        if (input[i + 1] === '"') {
          field += '"';
          i++;
        } else {
          quoted = false;
        }
      } else {
        field += char;
      }
      continue;
    }
    if (char === '"' && fieldStart) {
      quoted = true;
      fieldStart = false;
      continue;
    }
    if (char === '"') {
      return { ok: false, reason: "malformed" };
    }
    if (char === ",") {
      fields.push(field);
      field = "";
      fieldStart = true;
      continue;
    }
    if (char === "\r" || char === "\n") {
      fields.push(field);
      return fields.length === 1 && fields[0] === "" ? { ok: false, reason: "empty" } : { ok: true, headers: fields };
    }
    field += char;
    fieldStart = false;
  }
  if (quoted) {
    return { ok: false, reason: "too-long" };
  }
  // The whole text was one line without a line break: only acceptable when the file itself ended there (readCsvHeader checks).
  fields.push(field);
  return { ok: true, headers: fields };
}

/** Reads the header row of a CSV file (at most HEADER_READ_BYTES). */
export async function readCsvHeader(file: Blob): Promise<CsvHeaderResult> {
  const partial = file.size > HEADER_READ_BYTES;
  const text = await readText(file.slice(0, HEADER_READ_BYTES));
  const result = parseCsvHeader(text);
  if (result.ok && partial && !/[\r\n]/.test(text)) {
    return { ok: false, reason: "too-long" };
  }
  return result;
}

/**
 * The server's ownership-claim headers (`ImportPlanner.IsOwnershipHeader`): such a column can only be marked Do not import. Mirrored here
 * only to offer that one choice; the server refuses any other mapping with IMPORT_OWNER_CLAIM_MAPPING_REFUSED.
 */
const OWNERSHIP_HEADERS = new Set([
  "owner", "ownerid", "owneruser", "owneruserid", "ownerteam", "ownerteamid", "team", "teamid", "share", "shares", "sharedwith", "role", "roles", "classification",
  "organization", "organizationid", "tenant", "tenantid", "createdby", "createdbyuserid",
]);

export function isOwnershipHeader(header: string): boolean {
  const folded = header
    .normalize("NFKC")
    .toLowerCase()
    .replace(/[^\p{L}\p{N}]/gu, "");
  return OWNERSHIP_HEADERS.has(folded);
}

/** A loose comparison for suggestions only (never applied automatically). */
function fold(text: string): string {
  return text
    .normalize("NFKC")
    .toLowerCase()
    .replace(/[^\p{L}\p{N}]/gu, "");
}

export interface MappableField {
  fieldKey: string;
  label: string;
}

/** A suggested target field for a header: the field whose key or label equals the header after folding. Shown, never applied. */
export function suggestField(header: string, fields: readonly MappableField[]): MappableField | null {
  const wanted = fold(header);
  if (!wanted || isOwnershipHeader(header)) return null;
  return fields.find((field) => fold(field.fieldKey) === wanted) ?? fields.find((field) => fold(field.label) === wanted) ?? null;
}

export type JsonKeysResult = { ok: true; unknownKeys: string[] } | { ok: false; reason: "too-large" | "malformed" };

/**
 * The value and group keys of the root records of an `enterpriseforms.import.records.v1` file that are not field keys of the target form.
 * Each must be marked Do not import (the dry run refuses an unmarked one with MAPPING_INCOMPLETE). Keys of child records are listed by hand.
 */
export async function discoverJsonKeys(file: Blob, fieldKeys: ReadonlySet<string>, groupKeys: ReadonlySet<string>): Promise<JsonKeysResult> {
  if (file.size > JSON_DISCOVERY_BYTES) {
    return { ok: false, reason: "too-large" };
  }
  let parsed: unknown;
  try {
    const text = await readText(file);
    parsed = JSON.parse(text.startsWith("\uFEFF") ? text.slice(1) : text);
  } catch {
    return { ok: false, reason: "malformed" };
  }
  const records = typeof parsed === "object" && parsed !== null ? (parsed as { records?: unknown }).records : undefined;
  if (!Array.isArray(records)) {
    return { ok: false, reason: "malformed" };
  }
  const unknown = new Set<string>();
  for (const record of records) {
    if (typeof record !== "object" || record === null) continue;
    const values = (record as { values?: unknown }).values;
    if (typeof values === "object" && values !== null) {
      for (const key of Object.keys(values)) {
        if (!fieldKeys.has(key.normalize("NFC"))) unknown.add(key);
      }
    }
    const groups = (record as { groups?: unknown }).groups;
    if (typeof groups === "object" && groups !== null) {
      for (const [groupKey, entries] of Object.entries(groups)) {
        if (!groupKeys.has(groupKey.normalize("NFC"))) {
          unknown.add(groupKey);
          continue;
        }
        if (!Array.isArray(entries)) continue;
        for (const entry of entries) {
          if (typeof entry !== "object" || entry === null) continue;
          for (const key of Object.keys(entry)) {
            if (!fieldKeys.has(key.normalize("NFC"))) unknown.add(key);
          }
        }
      }
    }
  }
  return { ok: true, unknownKeys: [...unknown].sort() };
}

/** Keys typed by hand (one per line or separated by commas), trimmed and without duplicates. */
export function parseKeyList(text: string): string[] {
  return [...new Set(text.split(/[\n,]/).map((key) => key.trim()).filter((key) => key.length > 0))];
}
