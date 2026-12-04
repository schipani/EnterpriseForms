import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C17 (OD-AI-15): data-governance grants of the FullTenantAuthorized and MigrationPackage export intents.
 *
 * The wire types below mirror the business public contract by hand (one file, so the generated client types can replace them once the
 * OpenAPI artifact carries them). Every decision (roles, self-approval, expiry, target approval, single use, revocation) is the server's.
 */
export type GovernanceIntent = "FullTenantAuthorized" | "MigrationPackage";
export type GrantScopeKind = "Organization" | "Form";
export type GrantStatus = "Requested" | "Approved" | "Rejected" | "Withdrawn" | "Revoked" | "Executed" | "Expired";
export type GrantDecision = "approve" | "approve-target" | "reject" | "withdraw" | "revoke";

export interface DataGovernanceGrantResponse {
  dataGovernanceGrantId: string;
  organizationId: string;
  exportIntent: GovernanceIntent;
  grantScopeKind: GrantScopeKind;
  formDefinitionId?: string | null;
  targetOrganizationId?: string | null;
  recordHistoryIncluded: boolean;
  grantRequestReason: string;
  requestedByDisplayName?: string | null;
  grantRequestedOn: string;
  grantExpiresOn: string;
  grantStatus: GrantStatus;
  approvedByDisplayName?: string | null;
  grantDecidedOn?: string | null;
  targetApproved: boolean;
  executedExportJobId?: string | null;
  grantExecutedOn?: string | null;
  grantRevokedOn?: string | null;
  isCallerRequester: boolean;
  canDecide: boolean;
  canApproveAsTarget: boolean;
  canRevoke: boolean;
  canWithdraw: boolean;
}

export interface CreateDataGovernanceGrantRequest {
  exportIntent: GovernanceIntent;
  grantScopeKind: GrantScopeKind;
  formDefinitionId: string | null;
  targetOrganizationId: string | null;
  recordHistoryIncluded: boolean;
  grantRequestReason: string;
  useDevelopmentStepUp: boolean;
}

/** The members a governance export adds to the export scope and submission (optional until the generated client carries them). */
export interface GovernanceExportFields {
  dataGovernanceGrantId?: string | null;
  recordHistoryIncluded?: boolean;
}

/** The members a governance export adds to the job and preview responses. */
export interface GovernanceJobFields {
  dataGovernanceGrantId?: string | null;
  recordHistoryIncluded?: boolean;
  excludedChallengedRecordCount?: number;
}

export const GRANT_REASON_MINIMUM_LENGTH = 10;
export const GRANT_REASON_MAXIMUM_LENGTH = 500;

export const DATA_GOVERNANCE_ENDPOINTS = {
  list: "dataGovernance.list",
  request: "dataGovernance.request",
  approve: "dataGovernance.approve",
  "approve-target": "dataGovernance.approveTarget",
  reject: "dataGovernance.reject",
  withdraw: "dataGovernance.withdraw",
  revoke: "dataGovernance.revoke",
} as const;

/** Query keys are bound to the organization, so a tenant switch never shows another organization's grants. */
export const dataGovernanceGrantsQueryKey = (organizationId: string | null) => ["exports", organizationId ?? "none", "data-governance-grants"] as const;

export function createDataGovernanceApi(coordinator: IRequestCoordinator) {
  const write = <T>(endpointKey: string, payload: unknown, pathParams?: Record<string, string>) =>
    coordinator
      .execute<T>({ lane: "interactive-write", method: "POST", endpointKey, ...(pathParams ? { pathParams } : {}), payload, resourceKey: `data-governance:${Object.values(pathParams ?? {}).join(":") || "new"}` } as never)
      .then((r) => r.result);
  return {
    list: (signal?: AbortSignal) =>
      coordinator.execute<{ items: DataGovernanceGrantResponse[] }>({ lane: "interactive-read", method: "GET", endpointKey: DATA_GOVERNANCE_ENDPOINTS.list }, signal).then((r) => r.result),
    request: (request: CreateDataGovernanceGrantRequest) => write<DataGovernanceGrantResponse>(DATA_GOVERNANCE_ENDPOINTS.request, request),
    decide: (dataGovernanceGrantId: string, decision: GrantDecision, useDevelopmentStepUp: boolean) =>
      write<DataGovernanceGrantResponse>(DATA_GOVERNANCE_ENDPOINTS[decision], { useDevelopmentStepUp }, { dataGovernanceGrantId }),
  };
}

export type DataGovernanceApi = ReturnType<typeof createDataGovernanceApi>;

export function useDataGovernanceApi(): DataGovernanceApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createDataGovernanceApi(coordinator), [coordinator]);
}

/** A grant the requester can use for an export now: approved (and target-approved when it names a target), not yet executed. */
export function isUsableGrant(grant: DataGovernanceGrantResponse): boolean {
  return grant.isCallerRequester && grant.grantStatus === "Approved" && (!grant.targetOrganizationId || grant.targetApproved);
}
