import type { ApiClient } from "@enterpriseforms/api-client";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { describe, expect, it, vi } from "vitest";
import { createCatalogueApi, normalizeEffectiveOptions } from "./catalogueApi";

function fakes(result: unknown = {}) {
  const execute = vi.fn().mockResolvedValue({ result, status: 200 });
  const page = vi.fn().mockResolvedValue({ result, status: 200 });
  const listOptions = vi.fn().mockResolvedValue({ result, status: 200 });
  const api = { catalogue: { page, listOptions } } as unknown as ApiClient;
  return { api: createCatalogueApi(api, { execute } as unknown as IRequestCoordinator), execute, page, listOptions };
}

describe("catalogue API", () => {
  it("reads lookups and list items through the shared typed client only (one fetch path); empty filters dropped", async () => {
    const { api, execute, page, listOptions } = fakes({ effectiveOptions: [], policyRevision: "4", nextCursor: null });
    expect(await api.lookup("TIME_ZONE", { languageCode: "fr", cursor: undefined })).toEqual({ effectiveOptions: [], policyRevision: 4, nextCursor: null, defaultOptionId: null });
    expect(page).toHaveBeenLastCalledWith("catalog.timeZones", { languageCode: "fr", organizationContext: true }, undefined);
    await api.lookup("ADMINISTRATIVE_DIVISION", { countryCode: "CA", includeUnavailable: true });
    expect(page).toHaveBeenLastCalledWith("catalog.administrativeDivisions", { includeUnavailable: true, countryCode: "CA" }, undefined);
    await api.lookup("REGION", {});
    expect(page).toHaveBeenLastCalledWith("catalog.regions", {}, undefined);
    await api.listOptions("list-1", { parentOptionId: "p1" });
    expect(listOptions).toHaveBeenLastCalledWith("list-1", { parentOptionId: "p1" }, undefined);
    expect(execute).not.toHaveBeenCalled();
    await expect(api.lookup("FIELD_OPTION", {})).rejects.toThrow();
  });

  it("writes with If-Match (head revision), the given Idempotency-Key and one serializing resource key for policy writes", async () => {
    const { api, execute } = fakes({ results: [], headRevisions: {} });
    await api.updatePolicies("COUNTRY", { changes: [{ entryId: "e1", isOptionEnabled: false }], reasonText: "r" }, 12, "catalog-key-1");
    expect(execute).toHaveBeenLastCalledWith({ lane: "interactive-write", method: "PUT", endpointKey: "organization.updateCatalogPolicies", pathParams: { catalogTypeKey: "COUNTRY" }, payload: { changes: [{ entryId: "e1", isOptionEnabled: false }], reasonText: "r" }, idempotencyKey: "catalog-key-1", resourceKey: "organization:catalog-policies", expectedRevision: "12" });
    await api.bulkUpdatePolicies({ changes: [], reasonText: "r", expectedHeadRevisions: { COUNTRY: 12 } }, "catalog-key-2");
    expect(execute).toHaveBeenLastCalledWith(expect.objectContaining({ method: "POST", endpointKey: "organization.bulkUpdateCatalogPolicies", idempotencyKey: "catalog-key-2", resourceKey: "organization:catalog-policies" }));
    expect(execute.mock.lastCall![0]).not.toHaveProperty("expectedRevision");
    await api.updateListConfiguration({ optionListId: "L", isListEnabled: false, defaultOptionListItemId: null }, 21, "catalog-key-4");
    expect(execute).toHaveBeenLastCalledWith(expect.objectContaining({ method: "PUT", endpointKey: "organization.updateListConfigurations", expectedRevision: "21", idempotencyKey: "catalog-key-4", resourceKey: "organization:catalog-policies" }));
    await api.catalogLists();
    expect(execute).toHaveBeenLastCalledWith({ lane: "interactive-read", method: "GET", endpointKey: "organization.catalogLists" }, undefined);
    await api.updateListDependencies({ parentOptionListId: "a", childOptionListId: "b", dependencies: [], reasonText: "r" }, 3, "catalog-key-3");
    expect(execute).toHaveBeenLastCalledWith(expect.objectContaining({ method: "PUT", endpointKey: "organization.updateListDependencies", expectedRevision: "3", idempotencyKey: "catalog-key-3" }));
  });

  it("normalizes an older catalogue response without effective options to null (callers keep the earlier behaviour)", () => {
    expect(normalizeEffectiveOptions({})).toEqual({ effectiveOptions: null, policyRevision: null, nextCursor: null, defaultOptionId: null });
  });
});
