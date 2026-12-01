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

/**
 * A server code shown through the catalog (`console.<area>.<Code>`), as plain text for sentences and chips. An unknown code gets a
 * localized generic label naming the code (`Unrecognized value (X)`); where a label is displayed on its own, `CodeLabel`
 * (`labels.tsx`) renders the code inside `<code lang="en">` instead.
 */
export function codeLabel(area: string, code: string): string {
  return lookup(`console.${area}.${code}`) ?? t("console.common.unknownCode", { code });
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
 * A piece of a coded sentence: catalog text, or a parameter value. Free-text values (identity, directory and operator-entered values)
 * are rendered bidi-isolated (`<bdi dir="auto">`); every piece is a plain string rendered as a React text node.
 */
export type TextPart = { kind: "text"; text: string } | { kind: "value"; text: string; isolate: boolean };

/**
 * Text that is either from the Console catalog or, when the code is unknown, the server's English fallback (rendered with `lang="en"`).
 * `parts`, when present, is the same text split into catalog text and parameter values (for bidi isolation).
 */
export type LocalizedText = { text: string; english: boolean; parts?: TextPart[] };

/**
 * A mode code from the server (`approvalAssuranceMode`, `evidenceAssuranceMode`, `authenticationModeCode`: `SyntheticDevelopment`,
 * `None`, …) rendered from the catalog. When the code is absent or unknown, the deprecated English field is the fallback; an older
 * server without the code field still gets its leading mode identifier recognised (the identifier is a code, never display text).
 */
export function modeText(area: "assurance" | "authenticationMode", code: string | null | undefined, english?: string | null): LocalizedText {
  const known = code ? lookup(`console.${area}.${code}`) : undefined;
  if (known !== undefined) {
    return { text: known, english: false };
  }
  const raw = (english ?? "").trim();
  const mode = /^[A-Za-z][A-Za-z0-9]*/.exec(raw)?.[0];
  const fromEnglish = !code && mode ? lookup(`console.${area}.${mode}`) : undefined;
  return fromEnglish !== undefined ? { text: fromEnglish, english: false } : { text: raw || (code ?? ""), english: true };
}

/** A coded server text (`CodedText`: `code` + typed safe parameters) as sent by the Authority or the BFF. */
export type CodedTextItem = { code: string; parameters: Record<string, unknown> | Record<string, never> };

/** The coded server texts the Console renders, by catalog area (`console.<area>.<CODE>`). */
export type CodedTextArea = "consequence" | "warning";

/** `{name}` placeholders of a catalog template (same syntax as `@enterpriseforms/i18n`). */
const PLACEHOLDER = /\{([A-Za-z_][A-Za-z0-9_]*)\}/g;

/** Parameters whose values are free text from people (identity, directory or operator-entered values): bidi-isolated when shown. */
const FREE_TEXT_PARAMETERS: ReadonlySet<string> = new Set(["subjectIdentifier", "issuerUri", "organizationDisplayName", "incidentReference", "ownerUserId"]);

/** Splits a template into text and the given values; `null` when a placeholder has no value (checked before anything is inserted). */
export function templateParts(template: string, values: Readonly<Record<string, string>>, isolate: (name: string) => boolean = () => false): TextPart[] | null {
  const parts: TextPart[] = [];
  let last = 0;
  for (const match of template.matchAll(PLACEHOLDER)) {
    const name = match[1]!;
    if (!Object.prototype.hasOwnProperty.call(values, name)) {
      return null;
    }
    if (match.index > last) {
      parts.push({ kind: "text", text: template.slice(last, match.index) });
    }
    parts.push({ kind: "value", text: values[name]!, isolate: isolate(name) });
    last = match.index + match[0].length;
  }
  if (last < template.length) {
    parts.push({ kind: "text", text: template.slice(last) });
  }
  return parts;
}

/**
 * Parameters as display text: counts formatted in the rendered language, the expiry instant as a date and time, the role and the
 * assurance mode rendered from their codes; identity and directory values (`subjectIdentifier`, `issuerUri`, `organizationDisplayName`,
 * `incidentReference`, `ownerUserId`) are shown as given. Only strings and numbers are accepted.
 */
function codedParameters(parameters: Record<string, unknown>): Record<string, string> | null {
  const result: Record<string, string> = {};
  for (const [name, value] of Object.entries(parameters)) {
    if (typeof value !== "string" && typeof value !== "number") {
      return null;
    }
    const raw = String(value);
    switch (name) {
      case "count":
      case "recommended":
      case "organizationCount":
      case "removedCount":
        result[name] = Number.isFinite(Number(value)) ? formatNumber(value) : raw;
        break;
      case "expiresOn":
        result[name] = formatDateTime(raw);
        break;
      case "role":
        result[name] = lookup(`console.consequenceRole.${raw}`) ?? raw;
        break;
      case "assuranceMode":
        result[name] = lookup(`console.assuranceName.${raw}`) ?? raw;
        break;
      default:
        result[name] = raw;
    }
  }
  return result;
}

/**
 * Renders a coded server text from the catalog as parts (catalog text and parameter values; free-text values marked for bidi
 * isolation). Returns `null` for an unknown code, unusable parameters or a template placeholder without a parameter — checked against
 * the template before inserting, so a value that itself contains braces (`Acme {Canada}`) is shown as given. The caller then shows the
 * deprecated English text as a marked fallback.
 */
export function codedParts(area: CodedTextArea, item: CodedTextItem | null | undefined): TextPart[] | null {
  if (!item || typeof item.code !== "string") {
    return null;
  }
  const parameters = codedParameters((item.parameters ?? {}) as Record<string, unknown>);
  if (!parameters) {
    return null;
  }
  // Without parameters `lookup` returns the template of the rendered language (with the English fallback of the catalog).
  const template = lookup(`console.${area}.${item.code}`);
  return template === undefined ? null : templateParts(template, parameters, (name) => FREE_TEXT_PARAMETERS.has(name));
}

/** `codedParts` joined to plain text (`null` when the code cannot be rendered from the catalog). */
export function codedText(area: CodedTextArea, item: CodedTextItem | null | undefined): string | null {
  const parts = codedParts(area, item);
  return parts === null ? null : parts.map((part) => part.text).join("");
}

/**
 * A list of coded server texts with their deprecated English twins (same order): each entry from the catalog when its code is
 * known, otherwise the English text at the same position as a marked fallback. Without coded items the English list is used.
 */
export function codedList(area: CodedTextArea, items: readonly CodedTextItem[] | null | undefined, english: readonly string[] | null | undefined): LocalizedText[] {
  const fallback = english ?? [];
  if (!items || items.length === 0) {
    return fallback.map((text) => ({ text, english: true }));
  }
  return items.map((item, index) => {
    const parts = codedParts(area, item);
    return parts !== null ? { text: parts.map((part) => part.text).join(""), english: false, parts } : { text: fallback[index] ?? item.code, english: true };
  });
}

/** Key custody detail: `detailCode` from the catalog, else the deprecated English `detail` as a marked fallback. */
export function keyCustodyDetail(detailCode: string | null | undefined, detail: string | null | undefined): LocalizedText | null {
  const known = detailCode ? lookup(`console.keyCustodyDetail.${detailCode}`) : undefined;
  if (known !== undefined) {
    return { text: known, english: false };
  }
  const raw = (detail ?? "").trim() || (detailCode ?? "");
  return raw ? { text: raw, english: true } : null;
}

/** The development-operators environment notice: `environmentNoticeCode` from the catalog, else the BFF's English notice. */
export function environmentNoticeText(code: string | null | undefined, english: string | null | undefined): LocalizedText {
  const known = code ? lookup(`console.environmentNotice.${code}`) : undefined;
  return known !== undefined ? { text: known, english: false } : english ? { text: english, english: true } : { text: t("console.environmentNotice.DEVELOPMENT_OPERATORS_SYNTHETIC"), english: false };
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
