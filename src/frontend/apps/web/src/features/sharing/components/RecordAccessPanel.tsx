import type { AuditEventResponse, RecordProjectionResponse, RecordShareSummaryResponse } from "@enterpriseforms/api-client";
import { useApi, usePresence } from "@enterpriseforms/app-runtime";
import { Badge, Button, buttonClass, Card, Checkbox, DataTable, type DataTableColumn, DescriptionList, Dialog, legendClass, LoadingBlock, PresenceIndicator, Select, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ActivityTimeline } from "../../audit";
import { ErrorPanel } from "../../support";
import { codeText, useText, type SharingText } from "../i18n";
import { contributorViewOnlyReasons, viewOnlyReasonText, type ViewOnlyReason } from "./contributorPreview";
import { EditShareDialog } from "./EditShareDialog";
import { RecordSecurityHistoryCard } from "./RecordSecurityHistoryCard";
import { ShareDocumentSelection, toDocumentRequests, type DocumentSelection } from "./ShareDocumentSelection";

/** Role copy follows the Authority's contributor-write switch (Phase C5, D10): never promise an edit that cannot happen. */
const rolesFor = (contributorWritesEnabled: boolean, t: SharingText) => [
  { value: "Reader", label: t("sharing.roleOption.reader") },
  { value: "Contributor", label: contributorWritesEnabled ? t("sharing.roleOption.contributorWrites") : t("sharing.roleOption.contributorNoWrites") },
  { value: "Manager", label: contributorWritesEnabled ? t("sharing.roleOption.managerWrites") : t("sharing.roleOption.managerNoWrites") },
];

/**
 * A record-activity event with the shared-edit flag (C14 §3.3: shared edits carry the `sharedEdit` metadata flag instead of being told
 * apart by their English description). The record-activity response does not carry the flag yet; lane L-BE-TEXT is asked to add it
 * (request R-L-WEB-2). Until it does, no RECORD_UPDATED event is classified as a shared edit — never by its display text.
 */
type CollaborationEvent = AuditEventResponse & { sharedEdit?: boolean | null };

const isCollaborationEvent = (event: CollaborationEvent) =>
  event.eventAction === "RECORD_ACCESS_GRANTED" || event.eventAction === "RECORD_ACCESS_REVOKED" || (event.eventAction === "RECORD_UPDATED" && event.sharedEdit === true);

/** The share recipient's name as the server gives it (display name, else id); `null` when the share names none. */
const recipientOf = (share: Pick<RecordShareSummaryResponse, "recipientDisplayName" | "recipientUserId" | "recipientTeamId">): string | null =>
  share.recipientDisplayName ?? share.recipientUserId ?? share.recipientTeamId ?? null;

/**
 * PG-022 Access tab (CLAUDE.md §4H, ADR-PB-002 Stage B item 5): the caller's effective permissions as decided by the
 * authority for this request, and — for access managers — the record's explicit field-scoped shares with create and
 * revoke. Every list row is a local projection of an authority command; it confers nothing. New fields, child records
 * and documents are never covered by an existing share.
 */
export function RecordAccessPanel({ formRecordId, projection, verifiedScope }: { formRecordId: string; projection: RecordProjectionResponse; verifiedScope?: readonly (string | number | null)[] }) {
  useFormatter();
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const canManage = projection.permissions.canManageAccess;
  const readOnly = verifiedScope !== undefined;
  // The existing list is record-wide. The standalone page needs the scoped Authority read for delegated managers.
  const canListShares = canManage && (!readOnly || projection.permissions.canTransferOwnership);
  const revision = projection.record.authorizationRevision;
  const shares = useQuery({
    queryKey: verifiedScope ? ["record-sharing", "shares", ...verifiedScope, formRecordId, revision] : ["shares", formRecordId],
    queryFn: ({ signal }) => api.shares.list(formRecordId, signal).then((r) => r.result),
    enabled: canListShares,
    refetchOnMount: readOnly ? "always" : true,
  });
  const [open, setOpen] = useState(false);
  const [revokeTarget, setRevokeTarget] = useState<RecordShareSummaryResponse | null>(null);
  // C10 (independent review F-2): revocation is a human share command and needs the step-up, as edits and transfers do.
  const [revokeStepUp, setRevokeStepUp] = useState(false);
  const [editTarget, setEditTarget] = useState<RecordShareSummaryResponse | null>(null);
  const [revokedNotice, setRevokedNotice] = useState<{ name: string | null } | null>(null);
  const writesEnabled = projection.permissions.contributorWritesEnabled;
  const yesNo = (value: boolean) => (value ? t("sharing.common.yes") : t("sharing.common.no"));
  // Collaboration history (owners, who can read the record's activity): grants, revocations and shared edits only.
  const history = useQuery({
    queryKey: verifiedScope ? ["record-sharing", "history", ...verifiedScope, formRecordId, revision] : ["audit", "record", formRecordId],
    queryFn: ({ signal }) => api.audit.record(formRecordId, signal).then((r) => r.result),
    enabled: canListShares && projection.permissions.isCompleteProjection,
    refetchOnMount: readOnly ? "always" : true,
  });
  const sharesVerified = shares.isSuccess && shares.isFetchedAfterMount && shares.fetchStatus === "idle";
  const shareRevisionChanged = readOnly && sharesVerified && String(shares.data.authorizationRevision) !== String(revision);
  const shareData = !readOnly || (sharesVerified && !shareRevisionChanged) ? shares.data : undefined;
  const historyData = !readOnly || (history.isSuccess && history.isFetchedAfterMount && history.fetchStatus === "idle") ? history.data : undefined;
  const collaboration = ((historyData?.events ?? []) as CollaborationEvent[]).filter(isCollaborationEvent);
  const revoke = useMutation({
    mutationFn: (share: RecordShareSummaryResponse) => api.shares.revoke(formRecordId, share.recordShareId, revokeStepUp).then((r) => r.result),
    onSuccess: async (_result, share) => {
      setRevokeTarget(null);
      setRevokeStepUp(false);
      setRevokedNotice({ name: recipientOf(share) });
      await queryClient.invalidateQueries({ queryKey: ["shares", formRecordId] });
      await queryClient.invalidateQueries({ queryKey: ["audit", "record", formRecordId] });
    },
  });
  const activeShares = shareData?.items.filter((share) => share.shareStatus === "Active") ?? [];
  const sharedEditable = (projection.sharedFieldAccess ?? []).filter((item) => item.editable).length;
  const shareActions: DataTableColumn<RecordShareSummaryResponse>[] = readOnly ? [] : [
    {
      key: "actions",
      header: t("sharing.panel.columnActions"),
      isActions: true,
      render: (row) => {
        if (row.shareStatus !== "Active") {
          return null;
        }
        const name = recipientOf(row);
        return (
          <div className="flex gap-1">
            <Button size="sm" variant="ghost" aria-label={name ? t("sharing.panel.editShareFor", { name }) : t("sharing.panel.editShareForUnnamed")} onClick={() => setEditTarget(row)}>
              {t("sharing.common.edit")}
            </Button>
            <Button size="sm" variant="ghost" onClick={() => setRevokeTarget(row)}>{t("sharing.common.revoke")}</Button>
          </div>
        );
      },
    },
  ];

  return (
    <div className="flex flex-col gap-4">
      {canManage && !readOnly ? (
        <div>
          <Link to="/app/records/$formRecordId/sharing" params={{ formRecordId }} className={buttonClass("secondary", "sm")}>{t("sharing.panel.openManager")}</Link>
          {projection.permissions.canTransferOwnership ? (
            <Link to="/app/records/$formRecordId/ownership" params={{ formRecordId }} className={`ml-2 ${buttonClass("secondary", "sm")}`}>{t("sharing.panel.transferOwnership")}</Link>
          ) : null}
        </div>
      ) : null}
      <Card title={t("sharing.panel.permissionsTitle")}>
        <DescriptionList
          items={[
            { term: t("sharing.panel.termRead"), detail: yesNo(projection.permissions.canRead) },
            {
              term: t("sharing.panel.termEdit"),
              detail: projection.permissions.canEdit
                ? t("sharing.common.yes")
                : !projection.permissions.isCompleteProjection && sharedEditable > 0
                  ? t("sharing.panel.sharedFieldsYouCanChange", { count: sharedEditable })
                  : !projection.permissions.isCompleteProjection && !writesEnabled && (projection.sharedFieldAccess ?? []).length > 0
                    ? t("sharing.panel.editNotEnabled")
                    : t("sharing.common.no"),
            },
            { term: t("sharing.panel.termManageAccess"), detail: yesNo(projection.permissions.canManageAccess) },
            { term: t("sharing.panel.termTransferOwnership"), detail: yesNo(projection.permissions.canTransferOwnership) },
            { term: t("sharing.panel.termViewScope"), detail: projection.permissions.isCompleteProjection ? t("sharing.panel.completeRecord") : t("sharing.panel.sharedFieldsOnly", { count: projection.record.values.length }) },
            { term: t("sharing.panel.termAuthorizationRevision"), detail: String(projection.record.authorizationRevision) },
            { term: t("sharing.panel.termCommittedOperation"), detail: projection.record.committedOperationId ?? t("sharing.panel.noCommittedOperation") },
          ]}
        />
        <p className="text-sm text-muted">{t("sharing.panel.permissionsNote")}</p>
      </Card>
      {canListShares ? (
        <Card
          title={shareData ? t("sharing.panel.sharesTitleActive", { count: activeShares.length }) : t("sharing.panel.sharesTitle")}
          actions={
            <>
              <Button size="sm" variant="secondary" busy={shares.isFetching} onClick={() => void shares.refetch()}>
                {t("sharing.common.refresh")}
              </Button>
              {!readOnly ? (
                <Button size="sm" onClick={() => setOpen(true)} disabled={projection.record.values.length === 0}>
                  {t("sharing.panel.shareFields")}
                </Button>
              ) : null}
            </>
          }
        >
          {revokedNotice ? (
            <StatusMessage tone="success" title={revokedNotice.name ? t("sharing.panel.revokedTitle", { name: revokedNotice.name }) : t("sharing.panel.revokedTitleUnnamed")} actions={<Button size="sm" variant="ghost" onClick={() => setRevokedNotice(null)}>{t("sharing.common.dismiss")}</Button>}>
              {t("sharing.panel.revokedBody")}
            </StatusMessage>
          ) : null}
          {!shareData && !shares.isError && !shareRevisionChanged ? <LoadingBlock label={t("sharing.panel.loadingShares")} /> : null}
          {shareRevisionChanged ? <StatusMessage tone="info" title={t("sharing.panel.revisionChanged")} /> : null}
          {shares.isError ? <ErrorPanel error={shares.error} onRetry={() => void shares.refetch()} /> : null}
          {shareData ? (
            <DataTable
              caption={t("sharing.panel.sharesCaption")}
              rowKey={(row) => row.recordShareId}
              rows={shareData.items}
              emptyMessage={t("sharing.panel.noShares")}
              columns={[
                { key: "recipient", header: t("sharing.panel.columnRecipient"), isRowHeader: true, render: (row) => row.recipientDisplayName ?? (row.recipientTeamId ? t("sharing.common.teamRecipient", { teamId: row.recipientTeamId }) : (row.recipientUserId ?? t("sharing.common.unknown"))) },
                { key: "role", header: t("sharing.panel.columnRole"), render: (row) => codeText("sharing.role", row.recipientRole) },
                { key: "changes", header: t("sharing.panel.columnCanChange"), render: (row) => yesNo(row.recipientRole !== "Reader" && writesEnabled) },
                { key: "fields", header: t("sharing.panel.columnFields"), render: (row) => row.fieldKeys.join(", ") },
                { key: "status", header: t("sharing.panel.columnStatus"), render: (row) => <Badge tone={row.shareStatus === "Active" ? "success" : "neutral"}>{codeText("sharing.shareStatus", row.shareStatus)}</Badge> },
                { key: "by", header: t("sharing.panel.columnSharedBy"), render: (row) => row.sharedByDisplayName ?? row.sharedByUserId },
                { key: "created", header: t("sharing.panel.columnCreated"), render: (row) => getActiveFormatter().instant(row.shareCreatedOn) },
                {
                  key: "details",
                  header: t("sharing.panel.columnDetails"),
                  render: (row) => (
                    <Link to="/app/records/$formRecordId/sharing/$recordShareId" params={{ formRecordId, recordShareId: row.recordShareId }} aria-label={recipientOf(row) ? t("sharing.panel.detailsOf", { name: recipientOf(row) ?? "" }) : t("sharing.panel.detailsOfUnnamed")}>
                      {t("sharing.common.details")}
                    </Link>
                  ),
                },
                ...shareActions,
              ]}
            />
          ) : null}
          <StatusMessage tone="info" title={t("sharing.panel.coversTitle")}>
            {t("sharing.panel.coversBody")}
          </StatusMessage>
        </Card>
      ) : null}
      {canListShares && projection.permissions.isCompleteProjection ? (
        <Card
          title={t("sharing.panel.historyTitle")}
          aria-label={t("sharing.panel.historyTitle")}
          actions={
            <Button size="sm" variant="secondary" busy={history.isFetching} onClick={() => void history.refetch()}>
              {t("sharing.common.refresh")}
            </Button>
          }
        >
          {!historyData && !history.isError ? <LoadingBlock label={t("sharing.panel.loadingHistory")} /> : null}
          {history.isError ? <ErrorPanel error={history.error} onRetry={() => void history.refetch()} /> : null}
          {historyData ? (collaboration.length > 0 ? <ActivityTimeline events={collaboration} /> : <p className="text-sm text-muted">{t("sharing.panel.historyEmpty")}</p>) : null}
          <p className="mt-2 text-sm text-muted">{t("sharing.panel.historyNote")}</p>
        </Card>
      ) : null}
      {canListShares && !readOnly ? <RecordSecurityHistoryCard formRecordId={formRecordId} /> : null}
      {!readOnly && editTarget ? <EditShareDialog formRecordId={formRecordId} share={editTarget} projection={projection} onClose={() => setEditTarget(null)} /> : null}
      {!readOnly && open ? <CreateShareDialog formRecordId={formRecordId} projection={projection} contributorWritesEnabled={writesEnabled} onClose={() => setOpen(false)} /> : null}
      <Dialog
        open={!readOnly && revokeTarget !== null}
        onOpenChange={(next) => {
          if (!next) {
            setRevokeTarget(null);
            setRevokeStepUp(false);
          }
        }}
        title={t("sharing.revoke.title")}
        description={t("sharing.revoke.description")}
        locked={revoke.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => { setRevokeTarget(null); setRevokeStepUp(false); }} disabled={revoke.isPending}>
              {t("sharing.common.keep")}
            </Button>
            <Button variant="danger" busy={revoke.isPending} disabled={!revokeStepUp} onClick={() => revokeTarget && revoke.mutate(revokeTarget)}>
              {t("sharing.revoke.confirm")}
            </Button>
          </>
        }
      >
        {revokeTarget ? (
          <p className="text-sm">
            {t("sharing.revoke.summary", { name: recipientOf(revokeTarget) ?? t("sharing.common.unknown"), role: codeText("sharing.role", revokeTarget.recipientRole), fields: revokeTarget.fieldKeys.join(", ") })}
          </p>
        ) : null}
        <Checkbox label={t("sharing.stepUp.label")} checked={revokeStepUp} onCheckedChange={(checked) => setRevokeStepUp(checked === true)} helpText={t("sharing.stepUp.helpSharing")} />
        {revoke.isError ? <ErrorPanel error={revoke.error} /> : null}
      </Dialog>
    </div>
  );
}

/** What the dialog submits; C11 approval passes its own submit with the recipient fixed to the requester (WP-0 R-1). */
export type ShareScopeSubmission = { recipientUserId: string; role: string; fieldKeys: string[]; documents?: ReturnType<typeof toDocumentRequests>; useDevelopmentStepUp: boolean };

/**
 * PG-022 share creation. C11 (WP-0 Section 3.1) reuses it to approve an access request: `fixedRecipient` replaces the person picker and
 * `submit` replaces the C10 create call (the approval endpoint still runs the C10 CreateShare command).
 */
export function CreateShareDialog({ formRecordId, projection, contributorWritesEnabled, onClose, fixedRecipient, submit, title, initialRole }: {
  formRecordId: string;
  projection: RecordProjectionResponse;
  contributorWritesEnabled: boolean;
  onClose: () => void;
  fixedRecipient?: { userId: string; displayName: string };
  submit?: (submission: ShareScopeSubmission) => Promise<unknown>;
  title?: string;
  initialRole?: string;
}) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const users = useQuery({ queryKey: ["users"], queryFn: () => api.organization.users().then((r) => r.result), enabled: !fixedRecipient });
  const presence = usePresence((users.data ?? []).map((user) => user.userId), !!users.data);
  const [pickedRecipient, setRecipientUserId] = useState<string | undefined>(undefined);
  const recipientUserId = fixedRecipient?.userId ?? pickedRecipient;
  const [role, setRole] = useState(initialRole ?? "Reader");
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [documents, setDocuments] = useState<DocumentSelection>(new Map());
  // C10 (independent review F-2): creating a share is a human share command and needs the step-up.
  const [stepUp, setStepUp] = useState(false);
  const displayNames = new Map(projection.fields.map((field) => [field.fieldKey, field.fieldDisplayName]));
  // Only fields with a persisted value can be shared (the share binds to accepted manifest items). Fields of sections that
  // allow multiple entries are not shareable on their own in this version (the server refuses them: FIELD_IN_REPEATING_GROUP).
  const shareable = projection.record.values.filter((value) => !value.formRecordGroupId).map((value) => value.fieldKey).filter((key, index, all) => all.indexOf(key) === index).sort();
  const hasEntries = projection.record.values.some((value) => value.formRecordGroupId);
  // Phase C5: for a role that can change values, preview which selected fields would still be view only (advisory).
  const canChange = role !== "Reader" && contributorWritesEnabled;
  const viewOnly = canChange ? contributorViewOnlyReasons(projection.layoutVersion.layoutJson, projection.fields, selected) : new Map<string, ViewOnlyReason>();
  const create = useMutation({
    mutationFn: () =>
      submit
        ? submit({ recipientUserId: recipientUserId ?? "", role, fieldKeys: [...selected], useDevelopmentStepUp: stepUp, ...(documents.size > 0 ? { documents: toDocumentRequests(documents) } : {}) })
        : api.shares
            .create(formRecordId, { recipientUserId: recipientUserId ?? null, recipientTeamId: null, recipientRole: role, fieldKeys: [...selected], useDevelopmentStepUp: stepUp, ...(documents.size > 0 ? { documents: toDocumentRequests(documents) } : {}) })
            .then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["shares", formRecordId] });
      onClose();
    },
  });
  const toggle = (key: string, checked: boolean) =>
    setSelected((current) => {
      const next = new Set(current);
      if (checked) {
        next.add(key);
      } else {
        next.delete(key);
      }
      return next;
    });
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : onClose())}
      title={title ?? t("sharing.create.title")}
      description={t("sharing.create.description")}
      locked={create.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={create.isPending}>
            {t("sharing.common.cancel")}
          </Button>
          <Button busy={create.isPending} disabled={!recipientUserId || selected.size + documents.size === 0 || !stepUp} onClick={() => create.mutate()}>
            {t("sharing.create.submit")}
          </Button>
        </>
      }
    >
      <div className="flex flex-col gap-3">
        {fixedRecipient ? <DescriptionList items={[{ term: t("sharing.common.person"), detail: fixedRecipient.displayName }]} /> : null}
        {!fixedRecipient && users.isPending ? <LoadingBlock label={t("sharing.common.loadingPeople")} /> : null}
        {!fixedRecipient && users.isError ? <ErrorPanel error={users.error} onRetry={() => void users.refetch()} /> : null}
        {!fixedRecipient && users.data ? <Select label={t("sharing.common.person")} required value={recipientUserId} placeholder={t("sharing.common.choosePerson")} options={users.data.map((user) => ({ value: user.userId, label: user.displayName, trailing: <PresenceIndicator state={presence[user.userId] ?? "Unknown"} /> }))} onValueChange={setRecipientUserId} /> : null}
        <Select label={t("sharing.common.role")} required value={role} options={rolesFor(contributorWritesEnabled, t)} onValueChange={setRole} />
        <fieldset className="flex flex-col gap-2 rounded-control border border-line p-3">
          <legend className={`px-1 ${legendClass}`}>{t("sharing.create.fieldsLegend")}</legend>
          <div className="flex gap-2">
            <Button size="sm" variant="ghost" onClick={() => setSelected(new Set(shareable))}>
              {t("sharing.create.selectAll")}
            </Button>
            <Button size="sm" variant="ghost" onClick={() => setSelected(new Set())}>
              {t("sharing.create.clear")}
            </Button>
          </div>
          {shareable.map((key) => (
            <div key={key} className="flex flex-wrap items-center gap-2">
              <Checkbox label={displayNames.get(key) ?? key} checked={selected.has(key)} onCheckedChange={(checked) => toggle(key, checked === true)} />
              {viewOnly.has(key) ? <Badge tone="neutral">{t("sharing.create.viewOnly", { reason: viewOnlyReasonText(viewOnly.get(key)!) })}</Badge> : null}
            </div>
          ))}
          <p className="text-sm text-muted">{t("sharing.create.emptyFieldsNote")}</p>
          {hasEntries ? <p className="text-sm text-muted">{t("sharing.create.entriesNote")}</p> : null}
          {canChange ? <p className="text-sm text-muted">{t("sharing.create.contributorNote")}</p> : null}
        </fieldset>
        <ShareDocumentSelection documents={projection.documents} selection={documents} onChange={setDocuments} allowReplace={projection.permissions.canTransferOwnership && role !== "Reader"} />
        <Checkbox label={t("sharing.stepUp.label")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("sharing.stepUp.helpSharing")} />
        {create.isError ? <ErrorPanel error={create.error} /> : null}
      </div>
    </Dialog>
  );
}
