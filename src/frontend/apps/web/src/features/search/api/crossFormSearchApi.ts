import type { FieldSearchResponse } from "@enterpriseforms/api-client";
import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C16 (CLAUDE.md §11 #13 within ADR-PB-004): search across the forms the person may search — "all text fields" (FreeText) or a
 * field concept (Concept) — through the app-shell request coordinator (ADR-PB-007). The wire shapes mirror the server contracts
 * (`CrossFormSearchCapabilitiesResponse`, `CrossFormSearchRequest`); the result is an ordinary `FieldSearchResponse`, and its later pages
 * come from the existing `search.fieldSearchPage` endpoint. Predicate values travel only in the POST body (never a URL or query key).
 */
export const CROSS_FORM_SEARCH_ENDPOINTS = {
  capabilities: "search.crossFormCapabilities",
  search: "search.crossFormSearch",
} as const;

export interface CrossFormSearchConcept {
  fieldConceptId: string;
  conceptDisplayName: string;
  conceptDataType: string;
  operators: string[];
}

export interface CrossFormSearchCapabilities {
  available: boolean;
  unavailableReasonCode: string | null;
  minimumTextLength: number;
  maximumTextLength: number;
  concepts: CrossFormSearchConcept[];
}

export type CrossFormSearchMode = "FreeText" | "Concept";

export interface CrossFormSearchRequest {
  searchMode: CrossFormSearchMode;
  text?: string;
  fieldConceptId?: string;
  operator?: string;
  value?: string;
  lowerBound?: string;
  upperBound?: string;
  recordStatus?: string;
  includeArchived?: boolean;
  includeChildren?: boolean;
  sortBy?: string;
  sortDirection?: string;
  pageSize: number;
}

export const crossFormCapabilitiesQueryKey = ["search", "cross-form-capabilities"] as const;

export function createCrossFormSearchApi(coordinator: IRequestCoordinator) {
  return {
    capabilities: (signal?: AbortSignal) =>
      coordinator.execute<CrossFormSearchCapabilities>({ lane: "interactive-read", method: "GET", endpointKey: CROSS_FORM_SEARCH_ENDPOINTS.capabilities }, signal).then((r) => r.result),
    /** Not idempotency-keyed: a search changes nothing. */
    search: (request: CrossFormSearchRequest) =>
      coordinator.execute<FieldSearchResponse>({ lane: "interactive-read", method: "POST", endpointKey: CROSS_FORM_SEARCH_ENDPOINTS.search, payload: request }).then((r) => r.result),
  };
}

export type CrossFormSearchApi = ReturnType<typeof createCrossFormSearchApi>;

/** The cross-form search operations bound to this tab's request coordinator. */
export function useCrossFormSearchApi(): CrossFormSearchApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createCrossFormSearchApi(coordinator), [coordinator]);
}
