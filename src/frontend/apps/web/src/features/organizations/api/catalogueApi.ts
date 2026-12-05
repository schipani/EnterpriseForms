import type { ApiClient, CatalogLookupQuery, EnterpriseFormsV1Components } from "@enterpriseforms/api-client";
import { useApi, useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

type S = EnterpriseFormsV1Components["schemas"];

export type CatalogOptionResponse = S["CatalogOptionResponse"];
export type CatalogOptionsResponse = S["CatalogOptionsResponse"];
export type CatalogOptionPoliciesResponse = S["CatalogOptionPoliciesResponse"];
export type CatalogOptionPolicyResponse = S["CatalogOptionPolicyResponse"];
export type UpdateCatalogOptionPoliciesRequest = S["UpdateCatalogOptionPoliciesRequest"];
export type CatalogPolicyBulkUpdateRequest = S["CatalogPolicyBulkUpdateRequest"];
export type CatalogPolicyUpdateResponse = S["CatalogPolicyUpdateResponse"];
export type ListDependenciesResponse = S["ListDependenciesResponse"];
export type ListDependencyMapResponse = S["ListDependencyMapResponse"];
export type ListOptionDependencyResponse = S["ListOptionDependencyResponse"];
export type UpdateListDependenciesRequest = S["UpdateListDependenciesRequest"];
export type CatalogListsResponse = S["CatalogListsResponse"];
export type CatalogListResponse = S["CatalogListResponse"];
export type UpdateListConfigurationRequest = S["UpdateListConfigurationRequest"];
export type { CatalogLookupQuery };

/** The closed set of organization catalogue types (`catalog_type_key`, WP-0 §3.2), in the order PG-044 presents them. */
export const CATALOG_TYPE_KEYS = ["REGION", "COUNTRY", "ADMINISTRATIVE_DIVISION", "TIME_ZONE", "LANGUAGE", "DATE_FORMAT", "NUMBER_FORMAT", "LIST_OPTION", "FIELD_OPTION"] as const;
export type CatalogTypeKey = (typeof CATALOG_TYPE_KEYS)[number];

/** The three configuration heads beside the nine policy heads (delta review M5). */
export const ORGANIZATION_DEFAULTS_HEAD = "ORGANIZATION_DEFAULTS";
export const LIST_DEPENDENCY_HEAD = "LIST_DEPENDENCY";

/** Filters of the OrganizationOwner's policy list of one type (PG-044). */
export type CatalogPolicyQuery = {
  search?: string | undefined;
  parentKey?: string | undefined;
  optionListId?: string | undefined;
  formDefinitionId?: string | undefined;
  /** Only enabled or only disabled entries (server-side; omitted: all). The counts in the answer then describe this filtered set. */
  status?: "Enabled" | "Disabled" | undefined;
  languageCode?: string | undefined;
  cursor?: string | undefined;
  pageSize?: number | undefined;
};

export type ListDependencyQuery = { parentOptionListId?: string | undefined; childOptionListId?: string | undefined; languageCode?: string | undefined; cursor?: string | undefined; pageSize?: number | undefined };

/**
 * One page of effective options of any lookup, normalized: the C14b `CatalogOptionsResponse` and the five pre-C14b catalogue responses
 * (which carry `effectiveOptions` and `policyRevision` only when the server already implements C14b). `effectiveOptions` is null when
 * the server did not send them (an older server): callers then keep their pre-C14b behaviour.
 */
export type EffectiveOptionsPage = { effectiveOptions: CatalogOptionResponse[] | null; policyRevision: number | null; nextCursor: string | null; defaultOptionId: string | null };

type LegacyCatalogEnvelope = { effectiveOptions?: CatalogOptionResponse[] | null; policyRevision?: number | string | null; nextCursor?: string | null; defaultOptionId?: string | null };

type LookupEndpoint = Parameters<ApiClient["catalogue"]["page"]>[0];

const LOOKUP_ENDPOINTS: Partial<Record<CatalogTypeKey, LookupEndpoint>> = {
  REGION: "catalog.regions",
  COUNTRY: "catalog.countries",
  ADMINISTRATIVE_DIVISION: "catalog.administrativeDivisions",
  TIME_ZONE: "catalog.timeZones",
  LANGUAGE: "catalog.languages",
  DATE_FORMAT: "catalog.dateFormats",
  NUMBER_FORMAT: "catalog.numberFormats",
};

/** One resource key for every catalogue policy and list-configuration write, so the coordinator serializes them (review N-13). */
const POLICY_RESOURCE = "organization:catalog-policies";

function compact<T extends Record<string, string | number | boolean | undefined>>(query: T): Partial<T> {
  const out: Record<string, string | number | boolean> = {};
  for (const [name, value] of Object.entries(query)) {
    if (value !== undefined && value !== "") {
      out[name] = value;
    }
  }
  return out as Partial<T>;
}

export function normalizeEffectiveOptions(response: LegacyCatalogEnvelope): EffectiveOptionsPage {
  return {
    effectiveOptions: Array.isArray(response.effectiveOptions) ? response.effectiveOptions : null,
    policyRevision: response.policyRevision === null || response.policyRevision === undefined ? null : Number(response.policyRevision),
    nextCursor: response.nextCursor ?? null,
    defaultOptionId: response.defaultOptionId ?? null,
  };
}

/** A fresh Idempotency-Key for one intended command (the caller keeps it for transport retries of the same payload). */
export function newIdempotencyKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? `catalog-${crypto.randomUUID()}` : `catalog-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

/**
 * The catalogue operations of the organizations feature (PG-043/044/045). Picker lookups and list items go through the shared typed
 * client (`api.catalogue.page` / `api.catalogue.listOptions`), the one fetch path every feature uses. The OrganizationOwner's
 * administration operations (availability policies, list configurations, list dependencies) are used by this feature only and have no
 * shared-client methods, so they are typed here over the same app-shell request coordinator (ADR-PB-007), each naming a registered
 * endpoint key. Writes carry `If-Match` (head revision) and an `Idempotency-Key`; the server decides everything.
 */
export function createCatalogueApi(api: ApiClient, coordinator: IRequestCoordinator) {
  const read = <T>(endpointKey: string, pathParams: Record<string, string> | undefined, query: Record<string, string | number | boolean | undefined>, signal?: AbortSignal) => {
    const compacted = compact(query);
    return coordinator.execute<T>({ lane: "interactive-read", method: "GET", endpointKey, ...(pathParams ? { pathParams } : {}), ...(Object.keys(compacted).length > 0 ? { query: compacted } : {}) }, signal).then((r) => r.result);
  };
  const write = <T>(method: "PUT" | "POST", endpointKey: string, pathParams: Record<string, string> | undefined, payload: unknown, idempotencyKey: string, resourceKey: string, expectedRevision?: number) =>
    coordinator
      .execute<T>({
        lane: "interactive-write",
        method,
        endpointKey,
        ...(pathParams ? { pathParams } : {}),
        payload,
        idempotencyKey,
        resourceKey,
        ...(expectedRevision !== undefined ? { expectedRevision: String(expectedRevision) } : {}),
      })
      .then((r) => r.result);

  return {
    /** Effective options of a reference catalogue lookup (shared client), in server order (the client never re-sorts). */
    lookup: (catalogTypeKey: CatalogTypeKey, query: CatalogLookupQuery & { countryCode?: string | undefined }, signal?: AbortSignal): Promise<EffectiveOptionsPage> => {
      const endpointKey = LOOKUP_ENDPOINTS[catalogTypeKey];
      if (!endpointKey) {
        return Promise.reject(new Error(`no lookup for ${catalogTypeKey}`));
      }
      const { countryCode, ...rest } = query;
      const typed = catalogTypeKey === "TIME_ZONE" ? { ...rest, organizationContext: true } : catalogTypeKey === "ADMINISTRATIVE_DIVISION" ? { ...rest, countryCode } : rest;
      return api.catalogue.page<LegacyCatalogEnvelope>(endpointKey, compact(typed), signal).then((r) => normalizeEffectiveOptions(r.result));
    },
    /** Items of a global or organization list (shared client), optionally the children of `parentOptionId`. */
    listOptions: (optionListId: string, query: CatalogLookupQuery & { parentOptionId?: string | undefined }, signal?: AbortSignal): Promise<EffectiveOptionsPage> =>
      api.catalogue.listOptions(optionListId, compact(query), signal).then((r) => normalizeEffectiveOptions(r.result)),
    /** The OrganizationOwner's availability policy of one type (ETag = head revision = `policyRevision`). */
    policies: (catalogTypeKey: CatalogTypeKey, query: CatalogPolicyQuery, signal?: AbortSignal) => read<CatalogOptionPoliciesResponse>("organization.catalogPolicies", { catalogTypeKey }, query, signal),
    /** Changes of one type: If-Match with the type's head revision, an Idempotency-Key and a required reason. */
    updatePolicies: (catalogTypeKey: CatalogTypeKey, request: UpdateCatalogOptionPoliciesRequest, expectedRevision: number, idempotencyKey: string) =>
      write<CatalogPolicyUpdateResponse>("PUT", "organization.updateCatalogPolicies", { catalogTypeKey }, request, idempotencyKey, POLICY_RESOURCE, expectedRevision),
    /** One atomic command over several types and default replacements (expected head revisions in the body; no If-Match). */
    bulkUpdatePolicies: (request: CatalogPolicyBulkUpdateRequest, idempotencyKey: string) => write<CatalogPolicyUpdateResponse>("POST", "organization.bulkUpdateCatalogPolicies", undefined, request, idempotencyKey, POLICY_RESOURCE),
    /** The lists the OrganizationOwner governs with their configuration; `policyRevision` = ORGANIZATION_DEFAULTS head, `listOptionPolicyRevision` = LIST_OPTION head. */
    catalogLists: (signal?: AbortSignal) => read<CatalogListsResponse>("organization.catalogLists", undefined, {}, signal),
    /** One list's enablement and default item (If-Match: ORGANIZATION_DEFAULTS head revision). */
    updateListConfiguration: (request: UpdateListConfigurationRequest, expectedRevision: number, idempotencyKey: string) =>
      write<CatalogListsResponse>("PUT", "organization.updateListConfigurations", undefined, request, idempotencyKey, POLICY_RESOURCE, expectedRevision),
    /** The maps the caller may manage, or (with both list ids) that map's dependencies; `policyRevision` is the LIST_DEPENDENCY head. */
    listDependencies: (query: ListDependencyQuery, signal?: AbortSignal) => read<ListDependenciesResponse>("organization.listDependencies", undefined, query, signal),
    /** Replaces the organization's own associations of one map (If-Match: LIST_DEPENDENCY head revision). */
    updateListDependencies: (request: UpdateListDependenciesRequest, expectedRevision: number, idempotencyKey: string) =>
      write<ListDependenciesResponse>("PUT", "organization.updateListDependencies", undefined, request, idempotencyKey, "organization:catalog-list-dependencies", expectedRevision),
  };
}

export type CatalogueApi = ReturnType<typeof createCatalogueApi>;

/** The catalogue operations bound to this tab's typed client and request coordinator. */
export function useCatalogueApi(): CatalogueApi {
  const api = useApi();
  const { coordinator } = useRuntime();
  return useMemo(() => createCatalogueApi(api, coordinator), [api, coordinator]);
}
