import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { describe, expect, it, vi } from "vitest";
import { createCatalogueApi, normalizeEffectiveOptions } from "./catalogueApi";

function fakeCoordinator(result: unknown = {}) {
  const execute = vi.fn().mockResolvedValue({ result, status: 200 });
  return { coordinator: { execute } as unknown as IRequestCoordinator, execute };
}

describe("catalogue API (registered endpoint keys over the request coordinator)", () => {
  it("reads lookups by endpoint key; time zones in organization context; subdivisions by country; empty filters dropped", async () => {
    const { coordinator, execute } = fakeCoordinator({ effectiveOptions: [], policyRevision: "4", nextCursor: null });
    const api = createCatalogueApi(coordinator);
    expect(await api.lookup("TIME_ZONE", { languageCode: "fr", cursor: undefined })).toEqual({ effectiveOptions: [], policyRevision: 4, nextCursor: null, defaultOptionId: null });
    expect(execute).toHaveBeenLastCalledWith({ lane: "interactive-read", method: "GET", endpointKey: "catalog.timeZones", query: { languageCode: "fr", organizationContext: true } }, undefined);
    await api.lookup("ADMINISTRATIVE_DIVISION", { countryCode: "CA", includeUnavailable: true });
    expect(execute).toHaveBeenLastCalledWith({ lane: "interactive-read", method: "GET", endpointKey: "catalog.administrativeDivisions", query: { includeUnavailable: true, countryCode: "CA" } }, undefined);
    await api.lookup("REGION", {});
    expect(execute).toHaveBeenLastCalledWith({ lane: "interactive-read", method: "GET", endpointKey: "catalog.regions" }, undefined);
    await api.listOptions("list-1", { parentOptionId: "p1" });
    expect(execute).toHaveBeenLastCalledWith({ lane: "interactive-read", method: "GET", endpointKey: "lists.options", pathParams: { optionListId: "list-1" }, query: { parentOptionId: "p1" } }, undefined);
    await expect(api.lookup("FIELD_OPTION", {})).rejects.toThrow();
  });

  it("writes with If-Match (head revision), the given Idempotency-Key and a per-type resource key", async () => {
    const { coordinator, execute } = fakeCoordinator({ results: [], headRevisions: {} });
    const api = createCatalogueApi(coordinator);
    await api.updatePolicies("COUNTRY", { changes: [{ entryId: "e1", isOptionEnabled: false }], reasonText: "r" }, 12, "catalog-key-1");
    expect(execute).toHaveBeenLastCalledWith({ lane: "interactive-write", method: "PUT", endpointKey: "organization.updateCatalogPolicies", pathParams: { catalogTypeKey: "COUNTRY" }, payload: { changes: [{ entryId: "e1", isOptionEnabled: false }], reasonText: "r" }, idempotencyKey: "catalog-key-1", resourceKey: "organization:catalog:COUNTRY", expectedRevision: "12" });
    await api.bulkUpdatePolicies({ changes: [], reasonText: "r", expectedHeadRevisions: { COUNTRY: 12 } }, "catalog-key-2");
    expect(execute).toHaveBeenLastCalledWith(expect.objectContaining({ method: "POST", endpointKey: "organization.bulkUpdateCatalogPolicies", idempotencyKey: "catalog-key-2" }));
    expect(execute.mock.lastCall![0]).not.toHaveProperty("expectedRevision");
    await api.updateListDependencies({ parentOptionListId: "a", childOptionListId: "b", dependencies: [], reasonText: "r" }, 3, "catalog-key-3");
    expect(execute).toHaveBeenLastCalledWith(expect.objectContaining({ method: "PUT", endpointKey: "organization.updateListDependencies", expectedRevision: "3", idempotencyKey: "catalog-key-3" }));
  });

  it("normalizes an older catalogue response without effective options to null (callers keep the earlier behaviour)", () => {
    expect(normalizeEffectiveOptions({})).toEqual({ effectiveOptions: null, policyRevision: null, nextCursor: null, defaultOptionId: null });
  });
});
