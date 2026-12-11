import type { UploadItem } from "@enterpriseforms/upload-manager";

/**
 * Browser-side transfer speed and time-remaining estimate (OD-DUX-6, owner refinement 6). The estimate is derived only from bytes the server
 * acknowledged (`transferredBytes`, as the upload manager reports them) and the active transfer time between those acknowledgements. It is
 * smoothed with a time-weighted moving average. It never extrapolates progress that did not happen, and it never covers the server's
 * processing (scan, encryption, commit): once the transfer ends there is no estimate.
 *
 * - Pause, resume, retry and interruption: a phase other than Transferring drops the samples, so paused or waiting time never lowers the
 *   speed and the estimate starts again after the transfer resumes.
 * - A restart (fewer acknowledged bytes than before, as after a new session) also starts again.
 * - Nothing is shown until there is enough evidence: two acknowledgements and at least `MINIMUM_EVIDENCE_MS` of active transfer.
 * - A transfer is reported as stalled instead of showing a stale estimate when no acknowledgement arrives for `STALL_MS`, or for three
 *   times the time one chunk takes at the measured speed when that is longer (a slow link with 4 MB chunks is slow, not stalled); before
 *   the first acknowledgement, after `FIRST_ACK_STALL_MS`.
 * - Acknowledgements closer together than `MINIMUM_SAMPLE_MS` are merged into the next sample, so one burst cannot show an absurd speed.
 */
export const MINIMUM_EVIDENCE_MS = 2_000;
export const STALL_MS = 15_000;
export const FIRST_ACK_STALL_MS = 60_000;
export const MINIMUM_SAMPLE_MS = 250;
const SMOOTHING_WINDOW_MS = 5_000;

export interface TransferTracker {
  phase: string;
  lastBytes: number;
  lastAt: number;
  activeMs: number;
  samples: number;
  bytesPerSecond: number | null;
}

export type TransferEstimate =
  | { kind: "none" }
  | { kind: "stalled" }
  | { kind: "estimate"; bytesPerSecond: number; secondsRemaining: number };

const fresh = (item: Pick<UploadItem, "phase" | "transferredBytes">, at: number): TransferTracker => ({ phase: item.phase, lastBytes: item.transferredBytes, lastAt: at, activeMs: 0, samples: 0, bytesPerSecond: null });

/** The tracker after observing the item at time `at` (milliseconds). Observing the same bytes again changes nothing, so it is idempotent. */
export function observeTransfer(previous: TransferTracker | undefined, item: Pick<UploadItem, "phase" | "transferredBytes">, at: number): TransferTracker {
  if (!previous || item.phase !== "Transferring" || previous.phase !== "Transferring" || item.transferredBytes < previous.lastBytes) {
    return fresh(item, at);
  }
  if (item.transferredBytes === previous.lastBytes) {
    return previous;
  }
  if (at - previous.lastAt < MINIMUM_SAMPLE_MS) {
    return previous;
  }
  const elapsed = at - previous.lastAt;
  const instant = ((item.transferredBytes - previous.lastBytes) * 1000) / elapsed;
  const weight = 1 - Math.exp(-elapsed / SMOOTHING_WINDOW_MS);
  return {
    phase: item.phase,
    lastBytes: item.transferredBytes,
    lastAt: at,
    activeMs: previous.activeMs + elapsed,
    samples: previous.samples + 1,
    bytesPerSecond: previous.bytesPerSecond === null ? instant : previous.bytesPerSecond + weight * (instant - previous.bytesPerSecond),
  };
}

export function estimateOf(tracker: TransferTracker | undefined, item: Pick<UploadItem, "phase" | "transferredBytes" | "sizeBytes" | "chunkCount">, now: number): TransferEstimate {
  if (!tracker || item.phase !== "Transferring") {
    return { kind: "none" };
  }
  const quiet = now - tracker.lastAt;
  if (tracker.samples === 0 || !tracker.bytesPerSecond || tracker.bytesPerSecond <= 0) {
    if (quiet > FIRST_ACK_STALL_MS) {
      return { kind: "stalled" };
    }
  } else {
    const chunkBytes = item.chunkCount && item.chunkCount > 0 ? item.sizeBytes / item.chunkCount : item.sizeBytes;
    if (quiet > Math.max(STALL_MS, (3 * chunkBytes * 1000) / tracker.bytesPerSecond)) {
      return { kind: "stalled" };
    }
  }
  if (tracker.samples < 2 || tracker.activeMs < MINIMUM_EVIDENCE_MS || !tracker.bytesPerSecond || tracker.bytesPerSecond <= 0) {
    return { kind: "none" };
  }
  const remaining = Math.max(0, item.sizeBytes - item.transferredBytes);
  return { kind: "estimate", bytesPerSecond: tracker.bytesPerSecond, secondsRemaining: Math.ceil(remaining / tracker.bytesPerSecond) };
}
