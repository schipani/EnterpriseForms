import { useRuntime } from "@enterpriseforms/app-runtime";
import type { IRequestCoordinator } from "@enterpriseforms/work-queue";
import { useMemo } from "react";

/**
 * BL-DOCSEC-01 DS-2b: the Protected document PIN operations (agreed contract, docs/architecture/BL_DOCSEC_01_DS2B_API_CONTRACT.md).
 *
 * The calls go through the app-shell request coordinator with registered endpoint keys. The PIN is only ever a request payload held in
 * memory for the one call: never a query key, query data, mutation variable, URL, header, log or browser-storage value. `verify` carries no
 * Idempotency-Key, so the coordinator never replays an attempt; the commands carry a fresh one per submission.
 *
 * The wire types are declared here until the generated client carries them (they match the contract's section 2 exactly).
 */
export const DOCUMENT_PIN_ENDPOINTS = {
  state: "documentPin.state",
  verify: "documentPin.verify",
  protect: "documentPin.protect",
  change: "documentPin.change",
  remove: "documentPin.remove",
  readmit: "documentPin.readmit",
} as const;

export type DocumentSecurityLevelName = "Secured" | "Protected";
export type PinProtectionState = "Active" | "PinResetRequired" | "Removed";

export type DocumentPinStateResponse = {
  documentSecurityLevel: DocumentSecurityLevelName;
  pinProtectionState: PinProtectionState | null;
  /** The registration revision: the `If-Match` value of every PIN command. */
  registrationRevision: number | string;
  canManagePin: boolean;
  callerUnlockExpiresOn?: string | null;
  callerLockedOutUntil?: string | null;
  callerBlocked: boolean;
};
export type DocumentUnlockResponse = { unlockExpiresOn: string };
export type PinCommandOptions = { changeReason?: string; useDevelopmentStepUp: boolean };

/** The unlock lifetimes a person may choose (minutes). */
export const DOCUMENT_UNLOCK_LIFETIME_CHOICES = [5, 15, 30] as const;
export const DOCUMENT_PIN_MINIMUM_LENGTH = 6;
export const DOCUMENT_PIN_MAXIMUM_LENGTH = 12;

/** The query key of a document's PIN state. */
export const documentPinStateKey = (formRecordId: string, fileAttachmentId: string) => ["document-pin", formRecordId, fileAttachmentId] as const;

function newIdempotencyKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? `document-pin-${crypto.randomUUID()}` : `document-pin-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

export function createDocumentPinApi(coordinator: IRequestCoordinator) {
  const pathParams = (formRecordId: string, fileAttachmentId: string) => ({ formRecordId, fileAttachmentId });
  const resourceKey = (formRecordId: string, fileAttachmentId: string) => `document-pin:${formRecordId}:${fileAttachmentId}`;
  const command = (key: "protect" | "change" | "remove" | "readmit", formRecordId: string, fileAttachmentId: string, registrationRevision: number | string, payload: Record<string, unknown>) =>
    coordinator
      .execute<DocumentPinStateResponse>({ lane: "interactive-write", method: "POST", endpointKey: DOCUMENT_PIN_ENDPOINTS[key], pathParams: pathParams(formRecordId, fileAttachmentId), payload, idempotencyKey: newIdempotencyKey(), resourceKey: resourceKey(formRecordId, fileAttachmentId), expectedRevision: String(registrationRevision) })
      .then((r) => r.result);
  return {
    state: (formRecordId: string, fileAttachmentId: string, signal?: AbortSignal) =>
      coordinator.execute<DocumentPinStateResponse>({ lane: "interactive-read", method: "GET", endpointKey: DOCUMENT_PIN_ENDPOINTS.state, pathParams: pathParams(formRecordId, fileAttachmentId) }, signal).then((r) => r.result),
    /** Verify the PIN and open a session-bound unlock for the chosen lifetime. Never replayed: no Idempotency-Key. */
    verify: (formRecordId: string, fileAttachmentId: string, documentPin: string, unlockLifetimeMinutes: number) =>
      coordinator
        .execute<DocumentUnlockResponse>({ lane: "security", method: "POST", endpointKey: DOCUMENT_PIN_ENDPOINTS.verify, pathParams: pathParams(formRecordId, fileAttachmentId), payload: { documentPin, unlockLifetimeMinutes } })
        .then((r) => r.result),
    protect: (formRecordId: string, fileAttachmentId: string, registrationRevision: number | string, documentPin: string, options: PinCommandOptions) =>
      command("protect", formRecordId, fileAttachmentId, registrationRevision, { documentPin, ...(options.changeReason ? { changeReason: options.changeReason } : {}), useDevelopmentStepUp: options.useDevelopmentStepUp }),
    change: (formRecordId: string, fileAttachmentId: string, registrationRevision: number | string, documentPin: string, options: PinCommandOptions) =>
      command("change", formRecordId, fileAttachmentId, registrationRevision, { documentPin, ...(options.changeReason ? { changeReason: options.changeReason } : {}), useDevelopmentStepUp: options.useDevelopmentStepUp }),
    remove: (formRecordId: string, fileAttachmentId: string, registrationRevision: number | string, options: PinCommandOptions) =>
      command("remove", formRecordId, fileAttachmentId, registrationRevision, { ...(options.changeReason ? { changeReason: options.changeReason } : {}), useDevelopmentStepUp: options.useDevelopmentStepUp }),
    readmit: (formRecordId: string, fileAttachmentId: string, registrationRevision: number | string, userId: string, options: PinCommandOptions) =>
      command("readmit", formRecordId, fileAttachmentId, registrationRevision, { userId, ...(options.changeReason ? { changeReason: options.changeReason } : {}), useDevelopmentStepUp: options.useDevelopmentStepUp }),
  };
}

export type DocumentPinApi = ReturnType<typeof createDocumentPinApi>;

/** The document PIN operations bound to this tab's request coordinator. */
export function useDocumentPinApi(): DocumentPinApi {
  const { coordinator } = useRuntime();
  return useMemo(() => createDocumentPinApi(coordinator), [coordinator]);
}
