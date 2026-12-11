import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import type { UploadItem } from "@enterpriseforms/upload-manager";
import { describe, expect, it } from "vitest";
import { needsAttention, visibleDocuments } from "./documentList";
import { confirmationBackoffMs, confirmedInRecord, settledInRecord } from "./uploadConfirmation";
import { FIRST_ACK_STALL_MS, MINIMUM_EVIDENCE_MS, STALL_MS, estimateOf, observeTransfer, type TransferTracker } from "./transferEstimate";

const doc = (over: Partial<DocumentSummaryResponse>): DocumentSummaryResponse => ({
  fileAttachmentId: "a",
  fieldDefinitionId: "f",
  originalFileName: "a.pdf",
  currentVersionNumber: 1,
  detectedContentType: "application/pdf",
  plaintextSizeBytes: 10,
  scanVerdict: "Clean",
  attachmentLifecycleState: "Ready",
  uploadedOn: "2026-12-01T10:00:00Z",
  uploadedByUserId: "u",
  inAcceptedManifest: true,
  ...over,
});

const item = (over: Partial<UploadItem>): UploadItem => ({
  clientUploadId: "c",
  uploadSessionId: "s",
  formRecordId: "r",
  fieldDefinitionId: "f",
  replacesFileAttachmentId: null,
  expectedLayoutVersionId: null,
  fileName: "a.pdf",
  sizeBytes: 100_000_000,
  contentType: "application/pdf",
  phase: "Transferring",
  transferredBytes: 0,
  chunkCount: 10,
  receivedChunks: 0,
  processingStage: null,
  scanVerdict: null,
  fileAttachmentId: null,
  versionNumber: null,
  errorCode: null,
  errorDetail: null,
  startedAt: 0,
  updatedAt: 0,
  hasBytes: true,
  requestedDocumentSecurityLevel: null,
  awaitsPin: false,
  ...over,
});

describe("document list", () => {
  const list = [
    doc({ fileAttachmentId: "1", originalFileName: "Zeta.pdf", uploadedOn: "2026-12-01T10:00:00Z", plaintextSizeBytes: 5 }),
    doc({ fileAttachmentId: "2", originalFileName: "alpha 10.pdf", uploadedOn: "2026-12-03T10:00:00Z", plaintextSizeBytes: 50, documentSecurityLevel: "Protected" }),
    doc({ fileAttachmentId: "3", originalFileName: "alpha 9.pdf", uploadedOn: "2026-12-02T10:00:00Z", plaintextSizeBytes: 500, inAcceptedManifest: false }),
  ];
  it("sorts newest, oldest, by name (natural, case-insensitive) and by size", () => {
    expect(visibleDocuments(list, "", "all", "newest", "en").map((d) => d.fileAttachmentId)).toEqual(["2", "3", "1"]);
    expect(visibleDocuments(list, "", "all", "oldest", "en").map((d) => d.fileAttachmentId)).toEqual(["1", "3", "2"]);
    expect(visibleDocuments(list, "", "all", "name", "en").map((d) => d.fileAttachmentId)).toEqual(["3", "2", "1"]);
    expect(visibleDocuments(list, "", "all", "largest", "en").map((d) => d.fileAttachmentId)).toEqual(["3", "2", "1"]);
  });
  it("searches the file name only and filters Protected and needs-attention documents", () => {
    expect(visibleDocuments(list, "ALPHA", "all", "name", "en").map((d) => d.fileAttachmentId)).toEqual(["3", "2"]);
    expect(visibleDocuments(list, "", "protected", "name", "en").map((d) => d.fileAttachmentId)).toEqual(["2"]);
    expect(visibleDocuments(list, "", "attention", "name", "en").map((d) => d.fileAttachmentId)).toEqual(["3"]);
    expect(needsAttention(doc({ scanVerdict: "Infected" }))).toBe(true);
  });
});

describe("upload confirmation", () => {
  it("keeps a Ready upload until the projection lists its document and version in the verified content", () => {
    const ready = item({ phase: "Ready", fileAttachmentId: "a", versionNumber: 2 });
    expect(confirmedInRecord(ready, [])).toBe(false);
    expect(confirmedInRecord(ready, [doc({ currentVersionNumber: 1 })])).toBe(false);
    expect(confirmedInRecord(ready, [doc({ currentVersionNumber: 2, inAcceptedManifest: false })])).toBe(false);
    expect(confirmedInRecord(ready, [doc({ currentVersionNumber: 2 })])).toBe(true);
    expect(confirmedInRecord(ready, [doc({ currentVersionNumber: "3" as unknown as number })])).toBe(true);
    expect(confirmedInRecord(item({ phase: "Committing", fileAttachmentId: "a", versionNumber: 1 }), [doc({})])).toBe(false);
  });
  it("settles a Ready upload whose document was removed since, so its row never waits forever", () => {
    const ready = item({ phase: "Ready", fileAttachmentId: "a", versionNumber: 1 });
    expect(settledInRecord(ready, [doc({ attachmentLifecycleState: "Removed" })])).toBe(true);
    expect(settledInRecord(ready, [doc({})])).toBe(true);
    expect(settledInRecord(ready, [])).toBe(false);
    expect(settledInRecord(item({ phase: "Committing", fileAttachmentId: "a" }), [doc({ attachmentLifecycleState: "Removed" })])).toBe(false);
  });
  it("backs off 1, 2, 4, 8 then 15 seconds", () => {
    expect([0, 1, 2, 3, 4, 9].map(confirmationBackoffMs)).toEqual([1000, 2000, 4000, 8000, 15000, 15000]);
  });
});

describe("transfer estimate", () => {
  const run = (steps: Array<[number, Partial<UploadItem>]>) => {
    let tracker: TransferTracker | undefined;
    for (const [at, over] of steps) {
      tracker = observeTransfer(tracker, item(over), at);
    }
    return tracker;
  };
  it("shows nothing until there are two acknowledgements over enough active time", () => {
    const early = run([[0, { transferredBytes: 0 }], [500, { transferredBytes: 1_000_000 }], [1000, { transferredBytes: 2_000_000 }]]);
    expect(estimateOf(early, item({ transferredBytes: 2_000_000 }), 1000)).toEqual({ kind: "none" });
  });
  it("estimates speed and the time left from acknowledged bytes", () => {
    const steps: Array<[number, Partial<UploadItem>]> = [[0, { transferredBytes: 0 }]];
    for (let second = 1; second <= 5; second += 1) steps.push([second * 1000, { transferredBytes: second * 2_000_000 }]);
    const tracker = run(steps);
    const estimate = estimateOf(tracker, item({ transferredBytes: 10_000_000 }), 5000);
    expect(estimate.kind).toBe("estimate");
    if (estimate.kind === "estimate") {
      expect(estimate.bytesPerSecond).toBeCloseTo(2_000_000, -3);
      expect(estimate.secondsRemaining).toBe(45);
    }
    expect(tracker!.activeMs).toBeGreaterThanOrEqual(MINIMUM_EVIDENCE_MS);
  });
  it("does not count paused time and starts again after a resume or a restart", () => {
    const paused = run([[0, { transferredBytes: 0 }], [1000, { transferredBytes: 1_000_000 }], [2000, { transferredBytes: 2_000_000 }], [3000, { transferredBytes: 3_000_000 }], [4000, { phase: "Paused", transferredBytes: 3_000_000 }]]);
    expect(paused!.samples).toBe(0);
    expect(estimateOf(paused, item({ phase: "Paused", transferredBytes: 3_000_000 }), 60_000)).toEqual({ kind: "none" });
    const resumed = observeTransfer(paused, item({ transferredBytes: 3_000_000 }), 600_000);
    expect(resumed.activeMs).toBe(0);
    const restarted = run([[0, { transferredBytes: 0 }], [1000, { transferredBytes: 5_000_000 }], [2000, { transferredBytes: 1_000_000 }]]);
    expect(restarted!.samples).toBe(0);
  });
  it("reports a stall instead of a stale estimate and never estimates server processing", () => {
    // 1 MB/s with 1 MB chunks: three chunk times (3 s) are shorter than STALL_MS, so STALL_MS applies.
    const tracker = run([[0, { transferredBytes: 0 }], [1000, { transferredBytes: 1_000_000 }], [2000, { transferredBytes: 2_000_000 }], [3000, { transferredBytes: 3_000_000 }]]);
    const chunked = item({ transferredBytes: 3_000_000, sizeBytes: 100_000_000, chunkCount: 100 });
    expect(estimateOf(tracker, chunked, 3000 + STALL_MS - 1).kind).toBe("estimate");
    expect(estimateOf(tracker, chunked, 3000 + STALL_MS + 1)).toEqual({ kind: "stalled" });
    expect(estimateOf(tracker, item({ phase: "Processing", transferredBytes: 100_000_000 }), 3000)).toEqual({ kind: "none" });
  });
  it("does not call a slow link with large chunks stalled", () => {
    // 100 KB/s with 4 MB chunks: a chunk takes about 40 s, so no acknowledgement for 60 s is still within three chunk times.
    const tracker = run([[0, { transferredBytes: 0 }], [40_000, { transferredBytes: 4_000_000 }], [80_000, { transferredBytes: 8_000_000 }]]);
    const slow = item({ transferredBytes: 8_000_000, sizeBytes: 400_000_000, chunkCount: 100 });
    expect(estimateOf(tracker, slow, 140_000).kind).toBe("estimate");
    expect(estimateOf(tracker, slow, 80_000 + 121_000)).toEqual({ kind: "stalled" });
  });
  it("reports a stall before the first acknowledgement only after FIRST_ACK_STALL_MS", () => {
    const started = run([[0, { transferredBytes: 0 }]]);
    expect(estimateOf(started, item({ transferredBytes: 0 }), FIRST_ACK_STALL_MS - 1)).toEqual({ kind: "none" });
    expect(estimateOf(started, item({ transferredBytes: 0 }), FIRST_ACK_STALL_MS + 1)).toEqual({ kind: "stalled" });
  });
  it("merges acknowledgements closer than MINIMUM_SAMPLE_MS, so a burst cannot show an absurd speed", () => {
    const burst = run([[0, { transferredBytes: 0 }], [5, { transferredBytes: 4_000_000 }]]);
    expect(burst!.samples).toBe(0);
    const later = observeTransfer(burst, item({ transferredBytes: 8_000_000 }), 4000);
    expect(later.bytesPerSecond).toBe(2_000_000);
  });
});
