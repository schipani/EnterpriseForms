import type { RecordSecurityResponse } from "@enterpriseforms/api-client";
import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C15 outstanding: record security policy (form and organization) and lost-passphrase recovery requests.
 *
 * The wire types below mirror the business public contract by hand (one file, so the generated client types can replace them once the
 * OpenAPI artifact carries them). No call here ever carries a passphrase; the rotate-after-recovery command stays in `recordSecurityApi`.
 */
export type ChallengeRequirement = "Optional" | "Required";
export type DiscoveryMode = "AuthorizedListing" | "Concealed";
export type RecoveryStatus = "Requested" | "Approved" | "Rejected" | "Withdrawn" | "Expired" | "Completed";

export interface FormSecurityPolicyResponse {
  organizationId?: string;
  formDefinitionId: string;
  formChallengeRequirement: ChallengeRequirement;
  formDiscoveryMode: DiscoveryMode;
  organizationChallengeRequirement: ChallengeRequirement;
  organizationDiscoveryMode: DiscoveryMode;
  effectiveChallengeRequirement: ChallengeRequirement;
  effectiveDiscoveryMode: DiscoveryMode;
  formPolicyRevision: number | string;
  canManagePolicy: boolean;
}

export interface OrganizationRecordSecurityPolicyResponse {
  organizationId?: string;
  challengeRequirement: ChallengeRequirement;
  discoveryMode: DiscoveryMode;
  policyRevision: number | string;
  canManagePolicy: boolean;
}

export interface SecurityPolicyRequest {
  challengeRequirement: ChallengeRequirement;
  discoveryMode: DiscoveryMode;
  expectedPolicyRevision?: number;
  useDevelopmentStepUp: boolean;
}

export interface RecoveryRequestListItem {
  recordChallengeRecoveryRequestId: string;
  formRecordId: string;
  requestedByDisplayName: string;
  recoveryRequestReason: string;
  recoveryRequestedOn: string;
  recoveryRequestExpiresOn: string;
  recoveryStatusName: RecoveryStatus;
}

export interface RecoveryRequestSummary {
  recordChallengeRecoveryRequestId: string;
  recoveryStatusName: RecoveryStatus;
  recoveryRequestExpiresOn: string;
  recoveryCompletionDeadline?: string | null;
  isCallerRequester: boolean;
}

/** The record security state with the C15-outstanding members (optional until the generated client carries them). */
export type RecordSecurityDetail = RecordSecurityResponse & {
  effectiveChallengeRequirement?: ChallengeRequirement;
  effectiveDiscoveryMode?: DiscoveryMode;
  isSetupRequired?: boolean;
  recoveryRequest?: RecoveryRequestSummary | null;
};

export const RECORD_SECURITY_POLICY_ENDPOINTS = {
  formPolicyGet: "recordSecurity.formPolicyGet",
  formPolicyPut: "recordSecurity.formPolicyPut",
  organizationPolicyGet: "recordSecurity.organizationPolicyGet",
  organizationPolicyPut: "recordSecurity.organizationPolicyPut",
  requestRecovery: "recordSecurity.requestRecovery",
  listRecoveryRequests: "recordSecurity.listRecoveryRequests",
  approveRecovery: "recordSecurity.approveRecovery",
  rejectRecovery: "recordSecurity.rejectRecovery",
  withdrawRecovery: "recordSecurity.withdrawRecovery",
} as const;

export const formSecurityPolicyQueryKey = (formDefinitionId: string) => ["form-security-policy", formDefinitionId] as const;
export const organizationRecordSecurityPolicyQueryKey = ["organization", "record-security-policy"] as const;
export const recoveryRequestsQueryKey = ["organization", "record-challenge-recovery-requests"] as const;

function newIdempotencyKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? `record-security-${crypto.randomUUID()}` : `record-security-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

export function createRecordSecurityPolicyApi(coordinator: IRequestCoordinator) {
  const write = <T>(method: "PUT" | "POST", endpointKey: string, payload: unknown, pathParams?: Record<string, string>) =>
    coordinator.execute<T>({ lane: "interactive-write", method, endpointKey, ...(pathParams ? { pathParams } : {}), payload, idempotencyKey: newIdempotencyKey(), resourceKey: `record-security-policy:${endpointKey}:${Object.values(pathParams ?? {}).join(":")}` } as never).then((r) => r.result);
  return {
    getFormPolicy: (formDefinitionId: string, signal?: AbortSignal) =>
      coordinator.execute<FormSecurityPolicyResponse>({ lane: "interactive-read", method: "GET", endpointKey: RECORD_SECURITY_POLICY_ENDPOINTS.formPolicyGet, pathParams: { formDefinitionId } }, signal).then((r) => r.result),
    putFormPolicy: (formDefinitionId: string, request: SecurityPolicyRequest) => write<FormSecurityPolicyResponse>("PUT", RECORD_SECURITY_POLICY_ENDPOINTS.formPolicyPut, request, { formDefinitionId }),
    getOrganizationPolicy: (signal?: AbortSignal) =>
      coordinator.execute<OrganizationRecordSecurityPolicyResponse>({ lane: "interactive-read", method: "GET", endpointKey: RECORD_SECURITY_POLICY_ENDPOINTS.organizationPolicyGet }, signal).then((r) => r.result),
    putOrganizationPolicy: (request: SecurityPolicyRequest) => write<OrganizationRecordSecurityPolicyResponse>("PUT", RECORD_SECURITY_POLICY_ENDPOINTS.organizationPolicyPut, request),
    requestRecovery: (formRecordId: string, recoveryRequestReason: string) => write<RecoveryRequestSummary>("POST", RECORD_SECURITY_POLICY_ENDPOINTS.requestRecovery, { recoveryRequestReason }, { formRecordId }),
    listRecoveryRequests: (signal?: AbortSignal) =>
      coordinator
        .execute<{ items: RecoveryRequestListItem[] }>({ lane: "interactive-read", method: "GET", endpointKey: RECORD_SECURITY_POLICY_ENDPOINTS.listRecoveryRequests, query: { status: "Requested" } }, signal)
        .then((r) => r.result),
    decideRecovery: (recoveryRequestId: string, decision: "approve" | "reject" | "withdraw", useDevelopmentStepUp: boolean) =>
      write<unknown>("POST", decision === "approve" ? RECORD_SECURITY_POLICY_ENDPOINTS.approveRecovery : decision === "reject" ? RECORD_SECURITY_POLICY_ENDPOINTS.rejectRecovery : RECORD_SECURITY_POLICY_ENDPOINTS.withdrawRecovery, { useDevelopmentStepUp }, { recoveryRequestId }),
  };
}

export type RecordSecurityPolicyApi = ReturnType<typeof createRecordSecurityPolicyApi>;

export function useRecordSecurityPolicyApi(): RecordSecurityPolicyApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createRecordSecurityPolicyApi(coordinator), [coordinator]);
}
