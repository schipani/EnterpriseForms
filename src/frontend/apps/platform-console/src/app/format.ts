import type { RequestItem } from "../api/client";
import { lookup, t } from "../i18n";
import { consoleLocale, formatConsoleNumber } from "../i18n/language";

/**
 * Display formatting only; nothing here changes what is sent to or decided by the Authority. Dates, times and numbers follow the
 * rendered interface language (Phase C14 §3.1): the browser's tag for that language, else `en-CA` / `fr-CA`. Call these while
 * rendering so a language switch re-renders them.
 */
const dateTimeFormats = new Map<string, Intl.DateTimeFormat>();
const timeFormats = new Map<string, Intl.DateTimeFormat>();

function cached(cache: Map<string, Intl.DateTimeFormat>, options: Intl.DateTimeFormatOptions): Intl.DateTimeFormat {
  const locale = consoleLocale();
  let format = cache.get(locale);
  if (!format) {
    format = new Intl.DateTimeFormat(locale, options);
    cache.set(locale, format);
  }
  return format;
}

export const formatDateTime = (iso: string): string => (Number.isNaN(Date.parse(iso)) ? iso : cached(dateTimeFormats, { dateStyle: "medium", timeStyle: "short" }).format(new Date(iso)));
export const formatTime = (iso: string): string => (Number.isNaN(Date.parse(iso)) ? iso : cached(timeFormats, { timeStyle: "short" }).format(new Date(iso)));

/** A count or other number in the rendered language's conventions (wire values may arrive as strings: `Number()` first). */
export const formatNumber = (value: number | string): string => formatConsoleNumber(Number(value));

/** A list of names joined in the rendered language ("A and B" / « A et B »). The names themselves are never translated. */
export const formatList = (items: readonly string[]): string => new Intl.ListFormat(consoleLocale(), { type: "conjunction" }).format(items);

/** Verified identity summary: subject, with the issuer host beneath. Identifiers are shown as sent, never translated. */
export function identitySummary(identity: { issuerUri: string; subjectIdentifier: string } | null | undefined): { subject: string; issuer: string } {
  if (!identity) {
    return { subject: t("console.identity.unknown"), issuer: "" };
  }
  let issuer = identity.issuerUri;
  try {
    issuer = new URL(identity.issuerUri).host;
  } catch {
    // not a URL: show as sent
  }
  return { subject: identity.subjectIdentifier, issuer };
}

/** A server code shown through the catalog (`console.<area>.<Code>`); an unknown code is shown as the code itself (a technical identifier). */
function codeLabel(area: string, code: string): string {
  return lookup(`console.${area}.${code}`) ?? code;
}

/** Organization role names are codes (`Designer`, …). */
export const roleLabel = (role: string | null | undefined): string => (role ? codeLabel("role", role) : t("console.role.none"));

/** Request, approval, onboarding, recovery, lifecycle, key and activation states are codes from the Authority. */
export const stateLabel = (state: string): string => codeLabel("state", state);

/** Closure reasons of requests, cases and approvals are codes from the Authority. */
export const closureReasonLabel = (reason: string): string => codeLabel("closureReason", reason);

/** How an owner was verified (`SupportCallback`, …). */
export const VERIFICATION_METHODS = ["SupportCallback", "ContractSignatory", "CustomerAdministratorAttestation"] as const;
export const verificationMethodLabel = (method: string | null | undefined): string => (method ? codeLabel("verificationMethod", method) : "");
export const verificationMethodOptions = (): Array<{ value: string; label: string }> => VERIFICATION_METHODS.map((value) => ({ value, label: verificationMethodLabel(value) }));

/** Why an owner is declared unavailable (`LeftOrganization`, …). */
export const UNAVAILABILITY_REASONS = ["LeftOrganization", "AccountDeleted", "Deceased", "LostAuthenticator", "Unresponsive"] as const;
export const unavailabilityReasonLabel = (reason: string | null | undefined): string => (reason ? codeLabel("unavailabilityReason", reason) : "");
export const unavailabilityReasonOptions = (): Array<{ value: string; label: string }> => UNAVAILABILITY_REASONS.map((value) => ({ value, label: unavailabilityReasonLabel(value) }));

/**
 * Authority-provided descriptive text (an assurance or an authentication mode) begins with a mode identifier such as
 * `SyntheticDevelopment`. A known identifier is rendered from the catalog; any other value is returned as the Authority's English
 * text for a labelled `lang="en"` fallback. The identifier is a code, never display text.
 */
export function modeText(area: "assurance" | "authenticationMode", value: string | null | undefined): { text: string; english: boolean } {
  const raw = (value ?? "").trim();
  const mode = /^[A-Za-z][A-Za-z0-9]*/.exec(raw)?.[0];
  const known = mode ? lookup(`console.${area}.${mode}`) : undefined;
  return known !== undefined ? { text: known, english: false } : { text: raw, english: true };
}

export type StateTone = "info" | "success" | "warning" | "danger" | "neutral";

/** Progress chip from the Authority's own numbers; "you approved" and "awaiting another operator" come from the server. */
export function approvalChip(item: RequestItem): { text: string; tone: StateTone } {
  const recorded = formatNumber(item.approvalStatus.recorded);
  const required = formatNumber(item.approvalStatus.required);
  switch (item.requestState) {
    case "Approved":
      return { text: stateLabel("Approved"), tone: "success" };
    case "Rejected":
      return { text: stateLabel("Rejected"), tone: "danger" };
    case "Expired":
    case "Cancelled":
    case "Replaced":
      return { text: stateLabel(item.requestState), tone: "neutral" };
    default:
      if (item.approvalStatus.approvedByMe) {
        return { text: t("console.approvals.chip.youApproved", { recorded, required }), tone: "info" };
      }
      return Number(item.approvalStatus.recorded) > 0
        ? { text: t("console.approvals.chip.awaitingOther", { recorded, required }), tone: "warning" }
        : { text: t("console.approvals.chip.progress", { recorded, required }), tone: "neutral" };
  }
}

/** The membership queue's status filters (values are the Authority's filter codes). */
export const STATUS_FILTERS = ["needs_decision", "awaiting_first_approval", "awaiting_second_approval", "approved", "rejected", "expired", "cancelled_or_replaced", "all"] as const;
export const statusFilterOptions = (): Array<{ value: string; label: string }> => STATUS_FILTERS.map((value) => ({ value, label: codeLabel("approvals.filter", value) }));
