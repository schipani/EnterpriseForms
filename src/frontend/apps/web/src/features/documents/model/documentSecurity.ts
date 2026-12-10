import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { DOCUMENT_PIN_MAXIMUM_LENGTH, DOCUMENT_PIN_MINIMUM_LENGTH, type DocumentPinStateResponse, type PinProtectionState } from "../api/documentPinApi";

/**
 * BL-DOCSEC-01 DS-2b: the document security vocabulary shared by the documents components. Nothing here handles a PIN beyond checking
 * its shape; the PIN is never stored.
 */
export const DOCUMENT_PIN_REQUIRED = "DOCUMENT_PIN_REQUIRED";
export const DOCUMENT_PIN_FAILED = "DOCUMENT_PIN_FAILED";
export const DOCUMENT_PIN_LOCKED = "DOCUMENT_PIN_LOCKED";
export const DOCUMENT_PIN_USER_BLOCKED = "DOCUMENT_PIN_USER_BLOCKED";
export const DOCUMENT_PIN_RESET_REQUIRED = "DOCUMENT_PIN_RESET_REQUIRED";
export const DOCUMENT_PIN_CHANGED = "DOCUMENT_PIN_CHANGED";
export const DOCUMENT_PIN_MISSING = "DOCUMENT_PIN_MISSING";
export const DOCUMENT_REGISTRATION_REVISION_STALE = "DOCUMENT_REGISTRATION_REVISION_STALE";
export const RATE_LIMITED = "RATE_LIMITED";

/** The PIN rule codes the server may answer with; each names exactly one rule (their texts are in the shared error catalogue). */
export const DOCUMENT_PIN_RULE_CODES = ["DOCUMENT_PIN_FORMAT_INVALID", "DOCUMENT_PIN_ALL_SAME_DIGITS", "DOCUMENT_PIN_SEQUENTIAL", "DOCUMENT_PIN_REPEATED_PATTERN", "DOCUMENT_PIN_DATE_SHAPED", "DOCUMENT_PIN_TOO_COMMON"] as const;

export function errorCodeOf(error: unknown): string | undefined {
  return error instanceof OperationError ? error.errorCode : undefined;
}

/** The end of a lockout when the Problem carries it (typed parameters); otherwise null and the caller reads the PIN state. */
export function lockedOutUntilOf(error: unknown): string | null {
  if (!(error instanceof OperationError)) {
    return null;
  }
  const problem = (error.problem ?? {}) as Record<string, unknown>;
  const parameters = (problem["reason_parameters"] ?? {}) as Record<string, unknown>;
  for (const candidate of [parameters["callerLockedOutUntil"], parameters["lockedOutUntil"], problem["callerLockedOutUntil"], problem["lockedOutUntil"]]) {
    if (typeof candidate === "string" && !Number.isNaN(Date.parse(candidate))) {
      return new Date(Date.parse(candidate)).toISOString();
    }
  }
  return null;
}

/** A PIN is 6 to 12 digits; the server also applies the predictability rules and answers with a rule code. */
export function pinShapeValid(pin: string): boolean {
  return new RegExp(`^[0-9]{${DOCUMENT_PIN_MINIMUM_LENGTH},${DOCUMENT_PIN_MAXIMUM_LENGTH}}$`).test(pin);
}

/** Keeps only digits (a pasted PIN with spaces or dashes is cleaned), at most the maximum length. */
export function digitsOnly(value: string): string {
  return value.replace(/[^0-9]/g, "").slice(0, DOCUMENT_PIN_MAXIMUM_LENGTH);
}

/** What a document row shows of its security: the summary's level plus, for a Protected document, the caller's PIN state (GET pin/state). */
export type DocumentSecurityView = {
  level: "Secured" | "Protected";
  pinProtectionState: PinProtectionState | null;
  unlocked: boolean;
  unlockExpiresOn: string | null;
};

export function securityOf(document: DocumentSummaryResponse, state?: DocumentPinStateResponse | null): DocumentSecurityView {
  const level = document.documentSecurityLevel === "Protected" ? "Protected" : "Secured";
  const pin = state?.pinProtectionState;
  const expires = state?.callerUnlockExpiresOn ?? null;
  return {
    level,
    pinProtectionState: pin === "Active" || pin === "PinResetRequired" || pin === "Removed" ? pin : null,
    unlocked: level === "Protected" && expires !== null && Date.parse(expires) > Date.now(),
    unlockExpiresOn: expires,
  };
}

/** A Protected document whose content the caller can open now. */
export const isOpenable = (view: DocumentSecurityView) => view.level !== "Protected" || view.unlocked;
