/**
 * `/app/imports/new?form=<id>&job=<id>` (PG-076). `job` reopens one of the importer's own imports at its current step (the server answers
 * 404 for anyone else's); `form` preselects a target form. Both are opaque identifiers, never source data; anything else is ignored.
 */
export type ImportCenterSearch = { form?: string; job?: string };

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function parseImportCenterSearch(search: Record<string, unknown>): ImportCenterSearch {
  const result: ImportCenterSearch = {};
  if (typeof search["form"] === "string" && UUID.test(search["form"])) result.form = search["form"];
  if (typeof search["job"] === "string" && UUID.test(search["job"])) result.job = search["job"];
  return result;
}
