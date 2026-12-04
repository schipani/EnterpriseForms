import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C16 (C13 WP-0 §18 R4, R14): the import operator operations of Security Administrators and Organization Owners, through the app-shell
 * request coordinator (ADR-PB-007) with the registered endpoint keys below. The wire types mirror the business contract
 * (`EnterpriseForms.Contracts.Features.ImportOperationsResponse` and its records); they move to the generated client when the OpenAPI
 * artifact is regenerated at integration.
 *
 * Every decision is the Authority's (the role, step-up, the two-person rule, expiry); a release is executed from the Authority's evidence only.
 */
export const IMPORT_OPERATIONS_ENDPOINTS = {
  get: "importOperations.get",
  requestRelease: "importOperations.requestRelease",
  requestRotation: "importOperations.requestRotation",
  approve: "importOperations.approve",
  reject: "importOperations.reject",
  withdraw: "importOperations.withdraw",
  execute: "importOperations.execute",
} as const;

export type UnresolvedImportJob = {
  importJobId: string;
  targetFormDefinitionId: string;
  importJobState: string;
  terminalOn: string | null;
  duplicateDetectionEnabled: boolean;
  outcomesProvisional: boolean;
  ledgerUnreconciled: boolean;
  reconciliationStopped: boolean;
  evidenceReconciliationAttemptCount: number;
  approvedKeyedItemCount: number | null;
};

export type ImportOperatorApproval = {
  importOperatorApprovalId: string;
  operatorActionName: "ReleaseImportSourceKeys" | "RotateImportDuplicateMacKey" | string;
  importJobId: string | null;
  expectedMacKeyVersion: number | null;
  requestedByUserId: string;
  requestedByDisplayName: string | null;
  approvalRequestReason: string;
  approvalRequestedOn: string;
  approvalExpiresOn: string;
  approvalStatusName: "Requested" | "Approved" | "Rejected" | "Withdrawn" | "Completed" | "Expired" | string;
  decidedByUserId: string | null;
  decidedByDisplayName: string | null;
  approvalDecidedOn: string | null;
  approvalCompletedOn: string | null;
  completedMacKeyVersion: number | null;
  releasedLedgerEntryCount: number | null;
  isCallerRequester: boolean;
};

export type ImportMacKeyVersion = { macKeyVersion: number; macKeyCreatedOn: string; isCurrent: boolean };

export type ImportOperations = {
  unresolvedJobs: UnresolvedImportJob[];
  approvals: ImportOperatorApproval[];
  currentMacKeyVersion: number;
  macKeyVersions: ImportMacKeyVersion[];
};

/** The query key of the organization's import operations (keyed by organization: a tenant switch never shows another organization's). */
export const importOperationsKey = (organizationId: string | null) => ["import-operations", organizationId ?? "none"] as const;

export function createImportOperationsApi(coordinator: IRequestCoordinator) {
  const resourceKey = "import-operations";
  const write = <T>(endpointKey: string, pathParams: Record<string, string>, payload: unknown) =>
    coordinator.execute<T>({ lane: "interactive-write", method: "POST", endpointKey, pathParams, payload, resourceKey }).then((r) => r.result);
  return {
    get: (signal?: AbortSignal) => coordinator.execute<ImportOperations>({ lane: "interactive-read", method: "GET", endpointKey: IMPORT_OPERATIONS_ENDPOINTS.get }, signal).then((r) => r.result),
    requestRelease: (importJobId: string, approvalRequestReason: string, useDevelopmentStepUp: boolean) =>
      write<ImportOperatorApproval>(IMPORT_OPERATIONS_ENDPOINTS.requestRelease, { importJobId }, { approvalRequestReason, useDevelopmentStepUp }),
    requestRotation: (approvalRequestReason: string, useDevelopmentStepUp: boolean) =>
      write<ImportOperatorApproval>(IMPORT_OPERATIONS_ENDPOINTS.requestRotation, {}, { approvalRequestReason, useDevelopmentStepUp }),
    approve: (importOperatorApprovalId: string, useDevelopmentStepUp: boolean) =>
      write<ImportOperatorApproval>(IMPORT_OPERATIONS_ENDPOINTS.approve, { importOperatorApprovalId }, { useDevelopmentStepUp }),
    reject: (importOperatorApprovalId: string, useDevelopmentStepUp: boolean) =>
      write<ImportOperatorApproval>(IMPORT_OPERATIONS_ENDPOINTS.reject, { importOperatorApprovalId }, { useDevelopmentStepUp }),
    withdraw: (importOperatorApprovalId: string) => write<ImportOperatorApproval>(IMPORT_OPERATIONS_ENDPOINTS.withdraw, { importOperatorApprovalId }, {}),
    execute: (importOperatorApprovalId: string) => write<ImportOperatorApproval>(IMPORT_OPERATIONS_ENDPOINTS.execute, { importOperatorApprovalId }, {}),
  };
}

export type ImportOperationsApi = ReturnType<typeof createImportOperationsApi>;

/** The import operator operations bound to this tab's request coordinator. */
export function useImportOperationsApi(): ImportOperationsApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createImportOperationsApi(coordinator), [coordinator]);
}
