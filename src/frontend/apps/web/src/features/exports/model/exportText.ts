import { presentError } from "@enterpriseforms/app-runtime";

/**
 * Phase C12 copy (WP-0 §3.2, §3.6, §5). Every refusal is shown as text (never colour alone) and never names a record, field or value
 * the person cannot see: the server's codes are mapped to fixed sentences here.
 */

export const EXPORT_STATE_LABELS: Record<string, string> = {
  Admitted: "Starting",
  Generating: "Generating",
  Publishing: "Verifying and publishing",
  Ready: "Ready to download",
  Cancelled: "Cancelled",
  Failed: "Failed",
  Invalidated: "No longer available",
  Expired: "Expired",
};

export function exportStateLabel(state: string): string {
  return EXPORT_STATE_LABELS[state] ?? state;
}

export function exportStateTone(state: string): "info" | "success" | "warning" | "danger" | "neutral" {
  switch (state) {
    case "Ready":
      return "success";
    case "Failed":
    case "Invalidated":
      return "danger";
    case "Cancelled":
    case "Expired":
      return "neutral";
    default:
      return "info";
  }
}

export function exportFormatLabel(format: string): string {
  return format === "Csv" ? "CSV (lossy)" : format === "JsonArchive" ? "JSON archive" : format;
}

/** Failure codes of a Failed job (`lastErrorCode`). */
const FAILURE_TEXT: Record<string, string> = {
  AUTHORITY_UNAVAILABLE: "The authorization service was unavailable. You can retry the export.",
  AUTHORITY_NOT_READY: "Access was being updated. You can retry the export.",
  AUTHORIZATION_STATE_CHANGED: "Access changed while the export was running. You can retry the export.",
  STORAGE_UNAVAILABLE: "Encrypted storage was unavailable. You can retry the export.",
  ENCRYPTION_UNAVAILABLE: "The encryption service was unavailable. You can retry the export.",
  EXPORT_MANIFEST_SEAL_UNAVAILABLE: "The export could not be signed because the signing service is unavailable in this environment. You can retry the export later.",
  INTEGRITY_VERIFICATION_FAILED: "A record in the export failed integrity verification, so nothing was exported. The incident was recorded for security administrators.",
  EXPORT_SCOPE_TOO_LARGE: "The export grew beyond the size limits (1,000 documents or 2 GiB). Export fewer records or leave documents out.",
  FIELD_NOT_EXPORTABLE: "A field you can read has no current classification, so \"All readable fields\" cannot be exported. Start a new export and choose the fields explicitly.",
  SUBMISSION_INCOMPLETE: "The export was never fully submitted. Start a new export.",
  EXPORT_NOT_RETRYABLE: "The export failed after repeated temporary problems.",
};

export function exportFailureText(code: string | null | undefined): string {
  if (!code) {
    return "The export failed.";
  }
  return FAILURE_TEXT[code] ?? "The export failed.";
}

/** Reasons of an Invalidated job (`invalidationReasonCode`). */
const INVALIDATION_TEXT: Record<string, string> = {
  AUTHORIZATION_CHANGED: "Your access to an included record changed, or export permission was removed, so the export was withdrawn.",
  CONTENT_CHANGED: "An included record or document changed after it was exported, so the export was withdrawn. Start a new export to get the current content.",
  SCOPE_CHANGED: "The set of records you can export changed, so the export was withdrawn. Start a new export.",
  RECORD_SET_MISMATCH: "The export's record list did not match the authorization service's, so the export was withdrawn and the incident was recorded.",
  ARTIFACT_TAMPERED: "The stored export failed verification, so it was withdrawn and the incident was recorded.",
  MANIFEST_REJECTED: "The authorization service could not confirm the export's contents, so it was withdrawn and the incident was recorded.",
  PUBLICATION_CONFLICT: "The export could not be published consistently, so it was withdrawn.",
};

export function exportInvalidationText(code: string | null | undefined): string {
  return (code && INVALIDATION_TEXT[code]) || "The export was withdrawn because access, scope or content changed.";
}

/** Refusals of preview, submission, download, cancel and retry (WP-0 §5). */
const ERROR_TEXT: Record<string, string> = {
  EXPORT_SCOPE_NOT_AVAILABLE: "One or more of the selected records are not available to you. Nothing was exported. Check the selection and try again.",
  EXPORT_PERMISSION_REQUIRED: "You need export permission on every form in this selection, including the forms of related records. A security administrator can grant it. Being able to read records does not by itself allow exporting them.",
  EXPORT_SCOPE_TOO_LARGE: "This selection is larger than an export allows (at most 500 records, 1,000 documents and 2 GiB). Select fewer records or leave documents out.",
  EXPORT_FORMAT_NOT_AVAILABLE: "CSV exports one form only, without documents or related records. Choose JSON archive, or select records of a single form.",
  EXPORT_INTENT_NOT_AVAILABLE: "Only exports of what you can currently read are available.",
  EXPORT_LIMIT_REACHED: "You already have 3 exports in progress. Wait for one to finish, or cancel one on My jobs.",
  EXPORT_NOT_FOUND: "This export does not exist or is not yours.",
  EXPORT_NOT_READY: "The export is not ready to download yet.",
  EXPORT_INVALIDATED: "The export is no longer available because access, scope or content changed. Start a new export.",
  EXPORT_EXPIRED: "The export has expired. Start a new export.",
  EXPORT_DOWNLOAD_AUTHORIZATION_INVALID: "The download confirmation was already used, expired or belongs to another session. Download again to confirm once more.",
  EXPORT_RESUME_REQUIRED: "This export was started in another session. Use Resume here to continue it in this one.",
  EXPORT_NOT_CANCELLABLE: "The export has already ended.",
  EXPORT_NOT_RETRYABLE: "Only an export that failed for a temporary reason, before its deadline, can be retried.",
  EXPORT_SELF_GRANT_REFUSED: "You cannot grant export permission to yourself. Another security administrator must grant it.",
  FIELD_NOT_EXPORTABLE: "A field you can read has no current classification, so \"All readable fields\" cannot be exported. Choose the fields explicitly.",
  EXPORT_FIELD_NOT_EXPORTABLE: "A selected field has no current classification, so it cannot be exported. Choose other fields, or export all readable fields.",
  EXPORT_BUSY: "Another export you submitted is still being set up. Wait a moment and try again.",
  EXPORT_SESSION_INVALID: "Your session ended or changed. Sign in again; the export continues in the session that holds it.",
  EXPORT_STEP_IN_PROGRESS: "Another tab or device is preparing this export right now. It continues there; this page shows its progress.",
  EXPORT_STEP_CONFLICT: "The export moved on while this step ran. It has been read again and continues.",
  EXPORT_SCOPE_CHANGED: "What you can export changed since the export was authorized, so it cannot continue. Start a new export.",
  EXPORT_AUTHORIZATION_REVOKED: "The export's authorization was withdrawn (it was cancelled, withdrawn or expired). Start a new export.",
  EXPORT_PUBLICATION_CONFLICT: "The export could not be published consistently, so it was withdrawn. Start a new export.",
  EXPORT_MANIFEST_REJECTED: "The authorization service could not confirm the export's contents, so it was withdrawn and the incident was recorded.",
  EXPORT_RECORD_SET_MISMATCH: "The export's record list did not match the authorization service's, so it was withdrawn and the incident was recorded.",
  EXPORT_MANIFEST_SEAL_UNAVAILABLE: "The export cannot be signed in this environment, so it cannot be published. Try again later.",
  AUTHORITY_UNAVAILABLE: "The authorization service is unavailable right now. Try again in a moment; a download needs a new confirmation each time.",
  STEP_UP_REQUIRED: "Confirm with the step-up to continue.",
  PB08_STEP_UP_NOT_AVAILABLE: "A fresh passkey confirmation is required, and it is not available in this environment yet.",
  AUTHORIZATION_STATE_CHANGED: "Access changed while this was being checked. Try again.",
  INTEGRITY_VERIFICATION_FAILED: "A record failed integrity verification. The incident was recorded for security administrators.",
  PRECONDITION_FAILED: "The export changed since this page read it. It has been refreshed; try again.",
  IDEMPOTENCY_KEY_REUSED: "This submission was already sent with different details. Submit again.",
  IDEMPOTENCY_KEY_REQUIRED: "The submission could not be sent safely. Submit again.",
};

/**
 * Why the runner stopped preparing a still-open export in this tab (`stopped` phase): the export itself goes on existing and can be
 * continued here with "Continue here". Codes without a sentence of their own get a general one (never the server's detail).
 */
export function exportRunnerStopText(code: string | null | undefined): string {
  const known = code ? ERROR_TEXT[code] : undefined;
  return known ?? "This tab stopped preparing the export after an unexpected answer. Continue here to try again.";
}

/** Title and sentence for an export refusal; codes without an export sentence fall back to the shared presentation. */
export function exportErrorMessage(error: unknown): { code: string; title: string; detail: string } {
  const presented = presentError(error);
  const detail = ERROR_TEXT[presented.code];
  return { code: presented.code, title: presented.title, detail: detail ?? presented.detail };
}

export const CLASSIFICATION_LABELS: Record<string, string> = {
  Public: "Public",
  Internal: "Internal",
  Confidential: "Confidential",
  Restricted: "Restricted",
};

export function classificationTone(classification: string): "neutral" | "info" | "warning" | "danger" {
  switch (classification) {
    case "Restricted":
      return "danger";
    case "Confidential":
      return "warning";
    case "Internal":
      return "info";
    default:
      return "neutral";
  }
}

export function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  const units = ["KiB", "MiB", "GiB"];
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  return `${value.toFixed(value >= 10 ? 0 : 1)} ${units[unit]}`;
}
