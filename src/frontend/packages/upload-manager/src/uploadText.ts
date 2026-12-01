import { errorText } from "@enterpriseforms/i18n";

/**
 * Phase C14 (§3.3, OD-C14-12 B): the upload manager's failure kinds are stable codes; their text comes from the shared error
 * catalog in the rendered interface language. A server failure reason can carry internal detail after its code (for example
 * `PROCESSING_ERROR:<message>`), so only the code is ever looked at; server text is never shown.
 */
export const UPLOAD_ERROR_KINDS = ["UPLOAD_FAILED", "FORM_CHANGED", "SESSION_EXPIRED", "MALWARE_DETECTED", "SCAN_ERROR", "PROCESSING_ERROR", "DOCUMENT_REJECTED", "CHUNK_REJECTED", "SCAN_PENDING", "Expired", "Failed", "Cancelled"] as const;
export type UploadErrorKind = (typeof UPLOAD_ERROR_KINDS)[number];

/** Server codes the upload manager reports under one of its own kinds. */
const KIND_OF_CODE: Readonly<Record<string, UploadErrorKind>> = {
  EDIT_LAYOUT_CHANGED: "FORM_CHANGED",
  UPLOAD_SESSION_EXPIRED: "SESSION_EXPIRED",
  IMPORT_CHUNK_INVALID: "CHUNK_REJECTED",
  UPLOAD_INCOMPLETE: "CHUNK_REJECTED",
};

/**
 * The sentence for an upload failure: its own kind, else the server code's title, else the generic upload failure. With a
 * scanner verdict (a code such as `Infected`), the verdict follows as its own sentence.
 */
export function uploadFailureText(errorCode: string | null | undefined, scanVerdict?: string | null): string {
  const code = (errorCode ?? "UPLOAD_FAILED").split(":", 1)[0] || "UPLOAD_FAILED";
  const kind = KIND_OF_CODE[code] ?? code;
  const text =
    errorText.lookup(`errors.upload.${kind}`) ?? errorText.lookup(`errors.code.${code}`) ?? errorText.t("errors.upload.UPLOAD_FAILED");
  return scanVerdict ? `${text} ${errorText.t("errors.upload.SCANNER_VERDICT", { verdict: scanVerdict })}` : text;
}
