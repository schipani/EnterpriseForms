import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C16 (CLAUDE.md §2.2 FieldConcepts): the organization's field concepts and the mapping of a field to one, through the app-shell
 * request coordinator (ADR-PB-007). The wire shapes mirror the server contracts (`FieldConceptCatalogueResponse`,
 * `CreateFieldConceptRequest`, `SetFieldConceptRequest`). A concept is search metadata only: it never makes a field searchable or readable.
 */
export const FIELD_CONCEPT_ENDPOINTS = {
  list: "fieldConcepts.list",
  create: "fieldConcepts.create",
  setFieldConcept: "fieldConcepts.setFieldConcept",
} as const;

export interface FieldConcept {
  fieldConceptId: string;
  conceptKey: string;
  conceptDisplayName: string;
  conceptDescription: string;
  conceptDataType: string;
  conceptLifecycleStatus: string;
  fieldConceptRevision: number;
  mappedFieldCount: number | null;
}

export interface FieldConceptMapping {
  fieldDefinitionId: string;
  fieldConceptId: string | null;
  fieldDefinitionRevision: number;
}

export interface FieldConceptCatalogue {
  concepts: FieldConcept[];
  canManage: boolean;
  mappings: FieldConceptMapping[] | null;
}

export interface CreateFieldConceptRequest {
  conceptKey: string;
  conceptDisplayName: string;
  conceptDescription?: string;
  conceptDataType: string;
}

/** The concepts with the mapping of each field of the form (designers of the form). */
export const fieldConceptsQueryKey = (formDefinitionId: string) => ["forms", formDefinitionId, "field-concepts"] as const;

export function createFieldConceptsApi(coordinator: IRequestCoordinator) {
  return {
    list: (formDefinitionId: string, signal?: AbortSignal) =>
      coordinator.execute<FieldConceptCatalogue>({ lane: "interactive-read", method: "GET", endpointKey: FIELD_CONCEPT_ENDPOINTS.list, query: { formDefinitionId } }, signal).then((r) => r.result),
    create: (request: CreateFieldConceptRequest) =>
      coordinator.execute<FieldConcept>({ lane: "interactive-write", method: "POST", endpointKey: FIELD_CONCEPT_ENDPOINTS.create, payload: request, resourceKey: "field-concepts" }).then((r) => r.result),
    setFieldConcept: (formDefinitionId: string, fieldDefinitionId: string, fieldConceptId: string | null, expectedFieldDefinitionRevision: number) =>
      coordinator
        .execute<FieldConceptMapping>({ lane: "interactive-write", method: "PUT", endpointKey: FIELD_CONCEPT_ENDPOINTS.setFieldConcept, pathParams: { formDefinitionId, fieldDefinitionId }, payload: { fieldConceptId, expectedFieldDefinitionRevision }, resourceKey: `form:${formDefinitionId}` })
        .then((r) => r.result),
  };
}

export type FieldConceptsApi = ReturnType<typeof createFieldConceptsApi>;

export function useFieldConceptsApi(): FieldConceptsApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createFieldConceptsApi(coordinator), [coordinator]);
}
