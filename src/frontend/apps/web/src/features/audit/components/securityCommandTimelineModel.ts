import type { SecurityCommandTimelineDetailResponse, SecurityCommandTimelineQuery } from "@enterpriseforms/api-client";
import { auditBooleanText, timelineCodeText } from "@enterpriseforms/i18n";
import { localDateRange } from "@enterpriseforms/ui";
import { t } from "../i18n";

/**
 * C8 M4-3 security-command timeline (AC-8.2) filters and display helpers. The server (Authorization Authority) validates every
 * filter again and builds every envelope; this model only offers the classified kinds, builds the query and formats values.
 */
export type TimelineFilterState = { fromDate: string; toDate: string; kind: string; state: string };

export const EMPTY_TIMELINE_FILTERS: TimelineFilterState = { fromDate: "", toDate: "", kind: "all", state: "all" };

export const TIMELINE_PAGE_SIZE = 25;

/** Command kinds shown on the timeline (the Authority's classification; excluded kinds never appear). */
export const TIMELINE_COMMAND_KINDS = [
  "GrantSystemRole",
  "RevokeSystemRole",
  "GrantOrganizationRole",
  "RevokeOrganizationRole",
  "ProposeOrganizationOwnerChange",
  "DisableIdentityBinding",
  "EnableIdentityBinding",
  "RequestOrganizationMembership",
  "CancelOrganizationMembershipRequest",
  "ReplaceOrganizationMembershipRequest",
  "RegisterTeam",
  "AddTeamMember",
  "RemoveTeamMember",
  "UpdateFormUsers",
  "UpdateMandatoryPolicy",
  // BL-DOCSEC-01 DS-1: the organization document security policy (previous and new levels; never the step-up evidence).
  "UpdateDocumentSecurityPolicy",
  // BL-DOCSEC-01 DS-2a: the owner's document PIN commands (the document, its level and revisions; never the PIN or step-up evidence).
  "ProtectDocument",
  "ChangeDocumentPin",
  "UnprotectDocument",
  "ReadmitDocumentPinUser",
  "ReclassifyField",
  "PublishFormSecurityRevision",
  "ApproveFieldSearch",
  "WithdrawFieldSearch",
  "UpdateFieldSearchers",
  // Phase C12 (OD-C12-3): the per-form Record exporters relation (users only, step-up, no self-grant).
  "UpdateRecordExporters",
  "TransferOwnership",
  "CreateShare",
  "RevokeShare",
  "UpdateShareScope",
] as const;

/** Allowlisted audit-stream kinds shown on the timeline. */
export const TIMELINE_AUDIT_KINDS = [
  "AuditAccessAuthorized",
  "FieldSearchExecuted",
  "EnvelopeCapabilityRefused",
  "SecurityAlertRaised",
  "DocumentPinKeyProvisioned",
  "DocumentPinKeyProven",
  "DocumentPinUserBlocked",
  "DocumentUnlocksRevokedByRunbook",
  "DocumentPinProtectionPurged",
  "ProtectionReconciliationAttested",
  "SecurityAdministratorFirstAppointed",
  "SecurityAdministratorRecovered",
  "SecurityAdministratorProvisioningRejected",
  "OrganizationMembershipApproved",
  "OrganizationMembershipApprovalRejected",
  "OrganizationMembershipRejected",
  "PlatformOperatorApprovalRecorded",
  "PlatformOperatorApprovalWithdrawn",
  "PlatformOperatorDecisionRefused",
  "PlatformOperatorApprovalsInvalidated",
  "OrganizationInitialized",
  "OwnerRecoveryOpened",
  "OwnerRecoveryObjected",
  "OwnerRecoveryExecuted",
  "OwnerRecoveryInvalidated",
  "PlatformOrganizationDirectoryViewed",
  "PlatformMembershipRequestViewed",
  "PlatformOwnerRecoveryCaseViewed",
  "PlatformOwnerRecoveryMembersViewed",
  // Phase C12 (WP-0 §3.4, §3.10): export-authorization evidence journalled by the Authority (no security command, no revision change).
  "ExportAuthorized",
  "ExportAuthorizationRebound",
  "ExportPublished",
  "ExportDownloadAuthorized",
  "ExportDownloadStarted",
  "ExportAuthorizationRevoked",
  "ExportRefused",
] as const;

/** Command states a filter can select; labelled from the catalog by code (`audit.commandState.<State>`). */
export const TIMELINE_STATES = ["Pending", "CommittedAwaitingProjection", "Effective", "Rejected", "FailedReconciliation"] as const;

/** "CreateShare" → "Create share"; codes stay codes, this only spaces them (not used for display: kinds are labelled from the catalog). */
export function humanizeKind(kind: string): string {
  const spaced = kind.replace(/([a-z0-9])([A-Z])/g, "$1 $2").toLowerCase();
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}

/** "plaintext_search_permitted" → "Plaintext search permitted" (the English fallback for an Authority detail key without a catalog entry). */
export function humanizeKey(key: string): string {
  const spaced = key.replace(/_/g, " ");
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}

/** A command state's label in the rendered interface language; an unknown state is shown as its code. */
export function stateLabel(state: string | null | undefined): string {
  return state ? (timelineCodeText("commandState", state) ?? state) : "—";
}

export function validateTimelineFilters(state: TimelineFilterState): { toDate?: string } {
  return state.fromDate !== "" && state.toDate !== "" && state.toDate < state.fromDate ? { toDate: t("audit.common.endBeforeStart") } : {};
}

export function hasTimelineFilters(state: TimelineFilterState): boolean {
  return JSON.stringify(state) !== JSON.stringify(EMPTY_TIMELINE_FILTERS);
}

/** The server query (dates are local calendar days sent as UTC instants; the end day is included). */
export function toTimelineQuery(state: TimelineFilterState, cursor?: string): SecurityCommandTimelineQuery {
  const range = localDateRange(state.fromDate, state.toDate);
  const query: SecurityCommandTimelineQuery = { pageSize: TIMELINE_PAGE_SIZE };
  if (range.from) query.from = range.from;
  if (range.before) query.to = range.before;
  if (state.kind !== "all") query.kind = state.kind;
  if (state.state !== "all") query.state = state.state;
  if (cursor) query.cursor = cursor;
  return query;
}

/** "user:<id>" / "team:<id>" → "User 0199a2b3…" (identifiers are shortened for reading; the full value stays in the title). */
export function formatPrincipal(value: string): string {
  const [kind, id] = value.split(":", 2);
  const shortened = id ? id.slice(0, 8) : "";
  return kind === "team" ? t("audit.timeline.principalTeam", { id: shortened }) : t("audit.timeline.principalUser", { id: shortened });
}

/** A detail value for display in the rendered interface language; the full value is kept for the title attribute. */
export function formatDetail(detail: SecurityCommandTimelineDetailResponse): { text: string; full: string } {
  const values = detail.values ?? (detail.value === null || detail.value === undefined ? [] : [detail.value]);
  const full = values.join(", ");
  if (detail.displayName) {
    return { text: detail.displayName, full };
  }

  switch (detail.kind) {
    case "Identifier":
    case "IdentifierList":
      return { text: values.map((v) => `${v.slice(0, 8)}…`).join(", ") || t("audit.timeline.none"), full };
    case "Principal":
    case "PrincipalList":
      return { text: values.map(formatPrincipal).join(", ") || t("audit.timeline.none"), full };
    case "Flag":
      return { text: auditBooleanText(detail.value === "true"), full };
    case "Digest":
      return { text: `${(detail.value ?? "").slice(0, 12)}…`, full };
    default:
      return { text: full || "—", full };
  }
}
