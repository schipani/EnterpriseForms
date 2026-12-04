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
  update: "fieldConcepts.update",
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

export interface UpdateFieldConceptRequest {
  expectedFieldConceptRevision: number;
  conceptDisplayName?: string;
  conceptDescription?: string;
  conceptLifecycleStatus?: "Active" | "Retired";
}

/** All concepts of the organization (organization designers only). */
export const organizationFieldConceptsQueryKey = ["field-concepts"] as const;

export function createFieldConceptsApi(coordinator: IRequestCoordinator) {
  return {
    list: (formDefinitionId: string, signal?: AbortSignal) =>
      coordinator.execute<FieldConceptCatalogue>({ lane: "interactive-read", method: "GET", endpointKey: FIELD_CONCEPT_ENDPOINTS.list, query: { formDefinitionId } }, signal).then((r) => r.result),
    /** Without a form: the organization's concepts with their mapped-field counts (organization design permission; 403 otherwise). */
    listAll: (signal?: AbortSignal) =>
      coordinator.execute<FieldConceptCatalogue>({ lane: "interactive-read", method: "GET", endpointKey: FIELD_CONCEPT_ENDPOINTS.list }, signal).then((r) => r.result),
    /** Rename, describe, retire or reactivate (optimistic on the concept revision; key and data type are permanent). */
    update: (fieldConceptId: string, request: UpdateFieldConceptRequest) =>
      coordinator
        .execute<FieldConcept>({ lane: "interactive-write", method: "PATCH", endpointKey: FIELD_CONCEPT_ENDPOINTS.update, pathParams: { fieldConceptId }, payload: request, resourceKey: `field-concept:${fieldConceptId}` })
        .then((r) => r.result),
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
