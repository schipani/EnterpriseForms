import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * Phase C15 (CLAUDE.md §4C.5, §4C.8; C15 plan "Business public"): the record access challenge (passphrase unlock) operations.
 *
 * INTEGRATION NOTE (lane L-WEB): these four operations are typed here by hand against the fixed C15 contract, over the same app-shell
 * request coordinator every feature uses (ADR-PB-007; the pattern of `organizations/api/catalogueApi.ts`). They name the endpoint keys
 * below, which must be registered in `packages/work-queue/src/endpoints.ts` (the coordinator refuses unregistered keys with
 * UNREGISTERED_ENDPOINT). When the business lane's regenerated client lands, the wire types below are to be replaced by the generated
 * `components["schemas"]` types (and, if the shared client gains methods, these calls rebound to them); behaviour stays the same.
 *
 * The passphrase is only ever a request payload held in memory for the one call: it is never a query key, query data, mutation
 * variable, URL, header, log or browser-storage value.
 */
export const RECORD_SECURITY_ENDPOINTS = {
  get: "recordSecurity.get",
  configureChallenge: "recordSecurity.configureChallenge",
  verifyChallenge: "recordSecurity.verifyChallenge",
  revokeUnlocks: "recordSecurity.revokeUnlocks",
} as const;

/** `GET /api/v1/form-records/{formRecordId}/security` (requires discover; concealment 404 otherwise). */
export type RecordSecurityResponse = {
  organizationId: string;
  formRecordId: string;
  isChallengeEnabled: boolean;
  challengeTypeName: string | null;
  challengePolicyVersion: number | string;
  unlockLifetimeMinutes: number | null;
  canManageChallenge: boolean;
  callerUnlockExpiresOn?: string | null;
  callerLockedOutUntil?: string | null;
};

export type RecordChallengeAction = "Enable" | "Rotate" | "Disable";

/** `PUT /api/v1/form-records/{formRecordId}/security/challenge` (Idempotency-Key). */
export type ConfigureRecordChallengeRequest = {
  challengeAction: RecordChallengeAction;
  challengeSecret?: string;
  unlockLifetimeMinutes?: number;
  expectedChallengePolicyVersion?: number | string;
  useDevelopmentStepUp?: boolean;
};

/** `POST /api/v1/form-records/{formRecordId}/challenge/verify` → the unlock's expiry. */
export type RecordUnlockResponse = { unlockExpiresOn: string };

/** The unlock lifetimes the record owner may choose (minutes; the server's hard maximum is 60). */
export const UNLOCK_LIFETIME_CHOICES = [5, 15, 30] as const;

/** The query key of a record's security state. It contains the record id, so a record-wide invalidation or purge includes it. */
export const recordSecurityQueryKey = (formRecordId: string) => ["record-security", formRecordId] as const;

function newIdempotencyKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? `record-challenge-${crypto.randomUUID()}` : `record-challenge-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

export function createRecordSecurityApi(coordinator: IRequestCoordinator) {
  const resourceKey = (formRecordId: string) => `record-security:${formRecordId}`;
  return {
    get: (formRecordId: string, signal?: AbortSignal) =>
      coordinator.execute<RecordSecurityResponse>({ lane: "interactive-read", method: "GET", endpointKey: RECORD_SECURITY_ENDPOINTS.get, pathParams: { formRecordId } }, signal).then((r) => r.result),
    /** Enable, rotate or disable; one fresh Idempotency-Key per submission (the coordinator reuses it only for transport retries). */
    configureChallenge: (formRecordId: string, request: ConfigureRecordChallengeRequest) =>
      coordinator
        .execute<RecordSecurityResponse>({ lane: "interactive-write", method: "PUT", endpointKey: RECORD_SECURITY_ENDPOINTS.configureChallenge, pathParams: { formRecordId }, payload: request, idempotencyKey: newIdempotencyKey(), resourceKey: resourceKey(formRecordId) })
        .then((r) => r.result),
    /**
     * Verify the passphrase. Deliberately without an Idempotency-Key: the coordinator then never replays it, so a lockout (429) or a
     * failure reaches the person at once and no attempt is ever sent twice.
     */
    verifyChallenge: (formRecordId: string, challengeSecret: string) =>
      coordinator.execute<RecordUnlockResponse>({ lane: "security", method: "POST", endpointKey: RECORD_SECURITY_ENDPOINTS.verifyChallenge, pathParams: { formRecordId }, payload: { challengeSecret } }).then((r) => r.result),
    revokeUnlocks: (formRecordId: string, useDevelopmentStepUp: boolean) =>
      coordinator
        .execute<RecordSecurityResponse>({ lane: "interactive-write", method: "POST", endpointKey: RECORD_SECURITY_ENDPOINTS.revokeUnlocks, pathParams: { formRecordId }, payload: { useDevelopmentStepUp }, idempotencyKey: newIdempotencyKey(), resourceKey: resourceKey(formRecordId) })
        .then((r) => r.result),
  };
}

export type RecordSecurityApi = ReturnType<typeof createRecordSecurityApi>;

/** The record security operations bound to this tab's request coordinator. */
export function useRecordSecurityApi(): RecordSecurityApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createRecordSecurityApi(coordinator), [coordinator]);
}
