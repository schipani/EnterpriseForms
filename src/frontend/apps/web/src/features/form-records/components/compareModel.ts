import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { displayValue } from "./restoreModel";

/**
 * Phase C16 FR-C6-06 — side-by-side comparison of two record versions. Both sides are the server's authorized, Authority-verified
 * version projections (complete readers only, after any record challenge); nothing here widens what either side shows. Values are
 * matched by stable identity: field definition id, and for repeating sections the entry's stable id (never by position or label).
 */
export interface CompareRow {
  key: string;
  label: string;
  /** Section label and entry position for a value of a repeating section; null at the top level. */
  sectionLabel: string | null;
  entryPosition: number | null;
  left: string;
  right: string;
  leftEncrypted: boolean;
  rightEncrypted: boolean;
  changed: boolean;
  /** False when the current form no longer places the field. */
  inCurrentForm: boolean;
}

export interface CompareDocumentRow {
  fileAttachmentId: string;
  leftName: string | null;
  leftVersion: number | null;
  rightName: string | null;
  rightVersion: number | null;
  changed: boolean;
}

type Projection = Pick<RecordProjectionResponse, "record" | "fields" | "documents" | "layoutVersion">;

interface SideValue {
  wire: string;
  encrypted: boolean;
}

function valuesOf(projection: Projection): Map<string, SideValue> {
  const grouped = new Map<string, { parts: string[]; encrypted: boolean }>();
  for (const value of projection.record.values) {
    const key = `${value.fieldDefinitionId}|${value.formRecordGroupId ?? ""}`;
    const entry = grouped.get(key) ?? { parts: [], encrypted: false };
    entry.parts.push(value.stringValue ?? "");
    entry.encrypted = entry.encrypted || value.applicationEncrypted === true;
    grouped.set(key, entry);
  }
  return new Map([...grouped].map(([key, entry]) => [key, { wire: entry.parts.filter((part) => part !== "").sort().join(","), encrypted: entry.encrypted }]));
}

function positionsOf(projection: Projection): Map<string, { groupKey: string; position: number }> {
  const positions = new Map<string, { groupKey: string; position: number }>();
  for (const group of projection.record.groups ?? []) {
    [...group.occurrences].sort((a, b) => Number(a.groupSortOrder) - Number(b.groupSortOrder)).forEach((occurrence, index) => positions.set(occurrence.formRecordGroupId, { groupKey: group.groupKey, position: index + 1 }));
  }
  return positions;
}

/** Field ids in the order the current layout places them (sections in order); placement order sorts the rows. */
function placementOrder(layoutJson: string): { order: Map<string, number>; sectionTitles: Map<string, string> } {
  const order = new Map<string, number>();
  const sectionTitles = new Map<string, string>();
  try {
    const layout = JSON.parse(layoutJson) as { sections?: Array<{ title?: string; sectionKey?: string; repeat?: { groupDefinitionId?: string }; elements?: Array<{ fieldDefinitionId?: string }> }> };
    for (const section of layout.sections ?? []) {
      if (section.repeat?.groupDefinitionId) {
        sectionTitles.set(section.repeat.groupDefinitionId, section.title ?? section.sectionKey ?? "");
      }
      for (const element of section.elements ?? []) {
        if (element.fieldDefinitionId && !order.has(element.fieldDefinitionId)) {
          order.set(element.fieldDefinitionId, order.size);
        }
      }
    }
  } catch {
    // An unreadable layout only loses the ordering; every value is still compared.
  }
  return { order, sectionTitles };
}

export function compareRows(left: Projection, right: Projection): CompareRow[] {
  const leftValues = valuesOf(left);
  const rightValues = valuesOf(right);
  const positions = new Map([...positionsOf(left), ...positionsOf(right)]);
  const fieldsById = new Map([...left.fields, ...right.fields].map((field) => [field.fieldDefinitionId, field]));
  const { order, sectionTitles } = placementOrder(right.layoutVersion.layoutJson);
  const groupTitleByKey = new Map<string, string>();
  for (const field of fieldsById.values()) {
    if (field.groupDefinitionId && sectionTitles.has(field.groupDefinitionId)) {
      for (const group of [...(left.record.groups ?? []), ...(right.record.groups ?? [])]) {
        if (group.groupDefinitionId === field.groupDefinitionId) {
          groupTitleByKey.set(group.groupKey, sectionTitles.get(field.groupDefinitionId)!);
        }
      }
    }
  }
  const keys = new Set([...leftValues.keys(), ...rightValues.keys()]);
  const rows: (CompareRow & { sort: [number, number, number] })[] = [];
  for (const key of keys) {
    const [fieldDefinitionId = "", groupId = ""] = key.split("|");
    const field = fieldsById.get(fieldDefinitionId);
    const leftValue = leftValues.get(key);
    const rightValue = rightValues.get(key);
    const leftWire = leftValue?.wire ?? "";
    const rightWire = rightValue?.wire ?? "";
    const position = groupId ? positions.get(groupId) : undefined;
    rows.push({
      key,
      label: field?.fieldDisplayName || field?.fieldKey || fieldDefinitionId,
      sectionLabel: position ? groupTitleByKey.get(position.groupKey) || position.groupKey : null,
      entryPosition: position?.position ?? null,
      left: displayValue(leftWire, field),
      right: displayValue(rightWire, field),
      leftEncrypted: leftValue?.encrypted ?? false,
      rightEncrypted: rightValue?.encrypted ?? false,
      changed: leftWire !== rightWire,
      inCurrentForm: order.has(fieldDefinitionId),
      sort: [groupId ? 1 : 0, position?.position ?? 0, order.get(fieldDefinitionId) ?? Number.MAX_SAFE_INTEGER],
    });
  }
  return rows
    .sort((a, b) => a.sort[0] - b.sort[0] || a.sort[1] - b.sort[1] || a.sort[2] - b.sort[2] || a.label.localeCompare(b.label))
    .map((row): CompareRow => ({ key: row.key, label: row.label, sectionLabel: row.sectionLabel, entryPosition: row.entryPosition, left: row.left, right: row.right, leftEncrypted: row.leftEncrypted, rightEncrypted: row.rightEncrypted, changed: row.changed, inCurrentForm: row.inCurrentForm }));
}

export function compareDocuments(left: Projection, right: Projection): CompareDocumentRow[] {
  const ids = new Set([...left.documents, ...right.documents].map((document) => document.fileAttachmentId));
  return [...ids].map((id) => {
    const a = left.documents.find((document) => document.fileAttachmentId === id);
    const b = right.documents.find((document) => document.fileAttachmentId === id);
    return {
      fileAttachmentId: id,
      leftName: a?.originalFileName ?? null,
      leftVersion: a ? Number(a.currentVersionNumber) : null,
      rightName: b?.originalFileName ?? null,
      rightVersion: b ? Number(b.currentVersionNumber) : null,
      changed: (a ? Number(a.currentVersionNumber) : null) !== (b ? Number(b.currentVersionNumber) : null),
    };
  });
}

export { parseRecordCompareSearch, type RecordCompareSearch } from "./compareSearch";
