import { describe, expect, it } from "vitest";
import type { OperationEvent } from "./contracts";
import { OperationExecutor } from "./executor";

/**
 * Phase C14b (OD-C14b-4, m4): a refusal the server decided — the organization's catalogue policy changed or is being applied — is
 * retryable by the CALLER only. The coordinator never replays it with the same Idempotency-Key (that would reproduce the aborted
 * operation); it settles at once (`final`), still marked `retryable`, and the page resubmits as a new request with a new key.
 * Transport and availability failures of an idempotency-keyed write are still replayed as before.
 */

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

async function settle(events: OperationEvent[], predicate: (e: OperationEvent) => boolean, timeoutMs = 5000): Promise<OperationEvent> {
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

const write = (operationId: string, idempotencyKey: string) =>
  ({ type: "enqueue", operation: { operationId, lane: "interactive-write", method: "PATCH", endpointKey: "records.update", pathParams: { formRecordId: "r1" }, payload: { a: 1 }, idempotencyKey } }) as const;

describe("no same-key automatic retry of catalogue-policy refusals (C14b)", () => {
  for (const code of ["CATALOG_POLICY_CHANGED", "CATALOG_POLICY_PENDING"]) {
    it(`${code}: one request, settled final and still retryable for the caller`, async () => {
      const keys: string[] = [];
      const events: OperationEvent[] = [];
      const executor = new OperationExecutor(
        (e) => events.push(e),
        async (_url, init) => {
          keys.push((init.headers as Record<string, string>)["Idempotency-Key"]!);
          return jsonResponse(409, { title: code, status: 409, retryable: true });
        },
      );
      executor.handle(write("op-1", "idem-c14b-0001"));
      const failed = await settle(events, (e) => e.type === "failed");
      expect(failed).toMatchObject({ errorCode: code, status: 409, retryable: true, final: true });
      await new Promise((resolve) => setTimeout(resolve, 600)); // longer than the first backoff step
      expect(keys).toEqual(["idem-c14b-0001"]);
      expect(events.some((e) => e.type === "state" && e.state === "Retrying")).toBe(false);
    });
  }

  it("any server-decided retryable refusal of a write is surfaced, not replayed with the same key", async () => {
    let calls = 0;
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor(
      (e) => events.push(e),
      async () => {
        calls += 1;
        return jsonResponse(409, { title: "SOME_RETRYABLE_REFUSAL", status: 409, retryable: true });
      },
    );
    executor.handle(write("op-2", "idem-c14b-0002"));
    expect(await settle(events, (e) => e.type === "failed")).toMatchObject({ errorCode: "SOME_RETRYABLE_REFUSAL", retryable: true, final: true });
    await new Promise((resolve) => setTimeout(resolve, 600));
    expect(calls).toBe(1);
  });

  it("a keyed write is still replayed with its key after a transient 503, then succeeds", async () => {
    const keys: string[] = [];
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor(
      (e) => events.push(e),
      async (_url, init) => {
        keys.push((init.headers as Record<string, string>)["Idempotency-Key"]!);
        return keys.length < 2 ? jsonResponse(503, { title: "AUTHORITY_UNAVAILABLE", retryable: true }) : jsonResponse(200, { ok: true });
      },
    );
    executor.handle(write("op-3", "idem-c14b-0003"));
    expect(await settle(events, (e) => e.type === "succeeded")).toMatchObject({ type: "succeeded" });
    expect(keys).toEqual(["idem-c14b-0003", "idem-c14b-0003"]);
  });

  it("a catalogue-policy refusal of a read is not retried either (the answer cannot change by replaying it)", async () => {
    let calls = 0;
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor(
      (e) => events.push(e),
      async () => {
        calls += 1;
        return jsonResponse(409, { title: "CATALOG_POLICY_PENDING", status: 409, retryable: true });
      },
    );
    executor.handle({ type: "enqueue", operation: { operationId: "op-4", lane: "interactive-read", method: "GET", endpointKey: "catalog.timeZones" } });
    expect(await settle(events, (e) => e.type === "failed")).toMatchObject({ final: true });
    await new Promise((resolve) => setTimeout(resolve, 600));
    expect(calls).toBe(1);
  });
  it("N-2: 503 CATALOG_INTEGRITY_UNVERIFIED is fail-closed, not transient: a keyed write is not replayed with its key", async () => {
    const keys: string[] = [];
    const events: OperationEvent[] = [];
    const executor = new OperationExecutor(
      (e) => events.push(e),
      async (_url, init) => {
        keys.push((init.headers as Record<string, string>)["Idempotency-Key"]!);
        return jsonResponse(503, { title: "CATALOG_INTEGRITY_UNVERIFIED", status: 503, retryable: true });
      },
    );
    executor.handle(write("op-5", "idem-c14b-0005"));
    expect(await settle(events, (e) => e.type === "failed")).toMatchObject({ errorCode: "CATALOG_INTEGRITY_UNVERIFIED", status: 503, final: true });
    await new Promise((resolve) => setTimeout(resolve, 600));
    expect(keys).toEqual(["idem-c14b-0005"]);
  });
});
