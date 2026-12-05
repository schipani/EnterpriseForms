import type { components } from "./generated/platform-console-v1";
import type { OffboardingCaseDetail, OffboardingDecisionKind, OffboardingDecisionResponse, OffboardingPage, OffboardingStageInputs } from "./offboardingTypes";

type S = components["schemas"];
export type ConsoleSessionView = S["ConsoleSessionView"];
export type DevelopmentOperatorList = S["DevelopmentOperatorList"];
export type RequestPage = S["PlatformMembershipRequestPage"];
export type RequestItem = S["PlatformMembershipRequestItem"];
export type RequestDetail = S["PlatformMembershipRequestDetail"];
export type ApprovalView = S["PlatformApprovalView"];
export type DecisionResponse = S["PlatformMembershipDecisionResponse"];
export type DirectoryPage = S["OrganizationDirectoryPage"];
export type DirectoryItem = S["OrganizationDirectoryItem"];
export type DirectoryDetail = S["OrganizationDirectoryDetail"];
export type OnboardingPage = S["OrganizationOnboardingPage"];
export type OnboardingItem = S["OrganizationOnboardingListItem"];
export type OnboardingDetail = S["OrganizationOnboardingDetail"];
export type OnboardingCreateResponse = S["OrganizationOnboardingCreateResponse"];
export type OnboardingDecisionResponse = S["OrganizationOnboardingDecisionResponse"];
export type LanguageEntitlementView = S["OrganizationLanguageEntitlementView"];
export type LanguageEntitlementInput = S["LanguageEntitlementInput"];
export type RecoveryPage = S["OwnerRecoveryPage"];
export type RecoveryItem = S["OwnerRecoveryListItem"];
export type RecoveryDetail = S["OwnerRecoveryCaseDetail"];
export type RecoveryMemberPage = S["OwnerRecoveryMemberPage"];
export type RecoveryMemberItem = S["OwnerRecoveryMemberItem"];
export type RecoveryCreateResponse = S["OwnerRecoveryCreateResponse"];
export type RecoveryDecisionResponse = S["OwnerRecoveryDecisionResponse"];

/** The only module that talks to the network: same-origin calls to the Platform Console BFF (cookie session + CSRF). */
export const API_ROOT = "/console-api/v1";

/** A refusal from the BFF (RFC 9457 body) or a transport failure (status 0, code NETWORK). Never carries tokens or evidence. */
export class ConsoleApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    readonly detail: string,
    readonly retryable: boolean,
    readonly correlationId?: string,
  ) {
    super(`${code}: ${detail}`);
    this.name = "ConsoleApiError";
  }
}

/** Codes after which the BFF has ended the operator's session; the app returns to sign-in. */
const SESSION_ENDING = new Set(["SESSION_REQUIRED", "PLATFORM_OPERATOR_NOT_ACTIVE", "OPERATOR_IDENTITY_MISMATCH", "OPERATOR_SIGNING_KEY_MISMATCH"]);
export const endsSession = (error: unknown): error is ConsoleApiError => error instanceof ConsoleApiError && SESSION_ENDING.has(error.code);

// The CSRF token lives in memory only: it is returned by sign-in and by GET /session, never stored.
let csrfToken = "";
export const setCsrfToken = (value: string): void => {
  csrfToken = value;
};

async function request<T>(method: "GET" | "POST" | "PUT", path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json" };
  if (method !== "GET") {
    headers["X-CSRF-Token"] = csrfToken;
  }
  if (body !== undefined) {
    headers["Content-Type"] = "application/json";
  }
  let response: Response;
  try {
    response = await fetch(API_ROOT + path, { method, headers, credentials: "same-origin", cache: "no-store", ...(body !== undefined ? { body: JSON.stringify(body) } : {}) });
  } catch {
    throw new ConsoleApiError(0, "NETWORK", "The Platform Console could not be reached.", true);
  }
  if (response.status === 204) {
    return undefined as T;
  }
  const text = await response.text();
  let parsed: Record<string, unknown> = {};
  try {
    parsed = text ? (JSON.parse(text) as Record<string, unknown>) : {};
  } catch {
    parsed = {};
  }
  if (!response.ok) {
    throw new ConsoleApiError(
      response.status,
      typeof parsed["errorCode"] === "string" ? parsed["errorCode"] : `HTTP_${response.status}`,
      typeof parsed["detail"] === "string" ? parsed["detail"] : "",
      parsed["retryable"] === true,
      typeof parsed["correlationId"] === "string" ? parsed["correlationId"] : undefined,
    );
  }
  return parsed as T;
}

export interface QueueQuery {
  q: string;
  status: string;
  cursor?: string | undefined;
  limit: number;
}

export interface DecisionInput {
  expectedStatementSha256: string;
  justification: string;
}

export interface OnboardingOwnerInput {
  issuerUri: string;
  subjectIdentifier: string;
  displayNameHint: string;
  verificationMethod: string;
  verificationReference: string;
}

/** C14b (OD-C14b-8 A): the explicit country and the confirmed initial regional defaults. */
export interface OnboardingDefaultsInput {
  countryCode: string;
  regionId: string | null;
  ianaTimeZoneId: string;
  languageCode: string;
  dateFormatPresetKey: string;
  numberFormatPresetKey: string;
  /** BL-LANG-01: the languages the platform permits for the organization (always sent explicitly; omitted means unrestricted). */
  permittedLanguageCodes?: string[];
}

export interface OnboardingCreateInput {
  idempotencyKey: string;
  organizationDisplayName: string;
  initialOwners: OnboardingOwnerInput[];
  justification: string;
  dryRun: boolean;
  defaults: OnboardingDefaultsInput;
}

// The defaults reference and suggestion (hand-written until the Console contract is regenerated at integration).
export interface ReferenceName {
  english: string;
  french: string;
}
export interface OnboardingCountryOption {
  countryCode: string;
  regionId: string | null;
  topLevelSortOrder: number | null;
  name: ReferenceName;
}
export interface OnboardingRegionOption {
  regionId: string;
  regionCode: string;
  name: ReferenceName;
}
export interface OnboardingLanguageOption {
  languageCode: string;
  nativeName: string;
  name: ReferenceName;
}
export interface OnboardingPresetOption {
  presetKey: string;
  localeTag: string;
  example: string | null;
  name: ReferenceName;
}
export interface OnboardingZoneOption {
  ianaTimeZoneId: string;
  name: ReferenceName;
}
export interface OnboardingDefaultsReference {
  catalogVersion: string;
  tzdbVersion: string;
  combinedDigest: string;
  countries: OnboardingCountryOption[];
  regions: OnboardingRegionOption[];
  languages: OnboardingLanguageOption[];
  datePresets: OnboardingPresetOption[];
  numberPresets: OnboardingPresetOption[];
  zones: OnboardingZoneOption[];
}
export interface OnboardingDefaultsSuggestion {
  countryCode: string;
  regionId: string | null;
  ianaTimeZoneId: string;
  languageCode: string;
  dateFormatPresetKey: string;
  numberFormatPresetKey: string;
  zoneOrder: { ianaTimeZoneId: string; tier: "Country" | "Other" }[];
}

export type RecoveryCreateInput = S["RecoveryCreateInput"];
export type RecoveryDecisionKind = "approve" | "withdraw" | "cancel" | "execute";
const recoveryDecisionPath: Record<RecoveryDecisionKind, string> = { approve: "/approvals", withdraw: "/approvals/withdraw", cancel: "/cancel", execute: "/execute" };

export type OnboardingDecisionKind = "approve" | "withdraw" | "reject" | "cancel" | "initialize";
const onboardingDecisionPath: Record<OnboardingDecisionKind, string> = { approve: "/approvals", withdraw: "/approvals/withdraw", reject: "/reject", cancel: "/cancel", initialize: "/initialize" };

export type DecisionKind = "approve" | "withdraw" | "reject";
const decisionPath: Record<DecisionKind, string> = { approve: "/approvals", withdraw: "/approvals/withdraw", reject: "/reject" };
const requestPath = (organizationId: string, requestId: string) => `/organizations/${encodeURIComponent(organizationId)}/membership-requests/${encodeURIComponent(requestId)}`;

export const consoleApi = {
  // C17 organization offboarding (generated types re-exported from ./offboardingTypes).
  offboardingQueue: ({ status, cursor, limit }: { status: string; cursor?: string | undefined; limit: number }) => {
    const params = new URLSearchParams({ limit: String(limit) });
    if (status !== "All") {
      params.set("status", status);
    }
    if (cursor) {
      params.set("cursor", cursor);
    }
    return request<OffboardingPage>("GET", `/offboarding?${params.toString()}`);
  },
  offboardingDetail: (caseId: string) => request<OffboardingCaseDetail>("GET", `/offboarding/${encodeURIComponent(caseId)}`),
  previewOffboarding: (caseId: string, decision: OffboardingDecisionKind, inputs: OffboardingStageInputs) =>
    request<OffboardingDecisionResponse>("POST", `/offboarding/${encodeURIComponent(caseId)}/preview`, { decision, ...inputs }),
  decideOffboarding: (caseId: string, decision: OffboardingDecisionKind, input: DecisionInput & OffboardingStageInputs) =>
    request<OffboardingDecisionResponse>("POST", `/offboarding/${encodeURIComponent(caseId)}/${decision}`, input),
  developmentOperators: () => request<DevelopmentOperatorList>("GET", "/session/development-operators"),
  signIn: (subjectIdentifier: string) => request<ConsoleSessionView>("POST", "/session/development-login", { subjectIdentifier }),
  session: () => request<ConsoleSessionView>("GET", "/session"),
  signOut: () => request<void>("POST", "/session/sign-out", {}),
  queue: ({ q, status, cursor, limit }: QueueQuery) => {
    const params = new URLSearchParams({ status, limit: String(limit) });
    if (q.trim()) {
      params.set("q", q.trim());
    }
    if (cursor) {
      params.set("cursor", cursor);
    }
    return request<RequestPage>("GET", `/membership-requests?${params.toString()}`);
  },
  detail: (organizationId: string, requestId: string) => request<RequestDetail>("GET", requestPath(organizationId, requestId)),
  decide: (kind: DecisionKind, organizationId: string, requestId: string, input: DecisionInput) =>
    request<DecisionResponse>("POST", requestPath(organizationId, requestId) + decisionPath[kind], { expectedStatementSha256: input.expectedStatementSha256, justification: input.justification }),
  organizations: ({ q, filter, cursor, limit }: { q: string; filter: string; cursor?: string | undefined; limit: number }) => {
    const params = new URLSearchParams({ filter, limit: String(limit) });
    if (q.trim()) {
      params.set("q", q.trim());
    }
    if (cursor) {
      params.set("cursor", cursor);
    }
    return request<DirectoryPage>("GET", `/organizations?${params.toString()}`);
  },
  organization: (organizationId: string) => request<DirectoryDetail>("GET", `/organizations/${encodeURIComponent(organizationId)}`),
  languageEntitlement: (organizationId: string) => request<LanguageEntitlementView>("GET", `/organizations/${encodeURIComponent(organizationId)}/language-entitlement`),
  setLanguageEntitlement: (organizationId: string, input: LanguageEntitlementInput) =>
    request<LanguageEntitlementView>("PUT", `/organizations/${encodeURIComponent(organizationId)}/language-entitlement`, input),
  onboardingQueue: ({ q, status, cursor, limit }: QueueQuery) => {
    const params = new URLSearchParams({ status, limit: String(limit) });
    if (q.trim()) {
      params.set("q", q.trim());
    }
    if (cursor) {
      params.set("cursor", cursor);
    }
    return request<OnboardingPage>("GET", `/organization-onboarding?${params.toString()}`);
  },
  onboardingDefaultsReference: () => request<OnboardingDefaultsReference>("GET", "/organization-onboarding/defaults-reference"),
  onboardingDefaultsSuggestion: (countryCode: string) => request<OnboardingDefaultsSuggestion>("GET", `/organization-onboarding/defaults-suggestion?countryCode=${encodeURIComponent(countryCode)}`),
  createOnboarding: (input: OnboardingCreateInput) => request<OnboardingCreateResponse>("POST", "/organization-onboarding", input),
  onboardingDetail: (requestId: string) => request<OnboardingDetail>("GET", `/organization-onboarding/${encodeURIComponent(requestId)}`),
  decideOnboarding: (kind: OnboardingDecisionKind, requestId: string, input: DecisionInput) =>
    request<OnboardingDecisionResponse>("POST", `/organization-onboarding/${encodeURIComponent(requestId)}${onboardingDecisionPath[kind]}`, { expectedStatementSha256: input.expectedStatementSha256, justification: input.justification }),
  recoveryQueue: ({ q, status, cursor, limit }: QueueQuery) => {
    const params = new URLSearchParams({ status, limit: String(limit) });
    if (q.trim()) {
      params.set("q", q.trim());
    }
    if (cursor) {
      params.set("cursor", cursor);
    }
    return request<RecoveryPage>("GET", `/owner-recovery?${params.toString()}`);
  },
  recoveryMembers: (organizationId: string, { q, cursor, limit, exclude = [] }: { q: string; cursor?: string | undefined; limit: number; exclude?: readonly string[] }) => {
    const params = new URLSearchParams({ limit: String(limit) });
    if (q.trim()) {
      params.set("q", q.trim());
    }
    if (cursor) {
      params.set("cursor", cursor);
    }
    for (const id of exclude) {
      params.append("exclude", id);
    }
    return request<RecoveryMemberPage>("GET", `/owner-recovery/organizations/${encodeURIComponent(organizationId)}/members?${params.toString()}`);
  },
  createRecovery: (input: RecoveryCreateInput) => request<RecoveryCreateResponse>("POST", "/owner-recovery", input),
  recoveryDetail: (caseId: string) => request<RecoveryDetail>("GET", `/owner-recovery/${encodeURIComponent(caseId)}`),
  decideRecovery: (kind: RecoveryDecisionKind, caseId: string, input: DecisionInput) =>
    request<RecoveryDecisionResponse>("POST", `/owner-recovery/${encodeURIComponent(caseId)}${recoveryDecisionPath[kind]}`, { expectedStatementSha256: input.expectedStatementSha256, justification: input.justification }),
};
