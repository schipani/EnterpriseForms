import type { AdvanceExportRequest, ExportJobPageResponse, ExportJobResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";

/**
 * Phase C12 export runner (WP-0 §3.5, OD-C12-1 A): generation advances only through the person's own requests while a tab of their
 * session is open. The runner is owned by the app shell (one per tab, created before any route), so moving around the application never
 * stops it, like the upload manager (ADR-PB-007). It is a scheduler only: every step is decided by the server and the Authority, and the
 * server lease serializes competing steps from other tabs or devices; correctness never depends on this class.
 *
 * Within one tab there is at most one loop per job. Across tabs of the same browser a Web Lock per job keeps a second tab from polling
 * the same job (it waits and takes over if the first tab closes); where Web Locks are unavailable the server lease still decides.
 */
export interface ExportRunnerApi {
  mine(cursor?: string, signal?: AbortSignal): Promise<{ result: ExportJobPageResponse }>;
  get(exportJobId: string, signal?: AbortSignal): Promise<{ result: ExportJobResponse }>;
  advance(exportJobId: string, request: AdvanceExportRequest, signal?: AbortSignal): Promise<{ result: ExportJobResponse }>;
}

/**
 * - `queued`: about to start; `waiting-for-other-tab`: another tab of this browser holds the job's lock and advances it;
 * - `advancing`: a step is in flight or the next one follows immediately; `backing-off`: waiting after a retryable failure or a busy lease;
 * - `resume-required`: the job is bound to another session and needs "Resume here" (step-up); the loop has stopped;
 * - `stopped`: the loop ended in this tab without a terminal state (the session ended, or an answer the runner cannot act on); PG-026 says
 *   "Stopped in this tab" with the reason and offers "Continue here" (`track` again); `finished`: Ready or terminal.
 */
export type RunnerPhase = "queued" | "waiting-for-other-tab" | "advancing" | "backing-off" | "resume-required" | "stopped" | "finished";

export interface RunnerEntry {
  exportJobId: string;
  job: ExportJobResponse | null;
  phase: RunnerPhase;
  consecutiveFailures: number;
  /** Epoch milliseconds of the next attempt while backing off. */
  nextAttemptAt: number | null;
  lastErrorCode: string | null;
}

export interface LockManagerLike {
  request(name: string, options: { signal?: AbortSignal }, callback: () => Promise<void>): Promise<unknown>;
}

export interface ExportRunnerOptions {
  now?: () => number;
  /** Resolves after `ms` or as soon as `signal` aborts. */
  sleep?: (ms: number, signal: AbortSignal) => Promise<void>;
  /** Web Locks (`navigator.locks`) by default; `null` disables cross-tab coordination (the server lease still decides). */
  locks?: LockManagerLike | null;
  /** Pause between successful steps (each step is itself bounded by the server: 25 records, 64 MiB or 10 s). */
  stepPauseMs?: number;
  /**
   * First pause when another step holds the server lease (409 EXPORT_STEP_IN_PROGRESS); not a failure. Consecutive busy answers double
   * it up to `maxBusyPauseMs` (2 s, 4 s, 8 s … 30 s).
   */
  busyPauseMs?: number;
  maxBusyPauseMs?: number;
  /**
   * The coordinator's current context (organization and session generation) as an opaque key. The executor reports its own request
   * timeout as CANCELLED; the runner treats CANCELLED as a transient failure (backoff) only while its own loop was not aborted and this
   * key is the same as when the step started, and as the end of the session otherwise. Without it only the runner's own state decides.
   */
  contextKey?: () => string | null;
  /** Discovery reads at most this many pages of the person's exports. */
  maxDiscoveryPages?: number;
}

type Listener = (entries: ReadonlyMap<string, RunnerEntry>) => void;

const OPEN_STATES = new Set(["Admitted", "Generating", "Publishing"]);

/** A job the runner may advance: Admitted, Generating or Publishing (Ready and the terminal states need no step). */
export function isOpenExport(job: Pick<ExportJobResponse, "exportJobState">): boolean {
  return OPEN_STATES.has(job.exportJobState);
}

/** WP-0 §3.6: the wait after the n-th consecutive retryable failure (n from 0) is min(300, 10·2^n) seconds. */
export function backoffSeconds(n: number): number {
  return Math.min(300, 10 * 2 ** Math.max(0, n));
}

export function newerJob(a: ExportJobResponse | null | undefined, b: ExportJobResponse | null | undefined): ExportJobResponse | null {
  if (!a) return b ?? null;
  if (!b) return a;
  if (Number(b.jobRevision) !== Number(a.jobRevision)) return Number(b.jobRevision) > Number(a.jobRevision) ? b : a;
  // Same revision: the single-export read (b) also carries the withheld-document list a list item never has (DS-2b), so keep that detail.
  return a.withheldDocuments == null && b.withheldDocuments != null ? b : a;
}

/** Coordinator codes that mean the session or the tenant context ended: stop quietly (the shell resets the runner). */
const SESSION_ENDED = new Set(["CANCELLED", "TENANT_SWITCH", "SESSION_CLEARED", "UNAUTHORIZED", "EXPORT_SESSION_INVALID"]);
/** The job is bound to another session (or needs a fresh confirmation to be rebound): only "Resume here" can continue it. */
const RESUME = new Set(["EXPORT_RESUME_REQUIRED", "STEP_UP_REQUIRED", "PB08_STEP_UP_NOT_AVAILABLE"]);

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
  if (RESUME.has(code)) return { outcome: "resume", code };
  if (code === "EXPORT_STEP_IN_PROGRESS") return { outcome: "busy", code };
  // A revision conflict at commit, or a new authorization epoch that cancelled the queued step: read the job again and continue.
  if (code === "EXPORT_STEP_CONFLICT" || code === "AUTHORIZATION_EPOCH_CHANGED") return { outcome: "conflict", code };
  if (error.status === 401 || SESSION_ENDED.has(code)) return { outcome: "session", code };
  // 503 EXPORT_NOT_RETRYABLE: the server turned the job Failed after repeated transient failures.
  if (code === "EXPORT_NOT_RETRYABLE") return { outcome: "final", code };
  if (error.retryable || error.status === 503 || error.status === 502 || error.status === 504 || error.status === 0) return { outcome: "transient", code };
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

export class ExportRunner {
  private readonly entries = new Map<string, RunnerEntry>();
  private readonly loops = new Map<string, AbortController>();
  private readonly listeners = new Set<Listener>();
  private readonly now: () => number;
  private readonly sleep: (ms: number, signal: AbortSignal) => Promise<void>;
  private readonly locks: LockManagerLike | null;
  private readonly stepPauseMs: number;
  private readonly busyPauseMs: number;
  private readonly maxBusyPauseMs: number;
  private readonly contextKey: () => string | null;
  private readonly maxDiscoveryPages: number;
  private organizationId: string | null = null;
  private generation = 0;

  constructor(
    private readonly api: ExportRunnerApi,
    options: ExportRunnerOptions = {},
  ) {
    this.now = options.now ?? (() => Date.now());
    this.sleep = options.sleep ?? defaultSleep;
    this.locks = options.locks === undefined ? defaultLocks() : options.locks;
    this.stepPauseMs = options.stepPauseMs ?? 200;
    this.busyPauseMs = options.busyPauseMs ?? 2000;
    this.maxBusyPauseMs = options.maxBusyPauseMs ?? 30_000;
    this.contextKey = options.contextKey ?? (() => this.organizationId);
    this.maxDiscoveryPages = options.maxDiscoveryPages ?? 10;
  }

  /** The organization the runner works for (null after a reset). */
  get scope(): string | null {
    return this.organizationId;
  }

  /**
   * Starts for the signed-in organization and finds the person's open exports. A different organization resets first (tenant switch,
   * PB-08): nothing of the previous organization's jobs is kept or advanced.
   */
  async start(organizationId: string): Promise<void> {
    if (this.organizationId === organizationId) {
      return;
    }
    this.reset();
    this.organizationId = organizationId;
    const generation = this.generation;
    const oldest = this.now() - 25 * 3600_000; // the generation deadline is 24 hours; older open jobs expire on the server.
    let cursor: string | undefined;
    try {
      for (let page = 0; page < this.maxDiscoveryPages; page++) {
        const { result } = await this.api.mine(cursor);
        if (generation !== this.generation) {
          return;
        }
        for (const job of result.items) {
          if (isOpenExport(job)) {
            this.track(job);
          }
        }
        const last = result.items[result.items.length - 1];
        if (!result.nextCursor || !last || Date.parse(last.createdOn) < oldest) {
          return;
        }
        cursor = result.nextCursor;
      }
    } catch {
      // Discovery is best effort: PG-026 lists the jobs itself and shows its own errors; a later track() still starts a loop.
    }
  }

  /** Tenant switch, sign-out or session end: stop every loop and forget every job (no cross-tenant data, PB-08). */
  reset(): void {
    this.generation += 1;
    for (const controller of this.loops.values()) {
      controller.abort();
    }
    this.loops.clear();
    this.entries.clear();
    this.organizationId = null;
    this.emit();
  }

  subscribe(listener: Listener): () => void {
    this.listeners.add(listener);
    listener(this.snapshot());
    return () => {
      this.listeners.delete(listener);
    };
  }

  snapshot(): ReadonlyMap<string, RunnerEntry> {
    return new Map(this.entries);
  }

  entry(exportJobId: string): RunnerEntry | undefined {
    return this.entries.get(exportJobId);
  }

  /** Advances an open job (a no-op for Ready and terminal jobs, and while a loop for it already runs in this tab). */
  track(job: ExportJobResponse): void {
    if (this.organizationId === null || job.organizationId !== this.organizationId) {
      return;
    }
    const current = this.entries.get(job.exportJobId);
    const latest = newerJob(current?.job, job)!;
    if (!isOpenExport(latest)) {
      this.entries.set(job.exportJobId, { exportJobId: job.exportJobId, job: latest, phase: "finished", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null });
      this.stopLoop(job.exportJobId);
      this.emit();
      return;
    }
    if (this.loops.has(job.exportJobId)) {
      this.patch(job.exportJobId, { job: latest });
      return;
    }
    if (current?.phase === "resume-required") {
      // Only "Resume here" (with step-up) continues a job bound to another session; reading it again does not.
      this.patch(job.exportJobId, { job: latest });
      return;
    }
    this.entries.set(job.exportJobId, { exportJobId: job.exportJobId, job: latest, phase: "queued", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null });
    this.emit();
    this.launch(job.exportJobId);
  }

  /** A fresher read of a job (a card refresh, cancel or retry): records it and stops the loop if the job ended. Never starts a loop. */
  observe(job: ExportJobResponse): void {
    const current = this.entries.get(job.exportJobId);
    if (!current) {
      return;
    }
    const latest = newerJob(current.job, job)!;
    if (!isOpenExport(latest)) {
      this.stopLoop(job.exportJobId);
      this.patch(job.exportJobId, { job: latest, phase: "finished", nextAttemptAt: null });
      return;
    }
    this.patch(job.exportJobId, { job: latest });
  }

  /**
   * "Resume here" (WP-0 §3.5, C12-DR2-11): rebinds the job's Authority authorization to this session with step-up, then advances it here.
   * The Authority requires an unchanged scope and record set; otherwise the job is Invalidated. Errors are the caller's to show.
   */
  async resumeHere(exportJobId: string, useDevelopmentStepUp: boolean): Promise<ExportJobResponse> {
    const { result } = await this.api.advance(exportJobId, { resumeInThisSession: true, useDevelopmentStepUp });
    if (this.organizationId === null || result.organizationId !== this.organizationId) {
      return result;
    }
    const current = this.entries.get(exportJobId);
    this.entries.set(exportJobId, { exportJobId, job: newerJob(current?.job, result), phase: isOpenExport(result) ? "queued" : "finished", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null });
    this.emit();
    if (isOpenExport(result) && !this.loops.has(exportJobId)) {
      this.launch(exportJobId);
    }
    return result;
  }

  private launch(exportJobId: string): void {
    const controller = new AbortController();
    this.loops.set(exportJobId, controller);
    const generation = this.generation;
    const run = () => this.loop(exportJobId, controller.signal, generation);
    let done: Promise<unknown>;
    if (this.locks) {
      this.patch(exportJobId, { phase: "waiting-for-other-tab" });
      done = this.locks.request(`enterpriseforms-export:${this.organizationId}:${exportJobId}`, { signal: controller.signal }, run);
    } else {
      done = run();
    }
    void done
      .catch(() => undefined)
      .finally(() => {
        if (this.loops.get(exportJobId) === controller) {
          this.loops.delete(exportJobId);
        }
      });
  }

  private stopLoop(exportJobId: string): void {
    this.loops.get(exportJobId)?.abort();
    this.loops.delete(exportJobId);
  }

  private async loop(exportJobId: string, signal: AbortSignal, generation: number): Promise<void> {
    const alive = () => !signal.aborted && generation === this.generation;
    let failures = 0;
    let busy = 0;
    while (alive()) {
      this.patch(exportJobId, { phase: "advancing", nextAttemptAt: null });
      const context = this.contextKey();
      try {
        const { result } = await this.api.advance(exportJobId, { resumeInThisSession: false, useDevelopmentStepUp: false }, signal);
        if (!alive()) return;
        failures = 0;
        busy = 0;
        this.patch(exportJobId, { job: newerJob(this.entries.get(exportJobId)?.job, result), consecutiveFailures: 0, lastErrorCode: null });
        if (!isOpenExport(result)) {
          this.patch(exportJobId, { phase: "finished" });
          return;
        }
        await this.sleep(this.stepPauseMs, signal);
      } catch (error) {
        if (!alive()) return;
        const { outcome, code } = classifyAdvanceFailure(error, { interrupted: !signal.aborted && this.contextKey() === context });
        if (outcome !== "busy") busy = 0;
        switch (outcome) {
          case "resume":
            this.patch(exportJobId, { phase: "resume-required", lastErrorCode: code, nextAttemptAt: null });
            return;
          case "session":
            this.patch(exportJobId, { phase: "stopped", lastErrorCode: code, nextAttemptAt: null });
            return;
          case "busy": {
            // Another tab or device holds the step lease: 2 s, doubling to at most 30 s while it keeps holding it (review finding 11c).
            const pause = Math.min(this.maxBusyPauseMs, this.busyPauseMs * 2 ** busy);
            busy += 1;
            this.patch(exportJobId, { phase: "backing-off", nextAttemptAt: this.now() + pause });
            await this.sleep(pause, signal);
            break;
          }
          case "conflict":
            if (!(await this.reread(exportJobId, signal, alive))) return;
            await this.sleep(this.stepPauseMs, signal);
            break;
          case "transient": {
            const delay = backoffSeconds(failures) * 1000;
            failures += 1;
            this.patch(exportJobId, { phase: "backing-off", consecutiveFailures: failures, lastErrorCode: code, nextAttemptAt: this.now() + delay });
            await this.sleep(delay, signal);
            break;
          }
          case "final":
            await this.reread(exportJobId, signal, alive);
            if (!alive()) return;
            {
              const job = this.entries.get(exportJobId)?.job;
              this.patch(exportJobId, { phase: job && !isOpenExport(job) ? "finished" : "stopped", lastErrorCode: code, nextAttemptAt: null });
            }
            return;
        }
      }
    }
  }

  /** Reads the job again; returns false when the job ended (or the loop died) so the loop stops. */
  private async reread(exportJobId: string, signal: AbortSignal, alive: () => boolean): Promise<boolean> {
    try {
      const { result } = await this.api.get(exportJobId, signal);
      if (!alive()) return false;
      this.patch(exportJobId, { job: newerJob(this.entries.get(exportJobId)?.job, result) });
      if (!isOpenExport(result)) {
        this.patch(exportJobId, { phase: "finished", nextAttemptAt: null });
        return false;
      }
      return true;
    } catch {
      return alive();
    }
  }

  private patch(exportJobId: string, changes: Partial<RunnerEntry>): void {
    const current = this.entries.get(exportJobId);
    if (!current) {
      return;
    }
    this.entries.set(exportJobId, { ...current, ...changes });
    this.emit();
  }

  private emit(): void {
    const snapshot = this.snapshot();
    for (const listener of this.listeners) {
      listener(snapshot);
    }
  }
}
