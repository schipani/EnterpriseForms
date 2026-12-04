import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C17 (OD-AI-15, OD-AI-16): migration package imports. The wire types mirror the business public contract
 * (`MigrationImportContracts.cs`) by hand, in one file, so the generated client types can replace them once the OpenAPI artifact carries
 * them. Every decision is the server's and the Authority's; this module only sends the importer's choices.
 */
export type MigrationImportState = "Created" | "Verified" | "MappingApproved" | "Running" | "Completed" | "PartiallyCompleted" | "Failed" | "Cancelled";

export interface MigrationImportIssue {
  sourceEntityId: string;
  code: string;
}

export interface MigrationImportJob {
  migrationImportJobId: string;
  migrationJobState: MigrationImportState;
  migrationJobRevision: number | string;
  eTag: string;
  packageBytes: number | string;
  receivedChunkCount: number;
  receivedChunkNumbers: number[];
  sourceOrganizationId?: string | null;
  isCrossOrganization: boolean;
  packageIntent?: string | null;
  formCount: number;
  versionCount: number;
  recordCount: number;
  historyRevisionCount: number;
  documentCount: number;
  identityClaimCount: number;
  mappingSaved: boolean;
  mappingApprovedOn?: string | null;
  importedFormCount: number;
  publishedVersionCount: number;
  importedRecordCount: number;
  importedRevisionCount: number;
  appliedOwnerCount: number;
  ignoredClaimCount: number;
  failedItemCount: number;
  skippedDocumentCount: number;
  skippedValueCount: number;
  excludedChallengedRecordCount: number;
  lastErrorCode?: string | null;
  createdOn: string;
  terminalOn?: string | null;
  issues: MigrationImportIssue[];
}

export type MigrationClaimUsage = "Owner" | "ChildOwner" | "CreatedBy" | "RevisionActor";

export interface MigrationIdentityClaim {
  principalKind: "User" | "Team";
  sourcePrincipalId: string;
  displayNameClaim?: string | null;
  emailAddressClaim?: string | null;
  subjectIdentifierClaim?: string | null;
  usages: MigrationClaimUsage[];
  recordCount: number;
  targetPrincipalId?: string | null;
  targetAvailable?: boolean | null;
}

export interface MigrationIdentityMapping {
  migrationImportJobId: string;
  claims: MigrationIdentityClaim[];
  callerMayApproveOwnerMappings: boolean;
  eTag: string;
}

export interface MigrationIdentityMappingEntry {
  principalKind: "User" | "Team";
  sourcePrincipalId: string;
  targetPrincipalId: string | null;
}

export const MIGRATION_CHUNK_BYTES = 4 * 1024 * 1024;

export const migrationImportKeys = {
  job: (organizationId: string | null, id: string) => ["imports", organizationId, "migration", id] as const,
  mapping: (organizationId: string | null, id: string) => ["imports", organizationId, "migration", id, "mapping"] as const,
};

function newKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? `migration-${crypto.randomUUID()}` : `migration-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

function revisionOf(eTag: string): string {
  return eTag.replace(/^"|"$/g, "");
}

export function createMigrationImportApi(coordinator: IRequestCoordinator) {
  const resourceKey = (id: string) => `migration-import:${id}`;
  return {
    create: (idempotencyKey: string = newKey()) =>
      coordinator.execute<MigrationImportJob>({ lane: "interactive-write", method: "POST", endpointKey: "migrationImports.create", payload: {}, idempotencyKey, resourceKey: "migration-imports" }).then((r) => r.result),
    list: (signal?: AbortSignal) =>
      coordinator.execute<{ jobs: MigrationImportJob[] }>({ lane: "background-read", method: "GET", endpointKey: "migrationImports.list" }, signal).then((r) => r.result),
    get: (id: string, signal?: AbortSignal) =>
      coordinator.execute<MigrationImportJob>({ lane: "interactive-read", method: "GET", endpointKey: "migrationImports.get", pathParams: { migrationImportJobId: id } }, signal).then((r) => r.result),
    /** One acknowledged package chunk (1-based; 4 MiB except the last) on the file-transfer lane. */
    chunk: (id: string, chunkNumber: number, bytes: ArrayBuffer, signal?: AbortSignal) =>
      coordinator
        .execute<unknown>({ lane: "file-transfer", method: "PUT", endpointKey: "migrationImports.packageChunk", pathParams: { migrationImportJobId: id, chunkNumber: String(chunkNumber) }, binaryPayload: bytes, idempotencyKey: `${id}:${chunkNumber}`, timeoutMilliseconds: 300_000 }, signal)
        .then((r) => r.result),
    complete: (id: string, chunkCount: number, packageBytes: number) =>
      coordinator
        .execute<MigrationImportJob>({ lane: "file-transfer", method: "POST", endpointKey: "migrationImports.completePackage", pathParams: { migrationImportJobId: id }, payload: { chunkCount, packageBytes }, resourceKey: resourceKey(id), timeoutMilliseconds: 300_000 })
        .then((r) => r.result),
    mapping: (id: string, signal?: AbortSignal) =>
      coordinator.execute<MigrationIdentityMapping>({ lane: "interactive-read", method: "GET", endpointKey: "migrationImports.getMapping", pathParams: { migrationImportJobId: id } }, signal).then((r) => r.result),
    updateMapping: (id: string, entries: MigrationIdentityMappingEntry[], eTag: string) =>
      coordinator
        .execute<MigrationImportJob>({ lane: "interactive-write", method: "PUT", endpointKey: "migrationImports.updateMapping", pathParams: { migrationImportJobId: id }, payload: { entries }, resourceKey: resourceKey(id), expectedRevision: revisionOf(eTag) })
        .then((r) => r.result),
    /** Step-up; If-Match carries the ETag read last. */
    approve: (id: string, eTag: string, useDevelopmentStepUp: boolean) =>
      coordinator
        .execute<MigrationImportJob>({ lane: "security", method: "POST", endpointKey: "migrationImports.approve", pathParams: { migrationImportJobId: id }, payload: { useDevelopmentStepUp }, resourceKey: resourceKey(id), expectedRevision: revisionOf(eTag) })
        .then((r) => r.result),
    /** One bounded step; never retried by the coordinator (the page owns the loop). */
    advance: (id: string, signal?: AbortSignal) =>
      coordinator.execute<MigrationImportJob>({ lane: "file-transfer", method: "POST", endpointKey: "migrationImports.advance", pathParams: { migrationImportJobId: id }, payload: {}, timeoutMilliseconds: 120_000 }, signal).then((r) => r.result),
    cancel: (id: string) =>
      coordinator.execute<MigrationImportJob>({ lane: "interactive-write", method: "POST", endpointKey: "migrationImports.cancel", pathParams: { migrationImportJobId: id }, payload: {}, resourceKey: resourceKey(id) }).then((r) => r.result),
  };
}

export type MigrationImportApi = ReturnType<typeof createMigrationImportApi>;

/** Without a runtime (isolated page tests that stub only `useApi`), every call rejects instead of failing the whole page render. */
const NO_COORDINATOR = { execute: () => Promise.reject(new Error("no request coordinator")) } as unknown as IRequestCoordinator;

export function useMigrationImportApi(): MigrationImportApi {
  let coordinator: IRequestCoordinator;
  try {
    coordinator = useRuntime().coordinator;
  } catch {
    coordinator = NO_COORDINATOR;
  }
  return useMemo(() => createMigrationImportApi(coordinator), [coordinator]);
}

export function isTerminalMigration(state: MigrationImportState): boolean {
  return state === "Completed" || state === "PartiallyCompleted" || state === "Failed" || state === "Cancelled";
}
