import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * C17 organization offboarding (PB-13): the owner's operations over the app-shell request coordinator (ADR-PB-007). The wire types
 * below mirror the business contract (`OrganizationOffboarding*` in EnterpriseForms.Contracts) by hand, in this one file, until the
 * generated `@enterpriseforms/api-client` includes them (the orchestrator swaps them at integration).
 */
export const ORGANIZATION_OFFBOARDING_ENDPOINTS = {
  get: "organizationOffboarding.get",
  request: "organizationOffboarding.request",
  withdraw: "organizationOffboarding.withdraw",
  receipt: "organizationOffboarding.receipt",
} as const;

export interface OrganizationOffboardingCaseResponse {
  caseId: string;
  state: string;
  interruptedState: string | null;
  nextStage: string | null;
  canWithdraw: boolean;
  requestedByUserId: string;
  requestedByDisplayName: string;
  reason: string;
  requestedOn: string;
  verifiedOn: string | null;
  approvedOn: string | null;
  frozenOn: string | null;
  exportedOn: string | null;
  exportJobId: string | null;
  holdsEvaluatedOn: string | null;
  legalHoldDetermination: string | null;
  revokedOn: string | null;
  dispositionAuthorizedOn: string | null;
  dispositionReportedOn: string | null;
  completedOn: string | null;
  closedOn: string | null;
  closureReason: string | null;
  receiptAvailable: boolean;
  caseRevision: number | string;
}

export interface OrganizationOffboardingStatusResponse {
  case: OrganizationOffboardingCaseResponse | null;
  canRequest: boolean;
  stepUpOperational: boolean;
}

export interface OrganizationOffboardingReceiptClassResponse {
  className: string;
  status: string;
  scheduledDeletionOn: string | null;
  evidenceSource: string;
  deletedCount: number | string | null;
  retainedCount: number | string | null;
  noteCode: string | null;
}

export interface OrganizationOffboardingReceiptResponse {
  caseId: string;
  receiptJson: string;
  receiptSha256: string;
  classes: OrganizationOffboardingReceiptClassResponse[];
  attestations: Array<{ platformOperatorId: string; evidenceSha256: string; recordedOn: string }>;
  completedOn: string;
}

export const offboardingQueryKey = ["organization", "offboarding"] as const;

function newIdempotencyKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? `offboarding-${crypto.randomUUID()}` : `offboarding-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

export function createOffboardingApi(coordinator: IRequestCoordinator) {
  return {
    get: (signal?: AbortSignal) =>
      coordinator.execute<OrganizationOffboardingStatusResponse>({ lane: "interactive-read", method: "GET", endpointKey: ORGANIZATION_OFFBOARDING_ENDPOINTS.get }, signal).then((r) => r.result),
    /** One fresh Idempotency-Key per submission (the coordinator reuses it only for transport retries). */
    request: (reason: string, useDevelopmentStepUp: boolean) =>
      coordinator
        .execute<OrganizationOffboardingStatusResponse>({ lane: "security", method: "POST", endpointKey: ORGANIZATION_OFFBOARDING_ENDPOINTS.request, payload: { reason, useDevelopmentStepUp }, idempotencyKey: newIdempotencyKey(), resourceKey: "organization-offboarding" })
        .then((r) => r.result),
    withdraw: (caseId: string, reason: string, useDevelopmentStepUp: boolean) =>
      coordinator
        .execute<OrganizationOffboardingStatusResponse>({ lane: "security", method: "POST", endpointKey: ORGANIZATION_OFFBOARDING_ENDPOINTS.withdraw, pathParams: { caseId }, payload: { reason, useDevelopmentStepUp }, resourceKey: "organization-offboarding" })
        .then((r) => r.result),
    receipt: (caseId: string, signal?: AbortSignal) =>
      coordinator.execute<OrganizationOffboardingReceiptResponse>({ lane: "interactive-read", method: "GET", endpointKey: ORGANIZATION_OFFBOARDING_ENDPOINTS.receipt, pathParams: { caseId } }, signal).then((r) => r.result),
  };
}

export type OffboardingApi = ReturnType<typeof createOffboardingApi>;

export function useOffboardingApi(): OffboardingApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createOffboardingApi(coordinator), [coordinator]);
}
