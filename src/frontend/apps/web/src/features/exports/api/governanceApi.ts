import type {
  CreateDataGovernanceGrantRequest as GeneratedCreateDataGovernanceGrantRequest,
  DataGovernanceGrantResponse as GeneratedDataGovernanceGrantResponse,
} from "@enterpriseforms/api-client";
import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C17 (OD-AI-15): data-governance grants of the FullTenantAuthorized and MigrationPackage export intents.
 *
 * Wire types come from the generated client; the enumerations (string on the wire) are narrowed to their closed unions here. Every
 * decision (roles, self-approval, expiry, target approval, single use, revocation) is the server's.
 */
export type GovernanceIntent = "FullTenantAuthorized" | "MigrationPackage";
export type GrantScopeKind = "Organization" | "Form";
export type GrantStatus = "Requested" | "Approved" | "Rejected" | "Withdrawn" | "Revoked" | "Executed" | "Expired";
export type GrantDecision = "approve" | "approve-target" | "reject" | "withdraw" | "revoke";

type GrantEnums = { exportIntent: GovernanceIntent; grantScopeKind: GrantScopeKind };
export type DataGovernanceGrantResponse = Omit<GeneratedDataGovernanceGrantResponse, "exportIntent" | "grantScopeKind" | "grantStatus"> & GrantEnums & { grantStatus: GrantStatus };
export type CreateDataGovernanceGrantRequest = Omit<GeneratedCreateDataGovernanceGrantRequest, "exportIntent" | "grantScopeKind"> & GrantEnums;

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
