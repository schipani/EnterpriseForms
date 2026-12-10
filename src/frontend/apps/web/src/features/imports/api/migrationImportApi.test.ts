import { describe, expect, it } from "vitest";
import { ENDPOINTS } from "@enterpriseforms/work-queue";
import { createMigrationImportApi } from "./migrationImportApi";

/** Phase C17: the migration import calls go through the request coordinator only, to registered endpoints, with If-Match and the right lanes. */
describe("migration import api", () => {
  const recorded: Record<string, unknown>[] = [];
  const coordinator = { execute: (operation: Record<string, unknown>) => { recorded.push(operation); return Promise.resolve({ result: {} }); } } as never;
  const api = createMigrationImportApi(coordinator);

  it("uses registered endpoints, the security lane for approval and the job ETag as If-Match", async () => {
    recorded.length = 0;
    await api.create("key-1");
    await api.chunk("j1", 2, new ArrayBuffer(4));
    await api.updateMapping("j1", [{ principalKind: "User", sourcePrincipalId: "s1", targetPrincipalId: null }], '"j1:3"');
    await api.approve("j1", '"j1:4"', true);
    await api.approve("j1", '"j1:5"', true, "ab".repeat(32));
    await api.advance("j1");
    for (const operation of recorded) expect(Object.keys(ENDPOINTS)).toContain(operation["endpointKey"]);
    expect(recorded[0]).toMatchObject({ method: "POST", idempotencyKey: "key-1" });
    expect(recorded[1]).toMatchObject({ lane: "file-transfer", pathParams: { migrationImportJobId: "j1", chunkNumber: "2" }, idempotencyKey: "j1:2" });
    expect(recorded[2]).toMatchObject({ method: "PUT", expectedRevision: "j1:3", payload: { entries: [{ principalKind: "User", sourcePrincipalId: "s1", targetPrincipalId: null }] } });
    expect(recorded[3]).toMatchObject({ lane: "security", expectedRevision: "j1:4", payload: { useDevelopmentStepUp: true } });
    expect(recorded[4]).toMatchObject({ lane: "security", payload: { useDevelopmentStepUp: true, acknowledgedPartialPackageManifestSha256Hex: "ab".repeat(32) } });
    expect(recorded[5]).toMatchObject({ lane: "file-transfer", endpointKey: "migrationImports.advance" });
  });
});
