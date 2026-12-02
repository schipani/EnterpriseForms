import type { ApiOperation, OperationCommand, OperationEvent, OperationFailure, OperationSuccess, ProblemDetails, SecurityContext } from "./contracts";
import { ENDPOINTS, buildUrl, type EndpointKey } from "./endpoints";
import { LaneScheduler } from "./scheduler";

export type FetchLike = (input: string, init: RequestInit) => Promise<Response>;

const RETRYABLE_STATUS = new Set([408, 425, 429, 502, 503, 504]);
/**
 * Refusals whose status would otherwise be retried but whose answer cannot change by retrying at once. Phase C12: 429
 * EXPORT_LIMIT_REACHED (three exports already open) is a limit, not a rate; retrying only delays the answer (review finding 8).
 */
const NON_RETRYABLE_CODES = new Set(["EXPORT_LIMIT_REACHED"]);
const MAX_RETRIES = 3;
/**
 * Phase C14b (OD-C14b-4, m4): refusals of a command that the server decided — the organization's catalogue policy changed or is being
 * applied while it was validated. They are retryable BY THE CALLER (`retryable` stays true) but never automatically: replaying the same
 * Idempotency-Key would reproduce the aborted operation, so the page resubmits as a new request with a new key.
 */
// CATALOG_INTEGRITY_UNVERIFIED (503) is fail-closed, not transient (review N-2): replaying it with the same key cannot change the answer.
const CALLER_RETRY_ONLY_CODES = new Set(["CATALOG_POLICY_CHANGED", "CATALOG_POLICY_PENDING", "CATALOG_INTEGRITY_UNVERIFIED"]);

/**
 * Executes scheduled operations with same-origin credentials. Runs identically inside the Dedicated Web Worker and in
 * the main-thread adapter. Idempotent/safe operations retry with exponential backoff + jitter honoring Retry-After;
 * unsafe writes without an idempotency key never retry automatically. A cleared security context aborts everything.
 */
export class OperationExecutor {
  private readonly scheduler = new LaneScheduler();
  private readonly controllers = new Map<string, AbortController>();
  private readonly attempts = new Map<string, number>();
  private context: SecurityContext = { organizationId: null, csrfToken: null, authorizationEpoch: null };
  private pumping = false;

  constructor(
    private readonly emit: (event: OperationEvent) => void,
    private readonly fetchImpl: FetchLike,
    private readonly now: () => number = () => Date.now(),
  ) {}

  handle(command: OperationCommand): void {
    switch (command.type) {
      case "enqueue":
        try {
          this.scheduler.enqueue(command.operation, this.now());
          this.emit({ type: "state", operationId: command.operation.operationId, state: "Queued" });
        } catch (error) {
          this.emit({ type: "failed", operationId: command.operation.operationId, status: 0, errorCode: "QUEUE_FULL", retryable: true, problem: { detail: (error as Error).message } });
        }
        break;
      case "cancel":
        if (this.scheduler.remove(command.operationId)) {
          this.emit({ type: "state", operationId: command.operationId, state: "Cancelled" });
        }
        this.controllers.get(command.operationId)?.abort();
        break;
      case "set-security-context": {
        const previous = this.context;
        this.context = command.context;
        if (previous.organizationId !== null && previous.organizationId !== command.context.organizationId) {
          this.cancelAll("TENANT_SWITCH");
        } else if (previous.authorizationEpoch !== null && command.context.authorizationEpoch !== null && previous.authorizationEpoch !== command.context.authorizationEpoch) {
          this.cancelAll("AUTHORIZATION_EPOCH_CHANGED");
        }
        break;
      }
      case "clear-security-context":
        this.context = { organizationId: null, csrfToken: null, authorizationEpoch: null };
        this.cancelAll("SESSION_CLEARED");
        break;
    }
    void this.pump();
  }

  private cancelAll(reason: string): void {
    for (const operation of this.scheduler.drainAll()) {
      this.emit({ type: "failed", operationId: operation.operationId, status: 0, errorCode: reason, retryable: false });
    }
    for (const controller of this.controllers.values()) {
      controller.abort();
    }
  }

  private async pump(): Promise<void> {
    if (this.pumping) {
      return;
    }
    this.pumping = true;
    try {
      let operation = this.scheduler.next(this.now());
      while (operation !== undefined) {
        void this.run(operation);
        operation = this.scheduler.next(this.now());
      }
    } finally {
      this.pumping = false;
    }
  }

  private async run(operation: ApiOperation): Promise<void> {
    const controller = new AbortController();
    this.controllers.set(operation.operationId, controller);
    this.emit({ type: "state", operationId: operation.operationId, state: "Running" });
    // C14: a timeout is reported as TIMEOUT, not as a cancellation (same retry behaviour as before: not retried).
    let timedOut = false;
    const timeout = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, operation.timeoutMilliseconds ?? 60_000);
    try {
      const executed = await this.execute(operation, controller.signal);
      const outcome = executed.type === "failed" && executed.errorCode === "CANCELLED" && timedOut ? { ...executed, errorCode: "TIMEOUT" } : executed;
      const retrying = outcome.type === "failed" && outcome.retryable && this.canRetry(operation, outcome);
      // A failure that will not be retried (retries exhausted, or an unsafe write) is final, so the caller is settled
      // instead of waiting forever; `retryable` still tells the UI whether the error was transient.
      this.emit(outcome.type === "failed" && !retrying ? { ...outcome, final: true } : outcome);
      if (retrying) {
        const attempt = (this.attempts.get(operation.operationId) ?? 0) + 1;
        this.attempts.set(operation.operationId, attempt);
        this.emit({ type: "state", operationId: operation.operationId, state: "Retrying" });
        const retryAfter = outcome.problem?.retryable === true ? 0 : 0;
        const delay = retryAfter || Math.min(8000, 250 * 2 ** attempt) + Math.random() * 250;
        setTimeout(() => {
          this.scheduler.enqueue(operation, this.now());
          void this.pump();
        }, delay);
      } else {
        this.attempts.delete(operation.operationId);
      }
    } finally {
      clearTimeout(timeout);
      this.controllers.delete(operation.operationId);
      this.scheduler.complete(operation);
      void this.pump();
    }
  }

  private canRetry(operation: ApiOperation, outcome: OperationFailure): boolean {
    const attempts = this.attempts.get(operation.operationId) ?? 0;
    if (attempts >= MAX_RETRIES || CALLER_RETRY_ONLY_CODES.has(outcome.errorCode)) {
      return false;
    }
    if (operation.method === "GET") {
      return true;
    }
    // A write is replayed with its own Idempotency-Key only after a transport or availability failure (no answer, or a transient
    // status). A retryable refusal the server decided (for example a 409 with `retryable: true`) is surfaced to the caller, who
    // resubmits as a new request with a new key: the same key would reproduce the refused operation (Phase C14b).
    const transient = outcome.status === 0 || RETRYABLE_STATUS.has(outcome.status);
    return operation.idempotencyKey !== undefined && transient;
  }

  private async execute(operation: ApiOperation, signal: AbortSignal): Promise<OperationSuccess | OperationFailure> {
    const key = operation.endpointKey as EndpointKey;
    const endpoint = ENDPOINTS[key];
    if (endpoint === undefined || endpoint.method !== operation.method) {
      return { type: "failed", operationId: operation.operationId, status: 0, errorCode: "UNREGISTERED_ENDPOINT", retryable: false };
    }
    const headers: Record<string, string> = { Accept: "application/json", "X-Correlation-Id": operation.operationId };
    if (operation.method !== "GET" && this.context.csrfToken) {
      headers["X-CSRF-Token"] = this.context.csrfToken;
    }
    if (operation.idempotencyKey) {
      headers["Idempotency-Key"] = operation.idempotencyKey;
    }
    if (operation.expectedRevision) {
      headers["If-Match"] = `"${operation.expectedRevision}"`;
    }
    let body: BodyInit | undefined;
    if (operation.binaryPayload !== undefined) {
      headers["Content-Type"] = operation.binaryContentType ?? "application/octet-stream";
      body = operation.binaryPayload;
    } else if (operation.payload !== undefined) {
      headers["Content-Type"] = "application/json";
      body = JSON.stringify(operation.payload);
    }
    let response: Response;
    try {
      response = await this.fetchImpl(buildUrl(key, operation.pathParams, operation.query), { method: operation.method, headers, body: body ?? null, credentials: "same-origin", signal, redirect: "error" });
    } catch (error) {
      const aborted = signal.aborted;
      const offline = !aborted && typeof navigator !== "undefined" && navigator.onLine === false;
      return { type: "failed", operationId: operation.operationId, status: 0, errorCode: aborted ? "CANCELLED" : offline ? "OFFLINE" : "NETWORK_ERROR", retryable: !aborted, problem: { detail: (error as Error).message } };
    }
    if (response.ok) {
      const etag = response.headers.get("ETag") ?? undefined;
      const kind = operation.responseKind ?? (response.status === 204 ? "none" : "json");
      const result = kind === "none" ? undefined : kind === "text" ? await response.text() : await safeJson(response);
      return etag !== undefined ? { type: "succeeded", operationId: operation.operationId, status: response.status, result, etag } : { type: "succeeded", operationId: operation.operationId, status: response.status, result };
    }
    const problem = (await safeJson(response)) as ProblemDetails | undefined;
    // The Problem Details title is the stable code; a body that is not a Problem Details object (a proxy page, an empty body)
    // is reported as UNEXPECTED_RESPONSE with its status, never as text taken from the response.
    const errorCode = typeof problem?.title === "string" && /^[A-Z][A-Z0-9_]{1,80}$/.test(problem.title) ? problem.title : "UNEXPECTED_RESPONSE";
    const retryable = !NON_RETRYABLE_CODES.has(errorCode) && (RETRYABLE_STATUS.has(response.status) || problem?.retryable === true);
    const correlationId = response.headers.get("X-Correlation-Id") ?? problem?.correlation_id;
    return correlationId !== undefined && correlationId !== null
      ? { type: "failed", operationId: operation.operationId, status: response.status, errorCode, retryable, problem: problem ?? {}, correlationId }
      : { type: "failed", operationId: operation.operationId, status: response.status, errorCode, retryable, problem: problem ?? {} };
  }
}

async function safeJson(response: Response): Promise<unknown> {
  const text = await response.text();
  if (text.length === 0) {
    return undefined;
  }
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return undefined;
  }
}
