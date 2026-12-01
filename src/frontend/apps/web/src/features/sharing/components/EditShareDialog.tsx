import type { RecordProjectionResponse, RecordShareSummaryResponse } from "@enterpriseforms/api-client";
import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Button, Checkbox, DescriptionList, Dialog, legendClass, LoadingBlock, Select, StatusMessage, TextInput, getActiveFormatter, instantToLocalDateTime, localDateTimeToInstant, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { codeText, t as text, useText } from "../i18n";
import { ShareDocumentSelection, toDocumentRequests, type DocumentSelection } from "./ShareDocumentSelection";

const ROLES = ["Reader", "Contributor", "Manager"] as const;

const pad = (value: number) => String(value).padStart(2, "0");

/** The share's expiry as a `datetime-local` value in the viewer's effective time zone. */
export function toLocalInput(instant: string, timeZone: string): string {
  const local = instantToLocalDateTime(new Date(instant), timeZone);
  return `${local.year}-${pad(local.month)}-${pad(local.day)}T${pad(local.hour)}:${pad(local.minute)}`;
}

/** A `datetime-local` value in the viewer's time zone as an instant; DST gaps and folds are reported, never guessed. */
export function fromLocalInput(value: string, timeZone: string): { instant?: string; problem?: string } {
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(value);
  if (!match) {
    return { problem: text("sharing.edit.problemFormat") };
  }
  const [year, month, day, hour, minute] = match.slice(1).map(Number) as [number, number, number, number, number];
  const result = localDateTimeToInstant({ year, month, day, hour, minute }, timeZone);
  if (result.kind === "gap") {
    return { problem: text("sharing.edit.problemGap") };
  }
  if (result.kind === "ambiguous") {
    return { problem: text("sharing.edit.problemAmbiguous") };
  }
  return { instant: result.instant.toISOString() };
}

/**
 * PG-022/PG-023 (C10 M3, WP-0 Sections 3.2 and 3.5): edit one share. The dialog first reads the share from the Authority, so the
 * revision it edits — sent as `If-Match: "{recordShareId}:{shareRevision}"` — is the committed one, not the list's projection. A
 * stale revision (412) asks the person to reload; an organization conflict (409) is reported and never retried automatically.
 * The new scope replaces the old one: narrowing invalidates delegated shares that it no longer covers (WP-0 Section 3.4).
 */
export function EditShareDialog({ formRecordId, share, projection, onClose }: { formRecordId: string; share: RecordShareSummaryResponse; projection: RecordProjectionResponse; onClose: () => void }) {
  useFormatter();
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const timeZone = getActiveFormatter().settings.timeZone;
  const details = useQuery({
    queryKey: ["share-details", formRecordId, share.recordShareId],
    queryFn: ({ signal }) => api.shares.get(formRecordId, share.recordShareId, signal).then((r) => r.result),
    refetchOnMount: "always",
    staleTime: 0,
  });
  const shareable = projection.record.values.filter((value) => !value.formRecordGroupId).map((value) => value.fieldKey).filter((key, index, all) => all.indexOf(key) === index).sort();
  const displayNames = new Map(projection.fields.map((field) => [field.fieldKey, field.fieldDisplayName]));
  const [edits, setEdits] = useState<{ role?: string; selected?: Set<string>; documents?: DocumentSelection; noExpiry?: boolean; expiry?: string; stepUp: boolean }>({ stepUp: false });
  const loaded = details.data;
  const role = edits.role ?? loaded?.recipientRole ?? share.recipientRole;
  const selected = edits.selected ?? new Set((loaded?.fieldKeys ?? []).filter((key) => shareable.includes(key)));
  const documents: DocumentSelection = edits.documents ?? new Map((loaded?.documents ?? []).map((d) => [d.fileAttachmentId, { download: d.canDownloadDocument, replace: d.canReplaceDocument }]));
  const noExpiry = edits.noExpiry ?? !loaded?.shareExpiresOn;
  const expiry = edits.expiry ?? (loaded?.shareExpiresOn ? toLocalInput(loaded.shareExpiresOn, timeZone) : "");
  const parsedExpiry = noExpiry ? undefined : fromLocalInput(expiry, timeZone);
  const unnamedItems = loaded ? loaded.fieldValueItemIds.length - loaded.fieldKeys.length : 0;

  const save = useMutation({
    mutationFn: () => {
      if (!loaded) {
        throw new Error(t("sharing.edit.notRead"));
      }
      return api.shares
        .update(formRecordId, share.recordShareId, loaded.shareRevision, {
          recipientRole: role,
          fieldKeys: [...selected],
          ...(documents.size > 0 ? { documents: toDocumentRequests(documents) } : {}),
          shareExpiresOn: noExpiry ? null : (parsedExpiry?.instant ?? null),
          noExpiry: noExpiry ? true : null,
          parentRecordShareId: loaded.parentRecordShareId ?? null,
          useDevelopmentStepUp: edits.stepUp,
        })
        .then((r) => r.result);
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["shares", formRecordId] });
      await queryClient.invalidateQueries({ queryKey: ["share-details", formRecordId, share.recordShareId] });
      onClose();
    },
  });
  const failure = save.isError ? presentError(save.error) : null;
  const stale = failure?.status === 412;
  const organizationMoved = failure?.status === 409;
  const reload = async () => {
    save.reset();
    setEdits((current) => ({ stepUp: current.stepUp }));
    await details.refetch();
  };
  const toggle = (key: string, checked: boolean) =>
    setEdits((current) => {
      const next = new Set(current.selected ?? selected);
      if (checked) {
        next.add(key);
      } else {
        next.delete(key);
      }
      return { ...current, selected: next };
    });
  const canSave = !!loaded && loaded.shareStatus === "Active" && selected.size + documents.size > 0 && (noExpiry || !!parsedExpiry?.instant) && edits.stepUp && !stale;

  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : onClose())}
      title={t("sharing.edit.title")}
      description={t("sharing.edit.description")}
      locked={save.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={save.isPending}>
            {t("sharing.common.cancel")}
          </Button>
          <Button busy={save.isPending} disabled={!canSave} onClick={() => save.mutate()}>
            {t("sharing.edit.save")}
          </Button>
        </>
      }
    >
      <div className="flex flex-col gap-3">
        {details.isPending ? <LoadingBlock label={t("sharing.edit.reading")} /> : null}
        {details.isError ? <ErrorPanel error={details.error} onRetry={() => void details.refetch()} /> : null}
        {loaded ? (
          <>
            <DescriptionList
              items={[
                { term: t("sharing.edit.termRecipient"), detail: share.recipientDisplayName ?? loaded.recipientUserId ?? loaded.recipientTeamId ?? t("sharing.common.unknown") },
                { term: t("sharing.edit.termState"), detail: codeText("sharing.shareStatus", loaded.shareStatus) },
                { term: t("sharing.edit.termShareRevision"), detail: String(loaded.shareRevision) },
                { term: t("sharing.edit.termDelegation"), detail: loaded.parentRecordShareId ? t("sharing.edit.delegatedLevel", { level: String(loaded.delegationDepth) }) : loaded.legacyLineageUnresolved ? t("sharing.edit.legacyLineage") : t("sharing.edit.grantedByOwner") },
                { term: t("sharing.edit.termEffectiveExpiry"), detail: loaded.effectiveExpiresOn ? getActiveFormatter().instant(loaded.effectiveExpiresOn) : t("sharing.common.none") },
              ]}
            />
            {loaded.shareStatus !== "Active" ? <StatusMessage tone="info" title={t("sharing.edit.inactive")} /> : null}
            <Select label={t("sharing.common.role")} required value={role} options={ROLES.map((value) => ({ value, label: t(`sharing.role.${value}`) }))} onValueChange={(value) => setEdits((current) => ({ ...current, role: value }))} />
            <fieldset className="flex flex-col gap-2 rounded-control border border-line p-3">
              <legend className={`px-1 ${legendClass}`}>{t("sharing.create.fieldsLegend")}</legend>
              {shareable.map((key) => (
                <Checkbox key={key} label={displayNames.get(key) ?? key} checked={selected.has(key)} onCheckedChange={(checked) => toggle(key, checked === true)} />
              ))}
              {unnamedItems > 0 ? <p className="text-sm text-muted">{t("sharing.edit.unnamedItems", { count: unnamedItems })}</p> : null}
            </fieldset>
            <ShareDocumentSelection documents={projection.documents ?? []} selection={documents} onChange={(next) => setEdits((current) => ({ ...current, documents: next }))}
              allowReplace={!loaded.parentRecordShareId && !loaded.legacyLineageUnresolved && role !== "Reader"} />
            <Checkbox label={t("sharing.edit.noExpiry")} checked={noExpiry} onCheckedChange={(checked) => setEdits((current) => ({ ...current, noExpiry: checked === true }))} />
            {!noExpiry ? (
              <TextInput
                label={t("sharing.edit.expires", { timeZone })}
                type="datetime-local"
                value={expiry}
                required
                error={expiry && parsedExpiry?.problem ? parsedExpiry.problem : undefined}
                helpText={t("sharing.edit.expiresHelp")}
                onChange={(event) => setEdits((current) => ({ ...current, expiry: event.target.value }))}
              />
            ) : null}
            <Checkbox
              label={t("sharing.stepUp.label")}
              checked={edits.stepUp}
              onCheckedChange={(checked) => setEdits((current) => ({ ...current, stepUp: checked === true }))}
              helpText={t("sharing.stepUp.helpSharing")}
            />
          </>
        ) : null}
        {stale ? (
          <StatusMessage tone="warning" title={t("sharing.edit.staleTitle")} actions={<Button size="sm" variant="secondary" onClick={() => void reload()}>{t("sharing.edit.reload")}</Button>}>
            {t("sharing.edit.staleBody")}
          </StatusMessage>
        ) : null}
        {organizationMoved ? (
          <StatusMessage tone="warning" title={t("sharing.edit.organizationMovedTitle")}>
            {t("sharing.edit.organizationMovedBody")}
          </StatusMessage>
        ) : null}
        {save.isError && !stale && !organizationMoved ? <ErrorPanel error={save.error} /> : null}
      </div>
    </Dialog>
  );
}
