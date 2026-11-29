/**
 * PG-026 upload cards (review finding 6): the server's upload session state and failure reason as plain sentences. A failure reason can
 * carry internal detail after its code (for example `PROCESSING_ERROR:<message>`), so only the code is ever looked at and the detail is
 * never shown.
 */
const SESSION_STATE_TEXT: Record<string, string> = {
  Open: "Waiting for the rest of the file",
  Completed: "Received, waiting to be checked",
  Processing: "Being scanned and encrypted",
  Processed: "Checked, being added to the record",
  Committed: "Added to the record",
  Rejected: "Rejected",
  Failed: "Failed",
  Cancelled: "Cancelled",
  Expired: "Expired",
};

export function uploadSessionStateText(state: string): string {
  return SESSION_STATE_TEXT[state] ?? "In progress";
}

export function uploadSessionStateTone(state: string): "info" | "success" | "warning" | "danger" | "neutral" {
  switch (state) {
    case "Committed":
      return "success";
    case "Rejected":
    case "Failed":
      return "danger";
    case "Cancelled":
    case "Expired":
      return "neutral";
    default:
      return "info";
  }
}

const FAILURE_TEXT: Record<string, string> = {
  SESSION_EXPIRED: "The upload was not finished in time and expired. Upload the file again.",
  MALWARE_DETECTED: "The malware scanner rejected the file. It was not added to the record.",
  SCAN_ERROR: "The file could not be scanned, so it was not added to the record. Upload it again later.",
  PROCESSING_ERROR: "The file could not be processed, so it was not added to the record. Upload it again later.",
};

export function uploadFailureText(reasonCode: string): string {
  const code = reasonCode.split(":", 1)[0] ?? reasonCode;
  return FAILURE_TEXT[code] ?? "The upload could not be completed. Upload the file again.";
}
