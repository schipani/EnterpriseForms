import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { StatusMessage } from "@enterpriseforms/ui";
import { t as text, useText } from "../i18n";

/*
 * Phase C9 (CLAUDE.md §3): which published layout a record is shown and edited with depends on the form's version
 * behaviour — Historical (the version the record was created with, for both), Latest (the current version, for both) or
 * Hybrid (shown with the created version, edited with the current one). The server chooses; these helpers only explain it.
 * Values of fields that are not part of the layout shown are kept unchanged and are not displayed here (D9-8); the
 * record's version history shows them to people allowed to read them.
 */

type VersionInfo = Pick<RecordProjectionResponse, "layoutVersion" | "versionBehavior" | "createdFormVersionNumber" | "editLayoutVersionId" | "editLayoutVersionNumber" | "layoutPurpose">;

const versionNumber = (value: number | string | null | undefined): number | null => (value === null || value === undefined ? null : Number(value));

/** "Layout v3", or "Layout v3 (created with v1)" when the record was created with another version. */
export function layoutBadgeText(projection: VersionInfo): string {
  const shown = Number(projection.layoutVersion.versionNumber);
  const created = versionNumber(projection.createdFormVersionNumber);
  return created !== null && created !== shown ? text("formRecords.layout.badgeCreated", { shown: String(shown), created: String(created) }) : text("formRecords.layout.badge", { shown: String(shown) });
}

/** On the record page: says when edits use another layout than the one shown, or when no edit layout is available. */
export function ViewLayoutNotice({ projection, canEdit }: { projection: VersionInfo; canEdit: boolean }) {
  const t = useText();
  const shown = Number(projection.layoutVersion.versionNumber);
  const edit = versionNumber(projection.editLayoutVersionNumber);
  if (canEdit && (projection.editLayoutVersionId === null || projection.editLayoutVersionId === undefined)) {
    return (
      <StatusMessage tone="warning" title={t("formRecords.layout.notEditableTitle")}>
        {t("formRecords.layout.notEditableBody")}
      </StatusMessage>
    );
  }
  if (projection.versionBehavior === "Hybrid" && edit !== null && edit !== shown) {
    return (
      <StatusMessage tone="info" title={t("formRecords.layout.hybridTitle", { shown: String(shown), edit: String(edit) })}>
        {t("formRecords.layout.hybridBody")}
      </StatusMessage>
    );
  }
  return null;
}

/** On the edit page: which layout this edit is validated against, and how it relates to the version the record was created with. */
export function EditLayoutNotice({ projection }: { projection: VersionInfo }) {
  const t = useText();
  const editing = Number(projection.layoutVersion.versionNumber);
  const created = versionNumber(projection.createdFormVersionNumber);
  if (projection.versionBehavior === "Historical") {
    return (
      <div className="mb-4">
        <StatusMessage tone="info" title={t("formRecords.layout.historicalTitle", { version: String(editing) })}>
          {t("formRecords.layout.historicalBody")}
        </StatusMessage>
      </div>
    );
  }
  if (created === null || created === editing) {
    return null;
  }
  return (
    <div className="mb-4">
      <StatusMessage tone="info" title={t("formRecords.layout.currentTitle", { version: String(editing) })}>
        {projection.versionBehavior === "Hybrid" ? t("formRecords.layout.currentHybrid", { created: String(created) }) : t("formRecords.layout.currentLatest", { created: String(created) })} {t("formRecords.layout.keptValues")}
      </StatusMessage>
    </div>
  );
}
