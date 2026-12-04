import type { EnterpriseFormsV1Components, SecurityIncidentDetailResponse, SecurityOverviewSectionResponse } from "@enterpriseforms/api-client";
import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

type S = EnterpriseFormsV1Components["schemas"];

/**
 * Phase C16 (SD-1..SD-3, PG-057, PG-059): security operations reads through the app-shell request coordinator (ADR-PB-007) with the
 * registered endpoint keys below. The wire types are the generated contract
 * (`SecurityOperationsContracts`). Every response is counts, codes, identifiers, revisions, digests and times.
 */
export const SECURITY_OPERATIONS_ENDPOINTS = {
  overview: "security.overview",
  summary: "security.summary",
  journalIncidents: "security.journalIncidents",
  jobQueue: "security.jobQueue",
} as const;

/** PG-057: the Authority's signing configuration and integrity-failure evidence (no key material, key name or record id). */
export type SecurityOverviewTrust = S["SecurityOverviewTrustResponse"];

export type TrustSectionResponse = SecurityOverviewSectionResponse;

/** SD-2: counts only, for organization owners and Security Administrators. */
export type SecuritySummaryResponse = S["SecuritySummaryResponse"];

/** SD-1: one Authority-journaled integrity failure; the record id only when the viewer may discover the record. */
export type JournalIntegrityIncident = S["JournalIntegrityIncidentResponse"];

export type JournalIntegrityIncidentPage = S["JournalIntegrityIncidentPageResponse"];

/** SD-1: one investigation disposition as journaled by the Authority. */
export type SecurityIncidentDisposition = S["SecurityIncidentDispositionResponse"];

/** The incident detail with the Phase C16 additions (SD-1 journaled dispositions, SD-3 read-only flag). */
export type SecurityIncidentDetail = SecurityIncidentDetailResponse;

export const JOB_QUEUES = ["documents", "exports", "imports"] as const;
export type JobQueueName = (typeof JOB_QUEUES)[number];

export type JobQueueState = S["JobQueueStateResponse"];

export type JobQueueResponse = S["JobQueueResponse"];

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
