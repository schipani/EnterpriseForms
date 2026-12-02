import type { EnterpriseFormsV1Components } from "@enterpriseforms/api-client";
import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator, OperationLane } from "@enterpriseforms/work-queue";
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

/** The closed set of organization catalogue types (`catalog_type_key`, WP-0 §3.2), in the order PG-044 presents them. */
export const CATALOG_TYPE_KEYS = ["REGION", "COUNTRY", "ADMINISTRATIVE_DIVISION", "TIME_ZONE", "LANGUAGE", "DATE_FORMAT", "NUMBER_FORMAT", "LIST_OPTION", "FIELD_OPTION"] as const;
export type CatalogTypeKey = (typeof CATALOG_TYPE_KEYS)[number];

/** The three configuration heads beside the nine policy heads (delta review M5). */
export const ORGANIZATION_DEFAULTS_HEAD = "ORGANIZATION_DEFAULTS";
export const LIST_DEPENDENCY_HEAD = "LIST_DEPENDENCY";

/** Query of a picker lookup (`effectiveOptions`); `includeUnavailable` adds the organization-disabled group (search pickers only). */
export type CatalogLookupQuery = { languageCode?: string | undefined; includeUnavailable?: boolean | undefined; cursor?: string | undefined; pageSize?: number | undefined };

/** Filters of the OrganizationOwner's policy list of one type (PG-044). */
export type CatalogPolicyQuery = {
  search?: string | undefined;
  parentKey?: string | undefined;
  optionListId?: string | undefined;
  formDefinitionId?: string | undefined;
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

const LOOKUP_ENDPOINTS: Partial<Record<CatalogTypeKey, string>> = {
  REGION: "catalog.regions",
  COUNTRY: "catalog.countries",
  ADMINISTRATIVE_DIVISION: "catalog.administrativeDivisions",
  TIME_ZONE: "catalog.timeZones",
  LANGUAGE: "catalog.languages",
  DATE_FORMAT: "catalog.dateFormats",
  NUMBER_FORMAT: "catalog.numberFormats",
};

function compact(query: Record<string, string | number | boolean | undefined>): Record<string, string | number | boolean> | undefined {
  const out: Record<string, string | number | boolean> = {};
  for (const [name, value] of Object.entries(query)) {
    if (value !== undefined && value !== "") {
      out[name] = value;
    }
  }
  return Object.keys(out).length > 0 ? out : undefined;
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
 * Typed C14b catalogue operations of the organizations feature (PG-043/044/045) over the app-shell request coordinator (ADR-PB-007):
 * every call names a registered endpoint key of the generated `/api/v1` contract (WP-A1) and a lane; nothing else reaches the network.
 * Writes carry `If-Match` (head revision) and an `Idempotency-Key`; the server decides everything (Authority permission, head
 * verification, availability, ordering). Feature-local because the shared API-client facade has no C14b methods yet (reported gap).
 */
export function createCatalogueApi(coordinator: IRequestCoordinator) {
  const read = <T>(endpointKey: string, pathParams: Record<string, string> | undefined, query: Record<string, string | number | boolean | undefined>, signal?: AbortSignal, lane: OperationLane = "interactive-read") => {
    const compacted = compact(query);
    return coordinator.execute<T>({ lane, method: "GET", endpointKey, ...(pathParams ? { pathParams } : {}), ...(compacted ? { query: compacted } : {}) }, signal).then((r) => r.result);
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
    /** Effective options of a reference catalogue lookup, in server order (the client never re-sorts). */
    lookup: (catalogTypeKey: CatalogTypeKey, query: CatalogLookupQuery & { countryCode?: string | undefined }, signal?: AbortSignal): Promise<EffectiveOptionsPage> => {
      const endpointKey = LOOKUP_ENDPOINTS[catalogTypeKey];
      if (!endpointKey) {
        return Promise.reject(new Error(`no lookup for ${catalogTypeKey}`));
      }
      const { countryCode, ...rest } = query;
      const typed = catalogTypeKey === "TIME_ZONE" ? { ...rest, organizationContext: true } : catalogTypeKey === "ADMINISTRATIVE_DIVISION" ? { ...rest, countryCode } : rest;
      return read<LegacyCatalogEnvelope>(endpointKey, undefined, typed, signal).then(normalizeEffectiveOptions);
    },
    /** Items of a global or organization list (another organization's list is 404), optionally the children of `parentOptionId`. */
    listOptions: (optionListId: string, query: CatalogLookupQuery & { parentOptionId?: string | undefined }, signal?: AbortSignal): Promise<EffectiveOptionsPage> =>
      read<CatalogOptionsResponse>("lists.options", { optionListId }, query, signal).then(normalizeEffectiveOptions),
    /** The OrganizationOwner's availability policy of one type (ETag = head revision = `policyRevision`). */
    policies: (catalogTypeKey: CatalogTypeKey, query: CatalogPolicyQuery, signal?: AbortSignal) =>
      read<CatalogOptionPoliciesResponse>("organization.catalogPolicies", { catalogTypeKey }, query, signal),
    /** Changes of one type: If-Match with the type's head revision, an Idempotency-Key and a required reason. */
    updatePolicies: (catalogTypeKey: CatalogTypeKey, request: UpdateCatalogOptionPoliciesRequest, expectedRevision: number, idempotencyKey: string) =>
      write<CatalogPolicyUpdateResponse>("PUT", "organization.updateCatalogPolicies", { catalogTypeKey }, request, idempotencyKey, `organization:catalog:${catalogTypeKey}`, expectedRevision),
    /** One atomic command over several types and default replacements (expected head revisions in the body; no If-Match). */
    bulkUpdatePolicies: (request: CatalogPolicyBulkUpdateRequest, idempotencyKey: string) =>
      write<CatalogPolicyUpdateResponse>("POST", "organization.bulkUpdateCatalogPolicies", undefined, request, idempotencyKey, "organization:catalog:bulk"),
    /** The maps the caller may manage, or (with both list ids) that map's dependencies; `policyRevision` is the LIST_DEPENDENCY head. */
    listDependencies: (query: ListDependencyQuery, signal?: AbortSignal) => read<ListDependenciesResponse>("organization.listDependencies", undefined, query, signal),
    /** Replaces the organization's own associations of one map (If-Match: LIST_DEPENDENCY head revision). */
    updateListDependencies: (request: UpdateListDependenciesRequest, expectedRevision: number, idempotencyKey: string) =>
      write<ListDependenciesResponse>("PUT", "organization.updateListDependencies", undefined, request, idempotencyKey, "organization:catalog:list-dependencies", expectedRevision),
  };
}

export type CatalogueApi = ReturnType<typeof createCatalogueApi>;

/** The catalogue operations bound to this tab's request coordinator. */
export function useCatalogueApi(): CatalogueApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createCatalogueApi(coordinator), [coordinator]);
}
