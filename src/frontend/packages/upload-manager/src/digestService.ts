import { createContentDigest, type ContentDigest } from "./contentDigest";

/**
 * BL-DOCSEC-01 DS-1 (§5.2 step 4, C-253 review 2 B-m3): the incremental SHA-256 of an upload's bytes, computed in the upload manager's
 * dedicated Web Worker so hashing a large file never blocks the page. The worker receives a copy of each chunk exactly as it is sent, in
 * index order (the host refuses a gap, a repeat or a reordering), and returns only the lower-case hexadecimal digest. It never receives
 * the upload's intent token, which stays in the upload manager's memory on the main thread. Where no worker can be created, or after
 * the worker failed, the same digest is computed on the main thread (the pre-existing path).
 */

/** Versioned envelope of the digest worker (v1). */
export type DigestCommand =
  | { type: "start"; digestId: string }
  | { type: "update"; digestId: string; index: number; bytes: ArrayBuffer }
  | { type: "finish"; digestId: string }
  | { type: "discard"; digestId: string };

export type DigestEvent = { type: "finished"; digestId: string; hex: string } | { type: "failed"; digestId: string; reason: DigestFailureReason };

/** Why a digest could not be finished: never content, only the protocol state. */
export type DigestFailureReason = "UNKNOWN_DIGEST" | "OUT_OF_ORDER" | "WORKER_UNAVAILABLE";

export interface DigestEnvelope<T> {
  v: 1;
  message: T;
}

/** One upload's digest. Chunks are added with their index, once each, from 0 upwards. */
export interface DigestSession {
  update(index: number, bytes: Uint8Array): void;
  /** The digest of everything added; rejects if a chunk was out of order or the worker failed (the upload then fails, nothing is bound). */
  finish(): Promise<string>;
  /** Forgets the session (an aborted upload); the partial state is dropped. */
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
        if (!digest || digest.poisoned) {
          return;
        }
        if (command.index !== digest.next) {
          digest.poisoned = true;
          return;
        }
        digest.hash.update(new Uint8Array(command.bytes));
        digest.next++;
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
        update: (index, bytes) => {
          if (poisoned) {
            return;
          }
          if (index !== next) {
            poisoned = true;
            return;
          }
          hash.update(bytes);
          next++;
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
export function createDigestService(createWorker?: () => Worker): DigestService {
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
  const live = worker;
  live.onmessage = (message: MessageEvent<DigestEnvelope<DigestEvent>>) => {
    if (message.data?.v !== 1) {
      return;
    }
    const event = message.data.message;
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
      return {
        update: (index, bytes) => {
          if (closed || failed) {
            return;
          }
          const copy = bytes.slice().buffer as ArrayBuffer;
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
        },
      };
    },
  };
}
