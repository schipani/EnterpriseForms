import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import { DOWNLOAD_PATH, resolvePath, useApi, useRuntime } from "@enterpriseforms/app-runtime";
import type { DocumentSecuritySettings, LayoutUploadPolicy } from "@enterpriseforms/form-renderer";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import type { UploadItem } from "@enterpriseforms/upload-manager";
import { ActionIcons, Button, Card, Dialog, FileDropZone, StatusIcons, TextInput, useFileDrop, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQueries, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { useUploadItems } from "../../jobs";
import { ErrorPanel } from "../../support";
import { documentPinStateKey, useDocumentPinApi, type DocumentPinStateResponse } from "../api/documentPinApi";
import { useText } from "../i18n";
import { visibleDocuments, type DocumentFilter, type DocumentSort } from "../model/documentList";
import { isOpenable, securityOf } from "../model/documentSecurity";
import { formatBytes, typesText } from "../model/format";
import { CONFIRMATION_PATIENT_ATTEMPTS, confirmationBackoffMs, settledInRecord } from "../model/uploadConfirmation";
import { DocumentRow } from "./DocumentRow";
import { DocumentSecurityDialog } from "./DocumentSecurityDialog";
import { DocumentsToolbar } from "./DocumentsToolbar";
import { UnlockDocumentDialog } from "./UnlockDocumentDialog";
import { UploadList, type ClientRejection, type UploadRecovery } from "./UploadList";
import { RetryPinDialog, UploadSecurityDialog, type UploadSecurityChoice } from "./UploadSecurityDialog";
import { VersionHistoryDialog } from "./VersionHistoryDialog";

// UX modernization P0 (A8): the same glyphs from the shared icon sets of @enterpriseforms/ui, unchanged.
const Files = StatusIcons.documents;

export { formatBytes } from "../model/format";

/** `lang`/`dir` of the collection label when it is form content in a known language (the form display language). */
export type LabelAttributes = { lang?: string | undefined; dir?: "ltr" | "rtl" | "auto" | undefined };

type UnlockTarget = { document: DocumentSummaryResponse; then: "download" | "replace" | "retry" | "none"; versionNumber?: number; file?: File; clientUploadId?: string };

let rejectionSequence = 0;

/**
 * PG-020 Documents section of a record (docs/ui/DOCUMENTS_SECTION_REDESIGN.md): a drop zone (large when the section is empty, compact above
 * the list), the uploads with progress, speed and time left (durable across navigation through the app-shell upload manager), and the
 * record's documents with search, filter, sort and per-document actions in a menu. This component is the record adapter: it owns the
 * record-bound calls (upload target, download path, PIN state, removal) and composes the section parts, which other features can reuse
 * with their own adapter. Security is unchanged: the server decides every action; the browser only offers what the projection allows.
 */
export interface DocumentCollectionProps {
  formRecordId: string;
  fieldDefinitionId: string;
  label: string;
  labelAttributes?: LabelAttributes | undefined;
  documents: readonly DocumentSummaryResponse[];
  policy: LayoutUploadPolicy | undefined;
  canEdit: boolean;
  contentRevision: number;
  editLayoutVersionId?: string | null;
  onChanged: () => void;
  replaceableIds?: readonly string[];
  documentSecurity?: DocumentSecuritySettings | undefined;
}

/**
 * The Documents section of one record's File field. Its state (search, filter, sort, refused-file cards, a pending security choice, open
 * dialogues, upload confirmations) belongs to that record and field: the section is keyed by both, so moving to another record of the
 * same form, where the router keeps the page mounted, always starts from a clean section. Uploads stay in the app-wide upload manager and
 * are shown only for the record and field they were started for.
 */
export function DocumentCollection(props: DocumentCollectionProps) {
  return <RecordDocumentCollection key={`${props.formRecordId}:${props.fieldDefinitionId}`} {...props} />;
}

function RecordDocumentCollection({ formRecordId, fieldDefinitionId, label, labelAttributes, documents, policy, canEdit, contentRevision, editLayoutVersionId = null, onChanged, replaceableIds = [], documentSecurity }: DocumentCollectionProps) {
  // C10 WP8-B: a share recipient may replace only the documents the authority lists for them (advisory; the server decides).
  const mayReplace = (fileAttachmentId: string) => canEdit || replaceableIds.includes(fileAttachmentId);
  useFormatter();
  const t = useText();
  const language = useRenderedLanguage();
  const { uploads } = useRuntime();
  const api = useApi();
  const pinApi = useDocumentPinApi();
  const queryClient = useQueryClient();
  const items = useUploadItems().filter((item) => item.formRecordId === formRecordId && item.fieldDefinitionId === fieldDefinitionId);
  const replaceInput = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLUListElement>(null);
  const dropZone = useRef<HTMLDivElement>(null);
  // The remove dialogue stays mounted; remember whose row opened it, since the target is cleared before focus is restored.
  const lastRemoveTarget = useRef<string | null>(null);
  // A dialogue opened from a row's menu returns focus to that row (WCAG 2.4.3): the menu item that opened it no longer exists, so the
  // shared Dialog's remembered opener cannot be used. "primary" prefers the row's Unlock or Download button, falling back to its menu.
  const rowControl = (fileAttachmentId: string, prefer: "menu" | "primary") => (): HTMLElement | null => {
    const row = listRef.current?.querySelector<HTMLElement>(`li[data-document-id="${CSS.escape(fileAttachmentId)}"]`);
    const menu = row?.querySelector<HTMLElement>('button[aria-haspopup="menu"]') ?? null;
    if (prefer === "primary") {
      return row?.querySelector<HTMLElement>('[data-row-actions] > button:not([aria-haspopup="menu"])') ?? menu;
    }
    return menu;
  };
  const [replaceTarget, setReplaceTarget] = useState<DocumentSummaryResponse | null>(null);
  const [rejections, setRejections] = useState<ClientRejection[]>([]);
  const [removeTarget, setRemoveTarget] = useState<DocumentSummaryResponse | null>(null);
  const [reason, setReason] = useState("");
  const [historyTarget, setHistoryTarget] = useState<DocumentSummaryResponse | null>(null);
  const [search, setSearch] = useState("");
  const [filter, setFilter] = useState<DocumentFilter>("all");
  const [sort, setSort] = useState<DocumentSort>("newest");
  // BL-DOCSEC-01 DS-2b: files waiting for the person's security choice, the document whose security panel or unlock is open, and the Protected upload waiting for its PIN again.
  const [pendingFiles, setPendingFiles] = useState<File[] | null>(null);
  const [securityTarget, setSecurityTarget] = useState<DocumentSummaryResponse | null>(null);
  const [unlockTarget, setUnlockTarget] = useState<UnlockTarget | null>(null);
  const [retryPinTarget, setRetryPinTarget] = useState<{ clientUploadId: string; fileName: string; another: boolean } | null>(null);
  const permittedLevels = documentSecurity?.permittedDocumentSecurityLevels ?? ["Secured"];
  // The person chooses a level only when the field permits Protected; otherwise the upload takes the field's only level.
  const choosesLevel = permittedLevels.includes("Protected");
  const maxFiles = policy?.maxFiles ?? 100;
  const maxBytes = policy?.maxFileSizeBytes ?? 500 * 1024 * 1024;
  const allowed = policy?.allowedContentTypes ?? [];
  const activeDocuments = documents.filter((document) => document.attachmentLifecycleState !== "Removed");
  const protectedDocuments = activeDocuments.filter((document) => document.documentSecurityLevel === "Protected");
  // The caller's unlock state of each Protected document comes only from its PIN state (the summary carries the level alone).
  const pinStates = useQueries({
    queries: protectedDocuments.map((document) => ({ queryKey: documentPinStateKey(formRecordId, document.fileAttachmentId), queryFn: ({ signal }: { signal: AbortSignal }) => pinApi.state(formRecordId, document.fileAttachmentId, signal) })),
  });
  const stateOf = (fileAttachmentId: string): DocumentPinStateResponse | null => pinStates[protectedDocuments.findIndex((document) => document.fileAttachmentId === fileAttachmentId)]?.data ?? null;
  const labelNode = <bdi {...(labelAttributes?.lang ? { lang: labelAttributes.lang } : {})} dir={labelAttributes?.dir ?? "auto"}>{label}</bdi>;

  // Owner refinement 10: a finished upload leaves the list only once the record projection lists its document and version. A confirmed
  // upload is remembered, so a document removed later does not bring its upload row back.
  const confirmed = useRef(new Set<string>());
  for (const item of items) {
    if (settledInRecord(item, documents)) {
      confirmed.current.add(item.clientUploadId);
    }
  }
  const shownItems = items.filter((item) => !(item.phase === "Ready" && confirmed.current.has(item.clientUploadId)));
  const waitingKey = shownItems
    .filter((item) => item.phase === "Ready")
    .map((item) => item.clientUploadId)
    .join(",");
  const [attempts, setAttempts] = useState(0);
  // Each newly waiting upload starts the back-off from the beginning, so it is not held to an earlier upload's long wait.
  const seenWaiting = useRef(new Set<string>());
  const onChangedRef = useRef(onChanged);
  onChangedRef.current = onChanged;
  // While a finished upload is not listed yet (the projection can lag, for example while the record waits for its archive receipt), re-read
  // the record with back-off; after a while the row says it was uploaded and offers to refresh the list.
  useEffect(() => {
    if (waitingKey === "") {
      setAttempts(0);
      return undefined;
    }
    const newcomers = waitingKey.split(",").filter((id) => !seenWaiting.current.has(id));
    if (newcomers.length > 0) {
      newcomers.forEach((id) => seenWaiting.current.add(id));
      if (attempts !== 0) {
        setAttempts(0);
        return undefined;
      }
    }
    const timer = setTimeout(
      () => {
        onChangedRef.current();
        setAttempts((value) => value + 1);
      },
      attempts === 0 ? 0 : confirmationBackoffMs(attempts - 1),
    );
    return () => clearTimeout(timer);
  }, [waitingKey, attempts]);
  const waitingLong = useMemo(() => new Set(attempts >= CONFIRMATION_PATIENT_ATTEMPTS ? waitingKey.split(",").filter(Boolean) : []), [attempts, waitingKey]);
  // Phase C9 (D9-5): an upload refused because the form layout changed re-reads the record, so the next upload uses the current layout.
  const layoutChangedCount = items.filter((item) => item.errorCode === "EDIT_LAYOUT_CHANGED").length;
  useEffect(() => {
    if (layoutChangedCount > 0) {
      onChangedRef.current();
    }
  }, [layoutChangedCount]);

  const reject = (file: File, message: string): ClientRejection => ({ id: `rejected-${(rejectionSequence += 1)}`, fileName: file.name, contentType: file.type, message });
  const typeMessage = () => t("documents.rejected.typeShort", { types: typesText(allowed, language) });
  /** Replace = a new immutable version of an existing document through the same upload pipeline (B-05). */
  const acceptReplacement = (file: File, target: DocumentSummaryResponse) => {
    if (file.size > maxBytes) {
      setRejections((current) => [...current, reject(file, t("documents.rejected.tooLargeShort", { maxSize: formatBytes(maxBytes) }))]);
      return;
    }
    if (allowed.length > 0 && !allowed.includes(file.type)) {
      setRejections((current) => [...current, reject(file, typeMessage())]);
      return;
    }
    const enqueueReplacement = () => uploads.enqueue([file], { formRecordId, fieldDefinitionId, replacesFileAttachmentId: target.fileAttachmentId, expectedLayoutVersionId: editLayoutVersionId });
    if (target.documentSecurityLevel === "Protected") {
      // The replacement inherits the document's level, so no level is chosen and no PIN is sent; the Authority needs this person's valid unlock.
      void isUnlockedNow(target).then((unlocked) => (unlocked ? enqueueReplacement() : setUnlockTarget({ document: target, then: "replace", file })));
      return;
    }
    enqueueReplacement();
  };
  const unfinished = items.filter((item) => item.phase !== "Ready" && item.phase !== "Rejected" && item.phase !== "Failed" && item.phase !== "Cancelled" && !item.replacesFileAttachmentId).length;
  const room = Math.max(0, maxFiles - activeDocuments.length - unfinished);
  const accept = (files: File[]) => {
    if (pendingFiles !== null) {
      // The security choice for an earlier batch is open: a drop on its overlay must not replace that batch or exceed the field's limit.
      return;
    }
    const refused: ClientRejection[] = [];
    const accepted: File[] = [];
    for (const file of files) {
      if (accepted.length >= room) {
        refused.push(reject(file, t("documents.rejected.tooManyShort", { maxFiles })));
      } else if (file.size > maxBytes) {
        refused.push(reject(file, t("documents.rejected.tooLargeShort", { maxSize: formatBytes(maxBytes) })));
      } else if (allowed.length > 0 && !allowed.includes(file.type)) {
        refused.push(reject(file, typeMessage()));
      } else {
        accepted.push(file);
      }
    }
    setRejections((current) => [...current, ...refused]);
    if (accepted.length > 0) {
      if (choosesLevel) {
        setPendingFiles(accepted);
      } else {
        uploads.enqueue(accepted, { formRecordId, fieldDefinitionId, expectedLayoutVersionId: editLayoutVersionId });
      }
    }
  };
  const drop = useFileDrop(accept, canEdit);
  const confirmSecurity = (choice: UploadSecurityChoice) => {
    const files = pendingFiles ?? [];
    setPendingFiles(null);
    uploads.enqueue(files, { formRecordId, fieldDefinitionId, expectedLayoutVersionId: editLayoutVersionId }, { level: choice.level, documentPin: choice.documentPin });
  };
  const refreshAfterUnlock = () => {
    void queryClient.invalidateQueries({ queryKey: ["records"] });
    onChanged();
  };
  /** Starts the browser download of a document (a link click: the browser streams the server-decrypted bytes). */
  const startDownload = (row: DocumentSummaryResponse, versionNumber?: number) => {
    const link = window.document.createElement("a");
    link.href = `${resolvePath(DOWNLOAD_PATH, { formRecordId, fileAttachmentId: row.fileAttachmentId })}${versionNumber === undefined ? "" : `?versionNumber=${versionNumber}`}`;
    link.download = row.originalFileName;
    link.click();
  };
  /** A Protected document downloads only while this person's unlock is current (read fresh); otherwise the PIN is asked first. */
  const isUnlockedNow = async (row: DocumentSummaryResponse) => {
    const fresh = await queryClient.fetchQuery({ queryKey: documentPinStateKey(formRecordId, row.fileAttachmentId), queryFn: ({ signal }) => pinApi.state(formRecordId, row.fileAttachmentId, signal), staleTime: 0 }).catch(() => null);
    return Boolean(fresh?.callerUnlockExpiresOn && Date.parse(fresh.callerUnlockExpiresOn) > Date.now());
  };
  const downloadProtected = async (row: DocumentSummaryResponse, versionNumber?: number) => {
    if (await isUnlockedNow(row)) {
      startDownload(row, versionNumber);
    } else {
      setUnlockTarget({ document: row, then: "download", ...(versionNumber === undefined ? {} : { versionNumber }) });
    }
  };
  /** A version download: a plain link for a Secured document; a Protected one is checked against the current unlock first. */
  const downloadVersion = (row: DocumentSummaryResponse, versionNumber: number) => (row.documentSecurityLevel === "Protected" ? void downloadProtected(row, versionNumber) : startDownload(row, versionNumber));
  const remove = useMutation({
    mutationFn: (document: DocumentSummaryResponse) => api.documents.remove(formRecordId, document.fileAttachmentId, { expectedContentRevision: contentRevision, removalReason: reason.trim() }).then((r) => r.result),
    onSuccess: async () => {
      setRemoveTarget(null);
      setReason("");
      await queryClient.invalidateQueries({ queryKey: ["records"] });
      onChanged();
    },
  });
  const recover = (item: UploadItem, recovery: UploadRecovery) => {
    if (recovery === "anotherPin" || recovery === "pinAgain") {
      setRetryPinTarget({ clientUploadId: item.clientUploadId, fileName: item.fileName, another: recovery === "anotherPin" });
    } else if (recovery === "unlockAgain") {
      const target = documents.find((d) => d.fileAttachmentId === item.replacesFileAttachmentId);
      if (target) {
        setUnlockTarget({ document: target, then: "retry", clientUploadId: item.clientUploadId });
      }
    } else if (recovery === "retry") {
      uploads.retry(item.clientUploadId);
    } else if (recovery === "chooseAgain") {
      // The tab no longer holds the bytes, or the server session ended: the file is picked again and uploaded as a new upload.
      uploads.dismiss(item.clientUploadId);
      const target = item.replacesFileAttachmentId ? documents.find((d) => d.fileAttachmentId === item.replacesFileAttachmentId) : undefined;
      if (target) {
        setReplaceTarget(target);
        replaceInput.current?.click();
      } else {
        dropZone.current?.querySelector<HTMLInputElement>('input[type="file"]')?.click();
      }
    }
  };

  const shown = visibleDocuments(activeDocuments, search, filter, sort, language);
  const narrowed = search.trim() !== "" || filter !== "all";
  // Uploads confirmed during this visit whose documents the current search or filter hides: said, so a finished upload never looks lost.
  const hiddenUploads = narrowed ? items.filter((item) => confirmed.current.has(item.clientUploadId) && item.fileAttachmentId && !shown.some((d) => d.fileAttachmentId === item.fileAttachmentId) && activeDocuments.some((d) => d.fileAttachmentId === item.fileAttachmentId)).length : 0;
  const clearNarrowing = () => {
    setSearch("");
    setFilter("all");
  };
  const empty = activeDocuments.length === 0;
  const large = empty && shownItems.length === 0 && rejections.length === 0;
  const limits = allowed.length > 0 ? t("documents.drop.limitsWithTypes", { types: typesText(allowed, language), maxSize: formatBytes(maxBytes), maxFiles }) : t("documents.drop.limits", { maxSize: formatBytes(maxBytes), maxFiles });

  return (
    <Card title={labelNode} actions={<span className="text-sm text-muted">{policy ? t("documents.section.countOfMax", { count: activeDocuments.length, max: maxFiles }) : t("documents.section.count", { count: activeDocuments.length })}</span>} {...drop.handlers}>
      {canEdit && room > 0 ? (
        <div ref={dropZone} className="contents">
          <FileDropZone
            size={large ? "large" : "compact"}
            dragging={drop.dragging}
            title={large ? t("documents.drop.title") : t("documents.drop.compactTitle")}
            draggingTitle={large ? t("documents.drop.dragging") : t("documents.drop.compactDragging")}
            subtitle={t("documents.drop.subtitle")}
            browseLabel={t("documents.drop.browse")}
            browseAccessibleLabel={t("documents.drop.browseFor", { label })}
            inputLabel={t("documents.upload.chooseFor", { label })}
            limits={limits}
            accept={allowed.join(",")}
            onFiles={accept}
          />
        </div>
      ) : null}
      {canEdit && room === 0 ? <p className="text-sm text-muted">{t("documents.drop.full", { maxFiles })}</p> : null}
      <UploadList
        items={shownItems}
        rejections={rejections}
        waitingLong={waitingLong}
        canUnlockTarget={(item) => documents.some((d) => d.fileAttachmentId === item.replacesFileAttachmentId)}
        handlers={{
          onPause: (item) => uploads.pause(item.clientUploadId),
          onResume: (item) => uploads.retry(item.clientUploadId),
          onCancel: (item) => uploads.cancel(item.clientUploadId),
          onRecover: recover,
          onDismiss: (item) => uploads.dismiss(item.clientUploadId),
          onDismissRejection: (rejection) => setRejections((current) => current.filter((entry) => entry.id !== rejection.id)),
          onRefreshList: () => {
            setAttempts(0);
            onChanged();
          },
        }}
      />
      {empty ? (
        <div className="flex flex-col items-center gap-1 py-6 text-center">
          <Files aria-hidden="true" focusable="false" strokeWidth={1.75} className="h-7 w-7 text-muted" />
          <p className="mt-1 font-semibold">{t("documents.empty.title")}</p>
          <p className="text-sm text-muted">{t("documents.empty.body")}</p>
        </div>
      ) : (
        <>
          {activeDocuments.length > 1 || narrowed ? <DocumentsToolbar search={search} onSearch={setSearch} filter={filter} onFilter={setFilter} sort={sort} onSort={setSort} /> : null}
          {narrowed ? (
            <p role="status" className="text-sm text-muted">
              {t("documents.list.shown", { count: shown.length })}
            </p>
          ) : null}
          {hiddenUploads > 0 || (narrowed && shown.length === 0) ? (
            <div className="flex flex-wrap items-center justify-between gap-2 rounded-control border border-line bg-page p-3 text-sm">
              <span>{shown.length === 0 ? t("documents.list.noMatches") : t("documents.list.hiddenUploads", { count: hiddenUploads })}</span>
              <Button variant="secondary" size="sm" onClick={clearNarrowing}>
                {t("documents.list.clear")}
              </Button>
            </div>
          ) : null}
          <ul ref={listRef} aria-label={label} className="flex flex-col divide-y divide-line">
            {shown.map((row) => {
              const security = securityOf(row, stateOf(row.fileAttachmentId));
              const ready = row.attachmentLifecycleState === "Ready" && row.inAcceptedManifest;
              const locked = ready && !isOpenable(security);
              return (
                <DocumentRow
                  key={row.fileAttachmentId}
                  document={row}
                  security={security}
                  onUnlockExpired={refreshAfterUnlock}
                  actions={{
                    onUnlock: locked && security.pinProtectionState !== "PinResetRequired" ? () => setUnlockTarget({ document: row, then: "download" }) : undefined,
                    onDownload: ready && !locked ? () => (security.level === "Protected" ? void downloadProtected(row) : startDownload(row)) : undefined,
                    onReplace:
                      mayReplace(row.fileAttachmentId) && row.attachmentLifecycleState === "Ready"
                        ? () => {
                            setReplaceTarget(row);
                            replaceInput.current?.click();
                          }
                        : undefined,
                    onHistory: () => setHistoryTarget(row),
                    onSecurity: () => setSecurityTarget(row),
                    onRemove: canEdit
                      ? () => {
                          lastRemoveTarget.current = row.fileAttachmentId;
                          setRemoveTarget(row);
                        }
                      : undefined,
                  }}
                />
              );
            })}
          </ul>
        </>
      )}
      {canEdit || replaceableIds.length > 0 ? (
        <input
          ref={replaceInput}
          type="file"
          hidden
          tabIndex={-1}
          accept={allowed.join(",") || undefined}
          onChange={(event) => {
            const file = event.target.files?.[0];
            event.target.value = "";
            if (file && replaceTarget) {
              acceptReplacement(file, replaceTarget);
            }
            setReplaceTarget(null);
          }}
        />
      ) : null}
      <Dialog
        open={removeTarget !== null}
        onOpenChange={(open) => (open ? undefined : setRemoveTarget(null))}
        returnFocusTo={() => (lastRemoveTarget.current ? rowControl(lastRemoveTarget.current, "menu")() : null)}
        title={removeTarget ? t("documents.remove.title", { fileName: removeTarget.originalFileName }) : t("documents.remove.titleGeneric")}
        description={t("documents.remove.description")}
        locked={remove.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => setRemoveTarget(null)} disabled={remove.isPending}>
              {t("documents.remove.cancel")}
            </Button>
            <Button variant="danger" icon={ActionIcons.delete} busy={remove.isPending} disabled={reason.trim().length < 3} onClick={() => removeTarget && remove.mutate(removeTarget)}>
              {t("documents.remove.confirm")}
            </Button>
          </>
        }
      >
        <TextInput label={t("documents.remove.reason")} value={reason} required maxLength={500} onChange={(event) => setReason(event.target.value)} />
        {remove.isError ? <ErrorPanel error={remove.error} /> : null}
      </Dialog>
      {pendingFiles ? <UploadSecurityDialog fileNames={pendingFiles.map((file) => file.name)} permittedLevels={permittedLevels} defaultLevel={documentSecurity?.defaultDocumentSecurityLevel ?? "Secured"} onConfirm={confirmSecurity} onCancel={() => setPendingFiles(null)} /> : null}
      {retryPinTarget ? (
        <RetryPinDialog
          fileName={retryPinTarget.fileName}
          another={retryPinTarget.another}
          onCancel={() => setRetryPinTarget(null)}
          onConfirm={(documentPin) => {
            uploads.retry(retryPinTarget.clientUploadId, documentPin);
            setRetryPinTarget(null);
          }}
        />
      ) : null}
      {securityTarget ? (
        <DocumentSecurityDialog
          formRecordId={formRecordId}
          fileAttachmentId={securityTarget.fileAttachmentId}
          fileName={securityTarget.originalFileName}
          returnFocusTo={rowControl(securityTarget.fileAttachmentId, "menu")}
          onClose={() => {
            setSecurityTarget(null);
            refreshAfterUnlock();
          }}
        />
      ) : null}
      {unlockTarget ? (
        <UnlockDocumentDialog
          formRecordId={formRecordId}
          fileAttachmentId={unlockTarget.document.fileAttachmentId}
          fileName={unlockTarget.document.originalFileName}
          returnFocusTo={historyTarget ? undefined : rowControl(unlockTarget.document.fileAttachmentId, "primary")}
          onClose={() => setUnlockTarget(null)}
          onUnlocked={() => {
            refreshAfterUnlock();
            if (unlockTarget.then === "download") {
              startDownload(unlockTarget.document, unlockTarget.versionNumber);
            } else if (unlockTarget.then === "replace" && unlockTarget.file) {
              uploads.enqueue([unlockTarget.file], { formRecordId, fieldDefinitionId, replacesFileAttachmentId: unlockTarget.document.fileAttachmentId, expectedLayoutVersionId: editLayoutVersionId });
            } else if (unlockTarget.then === "retry" && unlockTarget.clientUploadId) {
              uploads.retry(unlockTarget.clientUploadId);
            }
          }}
        />
      ) : null}
      {historyTarget ? (
        <VersionHistoryDialog
          formRecordId={formRecordId}
          document={historyTarget}
          security={securityOf(historyTarget, stateOf(historyTarget.fileAttachmentId))}
          onClose={() => setHistoryTarget(null)}
          onDownloadVersion={downloadVersion}
          returnFocusTo={rowControl(historyTarget.fileAttachmentId, "menu")}
          onUnlock={() => setUnlockTarget({ document: historyTarget, then: "none" })}
        />
      ) : null}
    </Card>
  );
}
