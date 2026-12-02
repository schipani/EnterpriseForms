import { presentError, useSession } from "@enterpriseforms/app-runtime";
import { presentationText, type InterfaceLanguage } from "@enterpriseforms/i18n";

/**
 * Code-keyed catalogue presentation (WP-A1 shared presentation catalogue): catalogue type names, availability statuses and context
 * reasons are rendered from `presentation.*` by their stable codes; an unknown code (version skew) is shown as the code itself.
 */
function codeText(prefix: string, code: string, language?: InterfaceLanguage): string {
  return /^[A-Za-z][A-Za-z0-9_]{0,80}$/.test(code) ? (presentationText.lookup(`${prefix}.${code}`, undefined, language) ?? code) : code;
}

export const catalogTypeText = (catalogTypeKey: string, language?: InterfaceLanguage) => codeText("presentation.catalogType", catalogTypeKey, language);
export const availabilityText = (status: string, language?: InterfaceLanguage) => codeText("presentation.availability", status, language);
export const contextReasonText = (reason: string, language?: InterfaceLanguage) => codeText("presentation.contextReason", reason, language);

/** The organization of the session: part of every catalogue query key, so a tenant switch never shows another organization's state. */
export function useOrganizationKey(): string {
  return useSession().session?.organizationId ?? "no-organization";
}

/** Stable problem codes the catalogue screens react to (never classified by text). */
export const CATALOG_CODES = {
  integrityUnverified: "CATALOG_INTEGRITY_UNVERIFIED",
  policyChanged: "CATALOG_POLICY_CHANGED",
  policyPending: "CATALOG_POLICY_PENDING",
  wouldBeEmpty: "CATALOG_WOULD_BE_EMPTY",
  defaultDisabled: "ORGANIZATION_DEFAULT_DISABLED",
  requiredFieldWithoutOption: "REQUIRED_FIELD_WOULD_HAVE_NO_OPTION",
} as const;

/** What the screen should offer after a failed catalogue write. */
export type WriteFailureKind = "stale" | "pending" | "defaultReplacement" | "integrity" | "other";

export function classifyWriteFailure(error: unknown): WriteFailureKind {
  const presented = presentError(error);
  if (presented.code === CATALOG_CODES.policyChanged || presented.status === 412 || presented.status === 428) {
    return "stale";
  }
  if (presented.code === CATALOG_CODES.policyPending) {
    return "pending";
  }
  if (presented.code === CATALOG_CODES.defaultDisabled) {
    return "defaultReplacement";
  }
  if (presented.code === CATALOG_CODES.integrityUnverified) {
    return "integrity";
  }
  return "other";
}

/** Whether a failed write may be resent with the same Idempotency-Key (transport or server failure, never a definitive refusal). */
export function isTransientFailure(error: unknown): boolean {
  const presented = presentError(error);
  return presented.status === 0 || (presented.status >= 500 && presented.code !== CATALOG_CODES.integrityUnverified);
}
