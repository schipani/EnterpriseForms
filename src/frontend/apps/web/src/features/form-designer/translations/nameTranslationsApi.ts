import type { ApiResult, EnterpriseFormsV1Components } from "@enterpriseforms/api-client";
import type { useApi } from "@enterpriseforms/app-runtime";

export type FormNameTranslationsResponse = EnterpriseFormsV1Components["schemas"]["FormNameTranslationsResponse"];
export type FormNameTranslationEntryResponse = EnterpriseFormsV1Components["schemas"]["FormNameTranslationEntryResponse"];
export type ReplaceFormNameTranslationsRequest = EnterpriseFormsV1Components["schemas"]["ReplaceFormNameTranslationsRequest"];

/**
 * The two generated-client operations of `GET/PUT /api/v1/form-definitions/{formDefinitionId}/name-translations` (C14 WP4b,
 * design authority; aggregate ETag `"{nameTranslationsRevision}"`, `If-Match` required — 428 when missing, 412 when stale).
 * They are added to `api.forms` by the client owner (request filed by L-PG036: `forms.nameTranslations` and
 * `forms.replaceNameTranslations`, endpoint keys of the same names). Until then the editor reports itself unavailable
 * rather than reaching the network another way (one request coordinator, ADR-PB-007).
 */
export interface NameTranslationsClient {
  nameTranslations: (formDefinitionId: string, signal?: AbortSignal) => Promise<ApiResult<FormNameTranslationsResponse>>;
  /** `expectedRevision` is sent as `If-Match: "{nameTranslationsRevision}"`. */
  replaceNameTranslations: (formDefinitionId: string, request: ReplaceFormNameTranslationsRequest, expectedRevision: string) => Promise<ApiResult<FormNameTranslationsResponse>>;
}

export function nameTranslationsClient(api: ReturnType<typeof useApi>): NameTranslationsClient | null {
  const forms = api.forms as typeof api.forms & Partial<NameTranslationsClient>;
  return typeof forms.nameTranslations === "function" && typeof forms.replaceNameTranslations === "function" ? { nameTranslations: forms.nameTranslations, replaceNameTranslations: forms.replaceNameTranslations } : null;
}
