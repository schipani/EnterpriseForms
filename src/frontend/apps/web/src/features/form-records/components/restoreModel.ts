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
    case "DisposedByRetention":
      return t("formRecords.restore.change.DisposedByRetention");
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
export function exclusions(preview: Pick<RestorePreviewResponse, "unchangedDocumentCount" | "formHasRelatedRecords"> & Partial<Pick<RestorePreviewResponse, "documents">>): string[] {
  const count = Number(preview.unchangedDocumentCount);
  // Phase C16 FR-C6-05: when documents of the version can be restored, they are chosen above; the rest stay as they are.
  const documents = restorableDocuments({ documents: preview.documents ?? null }).length > 0
    ? t("formRecords.restore.exclusion.documentsSelectable")
    : count > 0 ? t("formRecords.restore.exclusion.documents", { count }) : t("formRecords.restore.exclusion.noDocuments");
  return [
    documents,
    preview.formHasRelatedRecords ? t("formRecords.restore.exclusion.relatedOwnHistory") : t("formRecords.restore.exclusion.related"),
    t("formRecords.restore.exclusion.sharing"),
    t("formRecords.restore.exclusion.status"),
    t("formRecords.restore.exclusion.protection"),
  ];
}

/**
 * Phase C16 FR-C6-02 / FR-C6-05 — what the person chose to restore. The server validates every key again and restores only the
 * selection; everything else keeps its current value. `excludedEntryIds` are entries of the version the person left out of a
 * selected section (restoring selected entries keeps every current entry and removes none).
 */
export interface RestoreSelectionState {
  fieldKeys: string[];
  groupKeys: string[];
  excludedEntryIds: string[];
  documentIds: string[];
}

/** The selection as sent to the server; null = the whole version's values and no documents (the C6 exact restore). */
export interface RestoreSelectionPayload {
  fieldKeys: string[] | null;
  groupKeys: string[] | null;
  groupEntryIds: string[] | null;
  excludedFieldKeys: string[] | null;
  documentIds: string[] | null;
}

type PreviewShape = Pick<RestorePreviewResponse, "fields" | "sections" | "documents">;

/** Top-level fields the restore would change (fields of repeating sections are chosen through their section). */
export function topLevelChanges(preview: Pick<RestorePreviewResponse, "fields">): RestoreFieldChangeResponse[] {
  return changedFields(preview).filter((field) => !field.sectionPath);
}

/** Repeating sections whose entries the restore would change. */
export function changedSections(preview: Pick<RestorePreviewResponse, "sections">): RestorePreviewResponse["sections"] {
  return preview.sections.filter(
    (section) =>
      Number(section.newEntryCount) > 0 ||
      Number(section.removedEntryCount) > 0 ||
      Number(section.currentEntryCount) !== Number(section.restoredEntryCount) ||
      (section.entries ?? []).some((entry) => entry.change !== "Unchanged"),
  );
}

/** Documents of the version that can be restored (a different or removed version that the current form still accepts). */
export function restorableDocuments(preview: Pick<RestorePreviewResponse, "documents">): NonNullable<RestorePreviewResponse["documents"]> {
  return (preview.documents ?? []).filter((document) => document.restorable && document.change !== "Unchanged");
}

/** Everything selected: every changed field and section, and every restorable document. */
export function initialSelection(preview: PreviewShape): RestoreSelectionState {
  return {
    fieldKeys: topLevelChanges(preview).map((field) => field.fieldKey),
    groupKeys: changedSections(preview).map((section) => section.groupKey),
    excludedEntryIds: [],
    documentIds: restorableDocuments(preview).map((document) => document.fileAttachmentId),
  };
}

export function selectionIsEmpty(selection: RestoreSelectionState): boolean {
  return selection.fieldKeys.length === 0 && selection.groupKeys.length === 0 && selection.documentIds.length === 0;
}

/** The server form of a selection; null when it equals the whole version without documents (the C6 restore). */
export function selectionPayload(selection: RestoreSelectionState, preview: PreviewShape): RestoreSelectionPayload | null {
  const allFields = topLevelChanges(preview).every((field) => selection.fieldKeys.includes(field.fieldKey));
  const allSections = changedSections(preview).every((section) => selection.groupKeys.includes(section.groupKey));
  if (allFields && allSections && selection.excludedEntryIds.length === 0 && selection.documentIds.length === 0) {
    return null;
  }
  const entryIds =
    selection.excludedEntryIds.length === 0
      ? null
      : preview.sections
          .filter((section) => selection.groupKeys.includes(section.groupKey))
          .flatMap((section) => (section.entries ?? []).map((entry) => entry.formRecordGroupId))
          .filter((id) => !selection.excludedEntryIds.includes(id));
  return {
    fieldKeys: [...selection.fieldKeys].sort(),
    groupKeys: [...selection.groupKeys].sort(),
    groupEntryIds: entryIds === null ? null : [...entryIds].sort(),
    excludedFieldKeys: null,
    documentIds: [...selection.documentIds].sort(),
  };
}

/** Adds or removes one value of a selection list (immutable). */
export function toggled(values: string[], value: string, on: boolean): string[] {
  const without = values.filter((item) => item !== value);
  return on ? [...without, value] : without;
}

/** Whether the dialog offers a selection: anything but a record that is not a draft (the server decides each selection again). */
export function selectionOffered(preview: Pick<RestorePreviewResponse, "blockedReasonCode" | "fields" | "sections" | "documents">): boolean {
  if (preview.blockedReasonCode === "RECORD_NOT_EDITABLE") {
    return false;
  }
  return topLevelChanges(preview).length > 0 || changedSections(preview).length > 0 || restorableDocuments(preview).length > 0;
}

export function documentChangeLabel(change: string): string {
  switch (change) {
    case "Replaced":
      return t("formRecords.restore.document.Replaced");
    case "Readded":
      return t("formRecords.restore.document.Readded");
    default:
      return t("formRecords.restore.document.Unchanged");
  }
}

export function documentBlockedText(code: string | null | undefined): string {
  switch (code) {
    case "DOCUMENT_NOT_SCANNED_CLEAN":
      return t("formRecords.restore.documentBlocked.DOCUMENT_NOT_SCANNED_CLEAN");
    case "DOCUMENT_FIELD_NOT_IN_FORM":
      return t("formRecords.restore.documentBlocked.DOCUMENT_FIELD_NOT_IN_FORM");
    case "FILE_TOO_LARGE":
      return t("formRecords.restore.documentBlocked.FILE_TOO_LARGE");
    case "CONTENT_TYPE_NOT_ALLOWED":
      return t("formRecords.restore.documentBlocked.CONTENT_TYPE_NOT_ALLOWED");
    case "FILE_COUNT_EXCEEDED":
      return t("formRecords.restore.documentBlocked.FILE_COUNT_EXCEEDED");
    case "DOCUMENT_DISPOSED_BY_RETENTION":
      return t("formRecords.restore.documentBlocked.DOCUMENT_DISPOSED_BY_RETENTION");
    default:
      return t("formRecords.restore.documentBlocked.other");
  }
}

export interface RestoreFieldGroup {
  /** The layout section key, or null for changed fields the current form no longer places. */
  sectionKey: string | null;
  title: string;
  fieldKeys: string[];
}

/**
 * Phase C16 FR-C6-02: the changed top-level fields grouped by the current form's (non-repeating) sections, so a whole section can be
 * chosen at once; changed fields that are no longer placed form their own group.
 */
export function fieldGroups(layout: { sections: ReadonlyArray<{ sectionKey: string; title?: string | undefined; repeat?: unknown; elements: ReadonlyArray<object> }> } | null, fields: readonly Pick<FieldDefinitionResponse, "fieldDefinitionId" | "fieldKey">[], preview: Pick<RestorePreviewResponse, "fields">): RestoreFieldGroup[] {
  const keyById = new Map(fields.map((field) => [field.fieldDefinitionId, field.fieldKey]));
  const changed = new Set(topLevelChanges(preview).map((field) => field.fieldKey));
  const groups: RestoreFieldGroup[] = [];
  const placed = new Set<string>();
  for (const section of layout?.sections ?? []) {
    if (section.repeat) {
      continue;
    }
    const keys = section.elements.map((element) => { const id = (element as { fieldDefinitionId?: unknown }).fieldDefinitionId; return typeof id === "string" ? keyById.get(id) : undefined; }).filter((key): key is string => key !== undefined && changed.has(key));
    keys.forEach((key) => placed.add(key));
    if (keys.length > 0) {
      groups.push({ sectionKey: section.sectionKey, title: section.title ?? section.sectionKey, fieldKeys: keys });
    }
  }
  const others = [...changed].filter((key) => !placed.has(key));
  if (others.length > 0) {
    groups.push({ sectionKey: null, title: "", fieldKeys: others });
  }
  return groups;
}

export function entryChangeLabel(change: string): string {
  switch (change) {
    case "Added":
      return t("formRecords.restore.entryChange.Added");
    case "Changed":
      return t("formRecords.restore.entryChange.Changed");
    default:
      return t("formRecords.restore.entryChange.Unchanged");
  }
}
