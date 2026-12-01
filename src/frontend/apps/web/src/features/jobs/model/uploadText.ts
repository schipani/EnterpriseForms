import { lookup, t } from "../i18n";

/**
 * PG-026 upload cards (review finding 6): the server's upload session state and failure reason as plain sentences. A failure reason can
 * carry internal detail after its code (for example `PROCESSING_ERROR:<message>`), so only the code is ever looked at and the detail is
 * never shown. Text comes from the jobs catalog in the rendered interface language (Phase C14).
 */

export function uploadSessionStateText(state: string): string {
  return lookup(`jobs.sessionState.${state}`) ?? t("jobs.sessionState.unknown");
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

/** The sentence for an upload failure code (a server failure reason, an upload manager error code or a terminal session state). */
export function uploadFailureText(reasonCode: string): string {
  const code = reasonCode.split(":", 1)[0] ?? reasonCode;
  return lookup(`jobs.uploadFailure.${code}`) ?? t("jobs.uploadFailure.unknown");
}

/** The upload manager's phase of an upload in this tab, with the server's processing stage while it is processed. */
export function uploadPhaseText(phase: string, processingStage: string | null): string {
  if (phase === "Processing") {
    return t("jobs.phase.processingStage", { stage: lookup(`jobs.processingStage.${processingStage ?? "queued"}`) ?? t("jobs.processingStage.unknown") });
  }
  return lookup(`jobs.phase.${phase}`) ?? t("jobs.phase.unknown");
}
