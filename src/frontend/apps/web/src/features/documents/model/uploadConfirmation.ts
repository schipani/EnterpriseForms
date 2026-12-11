import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import type { UploadItem } from "@enterpriseforms/upload-manager";

/**
 * When an upload row may leave the Documents section (owner refinement 10): only after the record projection lists the permanent document
 * with the uploaded version (or a later one) in the verified record content. The upload manager's `Ready` alone is not enough: the
 * projection can lag (for example while the record waits for its archive receipt), and until it lists the document the row stays, saying
 * the document is being added to the record.
 */
export function confirmedInRecord(item: UploadItem, documents: readonly DocumentSummaryResponse[]): boolean {
  if (item.phase !== "Ready" || !item.fileAttachmentId) {
    return false;
  }
  const document = documents.find((candidate) => candidate.fileAttachmentId === item.fileAttachmentId);
  if (!document || !document.inAcceptedManifest || document.attachmentLifecycleState === "Removed") {
    return false;
  }
  return Number(document.currentVersionNumber) >= Number(item.versionNumber ?? 1);
}

/**
 * Whether a finished upload no longer needs its row: confirmed in the record, or its document is listed but was removed since (by this
 * person or someone else). Without the second case a remount would bring back a row waiting forever for a document that is gone.
 */
export function settledInRecord(item: UploadItem, documents: readonly DocumentSummaryResponse[]): boolean {
  if (confirmedInRecord(item, documents)) {
    return true;
  }
  return item.phase === "Ready" && Boolean(item.fileAttachmentId) && documents.some((candidate) => candidate.fileAttachmentId === item.fileAttachmentId && candidate.attachmentLifecycleState === "Removed");
}

/** The delay before the next projection re-read while a finished upload is not listed yet: 1, 2, 4, 8, then every 15 seconds. */
export function confirmationBackoffMs(attempt: number): number {
  return Math.min(15_000, 1_000 * 2 ** Math.max(0, attempt));
}

/** After this many re-reads the row stops waiting quietly and offers to refresh the list. */
export const CONFIRMATION_PATIENT_ATTEMPTS = 8;
