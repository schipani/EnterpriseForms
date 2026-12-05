import type { ApiClient, UploadSessionResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/work-queue";
import { describe, expect, it, vi } from "vitest";
import { contentDigestHex } from "./contentDigest";
import { createDigestService, createMainThreadDigestService, DIGEST_WORKER_MAX_OUTSTANDING_BYTES, DigestHost, type DigestCommand, type DigestEnvelope, type DigestEvent, type DigestService } from "./digestService";
import { UploadManager } from "./uploadManager";

const TOKEN = "aW50ZW50LXRva2VuLWZvci10ZXN0cw==";

function fakeApi(script: { failChunk?: number; verdict?: "Clean" | "Infected"; conflictOnce?: boolean; chunkDelayMs?: number; layoutChanged?: boolean; bindRefusal?: OperationError; failCompleteOnce?: boolean; noToken?: boolean; size?: number }) {
  const size = script.size ?? 10;
  const calls: string[] = [];
  const beginRequests: unknown[] = [];
  const bindRequests: { uploadSessionId: string; documentIntentToken: string; contentSha256Hex: string }[] = [];
  const sentChunks = new Map<number, Uint8Array>();
  let completeFailed = false;
  const state = { received: new Set<number>(), state: "Open" as string, polls: 0, conflicted: false, chunkDelayMs: script.chunkDelayMs ?? 0 };
  const session = (id: string, size: number): UploadSessionResponse => ({
    uploadSessionId: id,
    formRecordId: "rec",
    fieldDefinitionId: "fld",
    originalFileName: "a.bin",
    declaredSizeBytes: size,
    chunkSizeBytes: 4,
    expectedChunkCount: Math.ceil(size / 4),
    receivedChunkIndexes: [...state.received],
    receivedBytes: state.received.size * 4,
    sessionState: state.state,
    failureReasonCode: state.state === "Rejected" ? "MALWARE_DETECTED" : null,
    processingStage: state.state === "Processing" ? "ScanPending" : state.state,
    sessionExpiresOn: "2030-01-01T00:00:00Z",
    fileAttachmentId: state.state === "Committed" ? "att" : null,
    versionNumber: state.state === "Committed" ? 1 : null,
    scanVerdict: state.state === "Rejected" ? "Infected" : state.state === "Committed" ? "Clean" : null,
  });
  const api = {
    uploads: {
      begin: async (request: unknown) => {
        calls.push("begin");
        beginRequests.push(request);
        if (script.layoutChanged) {
          throw new OperationError({ type: "failed", operationId: "x", status: 409, errorCode: "EDIT_LAYOUT_CHANGED", retryable: false, problem: { title: "conflict", detail: "the form layout this record is edited with has changed" } });
        }
        return { result: { ...session("s1", size), documentIntentToken: script.noToken ? null : TOKEN, documentContentBound: false }, status: 201 };
      },
      chunk: async (_id: string, index: number, bytes: ArrayBuffer) => {
        calls.push(`chunk${index}`);
        sentChunks.set(index, new Uint8Array(bytes.slice(0)));
        if (state.chunkDelayMs > 0) {
          await new Promise((resolve) => setTimeout(resolve, state.chunkDelayMs));
        }
        if (script.failChunk === index && !state.received.has(99)) {
          state.received.add(99);
          throw new Error("network");
        }
        state.received.add(index);
        return { result: { uploadSessionId: "s1", chunkIndex: index, receivedBytes: [...state.received].filter((i) => i !== 99).length * 4, receivedChunkIndexes: [...state.received].filter((i) => i !== 99), complete: false }, status: 200 };
      },
      bindContent: async (uploadSessionId: string, request: { documentIntentToken: string; contentSha256Hex: string }) => {
        calls.push("bind");
        bindRequests.push({ uploadSessionId, ...request });
        if (script.bindRefusal) {
          throw script.bindRefusal;
        }
        return { result: { ...session("s1", size), documentContentBound: true }, status: 200 };
      },
      complete: async () => {
        calls.push("complete");
        if (script.failCompleteOnce && !completeFailed) {
          completeFailed = true;
          throw new Error("network");
        }
        state.state = "Processing";
        return { result: session("s1", size), status: 200 };
      },
      get: async () => {
        calls.push("get");
        state.polls++;
        if (state.state === "Processing" && state.polls >= 2) {
          state.state = script.verdict === "Infected" ? "Rejected" : "Processed";
        }
        return { result: { ...session("s1", size), receivedChunkIndexes: [...state.received].filter((i) => i !== 99) }, status: 200 };
      },
      commit: async () => {
        calls.push("commit");
        if (script.conflictOnce && !state.conflicted) {
          state.conflicted = true;
          throw new OperationError({ type: "failed", operationId: "x", status: 409, errorCode: "CONTENT_REVISION_CONFLICT", retryable: false });
        }
        state.state = "Committed";
        return { result: session("s1", size), status: 200 };
      },
      cancel: async () => {
        calls.push("cancel");
        return { result: session("s1", size), status: 200 };
      },
      mine: async () => ({ result: [], status: 200 }),
    },
  } as unknown as ApiClient;
  return { api, calls, state, beginRequests, bindRequests, sentChunks, session };
}

async function waitFor(predicate: () => boolean, timeoutMs = 3000): Promise<void> {
  const started = Date.now();
  while (!predicate()) {
    if (Date.now() - started > timeoutMs) {
      throw new Error("timeout");
    }
    await new Promise((resolve) => setTimeout(resolve, 10));
  }
}

describe("UploadManager (ADR-PB-007 transfer ≠ commit)", () => {
  it("chunks, completes, polls the scan, commits in the user session and reports Ready", async () => {
    const { api, calls } = fakeApi({});
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    const [id] = manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.slice(0, 6)).toEqual(["begin", "chunk0", "chunk1", "chunk2", "bind", "complete"]);
    expect(calls).toContain("commit");
    expect(manager.snapshot()[0]).toMatchObject({ clientUploadId: id, fileAttachmentId: "att", scanVerdict: "Clean", transferredBytes: 10 });
  });

  it("marks an infected file Rejected with the server's reason and never reports Ready", async () => {
    const { api, calls } = fakeApi({ verdict: "Infected" });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Rejected");
    expect(manager.snapshot()[0]).toMatchObject({ errorCode: "MALWARE_DETECTED" });
    expect(calls).not.toContain("commit");
  });

  it("resumes after a failed chunk by re-reading received indexes from the server", async () => {
    const { api, calls } = fakeApi({ failChunk: 1 });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    const [id] = manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    manager.retry(id!);
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.filter((c) => c === "chunk0")).toHaveLength(1); // chunk 0 was not resent
    expect(calls.filter((c) => c === "begin")).toHaveLength(1);
  });

  it("retries the user-session commit after a content revision conflict", async () => {
    const { api, calls } = fakeApi({ conflictOnce: true });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.filter((c) => c === "commit")).toHaveLength(2);
  });

  it("pauses a transfer and resumes it without resending the chunks the server already holds", async () => {
    const { api, calls } = fakeApi({ chunkDelayMs: 30 });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    const [id] = manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => calls.includes("chunk1"));
    manager.pause(id!);
    expect(manager.snapshot()[0]?.phase).toBe("Paused");
    const chunkCallsWhilePaused = calls.filter((c) => c.startsWith("chunk")).length;
    await new Promise((resolve) => setTimeout(resolve, 80));
    expect(calls.filter((c) => c.startsWith("chunk")).length).toBeLessThanOrEqual(chunkCallsWhilePaused + 1); // at most the in-flight chunk lands
    expect(manager.snapshot()[0]?.hasBytes).toBe(true);
    manager.retry(id!);
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.filter((c) => c === "begin")).toHaveLength(1); // the same server session continues
    expect(calls.filter((c) => c === "chunk0")).toHaveLength(1);
    expect(calls).toContain("commit");
  });

  it("passes the replaced document id to the server so the upload becomes a new version (B-05)", async () => {
    const { api, beginRequests } = fakeApi({});
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld", replacesFileAttachmentId: "att-1" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(beginRequests[0]).toMatchObject({ replacesFileAttachmentId: "att-1", formRecordId: "rec", fieldDefinitionId: "fld" });
    expect(manager.snapshot()[0]?.replacesFileAttachmentId).toBe("att-1");
  });

  it("sends the edit layout the page showed the upload policy for (C9 D9-5)", async () => {
    const { api, beginRequests } = fakeApi({});
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld", expectedLayoutVersionId: "layout-2" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(beginRequests[0]).toMatchObject({ expectedLayoutVersionId: "layout-2" });
  });

  it("does not retry an upload refused because the form layout changed: the file must be chosen again after a reload", async () => {
    const { api, calls } = fakeApi({ layoutChanged: true });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    const [id] = manager.enqueue([new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld", expectedLayoutVersionId: "layout-1" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    expect(manager.snapshot()[0]).toMatchObject({ errorCode: "EDIT_LAYOUT_CHANGED", hasBytes: false });
    expect(manager.snapshot()[0]?.errorDetail).toMatch(/Reload the record and choose the file again/);
    manager.retry(id!);
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(calls.filter((call) => call === "begin")).toHaveLength(1);
    expect(manager.snapshot()[0]?.phase).toBe("Failed");
  });

  it("limits concurrency to two active transfers per user", async () => {
    const { api } = fakeApi({});
    const manager = new UploadManager(api, { pollIntervalMs: 5, maxConcurrentUploads: 2 });
    manager.enqueue([new File([new Uint8Array(10)], "a.bin"), new File([new Uint8Array(10)], "a.bin"), new File([new Uint8Array(10)], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
    const queued = manager.snapshot().filter((item) => item.phase === "Queued").length;
    expect(queued).toBe(1);
    await waitFor(() => manager.snapshot().every((item) => item.phase === "Ready"));
  });
});

describe("UploadManager content binding (BL-DOCSEC-01 DS-1)", () => {
  const bytes = Uint8Array.from({ length: 10 }, (_, index) => (index * 37 + 11) % 256);
  const file = () => new File([bytes], "a.bin");

  it("hashes with a known SHA-256 vector, and a chunked digest equals the one-shot digest", async () => {
    const { createContentDigest } = await import("./contentDigest");
    expect(contentDigestHex(new TextEncoder().encode("abc"))).toBe("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    expect(contentDigestHex(new Uint8Array(0))).toBe("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    const large = Uint8Array.from({ length: 100_003 }, (_, index) => (index * 7919) % 251);
    for (const size of [1, 4, 64, 4096, 65_536, 100_003]) {
      const digest = createContentDigest();
      for (let start = 0; start < large.length; start += size) {
        digest.update(large.subarray(start, start + size));
      }
      expect(digest.finishHex()).toBe(contentDigestHex(large));
    }
  });

  it("binds the digest of the exact bytes sent, with the token, after the last chunk is acknowledged and before complete", async () => {
    const { api, calls, bindRequests, sentChunks } = fakeApi({});
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.indexOf("bind")).toBe(calls.lastIndexOf("chunk2") + 1);
    expect(calls.indexOf("complete")).toBe(calls.indexOf("bind") + 1);
    const sent = Uint8Array.from([...sentChunks.entries()].sort(([a], [b]) => a - b).flatMap(([, chunk]) => [...chunk]));
    expect(bindRequests).toEqual([{ uploadSessionId: "s1", documentIntentToken: TOKEN, contentSha256Hex: contentDigestHex(sent) }]);
    expect(contentDigestHex(sent)).toBe(contentDigestHex(bytes));
  });

  it("re-hashes the chunks the server already holds when an upload resumes in the same tab", async () => {
    const { api, calls, bindRequests } = fakeApi({ failChunk: 1 });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    const [id] = manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    manager.retry(id!);
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.filter((c) => c === "chunk0")).toHaveLength(1); // not resent, but hashed
    expect(bindRequests).toHaveLength(1);
    expect(bindRequests[0]?.contentSha256Hex).toBe(contentDigestHex(bytes));
  });

  it("keeps the token out of every browser store, the emitted items and the console", async () => {
    const logged: unknown[] = [];
    const spies = (["log", "info", "warn", "error", "debug"] as const).map((level) => vi.spyOn(console, level).mockImplementation((...args: unknown[]) => void logged.push(...args)));
    try {
      const { api } = fakeApi({});
      const manager = new UploadManager(api, { pollIntervalMs: 5 });
      const emitted: string[] = [];
      manager.subscribe((items) => emitted.push(JSON.stringify(items)));
      manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
      await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
      const stored = [localStorage, sessionStorage].flatMap((storage) => Object.keys(storage).map((key) => `${key}=${storage.getItem(key) ?? ""}`));
      expect(stored.join("\n")).not.toContain(TOKEN);
      expect(emitted.join("\n")).not.toContain(TOKEN);
      expect(JSON.stringify(logged)).not.toContain(TOKEN);
      expect(document.cookie).not.toContain(TOKEN);
      expect(window.location.href).not.toContain(TOKEN);
    } finally {
      spies.forEach((spy) => spy.mockRestore());
    }
  });

  it("does not bind again when only complete is retried", async () => {
    const { api, calls } = fakeApi({ failCompleteOnce: true });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    const [id] = manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    manager.retry(id!);
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.filter((c) => c === "bind")).toHaveLength(1);
    expect(calls.filter((c) => c === "begin")).toHaveLength(1);
  });

  it("withdraws the session and restarts when the token is not in memory (never an unbound complete)", async () => {
    const { api, calls } = fakeApi({ noToken: true });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    expect(manager.snapshot()[0]).toMatchObject({ errorCode: "DOCUMENT_INTENT_INVALID", uploadSessionId: null });
    expect(calls).toContain("cancel");
    expect(calls).not.toContain("bind");
    expect(calls).not.toContain("complete");
    expect(calls.filter((c) => c.startsWith("chunk"))).toEqual([]); // nothing is sent for a session that could never be bound
  });

  it("restarts a session resumed after the tab was closed instead of completing it unbound", async () => {
    const { api, calls, session } = fakeApi({});
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.resume(session("s1", 10), file());
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.slice(0, 3)).toEqual(["get", "cancel", "begin"]);
    expect(calls).toContain("bind");
  });

  it("withdraws a session whose binding the server refuses, and a retry begins a new session", async () => {
    const refusal = new OperationError({ type: "failed", operationId: "x", status: 403, errorCode: "DOCUMENT_INTENT_TOKEN_INVALID", retryable: false });
    const { api, calls } = fakeApi({ bindRefusal: refusal });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    const [id] = manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    expect(manager.snapshot()[0]).toMatchObject({ errorCode: "DOCUMENT_INTENT_TOKEN_INVALID", uploadSessionId: null });
    expect(calls.slice(-2)).toEqual(["bind", "cancel"]);
    expect(calls).not.toContain("complete");
    manager.retry(id!);
    await waitFor(() => calls.filter((c) => c === "begin").length === 2);
  });

  it("acknowledges a rejected upload so the server abandons its intent", async () => {
    const { api, calls } = fakeApi({ verdict: "Infected" });
    const manager = new UploadManager(api, { pollIntervalMs: 5 });
    manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Rejected");
    await waitFor(() => calls.includes("cancel"));
  });
});

/**
 * A Worker stand-in running the real digest host: messages cross a structured clone with their transfer list (so a transferred buffer is
 * detached on the sender's side, as in a browser) and are answered asynchronously, each message handled `processingDelayMs` after it
 * was posted. It measures the chunk bytes posted and not yet acknowledged back to the sender (C-253 N-3).
 */
class FakeDigestWorker {
  onmessage: ((message: MessageEvent<DigestEnvelope<DigestEvent>>) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  readonly received: DigestEnvelope<DigestCommand>[] = [];
  outstandingBytes = 0;
  maxOutstandingBytes = 0;
  private readonly processingDelayMs: number;
  private readonly host = new DigestHost((event) =>
    setTimeout(() => {
      if (event.type === "acknowledged") {
        this.outstandingBytes -= event.byteLength;
      }
      this.onmessage?.({ data: { v: 1, message: event } } as MessageEvent<DigestEnvelope<DigestEvent>>);
    }, 0),
  );

  constructor(processingDelayMs = 0) {
    this.processingDelayMs = processingDelayMs;
  }

  postMessage(data: DigestEnvelope<DigestCommand>, transfer: Transferable[] = []): void {
    if (data.message.type === "update") {
      this.outstandingBytes += data.message.bytes.byteLength;
      this.maxOutstandingBytes = Math.max(this.maxOutstandingBytes, this.outstandingBytes);
    }
    const cloned = structuredClone(data, { transfer });
    this.received.push(cloned);
    setTimeout(() => this.host.handle(cloned.message), this.processingDelayMs);
  }

  crash(): void {
    this.onerror?.(new Event("error"));
  }

  terminate(): void {}
}

/** A digest worker that receives every command and never answers: no acknowledgement, no result (a hung worker). */
class HungDigestWorker {
  onmessage: ((message: MessageEvent<DigestEnvelope<DigestEvent>>) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  readonly received: DigestEnvelope<DigestCommand>[] = [];

  postMessage(data: DigestEnvelope<DigestCommand>, transfer: Transferable[] = []): void {
    this.received.push(structuredClone(data, { transfer }));
  }

  updates(): number[] {
    return this.received.flatMap((r) => (r.message.type === "update" ? [r.message.index] : []));
  }

  terminate(): void {}
}

const ABC = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
const EMPTY = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

async function digestOf(service: DigestService, chunks: Uint8Array[]): Promise<string> {
  const session = service.start();
  for (const [index, chunk] of chunks.entries()) {
    await session.update(index, chunk);
  }
  return session.finish();
}

describe("Upload content digest in the upload worker (BL-DOCSEC-01 DS-1, C-253 review 2 B-m3)", () => {
  const bytes = Uint8Array.from({ length: 10 }, (_, index) => (index * 37 + 11) % 256);
  const file = () => new File([bytes], "a.bin");

  const paths: [string, () => DigestService][] = [
    ["worker", () => createDigestService(() => new FakeDigestWorker() as unknown as Worker)],
    ["main-thread fallback", () => createDigestService()],
  ];

  const chunked = (content: Uint8Array, size: number): Uint8Array[] => {
    const chunks: Uint8Array[] = [];
    for (let start = 0; start < content.length; start += size) {
      chunks.push(content.subarray(start, start + size));
    }
    return chunks;
  };

  // C-253 N-4: deterministic and fast. The one-byte chunking path covers 4,099 bytes (64 SHA-256 blocks and a partial one) rather than
  // 100,003 one-byte worker round trips; the larger chunk sizes keep the 100,003-byte content. A generous explicit timeout remains.
  it.each(paths)(
    "produces the known SHA-256 vectors on the %s path, chunked equal to one-shot",
    async (name, create) => {
      const service = create();
      expect(service.transport).toBe(name === "worker" ? "worker" : "main-thread");
      expect(await digestOf(service, [new TextEncoder().encode("abc")])).toBe(ABC);
      expect(await digestOf(service, [new TextEncoder().encode("a"), new TextEncoder().encode("bc")])).toBe(ABC);
      expect(await digestOf(service, [])).toBe(EMPTY);
      expect(await digestOf(service, [new Uint8Array(0)])).toBe(EMPTY);
      const large = Uint8Array.from({ length: 100_003 }, (_, index) => (index * 7919) % 251);
      const small = large.subarray(0, 4_099);
      expect(await digestOf(service, chunked(small, 1))).toBe(contentDigestHex(small));
      for (const size of [4096, 65_536, 100_003]) {
        expect(await digestOf(service, chunked(large, size))).toBe(contentDigestHex(large));
      }
    },
    30_000,
  );

  it.each(paths)("refuses a chunk out of index order on the %s path (nothing is bound)", async (_name, create) => {
    const service = create();
    const skipped = service.start();
    await skipped.update(0, new Uint8Array([1]));
    await skipped.update(2, new Uint8Array([2]));
    await expect(skipped.finish()).rejects.toThrow("OUT_OF_ORDER");
    const repeated = service.start();
    await repeated.update(0, new Uint8Array([1]));
    await repeated.update(0, new Uint8Array([1]));
    await expect(repeated.finish()).rejects.toThrow("OUT_OF_ORDER");
  });

  it("sends the worker a copy of each chunk, never detaching the bytes the transport sends", async () => {
    const worker = new FakeDigestWorker();
    const service = createDigestService(() => worker as unknown as Worker);
    const chunk = new TextEncoder().encode("abc");
    const session = service.start();
    await session.update(0, chunk);
    expect(chunk.byteLength).toBe(3); // the original is intact after the transfer of its copy
    expect(await session.finish()).toBe(ABC);
    expect(worker.received.map((m) => m.message.type)).toEqual(["start", "update", "finish"]);
  });

  it("hashes an upload in the worker, binds the digest of the bytes sent and never gives the worker the token", async () => {
    const { api, bindRequests, sentChunks } = fakeApi({});
    const worker = new FakeDigestWorker();
    const manager = new UploadManager(api, { pollIntervalMs: 5, createDigestWorker: () => worker as unknown as Worker });
    expect(manager.digestTransport).toBe("worker");
    manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    const sent = Uint8Array.from([...sentChunks.entries()].sort(([a], [b]) => a - b).flatMap(([, chunk]) => [...chunk]));
    expect(sent).toEqual(bytes);
    expect(bindRequests).toEqual([{ uploadSessionId: "s1", documentIntentToken: TOKEN, contentSha256Hex: contentDigestHex(bytes) }]);
    const updates = worker.received.filter((m) => m.message.type === "update").map((m) => (m.message as { index: number }).index);
    expect(updates).toEqual([0, 1, 2]);
    const text = JSON.stringify(worker.received.map((m) => ({ ...m.message, bytes: undefined })));
    expect(text).not.toContain(TOKEN);
    expect(text).not.toContain("s1");
  });

  it("re-hashes in the worker, in index order, the chunks the server already holds when an upload resumes", async () => {
    const { api, calls, bindRequests } = fakeApi({ failChunk: 1 });
    const worker = new FakeDigestWorker();
    const manager = new UploadManager(api, { pollIntervalMs: 5, createDigestWorker: () => worker as unknown as Worker });
    const [id] = manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    manager.retry(id!);
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(calls.filter((c) => c === "chunk0")).toHaveLength(1);
    expect(bindRequests.map((b) => b.contentSha256Hex)).toEqual([contentDigestHex(bytes)]);
    // The failed attempt's digest was discarded; the resumed attempt hashed every chunk from 0.
    const types = worker.received.map((m) => (m.message.type === "update" ? `update${m.message.index}` : m.message.type));
    expect(types).toEqual(["start", "update0", "update1", "discard", "start", "update0", "update1", "update2", "finish"]);
  });

  it("falls back to the main thread when the worker cannot be created", async () => {
    const { api, bindRequests } = fakeApi({});
    const manager = new UploadManager(api, {
      pollIntervalMs: 5,
      createDigestWorker: () => {
        throw new Error("workers unavailable");
      },
    });
    expect(manager.digestTransport).toBe("main-thread");
    manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(bindRequests.map((b) => b.contentSha256Hex)).toEqual([contentDigestHex(bytes)]);
  });

  it("fails an upload whose worker crashed without binding, and the retry hashes on the main thread", async () => {
    const { api, calls, bindRequests } = fakeApi({ chunkDelayMs: 20 });
    const worker = new FakeDigestWorker();
    const manager = new UploadManager(api, { pollIntervalMs: 5, createDigestWorker: () => worker as unknown as Worker });
    const [id] = manager.enqueue([file()], { formRecordId: "rec", fieldDefinitionId: "fld" });
    await waitFor(() => calls.includes("chunk0"));
    worker.crash();
    await waitFor(() => manager.snapshot()[0]?.phase === "Failed");
    expect(bindRequests).toEqual([]);
    expect(manager.digestTransport).toBe("main-thread");
    manager.retry(id!);
    await waitFor(() => manager.snapshot()[0]?.phase === "Ready");
    expect(bindRequests.map((b) => b.contentSha256Hex)).toEqual([contentDigestHex(bytes)]);
  });

  it("bounds the bytes waiting in the digest worker when a resumed upload re-reads many held chunks (C-253 N-3)", async () => {
    expect(DIGEST_WORKER_MAX_OUTSTANDING_BYTES).toBe(24 * 1024 * 1024);
    const content = Uint8Array.from({ length: 64 }, (_, index) => (index * 53 + 7) % 256);
    const bound = 12; // three 4-byte chunks
    const resumed = async (maxOutstandingBytes: number) => {
      // 16 chunks; the first attempt fails at chunk 14, so the resume re-reads and hashes the 14 chunks the server holds back-to-back.
      const { api, calls, bindRequests } = fakeApi({ failChunk: 14, size: content.length });
      const worker = new FakeDigestWorker(40);
      const manager = new UploadManager(api, { pollIntervalMs: 5, digestService: createDigestService(() => worker as unknown as Worker, { maxOutstandingBytes }) });
      const [id] = manager.enqueue([new File([content], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
      await waitFor(() => manager.snapshot()[0]?.phase === "Failed", 10_000);
      manager.retry(id!);
      await waitFor(() => manager.snapshot()[0]?.phase === "Ready", 10_000);
      expect(calls.filter((c) => c === "chunk0")).toHaveLength(1);
      expect(bindRequests.map((b) => b.contentSha256Hex)).toEqual([contentDigestHex(content)]);
      expect(worker.outstandingBytes).toBe(0);
      return worker.maxOutstandingBytes;
    };

    // Without a bound the sender runs ahead of the worker (the scenario really queues bytes) ...
    expect(await resumed(Number.POSITIVE_INFINITY)).toBeGreaterThan(bound);
    // ... with one, the unacknowledged bytes never exceed it, and the sender still fills it before waiting.
    const bounded = await resumed(bound);
    expect(bounded).toBeLessThanOrEqual(bound);
    expect(bounded).toBeGreaterThan(4);
  }, 30_000);

  it("a discarded session or an aborted upload stops waiting on a worker that never acknowledges (C-253 AI review item 3)", async () => {
    const worker = new HungDigestWorker();
    const service = createDigestService(() => worker as unknown as Worker, { maxOutstandingBytes: 4 });

    // Discard: the sender waiting for room (chunk 1, nothing ever acknowledged) is released and posts nothing.
    const discarded = service.start();
    await discarded.update(0, new Uint8Array([1, 2, 3, 4]));
    let settled = false;
    const waiting = discarded.update(1, new Uint8Array([5, 6, 7, 8])).then(() => (settled = true));
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(settled).toBe(false);
    discarded.discard();
    await waiting;
    expect(worker.updates()).toEqual([0]);
    expect(worker.received.at(-1)?.message.type).toBe("discard");

    // Abort: the waiting sender of another session is released by its upload's signal alone, before any discard.
    const aborted = service.start();
    const controller = new AbortController();
    let released = false;
    const held = aborted.update(0, new Uint8Array([9]), controller.signal).then(() => (released = true));
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(released).toBe(false);
    controller.abort();
    await held;
    expect(worker.updates()).toEqual([0]);
    // An update after the abort returns at once without posting.
    await aborted.update(0, new Uint8Array([9]), controller.signal);
    expect(worker.updates()).toEqual([0]);
  });

  it("cancelling an upload whose digest worker hangs releases the waiting sender and ends the upload as cancelled", async () => {
    const content = Uint8Array.from({ length: 16 }, (_, index) => index + 1);
    const { api, calls, bindRequests } = fakeApi({ size: content.length });
    const worker = new HungDigestWorker();
    const inner = createDigestService(() => worker as unknown as Worker, { maxOutstandingBytes: 4 });
    const settledUpdates: number[] = [];
    const tracking: DigestService = {
      get transport() {
        return inner.transport;
      },
      start: () => {
        const session = inner.start();
        return {
          update: (index, bytes, signal) => session.update(index, bytes, signal).then(() => void settledUpdates.push(index)),
          finish: () => session.finish(),
          discard: () => session.discard(),
        };
      },
    };
    const manager = new UploadManager(api, { pollIntervalMs: 5, digestService: tracking });
    const [id] = manager.enqueue([new File([content], "a.bin")], { formRecordId: "rec", fieldDefinitionId: "fld" });
    // Chunk 0 is hashed and sent; chunk 1 waits for an acknowledgement that never comes.
    await waitFor(() => calls.includes("chunk0"));
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(settledUpdates).toEqual([0]);
    expect(manager.snapshot()[0]?.phase).toBe("Transferring");

    manager.cancel(id!);
    await waitFor(() => settledUpdates.length === 2);
    expect(settledUpdates).toEqual([0, 1]);
    expect(manager.snapshot()[0]?.phase).toBe("Cancelled");
    expect(worker.updates()).toEqual([0]);
    expect(worker.received.some((r) => r.message.type === "discard")).toBe(true);
    expect(calls.filter((c) => c.startsWith("chunk"))).toEqual(["chunk0"]);
    expect(bindRequests).toEqual([]);
  });

  it("the main-thread service is the pre-existing incremental digest", async () => {
    expect(await digestOf(createMainThreadDigestService(), [new TextEncoder().encode("abc")])).toBe(ABC);
  });
});

