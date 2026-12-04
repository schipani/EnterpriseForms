import { auditText, historyText, presentationText, timelineText } from "./catalogs";
import type { InterfaceLanguage } from "./language";
import { formatCount, formatInstant, getRenderedLanguage as currentLanguage } from "./source";

/**
 * Code-keyed lookups over the shared catalogs (Phase C14 §3.3) for feature lanes. Every function takes stable codes from the
 * server, never English text, and returns the text in the rendered interface language (or `language`), or `undefined` when the
 * catalog has no entry (version skew), so the caller shows its own marked fallback. Parameters are inserted as text; numbers and
 * ISO 8601 instants are formatted with the shared formatter.
 */

type Params = Readonly<Record<string, string | number | boolean | null | undefined>>;

/**
 * The name or description of a built-in (seeded, global) option list, by its stable `globalListKey`; `fallback` (the seeded name)
 * only for an unknown key. Organization-defined list names are user content and never go through this function.
 */
export function globalListText(globalListKey: string | null | undefined, part: "name" | "description", fallback: string, language?: InterfaceLanguage): string {
  return globalListKey && /^[a-z][a-z0-9_]{0,63}$/.test(globalListKey) ? (presentationText.lookup(`presentation.globalList.${globalListKey}.${part}`, undefined, language ?? currentLanguage()) ?? fallback) : fallback;
}

const CODE = /^[A-Za-z][A-Za-z0-9_]{0,80}$/;
const KEY = /^[A-Za-z][A-Za-z0-9_.]{0,120}$/;
const INSTANT = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})$/;

function textParams(params: Params | undefined): Record<string, string | number> | undefined {
  if (!params) {
    return undefined;
  }
  const out: Record<string, string | number> = {};
  for (const [name, value] of Object.entries(params)) {
    if (value === null || value === undefined) {
      continue;
    }
    if (typeof value === "number") {
      // `count` selects a plural form and is formatted by the plural rendering itself; other numbers are formatted here.
      out[name] = name === "count" ? value : formatCount(value);
    } else if (typeof value === "boolean") {
      out[name] = auditText.t(value ? "audit.value.yes" : "audit.value.no");
    } else {
      out[name] = INSTANT.test(value) ? formatInstant(value) : value;
    }
  }
  return out;
}

/** Leaves no `{placeholder}` visible when a parameter was dropped. */
function settle(text: string | undefined): string | undefined {
  return text?.replace(/\{[A-Za-z_][A-Za-z0-9_]*\}/g, "—");
}

// ---------------------------------------------------------------------------------------------------------------- audit

/** The action's name (`AuditEventResponse.action`). */
export function auditActionLabel(action: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(action) ? auditText.lookup(`audit.action.${action}.label`, undefined, language) : undefined;
}

/** The action's catalog sentence (descriptionSource `Catalog`). */
export function auditActionDescription(action: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(action) ? auditText.lookup(`audit.action.${action}.description`, undefined, language) : undefined;
}

/** The label shown for an action the server marks unrecognized (`recognized: false`, envelope only) or that the catalog lacks. */
export function auditUnrecognizedLabel(language?: InterfaceLanguage): string {
  return auditText.textIn(language ?? currentLanguage())("audit.unrecognized.label");
}

/** The explanation shown for an unrecognized action (only the event envelope is shown; it may be forged or newer). */
export function auditUnrecognizedDescription(language?: InterfaceLanguage): string {
  return auditText.textIn(language ?? currentLanguage())("audit.unrecognized.description");
}

/** The label of a metadata item or a withheld item by its key, preferring the action's own row. */
export function auditMetadataLabel(key: string, action?: string, language?: InterfaceLanguage): string | undefined {
  if (!KEY.test(key)) {
    return undefined;
  }
  const own = action && CODE.test(action) ? auditText.lookup(`audit.action.${action}.metadata.${key}`, undefined, language) : undefined;
  return own ?? auditText.lookup(`audit.metadata.${key}`, undefined, language);
}

/** A withheld item's label (withheld items carry their metadata key). */
export const auditWithheldLabel = auditMetadataLabel;

/** The withholding notice of a `policyCode` (FREE_TEXT, DESIGN_LABEL, DESIGN_DIFF, RECORD_SCOPE, UNEXPECTED_SHAPE). */
export function auditPolicyText(policyCode: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(policyCode) ? auditText.lookup(`audit.policy.${policyCode}`, undefined, language) : undefined;
}

/** A boolean metadata value (`booleanValue`). */
export function auditBooleanText(value: boolean, language?: InterfaceLanguage): string {
  return auditText.textIn(language ?? currentLanguage())(value ? "audit.value.yes" : "audit.value.no");
}

/** The label of a `descriptionSource` (Catalog, StoredEvidence). */
export function auditDescriptionSourceText(code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? auditText.lookup(`audit.descriptionSource.${code}`, undefined, language) : undefined;
}

/** Audit explorer and security-command timeline statements (`orderingStatementCode`, `evidenceStatementCode`, access evidence). */
export function auditStatementText(code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? auditText.lookup(`audit.statement.${code}`, undefined, language) : undefined;
}

/** An actor's `displayNameKind` other than `Directory` (whose name is shown as given), e.g. `FormerMember`. */
export function auditActorNameText(kind: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(kind) && kind !== "Directory" ? auditText.lookup(`audit.actorName.${kind}`, undefined, language) : undefined;
}

// ---------------------------------------------------------------------------------------------------------------- history

/** A record history version's `changeKind`, with `restoredFromVersion` for `Restored`. */
export function historyChangeKindText(changeKind: string, restoredFromVersion?: number | null, language?: InterfaceLanguage): string | undefined {
  if (!CODE.test(changeKind)) {
    return undefined;
  }
  if (typeof restoredFromVersion === "number") {
    const withParameters = historyText.lookup(`history.changeKind.${changeKind}.withParameters`, { restoredFromVersion: formatCount(restoredFromVersion) }, language);
    if (withParameters) {
      return withParameters;
    }
  }
  return historyText.lookup(`history.changeKind.${changeKind}`, undefined, language);
}

/** A history `actorNameKind` other than `Directory` (UnknownUser, ProtectionMigrationSystem). */
export function historyActorNameText(kind: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(kind) && kind !== "Directory" ? historyText.lookup(`history.actorName.${kind}`, undefined, language) : undefined;
}

// ---------------------------------------------------------------------------------------------------------------- statements

/** Security Home, security incident and member directory statement codes (with `listLimit` and similar parameters). */
export function statementText(code: string, params?: Params, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? settle(presentationText.lookup(`presentation.statement.${code}`, textParams(params), language)) : undefined;
}

/**
 * An Advanced Search result's scope statement (`scopeStatementCode` with `scopeStatementParameters`: `scopeRecordCount`,
 * `pendingCreationCount`), a plural sentence by the record count; undefined for an unknown code or missing counts (the caller then
 * shows the server's deprecated sentence marked `lang="en"`). R-L-WEB-2-12.
 */
export function searchScopeText(code: string | null | undefined, parameters: unknown, language?: InterfaceLanguage): string | undefined {
  if (!code || !/^FIELD_SEARCH_SCOPE_[A-Z_]+$/.test(code)) {
    return undefined;
  }
  const count = (name: string): number | undefined => {
    const value = parameters && typeof parameters === "object" ? (parameters as Record<string, unknown>)[name] : undefined;
    const number = typeof value === "number" ? value : typeof value === "string" && /^\d+$/.test(value) ? Number(value) : undefined;
    return number !== undefined && Number.isSafeInteger(number) && number >= 0 ? number : undefined;
  };
  const records = count("scopeRecordCount");
  const pending = count("pendingCreationCount");
  if (records === undefined || pending === undefined) {
    return undefined;
  }
  // Phase C16: a search across forms also names how many forms were searched (searchedFormCount).
  const forms = count("searchedFormCount");
  const sentence = presentationText.lookup(`presentation.statement.${code}`, { count: records, pending: formatCount(pending), ...(forms === undefined ? {} : { forms: formatCount(forms) }) }, language);
  // C15-D-15: records protected by a passphrase the caller has not unlocked are not searched; the optional typed count names them.
  const locked = count("lockedRecordCount");
  if (sentence && locked !== undefined && locked > 0) {
    return `${sentence} ${presentationText.lookup("presentation.statement.FIELD_SEARCH_LOCKED_NOTICE", { count: locked, locked: formatCount(locked) }, language)}`;
  }
  return sentence;
}

/** Publish-impact statement codes (`dataStatementCode`, `scopeStatementCode`) and protection `basisCode`. */
export function publishStatementText(code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? presentationText.lookup(`presentation.publish.${code}`, undefined, language) : undefined;
}

/** A publish-impact notice code (`PublishImpactNoticeResponse.code`). */
export function publishNoticeText(code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? presentationText.lookup(`presentation.publishNotice.${code}`, undefined, language) : undefined;
}

/** A notice severity (`Attention`, `Information`). */
export function noticeSeverityText(severity: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(severity) ? presentationText.lookup(`presentation.noticeSeverity.${severity}`, undefined, language) : undefined;
}

// ---------------------------------------------------------------------------------------------------------------- comparison

export type ComparisonCodeKind = "target" | "changeType" | "significance" | "aspect" | "valueKind";

/** A comparison target, change type, significance, aspect or value kind name. */
export function comparisonText(kind: ComparisonCodeKind, code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? presentationText.lookup(`presentation.comparison.${kind}.${code}`, undefined, language) : undefined;
}

/** The comparison's "(no label)" marker (`labelMissing`). */
export function comparisonLabelMissing(language?: InterfaceLanguage): string {
  return presentationText.textIn(language ?? currentLanguage())("presentation.comparison.labelMissing");
}

/** A classification code (Public, Internal, Confidential, Restricted). */
export function classificationText(code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? presentationText.lookup(`presentation.classification.${code}`, undefined, language) : undefined;
}

/** A protection mode code (Standard, ApplicationEncrypted). */
export function protectionModeText(code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? presentationText.lookup(`presentation.protectionMode.${code}`, undefined, language) : undefined;
}

type ComparisonValues = Readonly<Record<string, string | number | boolean | null | undefined>>;

/**
 * One side (`beforeValues` or `afterValues`) of a comparison change with a value kind, as text; `undefined` for an unknown value
 * kind or missing values (the caller then shows the designer's own before/after value).
 */
export function comparisonValueText(valueKind: string, values: ComparisonValues | null | undefined, language?: InterfaceLanguage): string | undefined {
  if (!values) {
    return undefined;
  }
  const t = presentationText.textIn(language ?? currentLanguage());
  const bool = (name: string) => (typeof values[name] === "boolean" ? (values[name] as boolean) : undefined);
  const num = (name: string) => (typeof values[name] === "number" ? formatCount(values[name] as number) : undefined);
  switch (valueKind) {
    case "BOOLEAN": {
      const value = bool("value");
      return value === undefined ? undefined : t(value ? "presentation.comparison.value.yes" : "presentation.comparison.value.no");
    }
    case "PRESENCE": {
      const present = bool("present");
      return present === undefined ? undefined : t(present ? "presentation.comparison.value.present" : "presentation.comparison.value.absent");
    }
    case "AVAILABILITY": {
      const available = bool("available");
      return available === undefined ? undefined : t(available ? "presentation.comparison.value.available" : "presentation.comparison.value.unavailable");
    }
    case "PLACEMENT": {
      const span = num("columnSpan");
      if (span === undefined) return undefined;
      const parts = [t("presentation.comparison.value.placement", { columnSpan: span })];
      const start = num("columnStart");
      if (start !== undefined) parts.push(t("presentation.comparison.value.placementColumn", { columnStart: start }));
      if (bool("startOnNewRow") === true) parts.push(t("presentation.comparison.value.placementNewRow"));
      return parts.join(", ");
    }
    case "REPEAT": {
      const min = num("minOccurrences");
      const max = num("maxOccurrences");
      if (min === undefined || max === undefined) return undefined;
      const parts = [t("presentation.comparison.value.repeat", { minOccurrences: min, maxOccurrences: max })];
      if (bool("allowAdd") === true) parts.push(t("presentation.comparison.value.repeatAdd"));
      if (bool("allowRemove") === true) parts.push(t("presentation.comparison.value.repeatRemove"));
      if (bool("allowReorder") === true) parts.push(t("presentation.comparison.value.repeatReorder"));
      return parts.join(", ");
    }
    case "UPLOAD_POLICY": {
      const parts: string[] = [];
      const files = num("maxFiles");
      if (files !== undefined) parts.push(t("presentation.comparison.value.uploadFiles", { maxFiles: files }));
      const multiple = bool("allowMultiple");
      if (multiple !== undefined) parts.push(t(multiple ? "presentation.comparison.value.uploadMultiple" : "presentation.comparison.value.uploadSingle"));
      if (typeof values["maxFileSizeBytes"] === "number") {
        parts.push(t("presentation.comparison.value.uploadSize", { maxFileSize: formatCount(Math.round(((values["maxFileSizeBytes"] as number) / (1024 * 1024)) * 10) / 10) }));
      }
      if (typeof values["allowedContentTypes"] === "string" && values["allowedContentTypes"] !== "") {
        parts.push(t("presentation.comparison.value.uploadTypes", { types: (values["allowedContentTypes"] as string).split(",").join(", ") }));
      }
      return parts.length > 0 ? parts.join(", ") : undefined;
    }
    case "PROTECTION": {
      const classification = typeof values["classification"] === "string" ? (classificationText(values["classification"] as string, language) ?? (values["classification"] as string)) : undefined;
      const mode = typeof values["protectionMode"] === "string" ? (protectionModeText(values["protectionMode"] as string, language) ?? (values["protectionMode"] as string)) : undefined;
      return classification && mode ? t("presentation.comparison.value.protection", { classification, protectionMode: mode }) : (classification ?? mode);
    }
    default:
      return undefined;
  }
}

// ---------------------------------------------------------------------------------------------------------------- Authority texts

export type AuthorityTextKind = "consequence" | "warning" | "keyCustody" | "statement" | "assuranceMode" | "environmentNotice" | "attestationIncompleteReason";

/**
 * A `CodedText` of the Authority or the Platform Console BFF (`{ code, parameters }`), e.g. membership consequences, owner warnings,
 * key custody details, the protection attestation coverage statement (`PROTECTION_ATTESTATION_COVERAGE`), assurance modes and
 * attestation incomplete reasons. Identity and directory parameters are shown as given; `role` and `assuranceMode` are codes
 * rendered from the catalog; numbers and instants are formatted.
 */
export function authorityText(kind: AuthorityTextKind, item: { code: string; parameters?: Params | null }, language?: InterfaceLanguage): string | undefined {
  if (!CODE.test(item.code)) {
    return undefined;
  }
  const params: Record<string, string | number | boolean | null | undefined> = { ...(item.parameters ?? {}) };
  if (typeof params["role"] === "string") {
    params["role"] = presentationText.lookup(`presentation.authority.role.${params["role"]}`, undefined, language) ?? params["role"];
  }
  if (typeof params["assuranceMode"] === "string") {
    params["assuranceMode"] = presentationText.lookup(`presentation.authority.assuranceMode.${params["assuranceMode"]}`, undefined, language) ?? params["assuranceMode"];
  }
  return settle(presentationText.lookup(`presentation.authority.${kind}.${item.code}`, textParams(params), language));
}

// ---------------------------------------------------------------------------------------------------------------- timeline

export type TimelineCodeKind = "detailKey" | "withheldField" | "source" | "evidenceBasis" | "reportedBy" | "archiveState" | "commandState" | "kind" | "receiptState";

/**
 * Security-command timeline and record activity codes (phase 5): a detail key's label (snake_case key), a withheld field's name,
 * the item kind, command state, source, evidence basis, reporter, archive state or audit receipt state.
 */
export function timelineCodeText(kind: TimelineCodeKind, code: string, language?: InterfaceLanguage): string | undefined {
  return /^[A-Za-z][A-Za-z0-9_]{0,80}$/.test(code) ? timelineText.lookup(`timeline.${kind}.${code}`, undefined, language) : undefined;
}
