import type { FieldDefinitionResponse, FieldValueResponse, RecordVersionItemResponse } from "@enterpriseforms/api-client";
import type { FormLayout } from "@enterpriseforms/form-renderer";
import { historyText } from "@enterpriseforms/i18n";
import { t } from "../i18n";

/**
 * Phase C6 M2 presentation rules for record history. Facts the Authorization Authority establishes (version number, time,
 * person, current version) are shown plainly; a change description from the local activity log says where it came from, and
 * nothing is invented when no description is recorded.
 */
export interface ChangeText {
  text: string;
  note?: string;
  /** True when no change was recorded (shown muted). */
  notRecorded?: boolean;
}

/**
 * Phase C14 §3.3: the change of a version row is rendered from the server's `changeKind` code (and `restoredFromVersion`), never
 * from the deprecated English `actionLabel`. A row without a code shows "Not recorded".
 */
export function changeText(item: Pick<RecordVersionItemResponse, "actionSource" | "changeKind" | "restoredFromVersion">): ChangeText {
  const kind = item.changeKind ?? null;
  if (!kind || item.actionSource === "None") {
    return { text: t("formRecords.history.notRecorded"), notRecorded: true };
  }
  const restored = item.restoredFromVersion === null || item.restoredFromVersion === undefined ? null : String(item.restoredFromVersion);
  const text = (restored !== null ? historyText.lookup(`history.changeKind.${kind}.withParameters`, { restoredFromVersion: restored }) : undefined) ?? historyText.lookup(`history.changeKind.${kind}`) ?? kind;
  // Phase C16 AC-3: an intent recorded by the Authority is the application's statement, labelled as such (the restore source is verified).
  if (item.actionSource === "RecordedIntent") {
    return { text, note: t("formRecords.history.recordedByApplication") };
  }
  return item.actionSource === "ActivityLog" ? { text, note: t("formRecords.history.fromActivityLog") } : { text };
}

/** The person of a version row: a directory display name (user content, shown as given) or a system/unknown actor by code. */
export function actorText(item: Pick<RecordVersionItemResponse, "actorKind" | "actorDisplayName" | "actorNameKind">): string {
  switch (item.actorNameKind) {
    case "Directory":
      return item.actorDisplayName ?? t("formRecords.actor.UnknownUser");
    case "UnknownUser":
      return t("formRecords.actor.UnknownUser");
    case "ProtectionMigrationSystem":
      return t("formRecords.actor.ProtectionMigrationSystem");
    default:
      break;
  }
  if (item.actorKind === "ProtectionMigration") {
    return t("formRecords.actor.ProtectionMigrationSystem");
  }
  if (item.actorKind === "User") {
    return item.actorDisplayName ?? t("formRecords.actor.UnknownUser");
  }
  return t("formRecords.actor.notKnown");
}

/** Field ids placed anywhere in the layout (ordinary and repeating sections). */
export function placedFieldIds(layout: FormLayout): Set<string> {
  const ids = new Set<string>();
  for (const section of layout.sections) {
    for (const element of section.elements) {
      if (element.kind === "field" || element.kind === "documentCollection") {
        ids.add(element.fieldDefinitionId);
      }
    }
  }
  return ids;
}

export interface OtherRecordedValue {
  fieldDefinitionId: string;
  label: string;
  value: string;
  retired: boolean;
}

/**
 * Values the version holds for fields the current form no longer places. They are shown separately (with the field's current
 * name), so data saved under an earlier form layout stays visible instead of silently disappearing from the view.
 */
export function otherRecordedValues(layout: FormLayout, values: readonly FieldValueResponse[], fields: readonly FieldDefinitionResponse[]): OtherRecordedValue[] {
  const placed = placedFieldIds(layout);
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  return values
    .filter((value) => !placed.has(value.fieldDefinitionId))
    .map((value) => {
      const field = byId.get(value.fieldDefinitionId);
      return { fieldDefinitionId: value.fieldDefinitionId, label: field?.fieldDisplayName || value.fieldKey, value: value.stringValue ?? "", retired: field?.lifecycleStatus === "Retired" };
    })
    .sort((a, b) => a.label.localeCompare(b.label));
}
