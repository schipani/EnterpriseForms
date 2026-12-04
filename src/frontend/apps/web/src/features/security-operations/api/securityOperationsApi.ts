import type { SecurityIncidentDetailResponse, SecurityOverviewSectionResponse } from "@enterpriseforms/api-client";
import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C16 (SD-1..SD-3, PG-057, PG-059): security operations reads through the app-shell request coordinator (ADR-PB-007) with the
 * registered endpoint keys below. The wire types mirror `EnterpriseForms.Contracts.Features.SecurityOperationsContracts` (camelCase)
 * until the generated client is regenerated at integration. Every response is counts, codes, identifiers, revisions, digests and times.
 */
export const SECURITY_OPERATIONS_ENDPOINTS = {
  overview: "security.overview",
  summary: "security.summary",
  journalIncidents: "security.journalIncidents",
  jobQueue: "security.jobQueue",
} as const;

/** PG-057: the Authority's signing configuration and integrity-failure evidence (no key material, key name or record id). */
export type SecurityOverviewTrust = {
  signingProviderName?: string | null;
  currentSigningKeyVersion?: number | null;
  minimumVerificationKeyVersion?: number | null;
  keyUsagePaused?: boolean | null;
  quarantinedRecordCount: number;
  integrityIncidentCount: number;
  latestIntegrityIncidentOn?: string | null;
  trustStatement: string;
};

export type TrustSectionResponse = SecurityOverviewSectionResponse & { trust?: SecurityOverviewTrust | null };

/** SD-2: counts only, for organization owners and Security Administrators. */
export type SecuritySummaryResponse = {
  openIncidentCount: number;
  investigatingIncidentCount: number;
  activeCriticalIncidentCount: number;
  activeHighIncidentCount: number;
  confirmedIntegrityFailureCount: number;
  closedIncidentCount: number;
  computedOn: string;
  coverageStatementCode: string;
};

/** SD-1: one Authority-journaled integrity failure; the record id only when the viewer may discover the record. */
export type JournalIntegrityIncident = {
  journalStreamRevision: number;
  journalCreatedOn: string;
  failureReasonCode: string;
  observerKind: "user" | "workload" | string;
  observedByWorkloadName?: string | null;
  committedContentRevision: number;
  recordWithheld: boolean;
  formRecordId?: string | null;
  recordReference?: string | null;
  journalEntryDigestHex: string;
  archiveDeliveryState: string;
  triageIncidentId?: string | null;
  triageIncidentReference?: string | null;
};

export type JournalIntegrityIncidentPage = {
  items: JournalIntegrityIncident[];
  totalIncidentCount: number;
  nextBeforeStreamRevision?: number | null;
  contentIntegrityRevision: number;
};

/** SD-1: one investigation disposition as journaled by the Authority. */
export type SecurityIncidentDisposition = {
  journalStreamRevision: number;
  recordedOn: string;
  incidentStatusName: string;
  assignedToUserId?: string | null;
  assignedToDisplayName?: string | null;
  resolutionDigestPresent: boolean;
  resolutionDigestMatchesCurrent: boolean;
  incidentRevision: number;
  actorDisplayName: string;
  journalEntryDigestHex: string;
  archiveDeliveryState: string;
};

/** The incident detail with the Phase C16 additions (SD-1 journaled dispositions, SD-3 read-only flag). */
export type SecurityIncidentDetail = SecurityIncidentDetailResponse & {
  canManageIncident?: boolean;
  journaledDispositions?: SecurityIncidentDisposition[] | null;
  dispositionHistoryAvailable?: boolean;
};

export const JOB_QUEUES = ["documents", "exports", "imports"] as const;
export type JobQueueName = (typeof JOB_QUEUES)[number];

export type JobQueueState = { jobStateName: string; jobCount: number; oldestCreatedOn: string; oldestAgeSeconds: number; retriedJobCount?: number | null };

export type JobQueueResponse = { queueName: JobQueueName; states: JobQueueState[]; totalJobCount: number; computedOn: string };

export function createSecurityOperationsApi(coordinator: IRequestCoordinator) {
  return {
    trust: (signal?: AbortSignal) =>
      coordinator.execute<TrustSectionResponse>({ lane: "interactive-read", method: "GET", endpointKey: SECURITY_OPERATIONS_ENDPOINTS.overview, pathParams: { section: "trust" } }, signal).then((r) => r.result),
    summary: (signal?: AbortSignal) =>
      coordinator.execute<SecuritySummaryResponse>({ lane: "interactive-read", method: "GET", endpointKey: SECURITY_OPERATIONS_ENDPOINTS.summary }, signal).then((r) => r.result),
    journalIncidents: (query: { before?: number; pageSize?: number }, signal?: AbortSignal) =>
      coordinator
        .execute<JournalIntegrityIncidentPage>({ lane: "interactive-read", method: "GET", endpointKey: SECURITY_OPERATIONS_ENDPOINTS.journalIncidents, query: { before: query.before, pageSize: query.pageSize } }, signal)
        .then((r) => r.result),
    jobQueue: (queue: JobQueueName, signal?: AbortSignal) =>
      coordinator.execute<JobQueueResponse>({ lane: "interactive-read", method: "GET", endpointKey: SECURITY_OPERATIONS_ENDPOINTS.jobQueue, pathParams: { queue } }, signal).then((r) => r.result),
  };
}

export type SecurityOperationsApi = ReturnType<typeof createSecurityOperationsApi>;

/** The security operations reads bound to this tab's request coordinator. */
export function useSecurityOperationsApi(): SecurityOperationsApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createSecurityOperationsApi(coordinator), [coordinator]);
}
