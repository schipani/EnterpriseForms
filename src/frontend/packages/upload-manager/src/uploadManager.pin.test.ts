import type { ApiClient } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/work-queue";
import { describe, expect, it, vi } from "vitest";
import { createMainThreadDigestService } from "./digestService";
import { UploadManager } from "./uploadManager";

/** BL-DOCSEC-01 DS-2b (contract section 1): the PIN of a Protected upload goes only into the begin request body and is then forgotten. */

const PIN = "482915";
const refusal = (errorCode: string) => new OperationError({ type: "failed", operationId: "x", status: 400, errorCode, retryable: false, problem: { title: errorCode } as never });

function manager(beginError: OperationError) {
  const requests: Record<string, unknown>[] = [];
  const begin = vi.fn(async (request: Record<string, unknown>) => {
    requests.push(request);
    throw beginError;
  });
  const api = { uploads: { begin, get: vi.fn(), cancel: vi.fn(async () => ({ result: undefined, status: 204 })) } } as unknown as ApiClient;
  return { requests, begin, uploads: new UploadManager(api, { digestService: createMainThreadDigestService() }) };
}
const file = () => new File(["abcd"], "a.bin", { type: "application/octet-stream" });
const target = { formRecordId: "rec", fieldDefinitionId: "fld" };
const settle = async (uploads: UploadManager, predicate: () => boolean) => {
  for (let i = 0; i < 100 && !predicate(); i++) {
    await new Promise((resolve) => setTimeout(resolve, 5));
  }
};

describe("UploadManager Protected uploads", () => {
  it("sends the level and the PIN in the begin body only, and keeps the PIN out of every emitted item", async () => {
    const { requests, uploads } = manager(refusal("DOCUMENT_PIN_FAILED"));
    const seen: string[] = [];
    uploads.subscribe((items) => seen.push(JSON.stringify(items)));
    uploads.enqueue([file()], target, { level: "Protected", documentPin: PIN });
    await settle(uploads, () => requests.length > 0 && uploads.snapshot()[0]?.phase === "Failed");
    expect(requests[0]).toMatchObject({ requestedDocumentSecurityLevel: "Protected", documentPin: PIN });
    expect(seen.join("")).not.toContain(PIN);
    expect(JSON.stringify(uploads.snapshot())).not.toContain(PIN);
    expect(uploads.snapshot()[0]).toMatchObject({ phase: "Failed", errorCode: "DOCUMENT_PIN_FAILED", requestedDocumentSecurityLevel: "Protected" });
  });

  it("forgets the PIN after begin returns: a retry without a PIN never reaches the server and never becomes Secured", async () => {
    const { requests, begin, uploads } = manager(refusal("DOCUMENT_PIN_FAILED"));
    const [id] = uploads.enqueue([file()], target, { level: "Protected", documentPin: PIN });
    await settle(uploads, () => uploads.snapshot()[0]?.phase === "Failed");
    uploads.retry(id!);
    await settle(uploads, () => uploads.snapshot()[0]?.errorCode === "DOCUMENT_PIN_MISSING");
    expect(begin).toHaveBeenCalledTimes(1);
    expect(uploads.snapshot()[0]).toMatchObject({ phase: "Failed", errorCode: "DOCUMENT_PIN_MISSING", requestedDocumentSecurityLevel: "Protected" });
    expect(requests.every((r) => r["requestedDocumentSecurityLevel"] === "Protected")).toBe(true);
  });

  it("retries with a freshly supplied PIN, again only in the begin body", async () => {
    const { requests, uploads } = manager(refusal("DOCUMENT_PIN_FAILED"));
    const [id] = uploads.enqueue([file()], target, { level: "Protected", documentPin: PIN });
    await settle(uploads, () => uploads.snapshot()[0]?.phase === "Failed");
    uploads.retry(id!, "739104");
    await settle(uploads, () => requests.length === 2 && uploads.snapshot()[0]?.phase === "Failed");
    expect(requests[1]).toMatchObject({ requestedDocumentSecurityLevel: "Protected", documentPin: "739104" });
  });

  it("sends no PIN for a Secured upload", async () => {
    const { requests, uploads } = manager(refusal("DOCUMENT_SECURITY_LEVEL_NOT_PERMITTED"));
    uploads.enqueue([file()], target, { level: "Secured" });
    await settle(uploads, () => requests.length > 0);
    expect(requests[0]).toMatchObject({ requestedDocumentSecurityLevel: "Secured" });
    expect(requests[0]).not.toHaveProperty("documentPin");
  });
});
