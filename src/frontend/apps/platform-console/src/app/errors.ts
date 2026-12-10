import { ConsoleApiError } from "../api/client";
import { lookup, t } from "../i18n";

/**
 * Console error catalog (Phase C14 §3.3, AC-C14-03/04/21).
 *
 * Every refusal the Console can receive — the Platform Console BFF's own codes, every Authority platform-plane code the BFF passes
 * through, the Authority's framework codes, the client's transport failure and the Console's own client-side conditions — is mapped
 * by its stable code to a message group of the Console catalog (`console.error.<group>.title` / `.message`, English and French).
 * The code is the classification: no path looks at the English `detail`. A code absent from this table (version skew) gets a
 * localized generic message naming the code, chosen by HTTP status, and only then is the server's diagnostic `detail` offered as
 * a labelled English fallback (rendered with `lang="en"`). Messages never echo identifiers beyond the safe correlation id.
 */

export type ErrorTone = "warning" | "danger";

type Behaviour = { tone: ErrorTone; reload: boolean; retryable: boolean };

/** Message groups and how the screen reacts (tone, reload the data, retry the same action). */
export const ERROR_GROUPS = {
  statementChanged: { tone: "warning", reload: true, retryable: false },
  membershipExpired: { tone: "warning", reload: true, retryable: false },
  membershipNotPending: { tone: "warning", reload: true, retryable: false },
  membershipChanged: { tone: "warning", reload: true, retryable: false },
  alreadyApproved: { tone: "warning", reload: true, retryable: false },
  conflictOfInterest: { tone: "danger", reload: false, retryable: false },
  approvalsNotIndependent: { tone: "danger", reload: false, retryable: false },
  noPendingApproval: { tone: "warning", reload: true, retryable: false },
  evidenceRefused: { tone: "danger", reload: false, retryable: true },
  evidenceUnavailable: { tone: "danger", reload: false, retryable: false },
  journalClosed: { tone: "danger", reload: false, retryable: false },
  journalPending: { tone: "warning", reload: false, retryable: true },
  keyNotProvisioned: { tone: "warning", reload: true, retryable: false },
  onboardingExpired: { tone: "warning", reload: true, retryable: false },
  onboardingNotPending: { tone: "warning", reload: true, retryable: false },
  onboardingUnavailable: { tone: "danger", reload: false, retryable: false },
  organizationNameConflict: { tone: "warning", reload: false, retryable: false },
  organizationIdReserved: { tone: "danger", reload: false, retryable: false },
  ownerIsOperator: { tone: "danger", reload: false, retryable: false },
  organizationDefaultsInvalid: { tone: "danger", reload: false, retryable: false },
  catalogueUnverified: { tone: "danger", reload: false, retryable: false },
  ownerIdentityInvalid: { tone: "danger", reload: false, retryable: false },
  ownerIssuerMismatch: { tone: "danger", reload: false, retryable: false },
  ownersInsufficient: { tone: "danger", reload: false, retryable: false },
  ownerLimit: { tone: "danger", reload: false, retryable: false },
  legacyBootstrapDisabled: { tone: "danger", reload: false, retryable: false },
  recoveryWaitingPeriod: { tone: "warning", reload: true, retryable: false },
  recoveryObjected: { tone: "danger", reload: true, retryable: false },
  recoveryApprovalsIncomplete: { tone: "warning", reload: true, retryable: false },
  recoveryCaseExists: { tone: "warning", reload: false, retryable: false },
  recoveryNotApplicable: { tone: "warning", reload: false, retryable: false },
  recoveryEvidenceRequired: { tone: "danger", reload: false, retryable: false },
  recoveryIdentityConflict: { tone: "danger", reload: false, retryable: false },
  recoveryOwnerSetChanged: { tone: "warning", reload: true, retryable: false },
  recoveryDeclaredOwnerActive: { tone: "warning", reload: true, retryable: false },
  recoveryExpired: { tone: "warning", reload: true, retryable: false },
  recoveryNotOpen: { tone: "warning", reload: true, retryable: false },
  recoveryUnavailable: { tone: "danger", reload: false, retryable: false },
  identityAlreadyBound: { tone: "warning", reload: true, retryable: false },
  identityNotAllowed: { tone: "danger", reload: false, retryable: false },
  ownerApprovalRequired: { tone: "warning", reload: true, retryable: false },
  operatorStateConflict: { tone: "warning", reload: true, retryable: false },
  selfChangeForbidden: { tone: "danger", reload: false, retryable: false },
  proposalConflict: { tone: "warning", reload: true, retryable: false },
  operatorQuorum: { tone: "danger", reload: false, retryable: false },
  operatorIdentityExists: { tone: "danger", reload: false, retryable: false },
  operationReplayed: { tone: "warning", reload: true, retryable: false },
  idempotencyConflict: { tone: "warning", reload: false, retryable: false },
  cursorInvalid: { tone: "warning", reload: true, retryable: false },
  signingUnavailable: { tone: "warning", reload: false, retryable: true },
  offboardingCaseExists: { tone: "warning", reload: true, retryable: false },
  offboardingStageNotAvailable: { tone: "warning", reload: true, retryable: false },
  offboardingIrreversible: { tone: "danger", reload: true, retryable: false },
  offboardingExportNotVerified: { tone: "danger", reload: false, retryable: false },
  organizationWriteFrozen: { tone: "warning", reload: false, retryable: false },
  organizationOffboarded: { tone: "danger", reload: false, retryable: false },
  offboardingLegalHoldsMismatch: { tone: "danger", reload: true, retryable: false },
  offboardingRetainedEvidenceUnverified: { tone: "warning", reload: false, retryable: false },
  offboardingExclusionInventoryChanged: { tone: "warning", reload: true, retryable: false },
  offboardingExclusionEvidenceUnavailable: { tone: "warning", reload: false, retryable: false },
  offboardingInventoryLimitExceeded: { tone: "danger", reload: false, retryable: false },
  offboardingDestructionAckRequired: { tone: "danger", reload: false, retryable: false },
  offboardingAcknowledgedInventoryMismatch: { tone: "danger", reload: true, retryable: false },
  languageEntitlementInvalid: { tone: "danger", reload: false, retryable: false },
  languageEntitlementDefaultRequired: { tone: "danger", reload: false, retryable: false },
  languageEntitlementStale: { tone: "warning", reload: true, retryable: false },
  invalidRequest: { tone: "danger", reload: false, retryable: false },
  operatorsUnavailable: { tone: "danger", reload: false, retryable: false },
  serviceUnavailable: { tone: "warning", reload: false, retryable: true },
  integrityProtection: { tone: "danger", reload: false, retryable: false },
  limitExceeded: { tone: "warning", reload: false, retryable: false },
  credentialRejected: { tone: "danger", reload: false, retryable: false },
  securityCheckFailed: { tone: "danger", reload: true, retryable: false },
  rateLimited: { tone: "warning", reload: false, retryable: true },
  notFound: { tone: "warning", reload: false, retryable: false },
  sessionEnded: { tone: "warning", reload: false, retryable: false },
  operatorAccessEnded: { tone: "danger", reload: false, retryable: false },
  unknownOperator: { tone: "danger", reload: false, retryable: false },
  sessionCapacity: { tone: "warning", reload: false, retryable: true },
  internalError: { tone: "warning", reload: false, retryable: true },
  notAllowed: { tone: "danger", reload: false, retryable: false },
  requestNotConfirmed: { tone: "warning", reload: false, retryable: false },
  caseNotConfirmed: { tone: "warning", reload: false, retryable: false },
  unexpected: { tone: "danger", reload: false, retryable: true },
} as const satisfies Record<string, Behaviour>;

export type ErrorGroup = keyof typeof ERROR_GROUPS;

/** Generic messages for a code the Console does not know, chosen by HTTP status; each names the code. */
export const FALLBACK_GROUPS = {
  fallbackForbidden: { tone: "danger", reload: false, retryable: false },
  fallbackConflict: { tone: "warning", reload: true, retryable: false },
  fallbackUnavailable: { tone: "warning", reload: false, retryable: true },
  fallbackRefused: { tone: "danger", reload: false, retryable: false },
} as const satisfies Record<string, Behaviour>;

/**
 * Every code the Console can receive, with its message group. Kept complete by `errors.test.ts`, which scans the BFF's and the
 * Authority platform plane's C# sources for the codes they emit.
 */
export const CONSOLE_ERROR_CODES = {
  // Platform Console BFF (ConsoleErrorCodes and its exception handler).
  SESSION_REQUIRED: "sessionEnded",
  CSRF_TOKEN_INVALID: "securityCheckFailed",
  ORIGIN_NOT_ALLOWED: "securityCheckFailed",
  INVALID_REQUEST: "invalidRequest",
  UNKNOWN_SYNTHETIC_OPERATOR: "unknownOperator",
  OPERATOR_IDENTITY_MISMATCH: "operatorAccessEnded",
  OPERATOR_SIGNING_KEY_MISMATCH: "operatorAccessEnded",
  OPERATOR_SIGNING_UNAVAILABLE: "serviceUnavailable",
  AUTHORITY_UNAVAILABLE: "serviceUnavailable",
  PLATFORM_CONSOLE_CREDENTIAL_REJECTED: "credentialRejected",
  RATE_LIMITED: "rateLimited",
  NOT_FOUND: "notFound",
  SESSION_CAPACITY_REACHED: "sessionCapacity",
  INTERNAL_ERROR: "internalError",
  // Client transport failure (api/client.ts) and the Console's own client-side conditions.
  NETWORK: "serviceUnavailable",
  CONSOLE_REQUEST_NOT_CONFIRMED: "requestNotConfirmed",
  CONSOLE_CASE_NOT_CONFIRMED: "caseNotConfirmed",
  // Authority platform plane: membership approvals.
  APPROVAL_STATEMENT_CHANGED: "statementChanged",
  MEMBERSHIP_REQUEST_EXPIRED: "membershipExpired",
  MEMBERSHIP_REQUEST_NOT_PENDING: "membershipNotPending",
  MEMBERSHIP_REQUEST_CHANGED: "membershipChanged",
  OPERATOR_ALREADY_APPROVED: "alreadyApproved",
  OPERATOR_CONFLICT_OF_INTEREST: "conflictOfInterest",
  OPERATOR_APPROVALS_NOT_INDEPENDENT: "approvalsNotIndependent",
  NO_PENDING_APPROVAL: "noPendingApproval",
  OPERATOR_EVIDENCE_REPLAYED: "evidenceRefused",
  OPERATOR_EVIDENCE_INVALID: "evidenceRefused",
  OPERATOR_EVIDENCE_IDENTITY_MISMATCH: "evidenceRefused",
  OPERATOR_EVIDENCE_UNAVAILABLE: "evidenceUnavailable",
  IDENTITY_ALREADY_BOUND: "identityAlreadyBound",
  IDENTITY_NOT_ALLOWED: "identityNotAllowed",
  OWNER_APPROVAL_REQUIRED: "ownerApprovalRequired",
  // Authority platform plane: the platform journal (fail closed).
  PLATFORM_JOURNAL_BEHIND_ARCHIVE: "journalClosed",
  PLATFORM_JOURNAL_QUARANTINED: "journalClosed",
  PLATFORM_JOURNAL_UNVERIFIABLE: "journalPending",
  PLATFORM_JOURNAL_ARCHIVE_PENDING: "journalPending",
  // Authority platform plane: organization onboarding.
  ORGANIZATION_KEY_NOT_PROVISIONED: "keyNotProvisioned",
  ORGANIZATION_ONBOARDING_EXPIRED: "onboardingExpired",
  ORGANIZATION_ONBOARDING_NOT_PENDING: "onboardingNotPending",
  ORGANIZATION_ONBOARDING_UNAVAILABLE: "onboardingUnavailable",
  ORGANIZATION_NAME_CONFLICT: "organizationNameConflict",
  ORGANIZATION_ID_RESERVED: "organizationIdReserved",
  ORGANIZATION_OWNER_IS_OPERATOR: "ownerIsOperator",
  ORGANIZATION_DEFAULTS_INVALID: "organizationDefaultsInvalid",
  CATALOG_INTEGRITY_UNVERIFIED: "catalogueUnverified",
  ORGANIZATION_OWNER_IDENTITY_INVALID: "ownerIdentityInvalid",
  ORGANIZATION_OWNER_ISSUER_MISMATCH: "ownerIssuerMismatch",
  ORGANIZATION_OWNERS_INSUFFICIENT: "ownersInsufficient",
  ORGANIZATION_OWNER_LIMIT: "ownerLimit",
  LEGACY_ORGANIZATION_BOOTSTRAP_DISABLED: "legacyBootstrapDisabled",
  // Authority platform plane: owner recovery.
  OWNER_RECOVERY_WAITING_PERIOD: "recoveryWaitingPeriod",
  OWNER_RECOVERY_OBJECTED: "recoveryObjected",
  OWNER_RECOVERY_APPROVALS_INCOMPLETE: "recoveryApprovalsIncomplete",
  OWNER_RECOVERY_CASE_EXISTS: "recoveryCaseExists",
  OWNER_RECOVERY_NOT_APPLICABLE: "recoveryNotApplicable",
  OWNER_RECOVERY_EVIDENCE_REQUIRED: "recoveryEvidenceRequired",
  OWNER_RECOVERY_IDENTITY_CONFLICT: "recoveryIdentityConflict",
  OWNER_RECOVERY_OWNER_SET_CHANGED: "recoveryOwnerSetChanged",
  OWNER_RECOVERY_DECLARED_OWNER_ACTIVE: "recoveryDeclaredOwnerActive",
  OWNER_RECOVERY_EXPIRED: "recoveryExpired",
  OWNER_RECOVERY_NOT_OPEN: "recoveryNotOpen",
  OWNER_RECOVERY_UNAVAILABLE: "recoveryUnavailable",
  // C17 organization offboarding.
  OFFBOARDING_CASE_EXISTS: "offboardingCaseExists",
  OFFBOARDING_STAGE_NOT_AVAILABLE: "offboardingStageNotAvailable",
  OFFBOARDING_IRREVERSIBLE: "offboardingIrreversible",
  OFFBOARDING_EXPORT_NOT_VERIFIED: "offboardingExportNotVerified",
  OFFBOARDING_DISPOSITION_REPORT_INVALID: "invalidRequest",
  ORGANIZATION_WRITE_FROZEN: "organizationWriteFrozen",
  ORGANIZATION_OFFBOARDED: "organizationOffboarded",
  OFFBOARDING_LEGAL_HOLDS_MISMATCH: "offboardingLegalHoldsMismatch",
  OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED: "offboardingRetainedEvidenceUnverified",
  OFFBOARDING_EXCLUSION_INVENTORY_CHANGED: "offboardingExclusionInventoryChanged",
  OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE: "offboardingExclusionEvidenceUnavailable",
  OFFBOARDING_INVENTORY_LIMIT_EXCEEDED: "offboardingInventoryLimitExceeded",
  OFFBOARDING_DESTRUCTION_ACKNOWLEDGEMENT_REQUIRED: "offboardingDestructionAckRequired",
  OFFBOARDING_ACKNOWLEDGED_INVENTORY_MISMATCH: "offboardingAcknowledgedInventoryMismatch",
  // BL-LANG-01 organization language entitlements.
  LANGUAGE_ENTITLEMENT_INVALID: "languageEntitlementInvalid",
  LANGUAGE_ENTITLEMENT_DEFAULT_REQUIRED: "languageEntitlementDefaultRequired",
  LANGUAGE_ENTITLEMENT_REVISION_STALE: "languageEntitlementStale",
  // Authority platform plane: the operator registry and shared refusals.
  PLATFORM_OPERATORS_UNAVAILABLE: "operatorsUnavailable",
  PLATFORM_OPERATOR_NOT_ACTIVE: "operatorAccessEnded",
  OPERATOR_STATE_CONFLICT: "operatorStateConflict",
  SELF_CHANGE_FORBIDDEN: "selfChangeForbidden",
  PROPOSAL_EXISTS: "proposalConflict",
  PROPOSAL_NOT_PENDING: "proposalConflict",
  PROPOSAL_EXPIRED: "proposalConflict",
  OPERATOR_QUORUM_UNAVAILABLE: "operatorQuorum",
  OPERATOR_QUORUM_PRESENT: "operatorQuorum",
  OPERATOR_IDENTITY_EXISTS: "operatorIdentityExists",
  PLATFORM_OPERATION_REPLAYED: "operationReplayed",
  IDEMPOTENCY_CONFLICT: "idempotencyConflict",
  CURSOR_INVALID: "cursorInvalid",
  ACTOR_NOT_BOUND: "notAllowed",
  // Authority framework and shared infrastructure refusals.
  SIGNING_UNAVAILABLE: "signingUnavailable",
  AUTHORITY_NOT_READY: "serviceUnavailable",
  ARCHIVE_UNAVAILABLE: "journalPending",
  KEY_UNAVAILABLE: "serviceUnavailable",
  INVALID_COMMAND: "invalidRequest",
  UNAUTHORIZED: "credentialRejected",
  FORBIDDEN: "notAllowed",
  STALE_AUTHORIZATION_REVISION: "statementChanged",
  PROJECTION_DIVERGENCE: "integrityProtection",
  INTEGRITY_QUARANTINE: "integrityProtection",
  INTEGRITY_VERIFICATION_FAILED: "integrityProtection",
  LIMIT_EXCEEDED: "limitExceeded",
} as const satisfies Record<string, ErrorGroup>;

export type ConsoleErrorCode = keyof typeof CONSOLE_ERROR_CODES;

export function isKnownErrorCode(code: string): code is ConsoleErrorCode {
  return Object.prototype.hasOwnProperty.call(CONSOLE_ERROR_CODES, code);
}

/** The catalog keys of a message group. */
export function errorKeys(group: ErrorGroup | keyof typeof FALLBACK_GROUPS): { title: string; message: string } {
  return { title: `console.error.${group}.title`, message: `console.error.${group}.message` };
}

export interface ErrorView {
  /** The stable code (or `HTTP_<status>`); never shown as the primary message. */
  code: string;
  title: string;
  message: string;
  tone: ErrorTone;
  /** The operator should reload the data (changed or stale), not simply retry. */
  reload: boolean;
  retryable: boolean;
  reference?: string | undefined;
  /** Only for a code the Console does not know: the server's English diagnostic detail, shown as a labelled fallback with `lang="en"`. */
  englishDetail?: string | undefined;
}

function text(key: string, params?: Readonly<Record<string, string>>): string {
  // Every key built here exists in the source catalog (typed groups + coverage test); the generic text is a last resort only.
  return lookup(key, params) ?? t("console.error.unexpected.message");
}

/**
 * Explicit handling of every Console refusal by its code, rendered in the current interface language. Call it while rendering
 * (keep the error in state, not the result), so a language switch re-renders the message.
 */
export function describeError(error: unknown): ErrorView {
  if (!(error instanceof ConsoleApiError)) {
    return { code: "UNEXPECTED", title: t("console.error.unexpected.title"), message: t("console.error.unexpected.message"), ...ERROR_GROUPS.unexpected };
  }
  const reference = error.correlationId;
  if (isKnownErrorCode(error.code)) {
    const group = CONSOLE_ERROR_CODES[error.code];
    const keys = errorKeys(group);
    return { code: error.code, title: text(keys.title), message: text(keys.message), ...ERROR_GROUPS[group], reference };
  }
  const group: keyof typeof FALLBACK_GROUPS =
    error.status === 403 ? "fallbackForbidden" : error.status === 409 ? "fallbackConflict" : error.status >= 500 || error.status === 423 ? "fallbackUnavailable" : "fallbackRefused";
  const keys = errorKeys(group);
  return {
    code: error.code,
    title: text(keys.title),
    message: text(keys.message, { code: error.code }),
    ...FALLBACK_GROUPS[group],
    reference,
    englishDetail: error.detail.trim() ? error.detail.trim() : undefined,
  };
}

/** The refusal message for an eligibility refusal code from the Authority (never its English detail). */
export function refusalMessage(code: string | null | undefined): string | null {
  return code ? describeError(new ConsoleApiError(409, code, "", false)).message : null;
}

/** A Console-side failure that has no server code (e.g. a created request that the Authority did not return). */
export function consoleFailure(code: "CONSOLE_REQUEST_NOT_CONFIRMED" | "CONSOLE_CASE_NOT_CONFIRMED"): ConsoleApiError {
  return new ConsoleApiError(0, code, "", false);
}
