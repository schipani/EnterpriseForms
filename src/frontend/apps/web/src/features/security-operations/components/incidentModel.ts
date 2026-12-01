import { getActiveFormatter } from "@enterpriseforms/ui";
import type { StatusTone } from "@enterpriseforms/ui";
import { lookup } from "../i18n";

/**
 * Display vocabulary for security incidents. A type describes what was observed, never who or why. The values are server codes;
 * their labels come from the feature catalog in the rendered interface language (C14). An unknown code is shown as itself.
 */
export const INCIDENT_TYPES = ["ConfirmedIntegrityMismatch", "IntegrityQuarantine", "VerificationServiceUnavailable", "OperationalVerificationFailure"] as const;

export const INCIDENT_SEVERITIES = [
  { value: "Critical", tone: "danger" },
  { value: "High", tone: "warning" },
  { value: "Medium", tone: "info" },
  { value: "Low", tone: "neutral" },
] as const;

export const INCIDENT_STATUSES = [
  { value: "Open", tone: "danger" },
  { value: "Investigating", tone: "warning" },
  { value: "Resolved", tone: "success" },
  { value: "FalsePositive", tone: "neutral" },
] as const;

/** The catalog label of a server code, or the code itself when this client does not know it (version skew only). */
function codeLabel(prefix: string, value: string): string {
  return lookup(`securityOperations.${prefix}.${value}`) ?? value;
}

export function incidentTypeLabel(value: string): string {
  return codeLabel("incidentType", value);
}

export function detectionSourceLabel(value: string): string {
  return codeLabel("detectionSource", value);
}

export function severityOf(value: string): { label: string; tone: StatusTone | "neutral" } {
  return { label: codeLabel("severity", value), tone: INCIDENT_SEVERITIES.find((s) => s.value === value)?.tone ?? "neutral" };
}

export function statusOf(value: string): { label: string; tone: StatusTone | "neutral" } {
  return { label: codeLabel("status", value), tone: INCIDENT_STATUSES.find((s) => s.value === value)?.tone ?? "neutral" };
}

/** Closed statuses need a resolution explanation; closing never restores access to the record. */
export function isClosedStatus(value: string): boolean {
  return value === "Resolved" || value === "FalsePositive";
}

/** What the incident search accepts: INC-xxxxxxxx, REC-xxxxxxxx or a full identifier. Null when the text is not one of them. */
export function parseIncidentSearch(text: string): string | null {
  const trimmed = text.trim();
  if (/^(INC|REC)-[0-9a-f]{8}$/i.test(trimmed)) {
    return trimmed.toUpperCase();
  }
  const unbraced = trimmed.replace(/^\{(.*)\}$/, "$1");
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(unbraced) ? unbraced.toLowerCase() : null;
}

export function formatInstant(value: string | null | undefined): string {
  return value ? getActiveFormatter().instant(value) : "—";
}
