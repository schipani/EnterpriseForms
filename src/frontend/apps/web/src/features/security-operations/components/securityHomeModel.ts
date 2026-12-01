import { OperationError } from "@enterpriseforms/app-runtime";
import { getRenderedLanguage } from "@enterpriseforms/i18n";
import { getActiveFormatter, type StatusTone } from "@enterpriseforms/ui";
import { lookup, t } from "../i18n";

/**
 * Display rules for the Security Home (PG-052, C8 M4-4). Pure functions only, so the wording that limits what a widget claims is
 * unit-tested. Nothing here decides access: every widget asks the server, and the server asks the Authorization Authority.
 * Server states and kinds are codes; their wording comes from the feature catalog in the rendered interface language (C14),
 * read at call time (components call these during render and re-render on a language change through `useText()`).
 */

/** How a failed widget request is presented. `forbidden` is shown as "not available to your role", never as an outage. */
export type WidgetFailure = "forbidden" | "gate-closed" | "unavailable" | "other";

export function widgetFailure(error: unknown): WidgetFailure {
  if (!(error instanceof OperationError)) {
    return "other";
  }

  if (error.status === 403) {
    return "forbidden";
  }

  if (error.errorCode === "AUTHORITY_GATE_CLOSED") {
    return "gate-closed";
  }

  return error.status === 503 || error.status === 0 ? "unavailable" : "other";
}

const GATE_TONES: Record<string, StatusTone> = { Ready: "success", AwaitingProjection: "warning", AwaitingArchive: "warning", Quarantined: "danger" };

export function gateStateOf(value: string): { label: string; tone: StatusTone; explanation: string } {
  const tone = GATE_TONES[value];
  if (!tone) {
    return { label: value, tone: "warning", explanation: t("securityOperations.gateState.unknown.explanation") };
  }
  return { label: lookup(`securityOperations.gateState.${value}`) ?? value, tone, explanation: lookup(`securityOperations.gateState.${value}.explanation`) ?? "" };
}

export function commandStateLabel(value: string): string {
  return lookup(`securityOperations.commandState.${value}`) ?? value;
}

/**
 * "GrantSystemRole" → "Grant system role". Kinds are codes: a catalogued kind is shown from the catalog; an uncatalogued one (version
 * skew) is spaced in English and shown as the code itself in any other interface language (never invented wording).
 */
export function commandKindLabel(value: string): string {
  const catalogued = lookup(`securityOperations.commandKind.${value}`);
  if (catalogued !== undefined) {
    return catalogued;
  }
  if (getRenderedLanguage() !== "en") {
    return value;
  }
  const spaced = value.replace(/([a-z0-9])([A-Z])/g, "$1 $2").toLowerCase();
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}

export function streamLabel(value: string): string {
  return lookup(`securityOperations.stream.${value}`) ?? value;
}

const COVERAGE_TONES: Record<string, StatusTone | "neutral"> = { Missing: "warning", StaleOrganizationWide: "warning", NoLaterOrganizationContentChange: "neutral" };

export function coverageStateOf(value: string): { label: string; tone: StatusTone | "neutral"; explanation: string } {
  const tone = COVERAGE_TONES[value];
  if (!tone) {
    return { label: value, tone: "warning", explanation: t("securityOperations.coverageState.unknown.explanation") };
  }
  return { label: lookup(`securityOperations.coverageState.${value}`) ?? value, tone, explanation: lookup(`securityOperations.coverageState.${value}.explanation`) ?? "" };
}

/**
 * The completeness badge of a recorded attestation. It describes the attestation when it was taken, never current coverage, so it
 * is never shown in a success tone (a stale attestation must not read as verified now).
 */
export function attestationBadge(attestationComplete: boolean): { label: string; tone: StatusTone | "neutral" } {
  return attestationComplete ? { label: t("securityOperations.coverage.completeWhenAttested"), tone: "neutral" } : { label: t("securityOperations.coverage.incompleteWhenAttested"), tone: "warning" };
}

/** Detail for the "complete when attested" count: how many of those attestations are possibly stale (organization-wide). */
export function completeWhenAttestedDetail(decisions: ReadonlyArray<{ attestationState: string; attestation?: { attestationComplete: boolean } | null }>): string {
  const stale = decisions.filter((d) => d.attestation?.attestationComplete === true && d.attestationState === "StaleOrganizationWide").length;
  return stale > 0 ? t("securityOperations.coverage.staleOfThese", { count: stale }) : t("securityOperations.coverage.asRecorded");
}

/** A compact age such as "45 s", "12 min", "3 h 5 min" or "2 d 4 h" (units from the catalog, numbers from the shared formatter). */
export function formatAge(seconds: number | string | null | undefined): string {
  if (seconds === null || seconds === undefined || seconds === "") {
    return "—";
  }

  const total = Math.max(0, Math.floor(Number(seconds)));
  if (!Number.isFinite(total)) {
    return "—";
  }

  const n = (value: number) => getActiveFormatter().number(value);
  if (total < 60) {
    return t("securityOperations.age.seconds", { seconds: n(total) });
  }

  const minutes = Math.floor(total / 60);
  if (minutes < 60) {
    return t("securityOperations.age.minutes", { minutes: n(minutes) });
  }

  const hours = Math.floor(minutes / 60);
  if (hours < 24) {
    const rest = minutes % 60;
    return rest ? t("securityOperations.age.hoursMinutes", { hours: n(hours), minutes: n(rest) }) : t("securityOperations.age.hours", { hours: n(hours) });
  }

  const days = Math.floor(hours / 24);
  const restHours = hours % 24;
  return restHours ? t("securityOperations.age.daysHours", { days: n(days), hours: n(restHours) }) : t("securityOperations.age.days", { days: n(days) });
}

/** The Security Home link is shown to either role (D8-70) from the existing capabilities only (OD-5): nothing new is granted. */
export function securityHomeVisible(hasCapability: (capability: string) => boolean): boolean {
  return hasCapability("security.administer") || hasCapability("audit.view");
}

/** The search-approval summary: counts over the forms the existing endpoint returns. */
export function approvalTotals(forms: ReadonlyArray<{ activeApprovalCount: number | string; invalidatedApprovalCount: number | string }>): { active: number; invalidated: number; forms: number } {
  return {
    active: forms.reduce((sum, f) => sum + Number(f.activeApprovalCount), 0),
    invalidated: forms.reduce((sum, f) => sum + Number(f.invalidatedApprovalCount), 0),
    forms: forms.filter((f) => Number(f.activeApprovalCount) > 0).length,
  };
}
