import type { CompleteImportSourceRequest, ImportJobPageResponse, ImportJobResponse, ImportSourceChunkReceiptResponse, RebindImportRequest } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { readFileChunk } from "@enterpriseforms/upload-manager";

/**
 * Phase C13 import runner (WP-0 §3.2, §3.3, §3.6; OD-C13-1 A), modelled on the C12 export runner: processing advances only through the
 * importer's own requests while a tab of their session is open. The runner is owned by the app shell (one per tab, created before any
 * route), so moving around the application stops neither the source transfer nor processing (ADR-PB-007). It is a scheduler only: every
 * step is decided by the server and the Authority, the server lease serializes competing steps from other tabs or devices, and correctness
 * never depends on this class. When every tab is closed processing pauses and later resumes from the last committed item.
 *
 * It does two things per job:
 * - the source transfer (§3.3): acknowledged 4 MiB chunks on the file-transfer lane through the upload-manager chunk reader, then
 *   `source/complete`. The File stays in this tab's memory only; nothing is persisted in the browser, and a closed tab needs the file again.
 * - the advance loop (§3.6) for approved jobs: one bounded step after another, with backoff on outages and "Resume here" (rebind with
 *   step-up) when the approval belongs to another session.
 *
 * Within one tab there is at most one loop per job. Across tabs of the same browser a Web Lock per job keeps a second tab from advancing
 * the same job (it waits and takes over if the first tab closes); where Web Locks are unavailable the server lease still decides.
 */
export interface ImportRunnerApi {
  mine(cursor?: string, signal?: AbortSignal): Promise<{ result: ImportJobPageResponse }>;
  get(importJobId: string, signal?: AbortSignal): Promise<{ result: ImportJobResponse }>;
  advance(importJobId: string, signal?: AbortSignal): Promise<{ result: ImportJobResponse }>;
  rebind(importJobId: string, request: RebindImportRequest): Promise<{ result: ImportJobResponse }>;
  sourceChunk(importJobId: string, chunkNumber: number, bytes: ArrayBuffer, signal?: AbortSignal): Promise<{ result: ImportSourceChunkReceiptResponse }>;
  completeSource(importJobId: string, request: CompleteImportSourceRequest): Promise<{ result: ImportJobResponse }>;
}

/** The server's chunk size (WP-0 §3.3): every chunk but the last holds exactly 4 MiB. */
export const IMPORT_CHUNK_BYTES = 4 * 1024 * 1024;

/**
 * - `queued`: about to start; `waiting-for-other-tab`: another tab of this browser holds the job's lock and advances it;
 * - `advancing`: a step is in flight or the next one follows immediately; `backing-off`: waiting after a retryable failure or a busy lease;
 * - `resume-required`: the approval is bound to another session and needs "Resume here" (step-up); the loop has stopped;
 * - `paused-here`: the importer chose Pause in this tab; nothing advances it here until "Continue here";
 * - `stopped`: the loop ended in this tab without a terminal state (the session ended, or an answer the runner cannot act on);
 * - `idle`: the job needs nothing from the runner yet (before approval); `finished`: a terminal state.
 */
export type ImportRunnerPhase = "idle" | "queued" | "waiting-for-other-tab" | "advancing" | "backing-off" | "resume-required" | "paused-here" | "stopped" | "finished";

export type TransferPhase = "transferring" | "completing" | "done" | "failed";

export interface TransferState {
  phase: TransferPhase;
  sentBytes: number;
  totalBytes: number;
  /** The chosen file's name, shown to the importer in this tab only (never sent, logged or kept after the tab closes). */
  localFileName: string;
  errorCode: string | null;
}

export interface ImportRunnerEntry {
  importJobId: string;
  job: ImportJobResponse | null;
  phase: ImportRunnerPhase;
  consecutiveFailures: number;
  /** Epoch milliseconds of the next attempt while backing off. */
  nextAttemptAt: number | null;
  lastErrorCode: string | null;
  transfer: TransferState | null;
}

export interface LockManagerLike {
  request(name: string, options: { signal?: AbortSignal }, callback: () => Promise<void>): Promise<unknown>;
}

export interface ImportRunnerOptions {
  now?: () => number;
  /** Resolves after `ms` or as soon as `signal` aborts. */
  sleep?: (ms: number, signal: AbortSignal) => Promise<void>;
  /** Web Locks (`navigator.locks`) by default; `null` disables cross-tab coordination (the server lease still decides). */
  locks?: LockManagerLike | null;
  /**
   * Pause between successful steps (each step is itself bounded by the server: 25 items, 64 MiB or 10 s). A step the organization's pacing
   * budget held back answers `retryAfterMilliseconds`; the runner then waits that long (at most `maxPacingPauseMs`) instead.
   */
  stepPauseMs?: number;
  maxPacingPauseMs?: number;
  /**
   * First pause when another step holds the server lease (409 IMPORT_STEP_IN_PROGRESS); doubles up to `maxBusyPauseMs`. A revision conflict
   * (409 IMPORT_STEP_CONFLICT) re-reads the job after `stepPauseMs`, doubling up to `maxBusyPauseMs` while conflicts follow one another.
   */
  busyPauseMs?: number;
  maxBusyPauseMs?: number;
  /** The coordinator's current context (organization and session generation) as an opaque key; see the C12 export runner. */
  contextKey?: () => string | null;
  /** Discovery reads at most this many pages of the person's imports. */
  maxDiscoveryPages?: number;
  /** Reads one chunk of the chosen file (the upload-manager chunk reader by default). */
  readChunk?: (blob: Blob) => Promise<ArrayBuffer>;
}

type Listener = (entries: ReadonlyMap<string, ImportRunnerEntry>) => void;

const EXECUTABLE_STATES = new Set(["Approved", "Processing", "Paused"]);
const TERMINAL_STATES = new Set(["Completed", "PartiallyCompleted", "Failed", "Cancelled", "Quarantined", "Stale"]);

/** A job the runner may advance: Approved, Processing or Paused (a retryable hold). */
export function isExecutableImport(job: Pick<ImportJobResponse, "importJobState">): boolean {
  return EXECUTABLE_STATES.has(job.importJobState);
}

export function isTerminalImport(job: Pick<ImportJobResponse, "importJobState">): boolean {
  return TERMINAL_STATES.has(job.importJobState);
}

/** WP-0 §3.6 (as the C12 export runner): the wait after the n-th consecutive retryable failure (n from 0) is min(300, 10·2^n) seconds. */
export function backoffSeconds(n: number): number {
  return Math.min(300, 10 * 2 ** Math.max(0, n));
}

export function newerImport(a: ImportJobResponse | null | undefined, b: ImportJobResponse | null | undefined): ImportJobResponse | null {
  if (!a) return b ?? null;
  if (!b) return a;
  return Number(b.importJobRevision) > Number(a.importJobRevision) ? b : a;
}

/** Coordinator codes that mean the session or the tenant context ended: stop quietly (the shell resets the runner). */
const SESSION_ENDED = new Set(["CANCELLED", "TENANT_SWITCH", "SESSION_CLEARED", "UNAUTHORIZED"]);
/** The approval is bound to another session (or needs a fresh confirmation to be rebound): only "Resume here" can continue it. */
const RESUME = new Set(["IMPORT_RESUME_REQUIRED", "IMPORT_SESSION_INVALID", "STEP_UP_REQUIRED", "PB08_STEP_UP_NOT_AVAILABLE"]);

type Outcome = "resume" | "busy" | "conflict" | "transient" | "session" | "final";

/**
 * `interrupted`: the step was cancelled by the transport (its own timeout) while the loop was not aborted and the coordinator context is
 * unchanged, so CANCELLED is a transient failure and not the end of the session.
 */
export function classifyAdvanceFailure(error: unknown, options: { interrupted?: boolean } = {}): { outcome: Outcome; code: string } {
  if (!(error instanceof OperationError)) {
    return { outcome: "transient", code: "NETWORK_ERROR" };
  }
  const code = error.errorCode;
  if (code === "CANCELLED" && options.interrupted === true) return { outcome: "transient", code };
  if (error.status === 401) return { outcome: "session", code };
  if (RESUME.has(code)) return { outcome: "resume", code };
  if (code === "IMPORT_STEP_IN_PROGRESS") return { outcome: "busy", code };
  // A revision conflict at commit, or a new authorization epoch that cancelled the queued step: read the job again and continue.
  if (code === "IMPORT_STEP_CONFLICT" || code === "AUTHORIZATION_EPOCH_CHANGED") return { outcome: "conflict", code };
  if (SESSION_ENDED.has(code)) return { outcome: "session", code };
  // 503 while paused by an outage (Authority, storage, encryption, scanner): the job resumes from the last committed item.
  if (error.retryable || error.status === 503 || error.status === 502 || error.status === 504 || error.status === 0) return { outcome: "transient", code };
  // 409 after repeated outages, 423 on a security or integrity failure, 409 IMPORT_FORM_VERSION_CHANGED (Stale), 403 a lost permission:
  // the server ended the job; the runner reads it once more and stops.
  return { outcome: "final", code };
}

function defaultSleep(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    if (signal.aborted) {
      resolve();
      return;
    }
    const timer = setTimeout(resolve, ms);
    signal.addEventListener(
      "abort",
      () => {
        clearTimeout(timer);
        resolve();
      },
      { once: true },
    );
  });
}

function defaultLocks(): LockManagerLike | null {
  const candidate = typeof navigator !== "undefined" ? (navigator as Navigator & { locks?: LockManagerLike }).locks : undefined;
  return candidate && typeof candidate.request === "function" ? candidate : null;
}

function emptyEntry(importJobId: string, job: ImportJobResponse | null): ImportRunnerEntry {
  return { importJobId, job, phase: "idle", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
}

function errorCode(error: unknown): string {
  return error instanceof OperationError ? error.errorCode : "UPLOAD_FAILED";
}

export class ImportRunner {
  private readonly entries = new Map<string, ImportRunnerEntry>();
  private readonly loops = new Map<string, AbortController>();
  private readonly transfers = new Map<string, AbortController>();
  private readonly files = new Map<string, File>();
  private readonly listeners = new Set<Listener>();
  private readonly now: () => number;
  private readonly sleep: (ms: number, signal: AbortSignal) => Promise<void>;
  private readonly locks: LockManagerLike | null;
  private readonly stepPauseMs: number;
  private readonly maxPacingPauseMs: number;
  private readonly busyPauseMs: number;
  private readonly maxBusyPauseMs: number;
  private readonly contextKey: () => string | null;
  private readonly maxDiscoveryPages: number;
  private readonly readChunk: (blob: Blob) => Promise<ArrayBuffer>;
  private organizationId: string | null = null;
  private userId: string | null = null;
  private generation = 0;

  constructor(
    private readonly api: ImportRunnerApi,
    options: ImportRunnerOptions = {},
  ) {
    this.now = options.now ?? (() => Date.now());
    this.sleep = options.sleep ?? defaultSleep;
    this.locks = options.locks === undefined ? defaultLocks() : options.locks;
    this.stepPauseMs = options.stepPauseMs ?? 200;
    this.maxPacingPauseMs = options.maxPacingPauseMs ?? 10_000;
    this.busyPauseMs = options.busyPauseMs ?? 2000;
    this.maxBusyPauseMs = options.maxBusyPauseMs ?? 30_000;
    this.contextKey = options.contextKey ?? (() => this.organizationId);
    this.maxDiscoveryPages = options.maxDiscoveryPages ?? 10;
    this.readChunk = options.readChunk ?? readFileChunk;
  }

  /** The organization the runner works for (null after a reset). */
  get scope(): string | null {
    return this.organizationId;
  }

  /**
   * Starts for the signed-in person in their organization and finds their approved imports. A different organization or a different person
   * in the same organization resets first (tenant switch or another sign-in, PB-08): nothing of the previous context's jobs, files or
   * transfers is kept or advanced.
   */
  async start(organizationId: string, userId: string | null = null): Promise<void> {
    if (this.organizationId === organizationId && this.userId === userId) {
      return;
    }
    this.reset();
    this.organizationId = organizationId;
    this.userId = userId;
    const generation = this.generation;
    const oldest = this.now() - 49 * 3600_000; // an approval lasts 24 hours plus one 24-hour rebind; older open jobs expire on the server.
    let cursor: string | undefined;
    try {
      for (let page = 0; page < this.maxDiscoveryPages; page++) {
        const { result } = await this.api.mine(cursor);
        if (generation !== this.generation) {
          return;
        }
        for (const job of result.jobs) {
          if (isExecutableImport(job)) {
            this.track(job);
          }
        }
        const last = result.jobs[result.jobs.length - 1];
        if (!result.nextCursor || !last || Date.parse(last.createdOn) < oldest) {
          return;
        }
        cursor = result.nextCursor;
      }
    } catch {
      // Discovery is best effort: PG-026 lists the jobs itself and shows its own errors; a later track() still starts a loop.
    }
  }

  /** Tenant switch, sign-out or session end: stop every loop and transfer and forget every job and file (no cross-tenant data, PB-08). */
  reset(): void {
    this.generation += 1;
    for (const controller of [...this.loops.values(), ...this.transfers.values()]) {
      controller.abort();
    }
    this.loops.clear();
    this.transfers.clear();
    this.entries.clear();
    this.files.clear();
    this.organizationId = null;
    this.userId = null;
    this.emit();
  }

  subscribe(listener: Listener): () => void {
    this.listeners.add(listener);
    listener(this.snapshot());
    return () => {
      this.listeners.delete(listener);
    };
  }

  snapshot(): ReadonlyMap<string, ImportRunnerEntry> {
    return new Map(this.entries);
  }

  entry(importJobId: string): ImportRunnerEntry | undefined {
    return this.entries.get(importJobId);
  }

  /** The source file chosen in this tab for this job (only while the tab lives; never persisted). */
  file(importJobId: string): File | undefined {
    return this.files.get(importJobId);
  }

  /**
   * Holds a file chosen again after the tab was reloaded, so the mapping step can read its column headers locally (the server never sends
   * source headers back). Only a file of exactly the uploaded size is accepted; the server's dry run still decides what the source holds.
   */
  attachFile(job: ImportJobResponse, file: File): boolean {
    if (this.organizationId === null || job.organizationId !== this.organizationId || file.size !== Number(job.sourceBytes)) {
      return false;
    }
    this.files.set(job.importJobId, file);
    if (!this.entries.has(job.importJobId)) {
      this.entries.set(job.importJobId, emptyEntry(job.importJobId, job));
    }
    this.emit();
    return true;
  }

  /**
   * Sends the source of a Created job (WP-0 §3.3): every chunk the server has not acknowledged yet, then `source/complete`. Moving around
   * the application never stops it; closing the tab does, and a later `upload` with the same file resumes from the acknowledged chunks.
   * Returns false (nothing is sent) for another organization's job, or for a file chosen again that cannot be this job's source because it
   * has fewer chunks than the server already acknowledged. The server keeps no file name or digest of a source that is still being sent,
   * so a different file of a compatible size is caught only by `source/complete` (total size) and the dry run (WP-0 §3.14).
   */
  upload(job: ImportJobResponse, file: File): boolean {
    if (this.organizationId === null || job.organizationId !== this.organizationId) {
      return false;
    }
    const chunkCount = Math.max(1, Math.ceil(file.size / IMPORT_CHUNK_BYTES));
    if (job.receivedChunkNumbers.some((n) => Number(n) > chunkCount)) {
      return false;
    }
    const id = job.importJobId;
    this.files.set(id, file);
    const current = this.entries.get(id) ?? emptyEntry(id, job);
    this.entries.set(id, { ...current, job: newerImport(current.job, job), transfer: { phase: "transferring", sentBytes: 0, totalBytes: file.size, localFileName: file.name, errorCode: null } });
    this.emit();
    if (this.transfers.has(id)) {
      return true;
    }
    const controller = new AbortController();
    this.transfers.set(id, controller);
    void this.transfer(id, controller.signal, this.generation).finally(() => {
      if (this.transfers.get(id) === controller) {
        this.transfers.delete(id);
      }
    });
    return true;
  }

  /** Sends the remaining chunks again after a failed transfer (the server keeps every acknowledged chunk). */
  retryUpload(importJobId: string): void {
    const file = this.files.get(importJobId);
    const job = this.entries.get(importJobId)?.job;
    if (file && job) {
      this.upload(job, file);
    }
  }

  private async transfer(importJobId: string, signal: AbortSignal, generation: number): Promise<void> {
    const alive = () => !signal.aborted && generation === this.generation;
    const file = this.files.get(importJobId);
    if (!file) return;
    const patchTransfer = (changes: Partial<TransferState>) => {
      const entry = this.entries.get(importJobId);
      if (entry?.transfer) {
        this.patch(importJobId, { transfer: { ...entry.transfer, ...changes } });
      }
    };
    try {
      if (file.size === 0) {
        patchTransfer({ phase: "failed", errorCode: "IMPORT_SOURCE_EMPTY" });
        return;
      }
      // The server's view decides which chunks are still needed (a resumed transfer never resends an acknowledged chunk).
      const { result: current } = await this.api.get(importJobId, signal);
      if (!alive()) return;
      this.patch(importJobId, { job: newerImport(this.entries.get(importJobId)?.job, current) });
      if (current.importJobState !== "Created") {
        patchTransfer({ phase: "done", sentBytes: file.size });
        return;
      }
      const chunkCount = Math.ceil(file.size / IMPORT_CHUNK_BYTES);
      const received = new Set(current.receivedChunkNumbers.map(Number));
      const sizeOf = (n: number) => Math.min(IMPORT_CHUNK_BYTES, file.size - (n - 1) * IMPORT_CHUNK_BYTES);
      let sent = [...received].filter((n) => n >= 1 && n <= chunkCount).reduce((sum, n) => sum + sizeOf(n), 0);
      patchTransfer({ sentBytes: sent });
      for (let n = 1; n <= chunkCount; n++) {
        if (!alive()) return;
        if (received.has(n)) continue;
        const start = (n - 1) * IMPORT_CHUNK_BYTES;
        const bytes = await this.readChunk(file.slice(start, start + sizeOf(n)));
        if (!alive()) return;
        await this.api.sourceChunk(importJobId, n, bytes, signal);
        if (!alive()) return;
        sent += sizeOf(n);
        patchTransfer({ sentBytes: sent });
      }
      patchTransfer({ phase: "completing" });
      const { result } = await this.api.completeSource(importJobId, { chunkCount, sourceBytes: file.size });
      if (!alive()) return;
      this.patch(importJobId, { job: newerImport(this.entries.get(importJobId)?.job, result) });
      patchTransfer({ phase: "done", sentBytes: file.size });
    } catch (error) {
      if (!alive()) return;
      patchTransfer({ phase: "failed", errorCode: errorCode(error) });
      // A refused source (format, limit or scan) ends the job on the server: read it so the page shows the outcome.
      try {
        const { result } = await this.api.get(importJobId, signal);
        if (alive()) this.patch(importJobId, { job: newerImport(this.entries.get(importJobId)?.job, result) });
      } catch {
        // The page reads the job itself.
      }
    }
  }

  /** Advances an approved job (a no-op before approval, after the end, and while a loop for it already runs in this tab). */
  track(job: ImportJobResponse): void {
    if (this.organizationId === null || job.organizationId !== this.organizationId) {
      return;
    }
    const id = job.importJobId;
    const current = this.entries.get(id);
    const latest = newerImport(current?.job, job)!;
    const base = current ?? emptyEntry(id, latest);
    if (isTerminalImport(latest)) {
      this.stopLoop(id);
      this.entries.set(id, { ...base, job: latest, phase: "finished", nextAttemptAt: null });
      this.emit();
      return;
    }
    if (!isExecutableImport(latest)) {
      this.entries.set(id, { ...base, job: latest });
      this.emit();
      return;
    }
    if (this.loops.has(id) || current?.phase === "resume-required" || current?.phase === "paused-here") {
      // Only "Resume here" (with step-up) or "Continue here" continues such a job; reading it again does not.
      this.entries.set(id, { ...base, job: latest });
      this.emit();
      return;
    }
    this.entries.set(id, { ...base, job: latest, phase: "queued", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null });
    this.emit();
    this.launch(id);
  }

  /** A fresher read of a job (a card refresh, a page step or a cancel): records it and stops the loop if the job ended. Never starts a loop. */
  observe(job: ImportJobResponse): void {
    const current = this.entries.get(job.importJobId);
    if (!current) {
      return;
    }
    const latest = newerImport(current.job, job)!;
    if (isTerminalImport(latest)) {
      this.stopLoop(job.importJobId);
      this.patch(job.importJobId, { job: latest, phase: "finished", nextAttemptAt: null });
      return;
    }
    this.patch(job.importJobId, { job: latest });
  }

  /** Pause in this tab (§3.2 step 7): the loop stops at once; a step already sent finishes on the server. Nothing is cancelled. */
  pauseHere(importJobId: string): void {
    const current = this.entries.get(importJobId);
    if (!current || current.phase === "finished" || current.phase === "idle") {
      return;
    }
    this.stopLoop(importJobId);
    this.patch(importJobId, { phase: "paused-here", nextAttemptAt: null });
  }

  /** "Continue here" after Pause or after the loop stopped in this tab. */
  continueHere(importJobId: string): void {
    const current = this.entries.get(importJobId);
    if (!current?.job || (current.phase !== "paused-here" && current.phase !== "stopped")) {
      return;
    }
    this.patch(importJobId, { phase: "idle" });
    this.track(current.job);
  }

  /**
   * "Resume here" (WP-0 §3.6): rebinds the job's Authority approval to this session with step-up (items and digests unchanged, one bounded
   * extension), then advances it here. Errors are the caller's to show.
   */
  async resumeHere(importJobId: string, useDevelopmentStepUp: boolean): Promise<ImportJobResponse> {
    const { result } = await this.api.rebind(importJobId, { useDevelopmentStepUp });
    if (this.organizationId === null || result.organizationId !== this.organizationId) {
      return result;
    }
    const current = this.entries.get(importJobId) ?? emptyEntry(importJobId, result);
    this.entries.set(importJobId, { ...current, job: newerImport(current.job, result), phase: "idle", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null });
    this.emit();
    this.track(result);
    return result;
  }

  private launch(importJobId: string): void {
    const controller = new AbortController();
    this.loops.set(importJobId, controller);
    const generation = this.generation;
    const run = () => this.loop(importJobId, controller.signal, generation);
    let done: Promise<unknown>;
    if (this.locks) {
      this.patch(importJobId, { phase: "waiting-for-other-tab" });
      done = this.locks.request(`enterpriseforms-import:${this.organizationId}:${importJobId}`, { signal: controller.signal }, run);
    } else {
      done = run();
    }
    void done
      .catch(() => undefined)
      .finally(() => {
        if (this.loops.get(importJobId) === controller) {
          this.loops.delete(importJobId);
        }
      });
  }

  private stopLoop(importJobId: string): void {
    this.loops.get(importJobId)?.abort();
    this.loops.delete(importJobId);
  }

  private async loop(importJobId: string, signal: AbortSignal, generation: number): Promise<void> {
    const alive = () => !signal.aborted && generation === this.generation;
    let failures = 0;
    let busy = 0;
    let conflicts = 0;
    while (alive()) {
      this.patch(importJobId, { phase: "advancing", nextAttemptAt: null });
      const context = this.contextKey();
      try {
        const { result } = await this.api.advance(importJobId, signal);
        if (!alive()) return;
        failures = 0;
        busy = 0;
        conflicts = 0;
        this.patch(importJobId, { job: newerImport(this.entries.get(importJobId)?.job, result), consecutiveFailures: 0, lastErrorCode: null });
        if (!isExecutableImport(result)) {
          this.patch(importJobId, { phase: isTerminalImport(result) ? "finished" : "stopped" });
          return;
        }
        // The organization's pacing budget held this step back: wait until the server says the next step can register records.
        const paced = Number(result.retryAfterMilliseconds ?? 0);
        await this.sleep(Number.isFinite(paced) && paced > 0 ? Math.min(this.maxPacingPauseMs, Math.max(this.stepPauseMs, paced)) : this.stepPauseMs, signal);
      } catch (error) {
        if (!alive()) return;
        const { outcome, code } = classifyAdvanceFailure(error, { interrupted: !signal.aborted && this.contextKey() === context });
        if (outcome !== "busy") busy = 0;
        if (outcome !== "conflict") conflicts = 0;
        switch (outcome) {
          case "resume":
            this.patch(importJobId, { phase: "resume-required", lastErrorCode: code, nextAttemptAt: null });
            return;
          case "session":
            this.patch(importJobId, { phase: "stopped", lastErrorCode: code, nextAttemptAt: null });
            return;
          case "busy": {
            // Another tab or device holds the step lease: 2 s, doubling to at most 30 s while it keeps holding it.
            const pause = Math.min(this.maxBusyPauseMs, this.busyPauseMs * 2 ** busy);
            busy += 1;
            this.patch(importJobId, { phase: "backing-off", nextAttemptAt: this.now() + pause });
            await this.sleep(pause, signal);
            break;
          }
          case "conflict": {
            // Bounded: conflicts in a row back off (200 ms doubling to at most 30 s) instead of re-reading every 200 ms indefinitely.
            if (!(await this.reread(importJobId, signal, alive))) return;
            const pause = Math.min(this.maxBusyPauseMs, this.stepPauseMs * 2 ** conflicts);
            conflicts += 1;
            await this.sleep(pause, signal);
            break;
          }
          case "transient": {
            const delay = backoffSeconds(failures) * 1000;
            failures += 1;
            this.patch(importJobId, { phase: "backing-off", consecutiveFailures: failures, lastErrorCode: code, nextAttemptAt: this.now() + delay });
            await this.sleep(delay, signal);
            // The server may have ended the job after repeated outages: read it before the next step.
            if (!(await this.reread(importJobId, signal, alive))) return;
            break;
          }
          case "final":
            await this.reread(importJobId, signal, alive);
            if (!alive()) return;
            {
              const job = this.entries.get(importJobId)?.job;
              this.patch(importJobId, { phase: job && isTerminalImport(job) ? "finished" : "stopped", lastErrorCode: code, nextAttemptAt: null });
            }
            return;
        }
      }
    }
  }

  /** Reads the job again; returns false when the job can no longer be advanced (or the loop died) so the loop stops. */
  private async reread(importJobId: string, signal: AbortSignal, alive: () => boolean): Promise<boolean> {
    try {
      const { result } = await this.api.get(importJobId, signal);
      if (!alive()) return false;
      this.patch(importJobId, { job: newerImport(this.entries.get(importJobId)?.job, result) });
      if (!isExecutableImport(result)) {
        this.patch(importJobId, { phase: isTerminalImport(result) ? "finished" : "stopped", nextAttemptAt: null });
        return false;
      }
      return true;
    } catch {
      return alive();
    }
  }

  private patch(importJobId: string, changes: Partial<ImportRunnerEntry>): void {
    const current = this.entries.get(importJobId);
    if (!current) {
      return;
    }
    this.entries.set(importJobId, { ...current, ...changes });
    this.emit();
  }

  private emit(): void {
    const snapshot = this.snapshot();
    for (const listener of this.listeners) {
      listener(snapshot);
    }
  }
}
