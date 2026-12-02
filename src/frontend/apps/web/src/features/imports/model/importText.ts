import { presentError } from "@enterpriseforms/app-runtime";
import { getActiveFormatter } from "@enterpriseforms/ui";
import { lookup, t } from "../i18n";
import { formatBytesShort } from "./units";

/**
 * Phase C13 copy (WP-0 §3.2, §3.6, §3.12), from the feature catalog (Phase C14 §3.1). Every refusal is shown as text (never colour
 * alone) and never names a value, a source header or a file name the server did not return: the server's codes are mapped to fixed
 * sentences of the catalog (`imports.stop.<code>`, `imports.error.<code>`, `imports.issue.<code>`), never to the server's English detail.
 * Every function returns text in the interface language rendered when it is called.
 */

/** Source limits named in the copy (WP-0 §3.3): CSV and JSON 100 MiB, archives 2 GiB, at most 2 000 records. */
const FILE_LIMIT_BYTES = 100 * 1024 * 1024;
const ARCHIVE_LIMIT_BYTES = 2 * 1024 * 1024 * 1024;
const RECORD_LIMIT = 2000;
/** At most three imports in progress per person (IMPORT_LIMIT_REACHED). */
const IMPORT_LIMIT = 3;
/** Reports and the stored file are kept this many days after the end (WP-0 §3.12). */
const RETENTION_DAYS = 7;

/** The size and record limits as message parameters, formatted in the rendered language. */
export function importLimitParams(): { fileLimit: string; archiveLimit: string; recordLimit: string } {
  return { fileLimit: formatBytesShort(FILE_LIMIT_BYTES), archiveLimit: formatBytesShort(ARCHIVE_LIMIT_BYTES), recordLimit: getActiveFormatter().number(RECORD_LIMIT) };
}

/** OD-C13-1 A (AC-C13-19): shown on PG-076 and on every import card. */
export function importPauseStatement(): string {
  return t("imports.pause.statement");
}

export function importStateLabel(state: string): string {
  return lookup(`imports.state.${state}`) ?? state;
}

export function importStateTone(state: string): "info" | "success" | "warning" | "danger" | "neutral" {
  switch (state) {
    case "Completed":
      return "success";
    case "PartiallyCompleted":
    case "ReviewRequired":
    case "ScanPending":
    case "Paused":
    case "Stale":
      return "warning";
    case "Failed":
    case "Quarantined":
      return "danger";
    case "Cancelled":
      return "neutral";
    default:
      return "info";
  }
}

export function importFormatLabel(format: string | null | undefined): string {
  return (format && lookup(`imports.format.${format}`)) || t("imports.format.unknown");
}

/** The title of an import ("CSV import"); "Import" while the source format is not known yet (never "Import import"). */
export function importTitle(format: string | null | undefined): string {
  return (format && lookup(`imports.title.${format}`)) || t("imports.title.unknown");
}

/** The name of a report kind (`DryRun`, `Execution`); the kind code itself for a kind this version does not know. */
export function importReportLabel(kind: string): string {
  return lookup(`imports.report.${kind}`) ?? kind;
}

/** The steps of PG-076 (§3.2), derived from the server's state only. */
export type ImportStep = "source" | "mapping" | "review" | "run" | "done";

export function importStep(state: string): ImportStep {
  switch (state) {
    case "Created":
      return "source";
    case "Uploaded":
    case "ScanPending":
      return "mapping";
    case "Validated":
    case "ReviewRequired":
      return "review";
    case "Approved":
    case "Processing":
    case "Paused":
      return "run";
    default:
      return "done";
  }
}

/** The catalog sentence of a code: the step refusal (`imports.error.<code>`) first, then why a job stopped (`imports.stop.<code>`). */
function codeSentence(code: string | null | undefined): string | undefined {
  if (!code) return undefined;
  const params = { ...importLimitParams(), count: IMPORT_LIMIT };
  return lookup(`imports.error.${code}`, params) ?? lookup(`imports.stop.${code}`, params);
}

/** Why a job ended or stopped (`lastErrorCode`, `stateReasonCode`). */
export function importStopText(code: string | null | undefined): string {
  return (code ? lookup(`imports.stop.${code}`, importLimitParams()) : undefined) ?? t("imports.stop.fallback");
}

/**
 * When the reports and the stored file of an ended import are deleted (WP-0 §3.12): 7 days after the end, or at once for an import that
 * ended because its approval expired (final AI review F4).
 */
export function importRetentionText(job: { stateReasonCode?: string | null; lastErrorCode?: string | null }): string {
  return job.stateReasonCode === "IMPORT_EXPIRED" || job.lastErrorCode === "IMPORT_EXPIRED" ? t("imports.retention.expired") : t("imports.retention.later", { count: RETENTION_DAYS });
}

/**
 * Title and sentence for an import refusal. The title is the shared presentation of the code; the sentence is the shared localized
 * reason sentence when the server sent a catalogued reason, else the import catalog's for the code, else a general sentence (with the
 * correlation reference when there is one). The server's English `detail` is never shown.
 */
export function importErrorMessage(error: unknown): { code: string; title: string; detail: string } {
  const presented = presentError(error);
  const detail = presented.reasonText ?? codeSentence(presented.code) ?? (presented.correlationId ? t("imports.error.genericReference", { reference: presented.correlationId }) : t("imports.error.generic"));
  return { code: presented.code, title: presented.title, detail };
}

/** The sentence for one code (a transfer failure, for example); a general sentence for codes without one. */
export function importCodeText(code: string | null | undefined): string {
  return codeSentence(code) ?? t("imports.error.unexpected");
}

/** Why this tab stopped advancing a still-open import (`stopped` phase). */
export function importRunnerStopText(code: string | null | undefined): string {
  return codeSentence(code) ?? t("imports.error.runnerStopped");
}

/** Row issue codes (§3.5, §3.7; codes only, never values). A code this version does not know is shown as the code. */
export function importIssueText(code: string): string {
  return lookup(`imports.issue.${code}`) ?? code;
}

export function importOutcomeLabel(outcome: string): string {
  return lookup(`imports.rowOutcome.${outcome}`) ?? outcome;
}

/** The label of a collision kind (possible duplicates). */
export function importCollisionText(kind: string): string {
  return lookup(`imports.collision.${kind}`) ?? kind;
}
