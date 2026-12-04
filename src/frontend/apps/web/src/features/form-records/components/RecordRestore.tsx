import { UserValue } from "@enterpriseforms/form-renderer";
import { errorReasonText, presentError, useApi } from "@enterpriseforms/app-runtime";
import type { RecordProjectionResponse, RecordRestoreResponse, RecordVersionItemResponse, RestorePreviewResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, Checkbox, DataTable, Dialog, LoadingBlock, StatusMessage, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { ErrorPanel } from "../../support";
import { lookup, t as text, useText } from "../i18n";
import { actorText, changeText } from "./historyModel";
import { formatDateTime } from "./recordList";
import { parseProjectionLayout } from "./recordModel";
import {
  RESTORE_REASON_MAX_LENGTH,
  canConfirmRestore,
  changeLabel,
  changedFields,
  changedSections,
  displayValue,
  documentBlockedText,
  documentChangeLabel,
  entryChangeLabel,
  exclusions,
  fieldGroups,
  initialSelection,
  needsPlaintextAcknowledgement,
  restoreEligibility,
  selectionIsEmpty,
  selectionOffered,
  selectionPayload,
  toggled,
  type RestoreSelectionState,
} from "./restoreModel";

/**
 * Phase C6 M3 — "Restore this version". Shown to the owner of a Draft record viewing an earlier version. The dialog loads a
 * server preview (current against restored values, entries, what is not restored, validation against today's form) and
 * asks for a reason before restoring. Restoring adds a new version; nothing earlier is changed. The server checks every
 * condition again — this component never decides eligibility on its own.
 */
export function RestoreVersionAction({ formRecordId, version, projection, onRestored }: { formRecordId: string; version: RecordVersionItemResponse; projection: RecordProjectionResponse | undefined; onRestored: (result: RecordRestoreResponse) => void }) {
  const t = useText();
  const [open, setOpen] = useState(false);
  const eligibility = restoreEligibility(version.isCurrent, projection);
  if (eligibility.kind === "hidden") {
    return null;
  }
  if (eligibility.kind === "explain") {
    return (
      <StatusMessage tone="info" title={eligibility.title}>
        {eligibility.detail}
      </StatusMessage>
    );
  }
  return (
    <>
      <Button icon={ActionIcons.restoreVersion} onClick={() => setOpen(true)}>
        {t("formRecords.restore.button")}
      </Button>
      {open ? (
        <RestoreDialog
          formRecordId={formRecordId}
          revision={Number(version.contentRevision)}
          projection={projection!}
          onClose={() => setOpen(false)}
          onRestored={(result) => {
            setOpen(false);
            onRestored(result);
          }}
        />
      ) : null}
    </>
  );
}

function RestoreDialog({ formRecordId, revision, projection, onClose, onRestored }: { formRecordId: string; revision: number; projection: RecordProjectionResponse; onClose: () => void; onRestored: (result: RecordRestoreResponse) => void }) {
  useFormatter();
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const [acknowledged, setAcknowledged] = useState(false);
  const [attempted, setAttempted] = useState(false);
  const preview = useQuery<RestorePreviewResponse>({
    queryKey: ["records", "restore-preview", formRecordId, revision],
    queryFn: ({ signal }) => api.records.restorePreview(formRecordId, revision, signal).then((r) => r.result),
    retry: false,
    staleTime: 0,
    gcTime: 0,
  });
  // Phase C16 FR-C6-02 / FR-C6-05: the person's selection (everything that changes, at first). A selection other than the whole
  // version is previewed again by the server, which decides validation, acknowledgement and whether it can be restored.
  const [selection, setSelection] = useState<RestoreSelectionState | null>(null);
  useEffect(() => {
    if (preview.data) {
      setSelection(initialSelection(preview.data));
    }
  }, [preview.data]);
  const payload = preview.data && selection ? selectionPayload(selection, preview.data) : null;
  const nothingSelected = selection !== null && selectionIsEmpty(selection);
  const selectionPreview = useQuery<RestorePreviewResponse>({
    queryKey: ["records", "restore-preview", formRecordId, revision, "selection", JSON.stringify(payload)],
    queryFn: () => api.records.restorePreviewSelection(formRecordId, revision, { selection: payload }).then((r) => r.result),
    enabled: payload !== null && !nothingSelected,
    retry: false,
    staleTime: 0,
    gcTime: 0,
  });
  const mutation = useMutation({
    mutationFn: (data: RestorePreviewResponse) =>
      api.records
        .restore(formRecordId, revision, {
          expectedCurrentContentRevision: Number(data.currentContentRevision),
          sourceOperationId: data.sourceOperationId,
          restoreReason: reason.trim(),
          acknowledgePlaintext: acknowledged,
          // Phase C9 (D9-5): the edit layout this preview was validated against must still be the record's edit layout.
          expectedLayoutVersionId: data.layoutVersionId ?? null,
          selection: payload,
        })
        .then((r) => r.result),
    onSuccess: async (result) => {
      // The version page itself stays as it is (it shows this earlier version); everything about the current record refreshes.
      await queryClient.invalidateQueries({ predicate: (query) => query.queryKey[0] === "records" && query.queryKey[1] !== "version" && query.queryKey[1] !== "restore-preview" });
      onRestored(result);
    },
  });

  const full = preview.data;
  // The decisions (blocked, validation, acknowledgement) are those of the selection; the tables show the whole version.
  const data = payload === null ? full : selectionPreview.data;
  const offered = full ? selectionOffered(full) : false;
  const layout = useMemo(() => parseProjectionLayout(projection).layout, [projection]);
  const reasonMissing = attempted && reason.trim().length === 0;
  const confirmable = data && !nothingSelected ? canConfirmRestore(data, reason, acknowledged) : false;
  const fieldsByKey = new Map(projection.fields.map((field) => [field.fieldKey, field]));
  const presented = mutation.isError ? presentError(mutation.error) : null;
  const stale = presented?.code === "CONTENT_REVISION_CONFLICT" || presented?.code === "PRECONDITION_FAILED" || presented?.code === "VERSION_CHANGED" || presented?.code === "EDIT_LAYOUT_CHANGED";

  return (
    <Dialog
      open
      size="large"
      onOpenChange={(next) => (next ? undefined : onClose())}
      title={t("formRecords.restore.dialogTitle", { version: String(revision) })}
      description={t("formRecords.restore.dialogDescription")}
      locked={mutation.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={mutation.isPending}>
            {t("formRecords.common.cancel")}
          </Button>
          {data?.canRestore && !nothingSelected ? (
            <Button
              icon={ActionIcons.restoreVersion}
              busy={mutation.isPending}
              disabled={mutation.isPending || (attempted && !confirmable)}
              onClick={() => {
                setAttempted(true);
                if (confirmable) {
                  mutation.mutate(data);
                }
              }}
            >
              {t("formRecords.restore.confirm", { version: String(revision) })}
            </Button>
          ) : null}
        </>
      }
    >
      {preview.isPending ? <LoadingBlock label={t("formRecords.restore.checking", { version: String(revision) })} /> : null}
      {preview.isError ? <PreviewError error={preview.error} onRetry={() => void preview.refetch()} /> : null}
      {full ? (
        <div className="flex flex-col gap-4">
          <section aria-labelledby="restore-version-heading" className="rounded-control border border-line bg-page px-4 py-3">
            <h3 id="restore-version-heading" className="font-semibold">
              {t("formRecords.restore.versionHeading", { version: String(revision) })}
            </h3>
            <p className="text-sm">
              {t("formRecords.restore.savedBy", { time: formatDateTime(full.version.acceptedOn), actor: actorText(full.version) })}
              {(() => {
                const change = changeText(full.version);
                return ` · ${change.note ? t("formRecords.version.changeWithNote", { change: change.text, note: change.note }) : change.text}`;
              })()}
            </p>
            <p className="text-sm text-muted">
              {t("formRecords.restore.authorityNote", { current: String(full.currentContentRevision), next: String(Number(full.currentContentRevision) + 1) })}
            </p>
          </section>

          {nothingSelected ? <StatusMessage tone="info" title={t("formRecords.restore.nothingSelected")} /> : null}
          {payload !== null && selectionPreview.isFetching ? <LoadingBlock label={t("formRecords.restore.checkingSelection")} /> : null}
          {payload !== null && selectionPreview.isError ? <PreviewError error={selectionPreview.error} onRetry={() => void selectionPreview.refetch()} /> : null}
          {data && !data.canRestore && !nothingSelected ? (
            <StatusMessage tone={data.blockedReasonCode === "RESTORE_NO_CHANGES" ? "info" : "warning"} title={blockedTitle(data.blockedReasonCode)}>
              <BlockedBody data={data} />
              {data.validation && data.validation.fieldKeys.length > 0 ? (
                <ul className="mt-2 list-disc pl-5">
                  {data.validation.fieldKeys.map((key) => (
                    <li key={key}>{fieldsByKey.get(key)?.fieldDisplayName ?? key}</li>
                  ))}
                </ul>
              ) : null}
              {offered && data.blockedReasonCode !== "RESTORE_NO_CHANGES" ? <p className="mt-2">{t("formRecords.restore.selectionBlockedHint")}</p> : null}
            </StatusMessage>
          ) : null}

          {offered && selection ? (
            <SelectionPanel data={full} selection={selection} onChange={setSelection} groups={fieldGroups(layout, projection.fields, full)} fieldsByKey={fieldsByKey} disabled={mutation.isPending} />
          ) : null}

          <ComparisonTable data={full} fieldsByKey={fieldsByKey} />

          {full.sections.length > 0 ? (
            <DataTable
              caption={t("formRecords.restore.sectionsCaption")}
              rowKey={(row) => row.groupKey}
              rows={full.sections}
              columns={[
                { key: "section", header: t("formRecords.restore.section"), isRowHeader: true, render: (row) => <span><bdi dir="auto">{row.label}</bdi>{row.inCurrentForm ? null : <> <Badge tone="warning">{t("formRecords.restore.noLongerInForm")}</Badge></>}</span> },
                { key: "current", header: t("formRecords.restore.entriesNow"), render: (row) => String(row.currentEntryCount) },
                { key: "restored", header: t("formRecords.restore.entriesAfter"), render: (row) => String(row.restoredEntryCount) },
                { key: "detail", header: t("formRecords.restore.detail"), render: (row) => sectionDetail(Number(row.newEntryCount), Number(row.removedEntryCount)) },
              ]}
            />
          ) : null}

          <section aria-labelledby="restore-excluded-heading" className="rounded-control border border-line px-4 py-3">
            <h3 id="restore-excluded-heading" className="font-semibold">
              {t("formRecords.restore.notRestored")}
            </h3>
            <ul className="mt-1 list-disc pl-5 text-sm">
              {exclusions(full).map((line) => (
                <li key={line}>{line}</li>
              ))}
            </ul>
          </section>

          {data?.canRestore && !nothingSelected ? (
            <>
              {needsPlaintextAcknowledgement(data) ? (
                <StatusMessage tone="warning" title={t("formRecords.restore.plaintextTitle")}>
                  {t("formRecords.restore.plaintextBody", { fields: data.plaintextAcknowledgementFieldKeys.map((key) => fieldsByKey.get(key)?.fieldDisplayName ?? key).join(", ") })}
                  <Checkbox label={t("formRecords.restore.plaintextConfirm")} checked={acknowledged} onCheckedChange={(checked) => setAcknowledged(checked === true)} error={attempted && !acknowledged ? t("formRecords.restore.plaintextRequired") : undefined} />
                </StatusMessage>
              ) : null}
              <TextInput
                label={t("formRecords.restore.reason")}
                value={reason}
                required
                maxLength={RESTORE_REASON_MAX_LENGTH}
                helpText={t("formRecords.restore.reasonHelp")}
                error={reasonMissing ? t("formRecords.restore.reasonMissing") : undefined}
                onChange={(event) => setReason(event.target.value)}
              />
            </>
          ) : null}

          {mutation.isError ? (
            stale ? (
              <StatusMessage
                tone="warning"
                title={t("formRecords.restore.staleTitle")}
                actions={
                  <Button size="sm" variant="secondary" onClick={() => { mutation.reset(); void preview.refetch(); }}>
                    {t("formRecords.restore.reviewAgain")}
                  </Button>
                }
              >
                {t("formRecords.restore.staleBody")}
              </StatusMessage>
            ) : (
              <div className="flex flex-col gap-2">
                <ErrorPanel error={mutation.error} />
                {presented && presented.fieldKeys.length > 0 ? (
                  <ul className="list-disc pl-5 text-sm">
                    {presented.fieldKeys.map((key) => (
                      <li key={key}>{fieldsByKey.get(key)?.fieldDisplayName ?? key}</li>
                    ))}
                  </ul>
                ) : null}
              </div>
            )
          ) : null}
        </div>
      ) : null}
    </Dialog>
  );
}

function ComparisonTable({ data, fieldsByKey }: { data: RestorePreviewResponse; fieldsByKey: Map<string, RecordProjectionResponse["fields"][number]> }) {
  const t = useText();
  const changed = changedFields(data);
  const unchanged = data.fields.length - changed.length;
  return (
    <section aria-labelledby="restore-compare-heading" className="flex flex-col gap-2">
      <h3 id="restore-compare-heading" className="font-semibold">
        {t("formRecords.restore.whatChanges")}
      </h3>
      <DataTable
        caption={t("formRecords.restore.compareCaption")}
        rowKey={(row) => `${row.sectionPath ?? ""}/${row.fieldKey}`}
        rows={changed}
        emptyMessage={t("formRecords.restore.noValueChanges")}
        columns={[
          {
            key: "field",
            header: t("formRecords.restore.field"),
            isRowHeader: true,
            render: (row) => (
              <span className="flex flex-col gap-1">
                <bdi dir="auto">{row.label}</bdi>
                {row.sectionPath ? <bdi dir="auto" className="text-xs text-muted">{row.sectionPath}</bdi> : null}
                <span className="flex flex-wrap gap-1">
                  {row.inCurrentForm ? null : <Badge tone="warning">{t("formRecords.restore.noLongerInForm")}</Badge>}
                  {row.storedEncrypted ? <Badge tone="neutral">{t("formRecords.restore.encrypted")}</Badge> : null}
                  {row.plaintextAcknowledgementRequired ? <Badge tone="warning">{t("formRecords.restore.willNotEncrypt")}</Badge> : null}
                </span>
              </span>
            ),
          },
          { key: "current", header: t("formRecords.restore.now"), render: (row) => <ValueText wire={row.currentValue} value={displayValue(row.currentValue, fieldsByKey.get(row.fieldKey))} /> },
          { key: "restored", header: t("formRecords.restore.after"), render: (row) => <ValueText wire={row.restoredValue} value={displayValue(row.restoredValue, fieldsByKey.get(row.fieldKey))} /> },
          { key: "change", header: t("formRecords.restore.change"), render: (row) => changeLabel(row.change) },
        ]}
      />
      {unchanged > 0 ? <p className="text-sm text-muted">{t("formRecords.restore.unchangedOthers", { count: unchanged })}</p> : null}
    </section>
  );
}

/**
 * Phase C16 FR-C6-02 / FR-C6-05 — choose what to restore: changed fields (one by one, or every changed field of a form section),
 * changed repeating sections and their entries, and the version's documents that can be restored. Clearing an item keeps it as it
 * is now. The server validates the selection again and restores nothing else.
 */
function SelectionPanel({ data, selection, onChange, groups, fieldsByKey, disabled }: { data: RestorePreviewResponse; selection: RestoreSelectionState; onChange: (next: RestoreSelectionState) => void; groups: ReturnType<typeof fieldGroups>; fieldsByKey: Map<string, RecordProjectionResponse["fields"][number]>; disabled: boolean }) {
  const t = useText();
  const sections = changedSections(data);
  const documents = (data.documents ?? []).filter((document) => document.change !== "Unchanged");
  const fieldLabel = (key: string) => data.fields.find((field) => field.fieldKey === key && !field.sectionPath)?.label ?? fieldsByKey.get(key)?.fieldDisplayName ?? key;
  return (
    <section aria-labelledby="restore-select-heading" className="flex flex-col gap-3 rounded-control border border-line px-4 py-3">
      <h3 id="restore-select-heading" className="font-semibold">
        {t("formRecords.restore.selectHeading")}
      </h3>
      <p className="text-sm text-muted">{t("formRecords.restore.selectIntro")}</p>
      {groups.map((group) => {
        const title = group.sectionKey === null ? t("formRecords.restore.otherFields") : group.title;
        const all = group.fieldKeys.every((key) => selection.fieldKeys.includes(key));
        return (
          <fieldset key={group.sectionKey ?? "other"} className="flex flex-col gap-1">
            <legend className="font-medium">
              <bdi dir="auto">{title}</bdi>
            </legend>
            {group.fieldKeys.length > 1 ? (
              <Checkbox
                label={t("formRecords.restore.selectSection", { section: title })}
                checked={all}
                disabled={disabled}
                onCheckedChange={(on) => onChange({ ...selection, fieldKeys: group.fieldKeys.reduce((keys, key) => toggled(keys, key, on), selection.fieldKeys) })}
              />
            ) : null}
            <div className={group.fieldKeys.length > 1 ? "flex flex-col gap-1 pl-6" : "flex flex-col gap-1"}>
              {group.fieldKeys.map((key) => (
                <Checkbox key={key} label={<bdi dir="auto">{fieldLabel(key)}</bdi>} checked={selection.fieldKeys.includes(key)} disabled={disabled} onCheckedChange={(on) => onChange({ ...selection, fieldKeys: toggled(selection.fieldKeys, key, on) })} />
              ))}
            </div>
          </fieldset>
        );
      })}
      {sections.map((section) => {
        const on = selection.groupKeys.includes(section.groupKey);
        return (
          <fieldset key={section.groupKey} className="flex flex-col gap-1">
            <legend className="font-medium">
              <bdi dir="auto">{section.label}</bdi>
            </legend>
            <Checkbox label={t("formRecords.restore.restoreSection", { section: section.label })} checked={on} disabled={disabled || !section.inCurrentForm} onCheckedChange={(checked) => onChange({ ...selection, groupKeys: toggled(selection.groupKeys, section.groupKey, checked) })} />
            {on && (section.entries ?? []).length > 1 ? (
              <div className="flex flex-col gap-1 pl-6">
                {(section.entries ?? []).map((entry) => (
                  <Checkbox
                    key={entry.formRecordGroupId}
                    label={
                      <span>
                        {t("formRecords.restore.entryLabel", { position: String(entry.position) })} <span className="text-muted">({entryChangeLabel(entry.change)})</span>
                      </span>
                    }
                    checked={!selection.excludedEntryIds.includes(entry.formRecordGroupId)}
                    disabled={disabled}
                    onCheckedChange={(checked) => onChange({ ...selection, excludedEntryIds: toggled(selection.excludedEntryIds, entry.formRecordGroupId, !checked) })}
                  />
                ))}
                <p className="text-sm text-muted">{t("formRecords.restore.entriesNote")}</p>
              </div>
            ) : null}
          </fieldset>
        );
      })}
      {documents.length > 0 ? (
        <section aria-labelledby="restore-documents-heading" className="flex flex-col gap-2">
          <h4 id="restore-documents-heading" className="font-medium">
            {t("formRecords.restore.documentsHeading")}
          </h4>
          <p className="text-sm text-muted">{t("formRecords.restore.documentsIntro")}</p>
          <DataTable
            caption={t("formRecords.restore.documentsCaption")}
            rowKey={(row) => row.fileAttachmentId}
            rows={documents}
            columns={[
              {
                key: "restore",
                header: t("formRecords.restore.restoreColumn"),
                render: (row) =>
                  row.restorable ? (
                    <Checkbox
                      label={<span className="sr-only">{t("formRecords.restore.restoreDocument", { fileName: row.fileName })}</span>}
                      checked={selection.documentIds.includes(row.fileAttachmentId)}
                      disabled={disabled}
                      onCheckedChange={(checked) => onChange({ ...selection, documentIds: toggled(selection.documentIds, row.fileAttachmentId, checked) })}
                    />
                  ) : null,
              },
              { key: "file", header: t("formRecords.restore.documentFile"), isRowHeader: true, render: (row) => <UserValue className="break-words">{row.fileName}</UserValue> },
              {
                key: "version",
                header: t("formRecords.restore.documentVersion"),
                render: (row) =>
                  row.currentVersionNumber === null || row.currentVersionNumber === undefined
                    ? t("formRecords.restore.documentVersionRemoved", { restored: String(row.restoredVersionNumber) })
                    : t("formRecords.restore.documentVersions", { restored: String(row.restoredVersionNumber), current: String(row.currentVersionNumber) }),
              },
              { key: "change", header: t("formRecords.restore.change"), render: (row) => (row.restorable ? documentChangeLabel(row.change) : documentBlockedText(row.blockedCode)) },
            ]}
          />
        </section>
      ) : null}
    </section>
  );
}

/** A compared value: stored data, shown as stored and bidi-isolated; the empty marker is interface text. */
function ValueText({ wire, value }: { wire: string; value: string }) {
  // Stored data: language unknown (lang=""), bidi-isolated, never translated (C14 M2).
  return wire === "" ? <span className="text-muted">{value}</span> : <UserValue className="break-words">{value}</UserValue>;
}

function sectionDetail(added: number, removed: number): string {
  const parts: string[] = [];
  if (added > 0) {
    parts.push(text("formRecords.restore.entriesBack", { count: added }));
  }
  if (removed > 0) {
    parts.push(text("formRecords.restore.entriesRemoved", { count: removed }));
  }
  return parts.length === 0 ? text("formRecords.restore.entryValuesChange") : parts.join("; ");
}

function blockedTitle(code: string | null | undefined): string {
  return (code ? lookup(`formRecords.restore.blocked.${code}`) : undefined) ?? text("formRecords.restore.blocked.other");
}

/**
 * Why the preview cannot be restored (Phase C14 §3.3): this feature's sentence for the code, plus the sub-reason
 * (`blockedSubReason`) or the validation rule's reason from the shared error catalog. The server's English `blockedReason` is only
 * a marked fallback (`lang="en"`) for a code this client does not know.
 */
function BlockedBody({ data }: { data: RestorePreviewResponse }) {
  const t = useText();
  const code = data.blockedReasonCode ?? "";
  const sub = data.blockedSubReason ?? null;
  const validation = data.validation ?? null;
  const reasonText =
    (sub ? errorReasonText(code, sub.reason, sub.parameters as Record<string, string | number | boolean>) : undefined) ??
    (validation?.reason ? errorReasonText(validation.code, validation.reason.reason, validation.reason.parameters as Record<string, string | number | boolean>) : undefined);
  const own = code ? lookup(`formRecords.restore.blockedBody.${code}`) : undefined;
  if (reasonText || own) {
    return (
      <>
        {own ? <p>{own}</p> : null}
        {reasonText ? <p>{reasonText}</p> : null}
      </>
    );
  }
  return data.blockedReason ? <span lang="en">{data.blockedReason}</span> : <>{t("formRecords.restore.blocked.other")}</>;
}

function PreviewError({ error, onRetry }: { error: unknown; onRetry: () => void }) {
  const t = useText();
  const presented = presentError(error);
  if (presented.status === 404) {
    return <StatusMessage tone="info" title={t("formRecords.restore.blocked.other")}>{t("formRecords.restore.notFound")}</StatusMessage>;
  }
  if (presented.code === "INTEGRITY_VERIFICATION_FAILED" || presented.code === "INTEGRITY_QUARANTINE") {
    return <StatusMessage tone="danger" title={t("formRecords.restore.unverifiedTitle")}>{t("formRecords.restore.unverifiedBody")}</StatusMessage>;
  }
  if (presented.code === "HISTORIC_VERSION_UNVERIFIABLE" || presented.code === "HISTORIC_KEY_UNAVAILABLE" || presented.code === "ENCRYPTION_UNAVAILABLE" || presented.code === "KEY_UNAVAILABLE") {
    return <StatusMessage tone="warning" title={t("formRecords.restore.keyTitle")}>{t("formRecords.restore.keyBody")}</StatusMessage>;
  }
  return <ErrorPanel error={error} onRetry={onRetry} />;
}
