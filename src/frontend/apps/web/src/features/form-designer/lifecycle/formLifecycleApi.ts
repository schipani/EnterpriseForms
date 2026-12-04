import type { FieldDefinitionResponse, FormDefinitionDetailResponse, FormDefinitionSummaryResponse } from "@enterpriseforms/api-client";
import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C16 (OD-AI-7, OD-AI-8): form archive/unarchive and field lifecycle. The calls go through the app-shell request coordinator
 * (ADR-PB-007) with the registered endpoint keys below; the wire shapes match `ChangeFormArchiveStateRequest` and
 * `ChangeFieldLifecycleRequest` of the business API (the generated client gains them at integration).
 */
export const FORM_LIFECYCLE_ENDPOINTS = {
  list: "forms.list",
  archive: "forms.archive",
  unarchive: "forms.unarchive",
  fieldLifecycle: "forms.changeFieldLifecycle",
} as const;

export type FieldLifecycleStatus = "Available" | "Deprecated" | "Retired";

/** The stable form lifecycle code of an archived form (`FormDefinitionSummaryResponse.lifecycleStatus`). */
export const ARCHIVED_FORM_STATUS = "Archived";

export interface ChangeFormArchiveStateRequest {
  expectedFormDefinitionRevision: number;
  changeReason: string;
  useDevelopmentStepUp: boolean;
}

export interface ChangeFieldLifecycleRequest {
  lifecycleStatus: FieldLifecycleStatus;
  expectedFieldRevision: number;
  changeReason?: string | null;
}

function newIdempotencyKey(prefix: string): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? `${prefix}-${crypto.randomUUID()}` : `${prefix}-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

export function createFormLifecycleApi(coordinator: IRequestCoordinator) {
  return {
    /** The form catalogue; `includeArchived` lists archived forms too (only those the caller may design). */
    list: (includeArchived: boolean, signal?: AbortSignal) =>
      coordinator
        .execute<FormDefinitionSummaryResponse[]>({ lane: "interactive-read", method: "GET", endpointKey: FORM_LIFECYCLE_ENDPOINTS.list, ...(includeArchived ? { query: { includeArchived: true } } : {}) }, signal)
        .then((r) => r.result),
    /** Archive or unarchive; one fresh Idempotency-Key per submission (the coordinator reuses it only for transport retries). */
    changeArchiveState: (formDefinitionId: string, archive: boolean, request: ChangeFormArchiveStateRequest) =>
      coordinator
        .execute<FormDefinitionDetailResponse>({
          lane: "interactive-write",
          method: "POST",
          endpointKey: archive ? FORM_LIFECYCLE_ENDPOINTS.archive : FORM_LIFECYCLE_ENDPOINTS.unarchive,
          pathParams: { formDefinitionId },
          payload: request,
          idempotencyKey: newIdempotencyKey(archive ? "form-archive" : "form-unarchive"),
          resourceKey: `form:${formDefinitionId}`,
        })
        .then((r) => r.result),
    changeFieldLifecycle: (formDefinitionId: string, fieldDefinitionId: string, request: ChangeFieldLifecycleRequest) =>
      coordinator
        .execute<FieldDefinitionResponse>({ lane: "interactive-write", method: "PUT", endpointKey: FORM_LIFECYCLE_ENDPOINTS.fieldLifecycle, pathParams: { formDefinitionId, fieldDefinitionId }, payload: request, resourceKey: `form:${formDefinitionId}` })
        .then((r) => r.result),
  };
}

export type FormLifecycleApi = ReturnType<typeof createFormLifecycleApi>;

/** The form lifecycle operations bound to this tab's request coordinator. */
export function useFormLifecycleApi(): FormLifecycleApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createFormLifecycleApi(coordinator), [coordinator]);
}
