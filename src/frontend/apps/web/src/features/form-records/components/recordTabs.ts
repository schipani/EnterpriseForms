/** Record workspace sections (C-30), addressable by URL so links can open a section directly. */
export const RECORD_TABS = ["details", "related", "documents", "sharing", "activity", "history"] as const;

export type RecordTab = (typeof RECORD_TABS)[number];

export interface RecordTabSearch {
  tab?: RecordTab | undefined;
  /** Set by the editor after a successful save; the record page confirms it once. */
  saved?: boolean | undefined;
  /**
   * Phase C14 (OD-C14-15 B): the form display language chosen on this view. Only a well-formed language tag is kept here; the
   * page accepts it only when the record's authorized projection offers it, else it uses the default display language.
   */
  formLang?: string | undefined;
}

export function parseRecordTabSearch(search: Record<string, unknown>): RecordTabSearch {
  const result: RecordTabSearch = {};
  if (typeof search["tab"] === "string" && (RECORD_TABS as readonly string[]).includes(search["tab"])) {
    result.tab = search["tab"] as RecordTab;
  }
  if (search["saved"] === true || search["saved"] === "true") {
    result.saved = true;
  }
  if (typeof search["formLang"] === "string" && /^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}$/.test(search["formLang"])) {
    result.formLang = search["formLang"];
  }
  return result;
}
