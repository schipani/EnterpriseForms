import type { FieldDefinitionResponse, RecordProjectionResponse, RestoreFieldChangeResponse, RestorePreviewResponse } from "@enterpriseforms/api-client";
import { t } from "../i18n";
import { formatDateTime } from "./recordList";

/**
 * Phase C6 M3 presentation rules for restoring an earlier version. Whether the Restore action is offered is a convenience
 * derived from the current verified projection; the server decides again (owner, Draft, Authority-verified version,
 * unchanged head, current form validation) and refuses anything else.
 */
export type RestoreEligibility = { kind: "eligible" } | { kind: "hidden" } | { kind: "explain"; title: string; detail: string };

export const RESTORE_REASON_MAX_LENGTH = 500;

export function restoreEligibility(isCurrentVersion: boolean, projection: RecordProjectionResponse | undefined): RestoreEligibility {
  if (isCurrentVersion || !projection) {
    return { kind: "hidden" };
  }
  // Only an owner restores: ownership transfer is an owner right, and the whole record must be readable.
  if (!projection.permissions.canTransferOwnership || !projection.permissions.isCompleteProjection) {
    return { kind: "hidden" };
  }
  const status = projection.lifecycle?.status ?? projection.record.recordStatus;
  if (status === "Draft" && (projection.lifecycle?.contentEditable ?? true) && projection.permissions.canEdit) {
    return { kind: "eligible" };
  }
  if (status === "Submitted") {
    return { kind: "explain", title: t("formRecords.restore.submittedTitle"), detail: t("formRecords.restore.submittedBody") };
  }
  if (status === "Archived") {
    return { kind: "explain", title: t("formRecords.restore.archivedTitle"), detail: t("formRecords.restore.archivedBody") };
  }
  return { kind: "hidden" };
}

/** Fields the restore would change (unchanged fields are summarized, not listed). */
export function changedFields(preview: Pick<RestorePreviewResponse, "fields">): RestoreFieldChangeResponse[] {
  return preview.fields.filter((field) => field.change !== "Unchanged");
}

export function changeLabel(change: string): string {
  switch (change) {
    case "Added":
      return t("formRecords.restore.change.Added");
    case "Cleared":
      return t("formRecords.restore.change.Cleared");
    case "Changed":
      return t("formRecords.restore.change.Changed");
    default:
      return t("formRecords.restore.change.Unchanged");
  }
}

/**
 * Readable form of a wire value for the comparison: option keys become their current display text, booleans Yes/No,
 * instants the person's date format. Fields the current form no longer has keep the raw value.
 */
export function displayValue(wire: string, field: FieldDefinitionResponse | undefined): string {
  if (wire === "") {
    return t("formRecords.restore.empty");
  }
  if (!field) {
    return wire;
  }
  switch (field.fieldDataType) {
    case "Option": {
      const byKey = new Map(field.options.map((option) => [option.optionKey, option.optionDisplayText]));
      return wire
        .split(",")
        .map((key) => byKey.get(key) ?? key)
        .join(", ");
    }
    case "Boolean":
      return wire === "true" ? t("formRecords.restore.yes") : wire === "false" ? t("formRecords.restore.no") : wire;
    case "DateTime":
      return formatDateTime(wire);
    default:
      return wire;
  }
}

export function reasonIsValid(reason: string): boolean {
  const trimmed = reason.trim();
  return trimmed.length > 0 && trimmed.length <= RESTORE_REASON_MAX_LENGTH;
}

export function needsPlaintextAcknowledgement(preview: Pick<RestorePreviewResponse, "plaintextAcknowledgementFieldKeys">): boolean {
  return preview.plaintextAcknowledgementFieldKeys.length > 0;
}

export function canConfirmRestore(preview: Pick<RestorePreviewResponse, "canRestore" | "plaintextAcknowledgementFieldKeys">, reason: string, acknowledged: boolean): boolean {
  return preview.canRestore && reasonIsValid(reason) && (!needsPlaintextAcknowledgement(preview) || acknowledged);
}

/** What a restore never brings back, always shown so nobody expects it to. */
export function exclusions(preview: Pick<RestorePreviewResponse, "unchangedDocumentCount" | "formHasRelatedRecords">): string[] {
  const count = Number(preview.unchangedDocumentCount);
  return [
    count > 0 ? t("formRecords.restore.exclusion.documents", { count }) : t("formRecords.restore.exclusion.noDocuments"),
    preview.formHasRelatedRecords ? t("formRecords.restore.exclusion.relatedOwnHistory") : t("formRecords.restore.exclusion.related"),
    t("formRecords.restore.exclusion.sharing"),
    t("formRecords.restore.exclusion.status"),
    t("formRecords.restore.exclusion.protection"),
  ];
}
