import { OperationError } from "@enterpriseforms/app-runtime";
import type { QueryClient, QueryKey } from "@tanstack/react-query";

/**
 * Phase C15 record access challenge helpers (CLAUDE.md §4C.5): which failures mean "this record needs a passphrase unlock", which cached
 * queries hold a record's content, and the purge of that content when an unlock expires. Nothing here stores the passphrase.
 */

export const RECORD_CHALLENGE_REQUIRED = "RECORD_CHALLENGE_REQUIRED";
export const RECORD_CHALLENGE_FAILED = "RECORD_CHALLENGE_FAILED";
export const RECORD_CHALLENGE_LOCKED = "RECORD_CHALLENGE_LOCKED";
export const RECORD_CHALLENGE_SECRET_INVALID = "RECORD_CHALLENGE_SECRET_INVALID";
export const RECORD_CHALLENGE_VERSION_CONFLICT = "RECORD_CHALLENGE_VERSION_CONFLICT";
/** A required passphrase is not set yet: content is withheld from everyone who cannot set it (C15 outstanding). */
export const RECORD_CHALLENGE_SETUP_REQUIRED = "RECORD_CHALLENGE_SETUP_REQUIRED";
/** Changing or disabling a passphrase needs the caller's valid unlock of the record. */
export const RECORD_CHALLENGE_UNLOCK_REQUIRED = "RECORD_CHALLENGE_UNLOCK_REQUIRED";
export const RECORD_CHALLENGE_RECOVERY_CONFLICT = "RECORD_CHALLENGE_RECOVERY_CONFLICT";
export const RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED = "RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED";
/** The server's short-term refusal of a verify (429 per-user rate, 503 passphrase hashing saturated); it costs no attempt. */
export const RATE_LIMITED = "RATE_LIMITED";

/** The passphrase rule of the server (C15 plan item 3): 12 to 256 characters after NFC normalization. */
export const PASSPHRASE_MINIMUM_LENGTH = 12;
export const PASSPHRASE_MAXIMUM_LENGTH = 256;

export function errorCodeOf(error: unknown): string | undefined {
  return error instanceof OperationError ? error.errorCode : undefined;
}

/** A record content call refused because the record has an active passphrase challenge and the caller holds no valid unlock. */
export function isRecordChallengeRequired(error: unknown): boolean {
  return errorCodeOf(error) === RECORD_CHALLENGE_REQUIRED;
}

/** A record content call refused because the record requires a passphrase that has not been set yet. */
export function isRecordSetupRequired(error: unknown): boolean {
  return errorCodeOf(error) === RECORD_CHALLENGE_SETUP_REQUIRED;
}

/** Characters (code points) of the passphrase as the server counts them: after NFC normalization. */
export function passphraseLength(value: string): number {
  return [...value.normalize("NFC")].length;
}

export function passphraseMeetsRule(value: string): boolean {
  const length = passphraseLength(value);
  return length >= PASSPHRASE_MINIMUM_LENGTH && length <= PASSPHRASE_MAXIMUM_LENGTH;
}

/**
 * When a lockout ends, if the 429 Problem says so. The coordinator does not expose response headers (Retry-After), so the time is read
 * from the Problem's typed parameters or extension members when the server sends them; otherwise the caller asks the record's security
 * state (`callerLockedOutUntil`). Returns an ISO instant or null.
 */
export function lockedOutUntilOf(error: unknown, now: number = Date.now()): string | null {
  if (!(error instanceof OperationError) || error.errorCode !== RECORD_CHALLENGE_LOCKED) {
    return null;
  }
  const problem = (error.problem ?? {}) as Record<string, unknown>;
  const parameters = (problem["reason_parameters"] ?? {}) as Record<string, unknown>;
  for (const candidate of [parameters["lockedOutUntil"], parameters["locked_out_until"], problem["lockedOutUntil"], problem["locked_out_until"]]) {
    if (typeof candidate === "string" && !Number.isNaN(Date.parse(candidate))) {
      return new Date(Date.parse(candidate)).toISOString();
    }
  }
  for (const candidate of [parameters["retryAfterSeconds"], parameters["retry_after_seconds"], problem["retryAfterSeconds"], problem["retry_after_seconds"]]) {
    const seconds = typeof candidate === "number" ? candidate : typeof candidate === "string" ? Number(candidate) : Number.NaN;
    if (Number.isFinite(seconds) && seconds > 0) {
      return new Date(now + seconds * 1000).toISOString();
    }
  }
  return null;
}

/** Whether a cached query belongs to the record: its key names the record id anywhere (projection, edit, history, activity, documents, security). */
export function queryKeyMentionsRecord(queryKey: QueryKey, formRecordId: string): boolean {
  const visit = (part: unknown): boolean => (Array.isArray(part) ? part.some(visit) : part !== null && typeof part === "object" ? Object.values(part).some(visit) : part === formRecordId);
  return queryKey.some(visit);
}

/** After an unlock or a challenge command: fetch the record's cached content again (mounted queries refetch now, others on their next use). */
export async function refreshRecordContent(queryClient: QueryClient, formRecordId: string): Promise<void> {
  expiredRecords.delete(formRecordId);
  await queryClient.invalidateQueries({ predicate: (query) => queryKeyMentionsRecord(query.queryKey, formRecordId) });
}

/** Purge every cached query of the record (data dropped; mounted queries fetch again and meet the server's challenge gate). */
export async function purgeRecordContent(queryClient: QueryClient, formRecordId: string): Promise<void> {
  await queryClient.resetQueries({ predicate: (query) => queryKeyMentionsRecord(query.queryKey, formRecordId) });
}

// In-memory only (never browser storage): the pending expiry purges of this tab, and the records whose unlock has expired in it.
const expiryTimers = new Map<string, { expiresOn: number; timer: ReturnType<typeof setTimeout> }>();
const expiredRecords = new Set<string>();
// The expiry each record was last purged for: a refetch that still reports that (already past) expiry, for example under a small clock
// difference with the server, must not purge again and again.
const purgedExpiries = new Map<string, number>();

/** Whether this tab saw the record's unlock expire (the locked state then says "expired" instead of "protected"). */
export function wasUnlockExpired(formRecordId: string): boolean {
  return expiredRecords.has(formRecordId);
}

/**
 * Schedule the purge of the record's cached content at the unlock's expiry. A later expiry for the same record replaces the earlier
 * timer; an instant already past purges at once. Returns false for an unreadable instant.
 */
export function scheduleUnlockExpiry(queryClient: QueryClient, formRecordId: string, unlockExpiresOn: string, now: number = Date.now()): boolean {
  const expiresOn = Date.parse(unlockExpiresOn);
  if (Number.isNaN(expiresOn)) {
    return false;
  }
  const existing = expiryTimers.get(formRecordId);
  if ((existing && existing.expiresOn === expiresOn) || (purgedExpiries.get(formRecordId) ?? Number.NEGATIVE_INFINITY) >= expiresOn) {
    return true;
  }
  if (existing) {
    clearTimeout(existing.timer);
  }
  // A setTimeout delay is a signed 32-bit value; unlocks last at most 60 minutes, so the cap only guards malformed data.
  const delay = Math.min(Math.max(0, expiresOn - now), 2_147_000_000);
  const timer = setTimeout(() => {
    expiryTimers.delete(formRecordId);
    purgedExpiries.set(formRecordId, expiresOn);
    expiredRecords.add(formRecordId);
    void purgeRecordContent(queryClient, formRecordId);
  }, delay);
  expiryTimers.set(formRecordId, { expiresOn, timer });
  return true;
}

/** Test support and sign-out hygiene: drop every pending expiry timer and expiry marker of this tab. */
export function clearUnlockExpiryState(): void {
  for (const { timer } of expiryTimers.values()) {
    clearTimeout(timer);
  }
  expiryTimers.clear();
  expiredRecords.clear();
  purgedExpiries.clear();
}
