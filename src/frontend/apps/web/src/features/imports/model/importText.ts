import { presentError } from "@enterpriseforms/app-runtime";

/**
 * Phase C13 copy (WP-0 §3.2, §3.6, §3.12). Every refusal is shown as text (never colour alone) and never names a value, a source header or a
 * file name the server did not return: the server's codes are mapped to fixed sentences here.
 */

/** OD-C13-1 A (AC-C13-19): shown on PG-076 and on every import card. */
export const IMPORT_PAUSE_STATEMENT =
  "Processing runs only while EnterpriseForms is open in a tab of the session that approved the import. It pauses when every tab is closed and resumes from the last committed record.";

/**
 * Owner decision 2026-11-29 (item 2): the PG-076 form list is filtered on record creation only (no API exposes the import permission per form),
 * so its copy must say so and must not imply that being able to create records authorizes importing them. The server and the Authority refuse a
 * form without the import permission at every step (IMPORT_PERMISSION_REQUIRED).
 */
/**
 * WP-0 §3.14 (late outcome reconciliation): an approved import that ended while the authorization service could not be read has provisional
 * counts (`outcomesProvisional`); shown with the counts on PG-076 and on the PG-026 card until the sweeper corrects them from the evidence.
 */
export const IMPORT_OUTCOMES_PROVISIONAL =
  "The import ended while the authorization service could not be reached, so these counts and the report are provisional: a record imported just before the end may still show as not started. They are corrected automatically from the authorization service's records once it is available again.";

/**
 * Third AI review minor 4 (WP-0 §3.14): provisional counts whose correction stopped because the authorization service's records for this import
 * failed a security verification (`outcomesCorrectionStopped`; a security incident was recorded). Not an outage: they are not corrected
 * automatically, so the outage sentence above would be wrong.
 */
export const IMPORT_OUTCOMES_CORRECTION_STOPPED =
  "These counts and the report are provisional and will not be corrected automatically: the authorization service's records for this import failed a security verification, and a security incident was recorded. A record imported just before the end may still show as not started. Ask a security administrator before importing these rows again.";

export const IMPORT_FORM_LIST_HELP =
  "This list shows the forms you can create records in. Importing also requires the import permission on the form, which a security administrator grants: being able to create records does not by itself allow importing them. The import permission is checked when you start and at every later step. Records are created in the form's current published version.";

export const IMPORT_FORM_LIST_EMPTY =
  "The list shows only published forms you can create records in, and there are none. Importing also requires the import permission on the form, which a security administrator grants.";

export const IMPORT_STATE_LABELS: Record<string, string> = {
  Created: "Waiting for the file",
  Uploaded: "Ready to map",
  ScanPending: "Waiting for the malware scanner",
  Validated: "Dry run complete",
  ReviewRequired: "Review required",
  Approved: "Approved",
  Processing: "Importing",
  Paused: "Paused",
  Completed: "Completed",
  PartiallyCompleted: "Partially completed",
  Failed: "Failed",
  Cancelled: "Cancelled",
  Quarantined: "Stopped for an integrity check",
  Stale: "Form changed",
};

export function importStateLabel(state: string): string {
  return IMPORT_STATE_LABELS[state] ?? state;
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
  switch (format) {
    case "Csv":
      return "CSV";
    case "Json":
      return "JSON records";
    case "JsonArchive":
      return "EnterpriseForms archive";
    default:
      return "Import";
  }
}

/** The title of an import ("CSV import"); "Import" while the source format is not known yet (never "Import import"). */
export function importTitle(format: string | null | undefined): string {
  const label = importFormatLabel(format);
  return label === "Import" ? "Import" : `${label} import`;
}

export const IMPORT_REPORT_LABELS: Record<string, string> = {
  DryRun: "Dry-run report (CSV)",
  Execution: "Import report (CSV)",
};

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

/** Why a job ended or stopped (`lastErrorCode`, `stateReasonCode`). */
const STOP_TEXT: Record<string, string> = {
  IMPORT_EXPIRED: "The approval expired before the import finished, so it ended. Records already committed stay committed; start a new import for the rest.",
  CANCELLED: "You cancelled the import. Records already committed stay committed; nothing was rolled back.",
  IMPORT_FORM_VERSION_CHANGED: "The form was published again after the import was approved, so it stopped. Start a new import to run a new dry run against the current version.",
  IMPORT_AUTHORIZATION_REVOKED: "The import's approval was withdrawn, so it stopped. Records already committed stay committed.",
  IMPORT_PERMISSION_REQUIRED: "You no longer have permission to import into this form or to create its records, so the import stopped.",
  IMPORT_OWNER_NOT_AVAILABLE: "The chosen owner is no longer available (for example, you left the team), so the import stopped.",
  INTEGRITY_VERIFICATION_FAILED: "The import failed a security or integrity verification and stopped. Nothing further was created; the incident was recorded for security administrators.",
  IMPORT_DIGEST_MISMATCH: "The import no longer matches what was approved, so it stopped before creating anything further. The incident was recorded.",
  IMPORT_AUTHORIZATION_REPOINTED: "The import's approval did not match this job, so it stopped. The incident was recorded.",
  IMPORT_PARTS_TAMPERED: "The stored source failed verification, so the import stopped. The incident was recorded.",
  IMPORT_PART_MISSING: "Part of the stored source is missing, so the import stopped. The incident was recorded.",
  IMPORT_SEED_TAMPERED: "The import's sealed data failed verification, so it stopped. The incident was recorded.",
  IMPORT_LAYOUT_TAMPERED: "The form's published layout no longer matches what was approved, so the import stopped. The incident was recorded.",
  IMPORT_DUPLICATE_MAC_KEY_TAMPERED: "The organization's duplicate-detection key failed verification, so the import stopped. The incident was recorded.",
  IMPORT_CREATION_FINGERPRINT_MISMATCH: "A record of the import no longer matches what was approved, so the import stopped. The incident was recorded.",
  IMPORT_PARENT_MISSING: "A record this import created can no longer be found, so the import stopped. The incident was recorded.",
  IMPORT_DOCUMENT_EVIDENCE_MISMATCH: "A document of the import did not match the authorization service's evidence, so the import stopped. The incident was recorded.",
  IMPORT_SOURCE_MALFORMED: "The file is not a valid CSV, JSON records or EnterpriseForms archive file, so it was refused.",
  IMPORT_FORMAT_UNSUPPORTED: "This file format cannot be imported. Use CSV, the EnterpriseForms JSON records format, or an EnterpriseForms archive.",
  IMPORT_CSV_SHAPE_UNSUPPORTED: "A CSV file can hold top-level fields only: no repeating sections, related records or documents.",
  IMPORT_LIMIT_EXCEEDED: "The file is larger than an import allows (CSV and JSON 100 MiB, archives 2 GiB, at most 2,000 records).",
  IMPORT_SOURCE_REJECTED: "The file did not pass the malware scan, so it was refused.",
  IMPORT_ARCHIVE_INVALID: "The archive is not a valid EnterpriseForms export, so it was refused.",
  IMPORT_ARCHIVE_SIGNATURE_INVALID: "The archive's signature could not be verified, so it was refused. A valid signature would not grant anything by itself.",
  IMPORT_ARCHIVE_ORGANIZATION_MISMATCH: "The archive was exported from another organization. Only archives of this organization can be imported.",
  IMPORT_ARCHIVE_REQUESTER_MISMATCH: "Only the person who exported this archive can import it.",
  IMPORT_IDENTIFIER_SPOOFED: "A key in the file looks like a field of the form but is not exactly the same, so the file was refused.",
  IMPORT_NOTHING_TO_IMPORT: "No record of the file can be imported.",
  IMPORT_TREE_TOO_DEEP: "Related records are nested too deeply.",
};

export function importStopText(code: string | null | undefined): string {
  return (code && STOP_TEXT[code]) || "The import stopped.";
}

/** Refusals of the PG-076 steps and the card actions (WP-0 §5). */
const ERROR_TEXT: Record<string, string> = {
  ...STOP_TEXT,
  IMPORT_PERMISSION_REQUIRED: "You need import permission on this form (granted by a security administrator) and permission to create its records. Being able to create records does not by itself allow importing them.",
  IMPORT_LIMIT_REACHED: "You already have 3 imports in progress. Wait for one to finish, or cancel one on My jobs.",
  IMPORT_NOT_FOUND: "This import does not exist or is not yours.",
  IMPORT_CANCEL_REFUSED: "Nothing was cancelled: the import's approval can no longer be withdrawn from this sign-in. It expires by itself, and records already committed stay committed.",
  IMPORT_STATE_INVALID: "The import has moved on since this page read it. It has been refreshed.",
  IMPORT_SOURCE_INCOMPLETE: "Not every part of the file arrived. Send the file again; parts already received are not sent twice.",
  IMPORT_CHUNK_INVALID: "A part of the file could not be sent. Send the file again.",
  IMPORT_MAPPING_REQUIRED: "Save the mapping before the dry run.",
  IMPORT_MAPPING_INVALID: "The mapping is not valid: each column is mapped once, each field at most once, and only top-level fields of the current version can receive CSV values.",
  MAPPING_INCOMPLETE: "Every source column or key that holds data must be mapped to a field or marked Do not import. Nothing is left out silently.",
  IMPORT_OWNER_CLAIM_MAPPING_REFUSED: "Owner, team, share, role and identifier columns can only be marked Do not import. Ownership is the one you choose below.",
  IMPORT_DUPLICATES_UNRESOLVED: "Choose what to do with every possible duplicate before approving.",
  IMPORT_DRY_RUN_STALE: "The dry run no longer matches the file, the mapping or the form. Run the dry run again.",
  IMPORT_SCAN_PENDING: "The malware scanner is unavailable right now. The file is kept; run the dry run again in a moment.",
  IMPORT_NOT_CANCELLABLE: "The import has already ended.",
  IMPORT_REPORT_NOT_READY: "The report is not ready yet.",
  IMPORT_RESUME_REQUIRED: "This import was approved in another session. Use Resume here to continue it in this one.",
  IMPORT_SESSION_INVALID: "This import's approval belongs to another session. Use Resume here to continue it in this one.",
  IMPORT_STEP_IN_PROGRESS: "Another tab or device is importing right now. It continues there; this page shows its progress.",
  IMPORT_STEP_CONFLICT: "The import moved on while this step ran. It has been read again and continues.",
  IMPORT_BUSY: "Another import you submitted is still being set up. Wait a moment and try again.",
  IMPORT_SELF_GRANT_REFUSED: "You cannot grant import permission to yourself. Another security administrator must grant it.",
  IMPORT_SOURCE_EMPTY: "The file is empty.",
  AUTHORITY_UNAVAILABLE: "The authorization service is unavailable right now. Try again in a moment.",
  STORAGE_UNAVAILABLE: "Encrypted storage is unavailable right now. Try again in a moment; parts already received are kept.",
  ENCRYPTION_UNAVAILABLE: "The encryption service is unavailable right now. Try again in a moment; parts already received are kept.",
  STEP_UP_REQUIRED: "Confirm with the step-up to continue.",
  PB08_STEP_UP_NOT_AVAILABLE: "A fresh passkey confirmation is required, and it is not available in this environment yet.",
  PRECONDITION_FAILED: "The import changed since this page read it. It has been refreshed; try again.",
  IDEMPOTENCY_KEY_REUSED: "This submission was already sent with different details. Submit again.",
};

/**
 * When the reports and the stored file of an ended import are deleted (WP-0 §3.12): 7 days after the end, or at once for an import that
 * ended because its approval expired (final AI review F4).
 */
export function importRetentionText(job: { stateReasonCode?: string | null; lastErrorCode?: string | null }): string {
  return job.stateReasonCode === "IMPORT_EXPIRED" || job.lastErrorCode === "IMPORT_EXPIRED"
    ? "Reports and the stored file were deleted when the import's approval expired."
    : "Reports and the stored file are deleted 7 days after the import ended.";
}

/** Title and sentence for an import refusal; codes without an import sentence fall back to the shared presentation. */
export function importErrorMessage(error: unknown): { code: string; title: string; detail: string } {
  const presented = presentError(error);
  const detail = ERROR_TEXT[presented.code];
  return { code: presented.code, title: presented.title, detail: detail ?? presented.detail };
}

/** The sentence for one code (a transfer failure, for example); a general sentence for codes without one. */
export function importCodeText(code: string | null | undefined): string {
  return (code && ERROR_TEXT[code]) || "Something went wrong. Try again in a moment.";
}

/** Why this tab stopped advancing a still-open import (`stopped` phase). */
export function importRunnerStopText(code: string | null | undefined): string {
  const known = code ? ERROR_TEXT[code] : undefined;
  return known ?? "This tab stopped importing after an unexpected answer. Continue here to try again.";
}

/** Row issue codes (§3.5, §3.7; codes only, never values). */
const ISSUE_TEXT: Record<string, string> = {
  FIELD_NOT_IN_TARGET_VERSION: "A value is for a field that is not in the current version of the form",
  AMBIGUOUS_RELATIONSHIP: "The related record cannot be placed under one parent",
  PARENT_NOT_IMPORTED: "Its parent record is not imported",
  IMPORT_OWNER_CLAIM_IGNORED: "An owner, team, share or role claim in the file was ignored",
  PartialSource: "The archive held only part of this record; nothing missing was invented",
  EXCLUDED_BY_MAPPING: "Values marked Do not import were left out",
  DUPLICATE_EXCLUDED: "Left out as a duplicate, as you chose",
  IMPORT_DUPLICATE_DETECTED: "Not imported: another import already imported a record with this source key",
  IMPORT_DUPLICATE_IN_ACTIVE_IMPORT: "Not imported: another import that has not finished, or whose results are not yet confirmed, has this source key and may import, or may already have imported, its record. Re-import these rows once the other import has finished and its results are confirmed",
  IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT: "Not imported: another import has this source key, and its results could not be verified, so they will not be confirmed automatically. Ask a security administrator to resolve it before importing these rows again",
  FORM_NOT_IMPORTABLE: "Its form cannot be imported into",
  FIELD_NOT_IMPORTABLE: "A field cannot receive imported values",
  DOCUMENT_NOT_PERMITTED: "A document is not allowed in this field",
  FILE_TOO_LARGE: "A document is larger than the field allows",
  CONTENT_TYPE_NOT_ALLOWED: "A document type is not allowed in this field",
  FILE_COUNT_EXCEEDED: "More documents than the field allows",
  IMPORT_TREE_TOO_DEEP: "Related records are nested too deeply",
  IMPORT_VALUE_INVALID: "A value is not valid for its field",
  IMPORT_VALUE_AMBIGUOUS: "A date or number can be read more than one way, so it was refused",
  ORGANIZATION_OPTION_DISABLED: "An option is no longer available",
  DEPENDENT_OPTION_INVALID: "An option does not belong to the option chosen in the field it depends on",
  FIELD_HIDDEN_BY_RULE: "A value is for a field that a rule hides",
  FIELD_READ_ONLY: "A value is for a read-only field",
  GROUP_ADD_NOT_ALLOWED: "A repeating section does not allow these entries",
  GROUP_OCCURRENCE_COUNT: "A repeating section has too few or too many entries",
  RECORD_TOO_LARGE: "The record is larger than a record allows",
  VALIDATION_FAILED: "A value fails the form's validation (for example a required field with no value)",
  INVALID_REQUEST: "The record is not valid for this form",
};

export function importIssueText(code: string): string {
  return ISSUE_TEXT[code] ?? code;
}

export const IMPORT_OUTCOME_LABELS: Record<string, string> = {
  Valid: "Ready to import",
  Invalid: "Will not be imported",
  Excluded: "Left out",
  Committed: "Imported",
  RegisteredNotCommitted: "Registered, content not committed",
  NotStarted: "Not started",
  DataError: "Data error",
  ChangedOutsideImport: "Changed outside the import",
};

export function importOutcomeLabel(outcome: string): string {
  return IMPORT_OUTCOME_LABELS[outcome] ?? outcome;
}
