import { createContentDigest, type ContentDigest } from "./contentDigest";

/**
 * BL-DOCSEC-01 DS-1 (§5.2 step 4, C-253 review 2 B-m3): the incremental SHA-256 of an upload's bytes, computed in the upload manager's
 * dedicated Web Worker so hashing a large file never blocks the page. The worker receives a copy of each chunk exactly as it is sent, in
 * index order (the host refuses a gap, a repeat or a reordering), and returns only the lower-case hexadecimal digest. It never receives
 * the upload's intent token, which stays in the upload manager's memory on the main thread. Where no worker can be created, or after
 * the worker failed, the same digest is computed on the main thread (the pre-existing path).
 *
 * Backpressure (C-253 N-3): the worker acknowledges every processed chunk, and the sender waits while the bytes posted and not yet
 * acknowledged would exceed {@link DIGEST_WORKER_MAX_OUTSTANDING_BYTES}, so a resumed upload re-reading many chunks the server already
 * holds never queues the whole file in the worker's message queue.
 */

/** The most chunk bytes posted to the digest worker and not yet acknowledged (C-253 N-3: 24 MiB, within the 16–32 MB bound). */
export const DIGEST_WORKER_MAX_OUTSTANDING_BYTES = 24 * 1024 * 1024;

/** Versioned envelope of the digest worker (v1). */
export type DigestCommand =
  | { type: "start"; digestId: string }
  | { type: "update"; digestId: string; index: number; bytes: ArrayBuffer }
  | { type: "finish"; digestId: string }
  | { type: "discard"; digestId: string };

export type DigestEvent =
  | { type: "finished"; digestId: string; hex: string }
  | { type: "failed"; digestId: string; reason: DigestFailureReason }
  /** One update processed (or skipped: unknown, poisoned or out of order); carries its byte count only, never content. */
  | { type: "acknowledged"; digestId: string; byteLength: number };

/** Why a digest could not be finished: never content, only the protocol state. */
export type DigestFailureReason = "UNKNOWN_DIGEST" | "OUT_OF_ORDER" | "WORKER_UNAVAILABLE";

export interface DigestEnvelope<T> {
  v: 1;
  message: T;
}

/** One upload's digest. Chunks are added with their index, once each, from 0 upwards. */
export interface DigestSession {
  /**
   * Adds the next chunk. The returned promise settles when the sender may continue: at once on the main thread; on the worker path,
   * once the chunk is posted without exceeding the outstanding-bytes bound. It never rejects (a failure surfaces in {@link finish}).
   * It also settles, without posting, as soon as the session is discarded or `signal` aborts (an aborted upload), so a worker that
   * stops acknowledging never holds a cancelled upload (C-253 AI review, item 3).
   */
  update(index: number, bytes: Uint8Array, signal?: AbortSignal): Promise<void>;
  /** The digest of everything added; rejects if a chunk was out of order or the worker failed (the upload then fails, nothing is bound). */
  finish(): Promise<string>;
  /** Forgets the session (an aborted upload); the partial state is dropped and a sender waiting in {@link update} is released. */
  discard(): void;
}

export interface DigestService {
  readonly transport: "worker" | "main-thread";
  start(): DigestSession;
}

export class DigestFailedError extends Error {
  constructor(readonly reason: DigestFailureReason) {
    super(`upload digest failed: ${reason}`);
  }
}

/**
 * The digest worker's state machine (also used directly by tests): one incremental hash per digest id, each expecting the next chunk
 * index. A chunk out of order poisons its digest; finishing a poisoned or unknown digest reports a failure instead of a value.
 */
export class DigestHost {
  private readonly digests = new Map<string, { hash: ContentDigest; next: number; poisoned: boolean }>();

  constructor(private readonly emit: (event: DigestEvent) => void) {}

  handle(command: DigestCommand): void {
    switch (command.type) {
      case "start":
        this.digests.set(command.digestId, { hash: createContentDigest(), next: 0, poisoned: false });
        return;
      case "update": {
        const digest = this.digests.get(command.digestId);
        if (digest && !digest.poisoned) {
          if (command.index !== digest.next) {
            digest.poisoned = true;
          } else {
            digest.hash.update(new Uint8Array(command.bytes));
            digest.next++;
          }
        }
        // Every update is acknowledged, whatever its state, so the sender's outstanding count always drains.
        this.emit({ type: "acknowledged", digestId: command.digestId, byteLength: command.bytes.byteLength });
        return;
      }
      case "finish": {
        const digest = this.digests.get(command.digestId);
        this.digests.delete(command.digestId);
        if (!digest) {
          this.emit({ type: "failed", digestId: command.digestId, reason: "UNKNOWN_DIGEST" });
        } else if (digest.poisoned) {
          this.emit({ type: "failed", digestId: command.digestId, reason: "OUT_OF_ORDER" });
        } else {
          this.emit({ type: "finished", digestId: command.digestId, hex: digest.hash.finishHex() });
        }
        return;
      }
      case "discard":
        this.digests.delete(command.digestId);
        return;
    }
  }
}

/** The main-thread path: the same ordering rule, computed in place. */
export function createMainThreadDigestService(): DigestService {
  return {
    transport: "main-thread",
    start: () => {
      const hash = createContentDigest();
      let next = 0;
      let poisoned = false;
      return {
        update: (index, bytes, signal) => {
          if (signal?.aborted) {
            return Promise.resolve();
          }
          if (!poisoned) {
            if (index !== next) {
              poisoned = true;
            } else {
              hash.update(bytes);
              next++;
            }
          }
          return Promise.resolve();
        },
        finish: () => (poisoned ? Promise.reject(new DigestFailedError("OUT_OF_ORDER")) : Promise.resolve(hash.finishHex())),
        discard: () => undefined,
      };
    },
  };
}

let digestSequence = 0;

/**
 * The worker path. Each chunk is copied into a buffer of its own and transferred to the worker, so the bytes the transport sends are
 * never detached or shared. If the worker fails, its open digests fail (their uploads are retried by the person) and later uploads are
 * hashed on the main thread.
 */
export function createDigestService(createWorker?: () => Worker, options: { maxOutstandingBytes?: number } = {}): DigestService {
  const maxOutstandingBytes = options.maxOutstandingBytes ?? DIGEST_WORKER_MAX_OUTSTANDING_BYTES;
  let worker: Worker | undefined;
  if (createWorker) {
    try {
      worker = createWorker();
    } catch {
      worker = undefined;
    }
  }
  const fallback = createMainThreadDigestService();
  if (!worker) {
    return fallback;
  }

  const pending = new Map<string, { resolve: (hex: string) => void; reject: (error: Error) => void }>();
  let failed = false;
  // Bytes posted to the worker and not yet acknowledged (all digests: the bound is on the worker's queue), and the senders waiting.
  let outstanding = 0;
  let waiters: (() => void)[] = [];
  const wake = () => {
    const woken = waiters;
    waiters = [];
    woken.forEach((resolve) => resolve());
  };
  const live = worker;
  live.onmessage = (message: MessageEvent<DigestEnvelope<DigestEvent>>) => {
    if (message.data?.v !== 1) {
      return;
    }
    const event = message.data.message;
    if (event.type === "acknowledged") {
      outstanding = Math.max(0, outstanding - event.byteLength);
      wake();
      return;
    }
    const waiting = pending.get(event.digestId);
    if (!waiting) {
      return;
    }
    pending.delete(event.digestId);
    if (event.type === "finished") {
      waiting.resolve(event.hex);
    } else {
      waiting.reject(new DigestFailedError(event.reason));
    }
  };
  live.onerror = () => {
    failed = true;
    outstanding = 0;
    wake();
    for (const waiting of pending.values()) {
      waiting.reject(new DigestFailedError("WORKER_UNAVAILABLE"));
    }
    pending.clear();
  };
  const post = (message: DigestCommand, transfer: Transferable[] = []) => live.postMessage({ v: 1, message } satisfies DigestEnvelope<DigestCommand>, transfer);

  return {
    get transport() {
      return failed ? "main-thread" : "worker";
    },
    start: () => {
      if (failed) {
        return fallback.start();
      }
      const digestId = `digest-${++digestSequence}`;
      let closed = false;
      post({ type: "start", digestId });
      // Releases this session's waiting senders (discard or abort); the other sessions' waiters re-check the bound and wait again.
      const release = () => wake();
      return {
        update: async (index, bytes, signal) => {
          // Wait while this chunk would take the unacknowledged bytes over the bound (a single larger chunk waits for an empty queue).
          // The wait ends on an acknowledgement, a worker failure, this session's discard or the upload's abort (a hung worker never
          // holds a cancelled upload).
          signal?.addEventListener("abort", release, { once: true });
          try {
            while (!closed && !failed && !signal?.aborted && outstanding > 0 && outstanding + bytes.byteLength > maxOutstandingBytes) {
              await new Promise<void>((resolve) => waiters.push(resolve));
            }
          } finally {
            signal?.removeEventListener("abort", release);
          }
          if (closed || failed || signal?.aborted) {
            return;
          }
          const copy = bytes.slice().buffer as ArrayBuffer;
          outstanding += copy.byteLength;
          post({ type: "update", digestId, index, bytes: copy }, [copy]);
        },
        finish: () => {
          if (closed || failed) {
            return Promise.reject(new DigestFailedError(failed ? "WORKER_UNAVAILABLE" : "UNKNOWN_DIGEST"));
          }
          closed = true;
          return new Promise<string>((resolve, reject) => {
            pending.set(digestId, { resolve, reject });
            post({ type: "finish", digestId });
          });
        },
        discard: () => {
          if (closed) {
            return;
          }
          closed = true;
          if (!failed) {
            post({ type: "discard", digestId });
          }
          release();
        },
      };
    },
  };
}
