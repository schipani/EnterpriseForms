import type { ApiClient, UploadSessionResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/work-queue";
import { createDigestService, type DigestService, type DigestSession } from "./digestService";
import { uploadFailureText } from "./uploadText";

export type UploadPhase = "Queued" | "Starting" | "Transferring" | "Paused" | "Finalizing" | "Processing" | "Committing" | "Ready" | "Rejected" | "Failed" | "Cancelled";

export interface UploadItem {
  /** Client identity; stable across session resumption. */
  clientUploadId: string;
  uploadSessionId: string | null;
  formRecordId: string;
  fieldDefinitionId: string;
  /** Set when this upload becomes a new immutable version of an existing document (B-05 replace). */
  replacesFileAttachmentId: string | null;
  /** Phase C9 (D9-5): the record's edit layout whose upload policy the page showed; a newer one refuses the upload. */
  expectedLayoutVersionId: string | null;
  fileName: string;
  sizeBytes: number;
  contentType: string;
  phase: UploadPhase;
  transferredBytes: number;
  chunkCount: number;
  receivedChunks: number;
  /** Server-side processing stage once transfer finished (Queued, Leased, ScanPending, Processed...). */
  processingStage: string | null;
  scanVerdict: string | null;
  fileAttachmentId: string | null;
  versionNumber: number | null;
  /** Stable failure code (a server code or an upload kind); classification always uses this, never the text. */
  errorCode: string | null;
  /**
   * The failure sentence in the interface language at the time of the failure (C14), from the catalogs: never server text. Use
   * `uploadFailureText(item.errorCode, item.scanVerdict)` to re-render it after a language change.
   */
  errorDetail: string | null;
  startedAt: number;
  updatedAt: number;
  /** True when the File handle is held in memory (resumable in this tab); false for server sessions needing re-selection. */
  hasBytes: boolean;
  /**
   * BL-DOCSEC-01 DS-2b: the document security level the person chose for this upload (null: the field's default; never a secret).
   * The PIN of a Protected upload is never part of an item: it is held in the manager's private memory (see `pins`).
   */
  requestedDocumentSecurityLevel: string | null;
  /** True while the manager holds the PIN this Protected upload still needs to begin (the PIN itself is never exposed). */
  awaitsPin: boolean;
}

/** BL-DOCSEC-01 DS-2b: the document security choice of an upload; the PIN is only in memory, only until the begin call returns. */
export interface UploadDocumentSecurity {
  level: string;
  documentPin?: string | undefined;
}

export interface UploadManagerOptions {
  /** PB-09: two simultaneous uploads per user. */
  maxConcurrentUploads?: number;
  pollIntervalMs?: number;
  now?: () => number;
  /**
   * BL-DOCSEC-01 DS-1 (C-253 review 2 B-m3): creates the upload manager's digest worker (`@enterpriseforms/upload-manager/digest-worker`).
   * Without it, or if it cannot be created, the content digest is computed on the main thread.
   */
  createDigestWorker?: () => Worker;
  /** Tests: a digest service in place of the worker or main-thread one. */
  digestService?: DigestService;
}

type Listener = (items: readonly UploadItem[]) => void;

/**
 * Reads a chunk; falls back to FileReader where Blob.arrayBuffer is unavailable (older engines, jsdom). Exported as `readFileChunk` for
 * the Phase C13 import source transfer, which sends its chunks through the same file-transfer transport.
 */
export function readBytes(blob: Blob): Promise<ArrayBuffer> {
  if (typeof blob.arrayBuffer === "function") {
    return blob.arrayBuffer();
  }
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(reader.error ?? new Error("chunk read failed"));
    reader.onload = () => resolve(reader.result as ArrayBuffer);
    reader.readAsArrayBuffer(blob);
  });
}

/** int64 wire values may arrive as strings; everything internal is a number. */
function n(value: number | string | null | undefined): number {
  return value === null || value === undefined ? 0 : Number(value);
}

/**
 * Durable-for-the-tab upload orchestration. Navigation inside the SPA never stops an upload because this object is
 * owned by the app shell, not by a route. The client transfer finishing is NOT success: an item is Ready only when the
 * server reports the verified version committed (B-05). Scan/encryption happen server-side; the manager only polls.
 */
export class UploadManager {
  private readonly items = new Map<string, UploadItem>();
  private readonly files = new Map<string, File>();
  private readonly controllers = new Map<string, AbortController>();
  /**
   * BL-DOCSEC-01 DS-1 (§5.2): the one-time intent token of each upload's server session, from begin until its content is bound. Held in
   * this tab's memory only: never in an item (items are emitted to listeners), browser storage, a URL or a log.
   */
  private readonly intentTokens = new Map<string, string>();
  /**
   * BL-DOCSEC-01 DS-2b (contract section 1): the PIN of each Protected upload, from enqueue (or `retry` with a PIN) until the begin
   * request returns, whatever its outcome. Held in this tab's memory only: never in an item (items are emitted to listeners), browser
   * storage, a URL, a log or a query cache. A failed Protected upload never silently becomes Secured: without a PIN the begin fails.
   */
  private readonly pins = new Map<string, string>();
  /** Server sessions whose content digest this tab has bound (a later retry goes straight to complete). */
  private readonly boundSessions = new Set<string>();
  private readonly listeners = new Set<Listener>();
  private readonly maxConcurrent: number;
  private readonly pollIntervalMs: number;
  private readonly now: () => number;
  private readonly digests: DigestService;
  private api: ApiClient;

  constructor(api: ApiClient, options: UploadManagerOptions = {}) {
    this.api = api;
    this.maxConcurrent = options.maxConcurrentUploads ?? 2;
    this.pollIntervalMs = options.pollIntervalMs ?? 1500;
    this.now = options.now ?? (() => Date.now());
    this.digests = options.digestService ?? createDigestService(options.createDigestWorker);
  }

  /** Where upload content digests are computed (the digest worker, or the main thread when it is unavailable). */
  get digestTransport(): "worker" | "main-thread" {
    return this.digests.transport;
  }

  /** Tenant switch / logout: abort everything and forget file handles (ADR-PB-008). */
  reset(api?: ApiClient): void {
    for (const controller of this.controllers.values()) {
      controller.abort();
    }
    this.controllers.clear();
    this.items.clear();
    this.files.clear();
    this.intentTokens.clear();
    this.pins.clear();
    this.boundSessions.clear();
    if (api) {
      this.api = api;
    }
    this.emit();
  }

  subscribe(listener: Listener): () => void {
    this.listeners.add(listener);
    listener(this.snapshot());
    return () => this.listeners.delete(listener);
  }

  snapshot(): readonly UploadItem[] {
    return [...this.items.values()].sort((a, b) => a.startedAt - b.startedAt);
  }

  forRecord(formRecordId: string): readonly UploadItem[] {
    return this.snapshot().filter((item) => item.formRecordId === formRecordId);
  }

  enqueue(files: readonly File[], target: { formRecordId: string; fieldDefinitionId: string; replacesFileAttachmentId?: string | null; expectedLayoutVersionId?: string | null }, documentSecurity?: UploadDocumentSecurity): string[] {
    const ids: string[] = [];
    for (const file of files) {
      const clientUploadId = crypto.randomUUID();
      this.files.set(clientUploadId, file);
      if (documentSecurity?.level === "Protected" && documentSecurity.documentPin) {
        this.pins.set(clientUploadId, documentSecurity.documentPin);
      }
      this.items.set(clientUploadId, {
        clientUploadId,
        uploadSessionId: null,
        formRecordId: target.formRecordId,
        fieldDefinitionId: target.fieldDefinitionId,
        replacesFileAttachmentId: target.replacesFileAttachmentId ?? null,
        expectedLayoutVersionId: target.expectedLayoutVersionId ?? null,
        fileName: file.name,
        sizeBytes: file.size,
        contentType: file.type || "application/octet-stream",
        phase: "Queued",
        transferredBytes: 0,
        chunkCount: 0,
        receivedChunks: 0,
        processingStage: null,
        scanVerdict: null,
        fileAttachmentId: null,
        versionNumber: null,
        errorCode: null,
        errorDetail: null,
        startedAt: this.now(),
        updatedAt: this.now(),
        hasBytes: true,
        requestedDocumentSecurityLevel: documentSecurity?.level ?? null,
        awaitsPin: false,
      });
      ids.push(clientUploadId);
    }
    this.emit();
    void this.pump();
    return ids;
  }

  /** Attach a re-selected file to a server session that survived a tab closure (name and size must match). */
  resume(session: UploadSessionResponse, file: File): string | undefined {
    if (file.name !== session.originalFileName || file.size !== n(session.declaredSizeBytes)) {
      return undefined;
    }
    const clientUploadId = crypto.randomUUID();
    this.files.set(clientUploadId, file);
    this.items.set(clientUploadId, this.fromSession(clientUploadId, session, true));
    this.emit();
    void this.pump();
    return clientUploadId;
  }

  /** Stop sending chunks but keep the file and the server session; `retry` resumes from the chunks the server holds. */
  pause(clientUploadId: string): void {
    const item = this.items.get(clientUploadId);
    if (!item || !(item.phase === "Queued" || item.phase === "Starting" || item.phase === "Transferring")) {
      return;
    }
    this.controllers.get(clientUploadId)?.abort();
    this.patch(clientUploadId, { phase: "Paused" });
    void this.pump();
  }

  cancel(clientUploadId: string): void {
    const item = this.items.get(clientUploadId);
    if (!item) {
      return;
    }
    this.controllers.get(clientUploadId)?.abort();
    this.patch(clientUploadId, { phase: "Cancelled" });
    this.files.delete(clientUploadId);
    this.intentTokens.delete(clientUploadId);
    this.pins.delete(clientUploadId);
    if (item.uploadSessionId && item.phase !== "Ready") {
      void this.api.uploads.cancel(item.uploadSessionId).catch(() => undefined);
    }
    void this.pump();
  }

  /** Re-queue a Failed or Paused upload; the run re-reads the server session so received chunks are never resent. */
  retry(clientUploadId: string, documentPin?: string): void {
    const item = this.items.get(clientUploadId);
    if (!item || !this.files.has(clientUploadId) || !(item.phase === "Failed" || item.phase === "Paused")) {
      return;
    }
    // BL-DOCSEC-01 DS-2b: a Protected upload needs its PIN again for every new begin (the first one was cleared when its begin returned).
    if (item.requestedDocumentSecurityLevel === "Protected" && documentPin) {
      this.pins.set(clientUploadId, documentPin);
    }
    this.patch(clientUploadId, { phase: "Queued", errorCode: null, errorDetail: null, awaitsPin: false });
    void this.pump();
  }

  dismiss(clientUploadId: string): void {
    const item = this.items.get(clientUploadId);
    if (item && (item.phase === "Ready" || item.phase === "Rejected" || item.phase === "Failed" || item.phase === "Cancelled")) {
      this.items.delete(clientUploadId);
      this.files.delete(clientUploadId);
      this.intentTokens.delete(clientUploadId);
      this.pins.delete(clientUploadId);
      this.emit();
    }
  }

  private active(): number {
    return [...this.items.values()].filter((item) => item.phase === "Starting" || item.phase === "Transferring" || item.phase === "Finalizing").length;
  }

  private async pump(): Promise<void> {
    while (this.active() < this.maxConcurrent) {
      const next = this.snapshot().find((item) => item.phase === "Queued");
      if (!next) {
        return;
      }
      this.patch(next.clientUploadId, { phase: "Starting" });
      void this.run(next.clientUploadId);
    }
  }

  private async run(clientUploadId: string): Promise<void> {
    const controller = new AbortController();
    this.controllers.set(clientUploadId, controller);
    try {
      const file = this.files.get(clientUploadId);
      const item = this.items.get(clientUploadId);
      if (!file || !item) {
        return;
      }
      let session: UploadSessionResponse | null = null;
      if (item.uploadSessionId) {
        session = (await this.api.uploads.get(item.uploadSessionId)).result;
        if (session.sessionState === "Open" && !this.boundSessions.has(session.uploadSessionId) && !this.intentTokens.has(clientUploadId)) {
          // BL-DOCSEC-01 DS-1: an open session whose intent token this tab no longer holds (a session resumed after the tab was closed)
          // can never be bound, so it is withdrawn and the upload restarts with a new session (never an unbound complete).
          await this.api.uploads.cancel(session.uploadSessionId).catch(() => undefined);
          session = null;
        }
      }
      if (session === null) {
        session = await this.begin(clientUploadId, item, file);
      }
      this.patch(clientUploadId, { uploadSessionId: session.uploadSessionId, chunkCount: n(session.expectedChunkCount), receivedChunks: session.receivedChunkIndexes.length, transferredBytes: n(session.receivedBytes), phase: "Transferring" });

      if (session.sessionState === "Open") {
        const received = new Set(session.receivedChunkIndexes);
        const bound = this.boundSessions.has(session.uploadSessionId);
        if (!bound && !this.intentTokens.has(clientUploadId)) {
          // A replayed begin returns no token: nothing is sent for a session that could never be bound.
          await this.withdraw(clientUploadId, session.uploadSessionId);
          throw new OperationError({ type: "failed", operationId: session.uploadSessionId, status: 409, errorCode: "DOCUMENT_INTENT_INVALID", retryable: true });
        }
        // BL-DOCSEC-01 DS-1 (§5.2 step 4): every chunk goes through the digest in index order, including the ones the server already
        // holds (re-read from the same file in this tab), so the digest always covers the whole file and is never assumed.
        // The digest is computed in the upload manager's worker (main thread when unavailable); it never sees the intent token.
        const digest: DigestSession | null = bound ? null : this.digests.start();
        // C-253 AI review item 3: cancelling discards the digest at once, which also releases a sender waiting on a hung worker.
        const discardOnAbort = () => digest?.discard();
        controller.signal.addEventListener("abort", discardOnAbort, { once: true });
        try {
          for (let index = 0; index < n(session.expectedChunkCount); index++) {
            if (controller.signal.aborted) {
              digest?.discard();
              return;
            }
            if (bound && received.has(index)) {
              continue;
            }
            const start = index * n(session.chunkSizeBytes);
            const end = Math.min(file.size, start + n(session.chunkSizeBytes));
            const bytes = await readBytes(file.slice(start, end));
            // Hashed (a copy, in index order) before it is handed to the transport (the coordinator may transfer, and so detach, the buffer).
            // C-253 N-3: waits while the digest worker holds too many unacknowledged bytes (a resume re-reads held chunks back-to-back).
            await digest?.update(index, new Uint8Array(bytes), controller.signal);
            if (controller.signal.aborted) {
              digest?.discard();
              return;
            }
            if (received.has(index)) {
              continue;
            }
            const receipt = (await this.api.uploads.chunk(session.uploadSessionId, index, bytes)).result;
            this.patch(clientUploadId, { transferredBytes: n(receipt.receivedBytes), receivedChunks: receipt.receivedChunkIndexes.length });
          }
          if (controller.signal.aborted) {
            digest?.discard();
            return;
          }
          this.patch(clientUploadId, { phase: "Finalizing" });
          if (digest) {
            await this.bind(clientUploadId, session.uploadSessionId, await digest.finish());
          }
        } catch (error) {
          // A failed chunk or digest leaves nothing behind in the digest worker.
          digest?.discard();
          throw error;
        } finally {
          controller.signal.removeEventListener("abort", discardOnAbort);
        }
        session = (await this.api.uploads.complete(session.uploadSessionId)).result;
      }
      await this.trackProcessing(clientUploadId, session, controller.signal);
    } catch (error) {
      if (controller.signal.aborted) {
        return;
      }
      const code = error instanceof OperationError ? error.errorCode : "UPLOAD_FAILED";
      if (code === "EDIT_LAYOUT_CHANGED") {
        // Phase C9 (D9-5): the form changed since the page was loaded. Retrying would repeat the stale expectation, so the
        // file is released and the person chooses it again after the record reloads with the current layout.
        this.files.delete(clientUploadId);
        this.patch(clientUploadId, { phase: "Failed", errorCode: code, errorDetail: uploadFailureText(code), hasBytes: false });
        return;
      }
      this.patch(clientUploadId, { phase: "Failed", errorCode: code, errorDetail: uploadFailureText(code) });
    } finally {
      this.controllers.delete(clientUploadId);
      void this.pump();
    }
  }

  private async trackProcessing(clientUploadId: string, initial: UploadSessionResponse, signal: AbortSignal): Promise<void> {
    let session = initial;
    for (;;) {
      this.applySession(clientUploadId, session);
      if (signal.aborted) {
        return;
      }
      switch (session.sessionState) {
        case "Processed": {
          this.patch(clientUploadId, { phase: "Committing" });
          session = await this.commitWithRetry(session);
          continue;
        }
        case "Committed":
          this.patch(clientUploadId, { phase: "Ready", transferredBytes: n(session.declaredSizeBytes) });
          this.files.delete(clientUploadId);
          return;
        case "Rejected":
          this.patch(clientUploadId, { phase: "Rejected", errorCode: session.failureReasonCode ?? "DOCUMENT_REJECTED", errorDetail: uploadFailureText(session.failureReasonCode ?? "DOCUMENT_REJECTED", session.scanVerdict) });
          this.files.delete(clientUploadId);
          this.acknowledgeTerminalFailure(clientUploadId, session.uploadSessionId);
          return;
        case "Failed":
          this.patch(clientUploadId, { phase: "Failed", errorCode: session.failureReasonCode ?? session.sessionState, errorDetail: uploadFailureText(session.failureReasonCode ?? session.sessionState) });
          this.acknowledgeTerminalFailure(clientUploadId, session.uploadSessionId);
          return;
        case "Expired":
        case "Cancelled":
          this.patch(clientUploadId, { phase: "Failed", errorCode: session.failureReasonCode ?? session.sessionState, errorDetail: uploadFailureText(session.failureReasonCode ?? session.sessionState) });
          return;
        default:
          await new Promise((resolve) => setTimeout(resolve, this.pollIntervalMs));
          session = (await this.api.uploads.get(session.uploadSessionId)).result;
      }
    }
  }

  /** Opens a server session; its intent token (present only in this response) is kept in memory until the content is bound. */
  private async begin(clientUploadId: string, item: UploadItem, file: File): Promise<UploadSessionResponse> {
    this.intentTokens.delete(clientUploadId);
    const protectedUpload = item.requestedDocumentSecurityLevel === "Protected";
    const documentPin = this.pins.get(clientUploadId);
    // The PIN leaves the manager's memory now, whatever the outcome (a failure needs it typed again).
    this.pins.delete(clientUploadId);
    if (protectedUpload && !documentPin) {
      this.patch(clientUploadId, { awaitsPin: true });
      throw new OperationError({ type: "failed", operationId: clientUploadId, status: 400, errorCode: "DOCUMENT_PIN_MISSING", retryable: false });
    }
    const session = (
      await this.api.uploads.begin({
        formRecordId: item.formRecordId,
        fieldDefinitionId: item.fieldDefinitionId,
        originalFileName: file.name,
        contentType: item.contentType,
        sizeBytes: file.size,
        replacesFileAttachmentId: item.replacesFileAttachmentId,
        expectedLayoutVersionId: item.expectedLayoutVersionId,
        ...(item.requestedDocumentSecurityLevel ? { requestedDocumentSecurityLevel: item.requestedDocumentSecurityLevel } : {}),
        ...(protectedUpload && documentPin ? { documentPin } : {}),
      } as Parameters<ApiClient["uploads"]["begin"]>[0])
    ).result;
    if (session.documentIntentToken) {
      this.intentTokens.set(clientUploadId, session.documentIntentToken);
    }
    return session;
  }

  /**
   * BL-DOCSEC-01 DS-1 (§5.2 step 4): binds the digest of the bytes sent, after the last chunk was acknowledged and before complete. With no
   * token in memory (a replayed begin returns none) or after a refusal, the session is withdrawn and the next attempt starts a new one;
   * an unbound session is never completed.
   */
  private async bind(clientUploadId: string, uploadSessionId: string, contentSha256Hex: string): Promise<void> {
    const documentIntentToken = this.intentTokens.get(clientUploadId);
    if (!documentIntentToken) {
      await this.withdraw(clientUploadId, uploadSessionId);
      throw new OperationError({ type: "failed", operationId: uploadSessionId, status: 409, errorCode: "DOCUMENT_INTENT_INVALID", retryable: true });
    }
    try {
      await this.api.uploads.bindContent(uploadSessionId, { documentIntentToken, contentSha256Hex });
    } catch (error) {
      if (error instanceof OperationError && !error.retryable && error.status >= 400 && error.status < 500) {
        await this.withdraw(clientUploadId, uploadSessionId);
      }
      throw error;
    }
    this.intentTokens.delete(clientUploadId);
    this.boundSessions.add(uploadSessionId);
  }

  /** Abandons the session (and so its intent) and forgets it, so a retry begins a new session. */
  private async withdraw(clientUploadId: string, uploadSessionId: string): Promise<void> {
    this.intentTokens.delete(clientUploadId);
    this.patch(clientUploadId, { uploadSessionId: null, receivedChunks: 0, transferredBytes: 0 });
    await this.api.uploads.cancel(uploadSessionId).catch(() => undefined);
  }

  /** A processing failure is acknowledged to the server, which abandons the session's intent (the worker has no user to act as). */
  private acknowledgeTerminalFailure(clientUploadId: string, uploadSessionId: string): void {
    this.intentTokens.delete(clientUploadId);
    void this.api.uploads.cancel(uploadSessionId).catch(() => undefined);
  }

  /** Two users (or two tabs) committing to one record race on the content revision; the loser retries against the new head. */
  private async commitWithRetry(session: UploadSessionResponse): Promise<UploadSessionResponse> {
    for (let attempt = 0; ; attempt++) {
      try {
        return (await this.api.uploads.commit(session.uploadSessionId, session.formRecordId)).result;
      } catch (error) {
        if (error instanceof OperationError && error.errorCode === "CONTENT_REVISION_CONFLICT" && attempt < 4) {
          await new Promise((resolve) => setTimeout(resolve, 300 * (attempt + 1)));
          continue;
        }
        throw error;
      }
    }
  }

  private applySession(clientUploadId: string, session: UploadSessionResponse): void {
    const phase: UploadPhase = session.sessionState === "Completed" || session.sessionState === "Processing" ? "Processing" : (this.items.get(clientUploadId)?.phase ?? "Processing");
    this.patch(clientUploadId, {
      uploadSessionId: session.uploadSessionId,
      processingStage: session.processingStage,
      scanVerdict: session.scanVerdict,
      fileAttachmentId: session.fileAttachmentId,
      versionNumber: session.versionNumber === null ? null : n(session.versionNumber),
      receivedChunks: session.receivedChunkIndexes.length,
      transferredBytes: n(session.receivedBytes),
      phase,
    });
  }

  private fromSession(clientUploadId: string, session: UploadSessionResponse, hasBytes: boolean): UploadItem {
    return {
      clientUploadId,
      uploadSessionId: session.uploadSessionId,
      formRecordId: session.formRecordId,
      fieldDefinitionId: session.fieldDefinitionId,
      replacesFileAttachmentId: null,
      expectedLayoutVersionId: null,
      fileName: session.originalFileName,
      sizeBytes: n(session.declaredSizeBytes),
      contentType: "application/octet-stream",
      phase: "Queued",
      transferredBytes: n(session.receivedBytes),
      chunkCount: n(session.expectedChunkCount),
      receivedChunks: session.receivedChunkIndexes.length,
      processingStage: session.processingStage,
      scanVerdict: session.scanVerdict,
      fileAttachmentId: session.fileAttachmentId,
      versionNumber: session.versionNumber === null ? null : n(session.versionNumber),
      errorCode: null,
      errorDetail: null,
      startedAt: this.now(),
      updatedAt: this.now(),
      hasBytes,
      requestedDocumentSecurityLevel: session.documentSecurityLevel ?? null,
      awaitsPin: false,
    };
  }

  private patch(clientUploadId: string, changes: Partial<UploadItem>): void {
    const current = this.items.get(clientUploadId);
    if (!current) {
      return;
    }
    this.items.set(clientUploadId, { ...current, ...changes, updatedAt: this.now() });
    this.emit();
  }

  private emit(): void {
    const snapshot = this.snapshot();
    for (const listener of this.listeners) {
      listener(snapshot);
    }
  }
}
