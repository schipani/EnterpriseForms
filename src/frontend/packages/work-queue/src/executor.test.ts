import { describe, expect, it, vi } from "vitest";
import type { OperationEvent } from "./contracts";
import { OperationExecutor } from "./executor";

function jsonResponse(status: number, body: unknown, headers: Record<string, string> = {}): Response {
  return new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { "Content-Type": "application/json", ...headers } });
}

async function settle(events: OperationEvent[], predicate: (e: OperationEvent) => boolean, timeoutMs = 2000): Promise<OperationEvent> {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    const found = events.find(predicate);
    if (found) {
      return found;
    }
    await new Promise((resolve) => setTimeout(resolve, 5));
  }
  throw new Error("event not observed: " + JSON.stringify(events));
}

describe("OperationExecutor (same-origin transport policy)", () => {
  it("sends CSRF and idempotency headers for mutations and parses ETags", async () => {
    const calls: { url: string; init: RequestInit }[] = [];
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor(
      (e) => events.push(e),
      async (url, init) => {
        calls.push({ url, init });
        return jsonResponse(200, { ok: true }, { ETag: '"7"' });
      },
    );
    executor.handle({ type: "set-security-context", context: { organizationId: "org", csrfToken: "csrf-1", authorizationEpoch: "1" } });
    executor.handle({ type: "enqueue", operation: { operationId: "op1", lane: "interactive-write", method: "PATCH", endpointKey: "records.update", pathParams: { formRecordId: "r1" }, payload: { a: 1 }, idempotencyKey: "idem-00000001", expectedRevision: "7" } });
    const done = await settle(events, (e) => e.type === "succeeded");
    expect(done).toMatchObject({ type: "succeeded", etag: '"7"' });
    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(calls[0]!.url).toBe("/api/v1/form-records/r1");
    expect(headers["X-CSRF-Token"]).toBe("csrf-1");
    expect(headers["Idempotency-Key"]).toBe("idem-00000001");
    expect(headers["If-Match"]).toBe('"7"');
    expect(calls[0]!.init.credentials).toBe("same-origin");
  });

  it("refuses unregistered endpoints and never builds arbitrary URLs", async () => {
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), vi.fn());
    executor.handle({ type: "enqueue", operation: { operationId: "x", lane: "interactive-read", method: "GET", endpointKey: "https://evil.example/steal" } });
    const failed = await settle(events, (e) => e.type === "failed");
    expect(failed).toMatchObject({ errorCode: "UNREGISTERED_ENDPOINT", retryable: false });
  });

  it("maps Problem Details to a non-retryable failure with the error code", async () => {
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async () => jsonResponse(409, { title: "CONTENT_REVISION_CONFLICT", status: 409, detail: "stale" }, { "X-Correlation-Id": "c-1" }));
    executor.handle({ type: "enqueue", operation: { operationId: "y", lane: "interactive-write", method: "PATCH", endpointKey: "records.update", pathParams: { formRecordId: "r1" }, payload: {} } });
    const failed = await settle(events, (e) => e.type === "failed");
    expect(failed).toMatchObject({ errorCode: "CONTENT_REVISION_CONFLICT", status: 409, retryable: false, correlationId: "c-1" });
  });

  it("retries idempotent reads on 503 with backoff and does not retry unsafe writes", async () => {
    let getCalls = 0;
    let postCalls = 0;
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async (_url, init) => {
      if (init.method === "GET") {
        getCalls++;
        return getCalls < 2 ? jsonResponse(503, { title: "AUTHORITY_UNAVAILABLE", retryable: true }) : jsonResponse(200, { fine: true });
      }
      postCalls++;
      return jsonResponse(503, { title: "AUTHORITY_UNAVAILABLE" });
    });
    executor.handle({ type: "enqueue", operation: { operationId: "g", lane: "interactive-read", method: "GET", endpointKey: "session.get" } });
    await settle(events, (e) => e.type === "succeeded" && e.operationId === "g", 5000);
    expect(getCalls).toBe(2);
    executor.handle({ type: "enqueue", operation: { operationId: "p", lane: "interactive-write", method: "POST", endpointKey: "teams.create", payload: {} } });
    await settle(events, (e) => e.type === "failed" && e.operationId === "p");
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(postCalls).toBe(1);
  });

  it("does not retry 429 EXPORT_LIMIT_REACHED, even for an idempotent submission (C12 review finding 8)", async () => {
    let calls = 0;
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async () => {
      calls++;
      return jsonResponse(429, { title: "EXPORT_LIMIT_REACHED", status: 429, detail: "limit" });
    });
    executor.handle({ type: "enqueue", operation: { operationId: "x1", lane: "interactive-write", method: "POST", endpointKey: "exports.create", payload: {}, idempotencyKey: "idem-export-1" } });
    const failed = await settle(events, (e) => e.type === "failed");
    expect(failed).toMatchObject({ errorCode: "EXPORT_LIMIT_REACHED", status: 429, retryable: false, final: true });
    await new Promise((resolve) => setTimeout(resolve, 600));
    expect(calls).toBe(1);
  });

  it("still retries another 429 of an idempotent operation", async () => {
    let calls = 0;
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async () => {
      calls++;
      return calls < 2 ? jsonResponse(429, { title: "RATE_LIMITED", status: 429 }) : jsonResponse(200, { ok: true });
    });
    executor.handle({ type: "enqueue", operation: { operationId: "x2", lane: "interactive-write", method: "POST", endpointKey: "exports.create", payload: {}, idempotencyKey: "idem-export-2" } });
    await settle(events, (e) => e.type === "succeeded", 5000);
    expect(calls).toBe(2);
  });

  it("marks the last failure final when retries are exhausted, so the caller is settled instead of waiting forever", async () => {
    let calls = 0;
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async () => {
      calls++;
      return jsonResponse(503, { title: "AUTHORITY_UNAVAILABLE" });
    });
    executor.handle({ type: "enqueue", operation: { operationId: "down", lane: "interactive-read", method: "GET", endpointKey: "records.list", query: { q: "REC-11111111" } } });
    const last = await settle(events, (e) => e.type === "failed" && e.operationId === "down" && e.final === true, 15000);
    expect(last).toMatchObject({ errorCode: "AUTHORITY_UNAVAILABLE", status: 503, retryable: true, final: true });
    expect(calls).toBe(4); // the first attempt and three retries
    expect(events.filter((e) => e.type === "failed" && e.operationId === "down" && e.final === true)).toHaveLength(1);
    expect(events.filter((e) => e.type === "failed" && e.operationId === "down" && !e.final)).toHaveLength(3);
  }, 20000);

  it("clears the queue when the security context is cleared", async () => {
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async () => {
      await new Promise((resolve) => setTimeout(resolve, 200));
      return jsonResponse(200, {});
    });
    for (let i = 0; i < 6; i++) {
      executor.handle({ type: "enqueue", operation: { operationId: `q${i}`, lane: "polling", method: "GET", endpointKey: "uploads.mine" } });
    }
    executor.handle({ type: "clear-security-context" });
    const failed = await settle(events, (e) => e.type === "failed" && e.errorCode === "SESSION_CLEARED");
    expect(failed.type).toBe("failed");
  });
});

describe("OperationExecutor stable failure kinds (Phase C14)", () => {
  const write = { lane: "interactive-write", method: "PATCH", endpointKey: "records.update", pathParams: { formRecordId: "r1" }, payload: {} } as const;

  it("reports a non-Problem-Details body as UNEXPECTED_RESPONSE, never as text from the response", async () => {
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async () => new Response("<html>Bad gateway page</html>", { status: 409, headers: { "Content-Type": "text/html" } }));
    executor.handle({ type: "enqueue", operation: { operationId: "u1", ...write } });
    expect(await settle(events, (e) => e.type === "failed")).toMatchObject({ errorCode: "UNEXPECTED_RESPONSE", status: 409 });
    const lower: OperationEvent[] = [];
    const executor2 = new OperationExecutor((e) => lower.push(e), async () => jsonResponse(409, { title: "Not Found" }));
    executor2.handle({ type: "enqueue", operation: { operationId: "u2", ...write } });
    expect(await settle(lower, (e) => e.type === "failed")).toMatchObject({ errorCode: "UNEXPECTED_RESPONSE" });
  });

  it("carries the reason and reason parameters of a Problem Details body", async () => {
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor((e) => events.push(e), async () => jsonResponse(422, { title: "VALIDATION_FAILED", reason: "LABEL_TOO_LONG", reason_parameters: { maxLength: 200 } }));
    executor.handle({ type: "enqueue", operation: { operationId: "r1", ...write } });
    expect(await settle(events, (e) => e.type === "failed")).toMatchObject({ errorCode: "VALIDATION_FAILED", problem: { reason: "LABEL_TOO_LONG", reason_parameters: { maxLength: 200 } } });
  });

  it("reports a timeout as TIMEOUT (not CANCELLED) and an offline browser as OFFLINE", async () => {
    const events: OperationEvent[] = [];
    const hang = (_url: string, init: RequestInit) => new Promise<Response>((_, reject) => init.signal?.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError"))));
    const executor = new OperationExecutor((e) => events.push(e), hang);
    executor.handle({ type: "enqueue", operation: { operationId: "t1", ...write, timeoutMilliseconds: 10 } });
    expect(await settle(events, (e) => e.type === "failed")).toMatchObject({ errorCode: "TIMEOUT", retryable: false });

    vi.stubGlobal("navigator", { ...navigator, onLine: false });
    try {
      const offline: OperationEvent[] = [];
      const executor2 = new OperationExecutor((e) => offline.push(e), async () => {
        throw new TypeError("Failed to fetch");
      });
      executor2.handle({ type: "enqueue", operation: { operationId: "o1", ...write } });
      expect(await settle(offline, (e) => e.type === "failed")).toMatchObject({ errorCode: "OFFLINE" });
    } finally {
      vi.unstubAllGlobals();
    }
  });
});
