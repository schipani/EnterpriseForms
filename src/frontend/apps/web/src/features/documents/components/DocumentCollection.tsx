import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import { DOWNLOAD_PATH, resolvePath, useApi, useRuntime } from "@enterpriseforms/app-runtime";
import type { DocumentSecuritySettings, LayoutUploadPolicy } from "@enterpriseforms/form-renderer";
import { uploadFailureText } from "@enterpriseforms/upload-manager";
import { ActionIcons, Badge, Button, buttonClass, Card, DataTable, Dialog, LoadingBlock, ProgressBar, RowActions, StatusMessage, TextInput, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState, type DragEvent, type ReactNode } from "react";
import { phaseTone, useUploadItems } from "../../jobs";
import { ErrorPanel } from "../../support";
import { documentPinStateKey, useDocumentPinApi } from "../api/documentPinApi";
import { lookup, t as text, useText } from "../i18n";
import { isOpenable, securityOf } from "../model/documentSecurity";
import { DocumentSecurityBadge } from "./DocumentSecurityBadge";
import { DocumentSecurityDialog } from "./DocumentSecurityDialog";
import { UnlockDocumentDialog } from "./UnlockDocumentDialog";
import { RetryPinDialog, UploadSecurityDialog, type UploadSecurityChoice } from "./UploadSecurityDialog";

/** A size in the viewer's number format (B, KB, MB with one decimal). */
export const formatBytes = (bytes: number | string) => {
  const value = Number(bytes);
  const number = (amount: number, digits: number) => getActiveFormatter().number(Number(amount.toFixed(digits)), { minimumFractionDigits: digits, maximumFractionDigits: digits });
  return value < 1024 ? text("documents.size.bytes", { value: number(value, 0) }) : value < 1024 * 1024 ? text("documents.size.kilobytes", { value: number(value / 1024, 1) }) : text("documents.size.megabytes", { value: number(value / (1024 * 1024), 1) });
};

/** The label of a code (upload phase, document state, scan verdict); an unknown code is shown as itself. */
const codeText = (prefix: "documents.phase" | "documents.state" | "documents.scan" | "documents.versionState", code: string) => lookup(`${prefix}.${code}`) ?? code;

/** `lang`/`dir` of the collection label when it is form content in a known language (the form display language). */
export type LabelAttributes = { lang?: string | undefined; dir?: "ltr" | "rtl" | "auto" | undefined };

/**
 * PG-020 document collection on a record: concurrent uploads with progress (durable across navigation via the
 * app-shell upload manager), listing, authorized download (browser-native, server-decrypted), version history, remove.
 * A document is only shown as Ready when the server committed its verified version.
 */
export function DocumentCollection({ formRecordId, fieldDefinitionId, label, labelAttributes, documents, policy, canEdit, contentRevision, editLayoutVersionId = null, onChanged, replaceableIds = [], documentSecurity }: { formRecordId: string; fieldDefinitionId: string; label: string; labelAttributes?: LabelAttributes | undefined; documents: readonly DocumentSummaryResponse[]; policy: LayoutUploadPolicy | undefined; canEdit: boolean; contentRevision: number; editLayoutVersionId?: string | null; onChanged: () => void; replaceableIds?: readonly string[]; documentSecurity?: DocumentSecuritySettings | undefined }) {
  // C10 WP8-B: a share recipient may replace only the documents the authority lists for them (advisory; the server decides).
  const mayReplace = (fileAttachmentId: string) => canEdit || replaceableIds.includes(fileAttachmentId);
  useFormatter();
  const t = useText();
  const { uploads } = useRuntime();
  const api = useApi();
  const pinApi = useDocumentPinApi();
  const queryClient = useQueryClient();
  const items = useUploadItems().filter((item) => item.formRecordId === formRecordId && item.fieldDefinitionId === fieldDefinitionId);
  const input = useRef<HTMLInputElement>(null);
  const replaceInput = useRef<HTMLInputElement>(null);
  const [replaceTarget, setReplaceTarget] = useState<DocumentSummaryResponse | null>(null);
  const [dragging, setDragging] = useState(false);
  const [rejected, setRejected] = useState<string[]>([]);
  const [removeTarget, setRemoveTarget] = useState<DocumentSummaryResponse | null>(null);
  const [reason, setReason] = useState("");
  const [historyTarget, setHistoryTarget] = useState<DocumentSummaryResponse | null>(null);
  // BL-DOCSEC-01 DS-2b: files waiting for the person's security choice, the document whose security panel or unlock is open, and the Protected upload waiting for its PIN again.
  const [pendingFiles, setPendingFiles] = useState<File[] | null>(null);
  const [securityTarget, setSecurityTarget] = useState<DocumentSummaryResponse | null>(null);
  const [unlockTarget, setUnlockTarget] = useState<{ document: DocumentSummaryResponse; then: "download" | "replace" | "retry" | "none"; versionNumber?: number; file?: File; clientUploadId?: string } | null>(null);
  const [retryPinTarget, setRetryPinTarget] = useState<{ clientUploadId: string; fileName: string } | null>(null);
  const permittedLevels = documentSecurity?.permittedDocumentSecurityLevels ?? ["Secured"];
  // The person chooses a level only when the field permits Protected; otherwise the upload takes the field's only level.
  const choosesLevel = permittedLevels.includes("Protected");
  const maxFiles = policy?.maxFiles ?? 100;
  const maxBytes = policy?.maxFileSizeBytes ?? 500 * 1024 * 1024;
  const allowed = policy?.allowedContentTypes ?? [];
  const activeDocuments = documents.filter((document) => document.attachmentLifecycleState !== "Removed");
  // The caller's unlock state of each Protected document comes only from its PIN state (the summary carries the level alone).
  const pinStates = useQueries({
    queries: activeDocuments
      .filter((document) => document.documentSecurityLevel === "Protected")
      .map((document) => ({ queryKey: documentPinStateKey(formRecordId, document.fileAttachmentId), queryFn: ({ signal }: { signal: AbortSignal }) => pinApi.state(formRecordId, document.fileAttachmentId, signal) })),
  });
  const stateOf = (fileAttachmentId: string) => pinStates.map((query) => query.data).find((data, index) => data !== undefined && activeDocuments.filter((d) => d.documentSecurityLevel === "Protected")[index]?.fileAttachmentId === fileAttachmentId) ?? null;
  const labelNode = <bdi {...(labelAttributes?.lang ? { lang: labelAttributes.lang } : {})} dir={labelAttributes?.dir ?? "auto"}>{label}</bdi>;

  // Re-read the projection whenever another upload becomes Ready (server-committed). The callback is kept in a ref
  // so a parent re-render does not retrigger the effect.
  const readyCount = items.filter((item) => item.phase === "Ready").length;
  const onChangedRef = useRef(onChanged);
  onChangedRef.current = onChanged;
  useEffect(() => {
    if (readyCount > 0) {
      onChangedRef.current();
    }
  }, [readyCount]);
  // Phase C9 (D9-5): an upload refused because the form layout changed re-reads the record, so the next upload uses the current layout.
  const layoutChangedCount = items.filter((item) => item.errorCode === "EDIT_LAYOUT_CHANGED").length;
  useEffect(() => {
    if (layoutChangedCount > 0) {
      onChangedRef.current();
    }
  }, [layoutChangedCount]);

  const typeProblem = (file: File) => t("documents.rejected.type", { fileName: file.name, type: file.type || t("documents.rejected.unknownType") });
  /** Replace = a new immutable version of an existing document through the same upload pipeline (B-05). */
  const acceptReplacement = (file: File, target: DocumentSummaryResponse) => {
    if (file.size > maxBytes) {
      setRejected([t("documents.rejected.tooLarge", { fileName: file.name, maxSize: formatBytes(maxBytes) })]);
      return;
    }
    if (allowed.length > 0 && !allowed.includes(file.type)) {
      setRejected([typeProblem(file)]);
      return;
    }
    setRejected([]);
    const enqueueReplacement = () => uploads.enqueue([file], { formRecordId, fieldDefinitionId, replacesFileAttachmentId: target.fileAttachmentId, expectedLayoutVersionId: editLayoutVersionId });
    if (target.documentSecurityLevel === "Protected") {
      // The replacement inherits the document's level, so no level is chosen and no PIN is sent; the Authority needs this person's valid unlock.
      void isUnlockedNow(target).then((unlocked) => (unlocked ? enqueueReplacement() : setUnlockTarget({ document: target, then: "replace", file })));
      return;
    }
    enqueueReplacement();
  };
  const accept = (files: FileList | File[]) => {
    const list = [...files];
    const problems: string[] = [];
    const accepted: File[] = [];
    const remaining = maxFiles - activeDocuments.length - items.filter((item) => item.phase !== "Ready" && item.phase !== "Rejected" && item.phase !== "Failed" && item.phase !== "Cancelled").length;
    for (const file of list) {
      if (accepted.length >= remaining) {
        problems.push(t("documents.rejected.tooMany", { fileName: file.name, maxFiles }));
      } else if (file.size > maxBytes) {
        problems.push(t("documents.rejected.tooLarge", { fileName: file.name, maxSize: formatBytes(maxBytes) }));
      } else if (allowed.length > 0 && !allowed.includes(file.type)) {
        problems.push(typeProblem(file));
      } else {
        accepted.push(file);
      }
    }
    setRejected(problems);
    if (accepted.length > 0) {
      if (choosesLevel) {
        setPendingFiles(accepted);
      } else {
        uploads.enqueue(accepted, { formRecordId, fieldDefinitionId, expectedLayoutVersionId: editLayoutVersionId });
      }
    }
  };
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
  const onDrop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setDragging(false);
    if (canEdit) {
      accept(event.dataTransfer.files);
    }
  };
  const remove = useMutation({
    mutationFn: (document: DocumentSummaryResponse) => api.documents.remove(formRecordId, document.fileAttachmentId, { expectedContentRevision: contentRevision, removalReason: reason.trim() }).then((r) => r.result),
    onSuccess: async () => {
      setRemoveTarget(null);
      setReason("");
      await queryClient.invalidateQueries({ queryKey: ["records"] });
      onChanged();
    },
  });

  // The card title keeps the label as its own bidi-isolated element (form content) around the interface-language count.
  const titleText = policy ? t("documents.collection.titleOfMax", { label: "\u0000", count: activeDocuments.length, max: maxFiles }) : t("documents.collection.title", { label: "\u0000", count: activeDocuments.length });
  const [titleBefore, titleAfter] = titleText.split("\u0000") as [string, string | undefined];

  return (
    <Card
      title={
        <>
          {titleBefore}
          {labelNode}
          {titleAfter ?? ""}
        </>
      }
    >
      {canEdit ? (
        <div
          role="group"
          aria-label={t("documents.upload.group", { label })}
          onDragOver={(event) => {
            event.preventDefault();
            setDragging(true);
          }}
          onDragLeave={() => setDragging(false)}
          onDrop={onDrop}
          className={`flex flex-col items-start gap-2 rounded-control border-2 border-dashed p-4 ${dragging ? "border-primary bg-page" : "border-input"}`}
        >
          <p className="text-sm">{t("documents.upload.drop")}</p>
          <Button variant="secondary" size="sm" onClick={() => input.current?.click()}>
            {t("documents.upload.choose")}
          </Button>
          <input ref={input} type="file" multiple className="sr-only" aria-label={t("documents.upload.chooseFor", { label })} accept={allowed.join(",") || undefined} onChange={(event) => { if (event.target.files) { accept(event.target.files); } event.target.value = ""; }} />
          <p className="text-xs text-muted">{allowed.length > 0 ? t("documents.upload.limitsWithTypes", { maxFiles, maxSize: formatBytes(maxBytes), types: allowed.join(", ") }) : t("documents.upload.limits", { maxFiles, maxSize: formatBytes(maxBytes) })}</p>
        </div>
      ) : null}
      {rejected.length > 0 ? (
        <StatusMessage tone="warning" title={t("documents.rejected.title")}>
          <ul className="list-disc pl-5">
            {rejected.map((problem) => (
              <li key={problem}>{problem}</li>
            ))}
          </ul>
        </StatusMessage>
      ) : null}
      {items.length > 0 ? (
        <ul className="flex flex-col gap-2" aria-label={t("documents.uploads.label")}>
          {items.map((item) => (
            <li key={item.clientUploadId} className="rounded-control border border-line p-2">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span className="font-medium">
                  {item.fileName}
                  {item.requestedDocumentSecurityLevel === "Protected" ? <span className="ml-2 text-xs text-muted">({t("documents.uploads.protectedNote")})</span> : null}
                  {item.replacesFileAttachmentId ? <span className="ml-2 text-xs text-muted">{t("documents.uploads.newVersion")}</span> : null}
                </span>
                <Badge tone={phaseTone(item.phase)}>{item.phase === "Processing" ? t("documents.uploads.processing", { stage: item.processingStage ?? t("documents.uploads.queuedStage") }) : codeText("documents.phase", item.phase)}</Badge>
              </div>
              {item.phase !== "Ready" ? <ProgressBar label={t("documents.uploads.transfer", { fileName: item.fileName })} value={item.transferredBytes} max={item.sizeBytes} /> : null}
              {/* Phase C14 §3.3: the failure is rendered from its stable code; server diagnostic text is never shown. */}
              {item.errorCode ? <p className="text-sm text-danger">{uploadFailureText(item.errorCode)}</p> : null}
              <div className="mt-1 flex gap-2">
                {item.phase === "Failed" && item.hasBytes && item.replacesFileAttachmentId && (item.errorCode === "DOCUMENT_PIN_REQUIRED" || item.errorCode === "DOCUMENT_PIN_CHANGED") && documents.some((d) => d.fileAttachmentId === item.replacesFileAttachmentId) ? (
                  <Button size="sm" variant="secondary" onClick={() => setUnlockTarget({ document: documents.find((d) => d.fileAttachmentId === item.replacesFileAttachmentId)!, then: "retry", clientUploadId: item.clientUploadId })}>{t("documents.actions.unlockAgain")}</Button>
                ) : null}
                {item.phase === "Failed" && item.hasBytes ? (
                  item.requestedDocumentSecurityLevel === "Protected" ? (
                    <Button size="sm" variant="secondary" onClick={() => setRetryPinTarget({ clientUploadId: item.clientUploadId, fileName: item.fileName })}>{t("documents.uploads.retryWithPin")}</Button>
                  ) : (
                    <Button size="sm" variant="secondary" onClick={() => uploads.retry(item.clientUploadId)}>{t("documents.uploads.retry")}</Button>
                  )
                ) : null}
                {item.phase === "Paused" && item.hasBytes ? <Button size="sm" variant="secondary" onClick={() => uploads.retry(item.clientUploadId)}>{t("documents.uploads.resume")}</Button> : null}
                {item.phase === "Queued" || item.phase === "Transferring" || item.phase === "Starting" ? <Button size="sm" variant="secondary" onClick={() => uploads.pause(item.clientUploadId)}>{t("documents.uploads.pause")}</Button> : null}
                {item.phase === "Queued" || item.phase === "Transferring" || item.phase === "Starting" || item.phase === "Paused" ? <Button size="sm" variant="secondary" onClick={() => uploads.cancel(item.clientUploadId)}>{t("documents.uploads.cancel")}</Button> : null}
                {item.phase === "Ready" || item.phase === "Rejected" || item.phase === "Failed" || item.phase === "Cancelled" ? <Button size="sm" variant="ghost" onClick={() => uploads.dismiss(item.clientUploadId)}>{t("documents.uploads.dismiss")}</Button> : null}
              </div>
            </li>
          ))}
        </ul>
      ) : null}
      <DataTable
        caption={labelNode}
        rowKey={(row) => row.fileAttachmentId}
        rows={activeDocuments}
        emptyMessage={t("documents.table.empty")}
        columns={[
          { key: "name", header: t("documents.column.file"), isRowHeader: true, render: (row) => row.originalFileName },
          { key: "type", header: t("documents.column.type"), render: (row) => row.detectedContentType },
          { key: "size", header: t("documents.column.size"), render: (row) => formatBytes(row.plaintextSizeBytes) },
          { key: "version", header: t("documents.column.version"), render: (row) => t("documents.version.short", { version: String(row.currentVersionNumber) }) },
          { key: "scan", header: t("documents.column.scan"), render: (row) => <Badge tone={row.scanVerdict === "Clean" ? "success" : "danger"}>{codeText("documents.scan", row.scanVerdict)}</Badge> },
          { key: "state", header: t("documents.column.state"), render: (row) => <Badge tone={row.attachmentLifecycleState === "Ready" && row.inAcceptedManifest ? "success" : "warning"}>{row.inAcceptedManifest ? codeText("documents.state", row.attachmentLifecycleState) : t("documents.state.notInManifest")}</Badge> },
          { key: "security", header: t("documents.security.column"), render: (row) => <DocumentSecurityBadge view={securityOf(row, stateOf(row.fileAttachmentId))} onUnlockExpired={refreshAfterUnlock} /> },
          { key: "uploaded", header: t("documents.column.uploaded"), render: (row) => getActiveFormatter().instant(row.uploadedOn) },
          {
            key: "actions",
            header: t("documents.column.actions"),
            isActions: true,
            render: (row) => {
              const ready = row.attachmentLifecycleState === "Ready" && row.inAcceptedManifest;
              const overflow: Array<{ key: string; content: ReactNode }> = [];
              const security = securityOf(row, stateOf(row.fileAttachmentId));
              overflow.push({ key: "security", content: <button type="button" className="w-full text-left" onClick={() => setSecurityTarget(row)}>{t("documents.actions.security")}</button> });
              if (ready) {
                overflow.push({ key: "versions", content: <button type="button" className="w-full text-left" onClick={() => setHistoryTarget(row)}>{t("documents.actions.versions")}</button> });
              }
              if (mayReplace(row.fileAttachmentId) && row.attachmentLifecycleState === "Ready") {
                overflow.push({
                  key: "replace",
                  content: (
                    <button
                      type="button"
                      className="w-full text-left"
                      onClick={() => {
                        setReplaceTarget(row);
                        replaceInput.current?.click();
                      }}
                    >
                      {t("documents.actions.replace")}
                    </button>
                  ),
                });
              }
              if (canEdit) {
                overflow.push({ key: "remove", content: <button type="button" className="w-full text-left" onClick={() => setRemoveTarget(row)}>{t("documents.actions.remove")}</button> });
              }
              return (
                <RowActions
                  overflowLabel={t("documents.actions.more", { fileName: row.originalFileName })}
                  primary={
                    ready && !isOpenable(security) && security.pinProtectionState !== "PinResetRequired" ? (
                      <Button size="sm" variant="secondary" onClick={() => setUnlockTarget({ document: row, then: "download" })}>
                        {t("documents.actions.unlock")}
                      </Button>
                    ) : ready && security.level === "Protected" ? (
                      <Button size="sm" variant="secondary" onClick={() => void downloadProtected(row)}>
                        {t("documents.actions.download")}
                      </Button>
                    ) : ready ? (
                      <a href={resolvePath(DOWNLOAD_PATH, { formRecordId, fileAttachmentId: row.fileAttachmentId })} download={row.originalFileName} className={buttonClass("secondary", "sm")}>
                        {t("documents.actions.download")}
                      </a>
                    ) : (
                      <Button size="sm" variant="secondary" onClick={() => setHistoryTarget(row)}>
                        {t("documents.actions.versions")}
                      </Button>
                    )
                  }
                  overflow={ready ? overflow : overflow.filter((item) => item.key !== "versions")}
                />
              );
            },
          },
        ]}
      />
      {canEdit || replaceableIds.length > 0 ? (
        <input
          ref={replaceInput}
          type="file"
          className="sr-only"
          aria-label={replaceTarget ? t("documents.replace.choose", { fileName: replaceTarget.originalFileName }) : t("documents.replace.chooseSelected")}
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
      {pendingFiles ? <UploadSecurityDialog fileCount={pendingFiles.length} permittedLevels={permittedLevels} defaultLevel={documentSecurity?.defaultDocumentSecurityLevel ?? "Secured"} onConfirm={confirmSecurity} onCancel={() => setPendingFiles(null)} /> : null}
      {retryPinTarget ? (
        <RetryPinDialog
          fileName={retryPinTarget.fileName}
          onCancel={() => setRetryPinTarget(null)}
          onConfirm={(documentPin) => {
            uploads.retry(retryPinTarget.clientUploadId, documentPin);
            setRetryPinTarget(null);
          }}
        />
      ) : null}
      {securityTarget ? <DocumentSecurityDialog formRecordId={formRecordId} fileAttachmentId={securityTarget.fileAttachmentId} fileName={securityTarget.originalFileName} onClose={() => { setSecurityTarget(null); refreshAfterUnlock(); }} /> : null}
      {unlockTarget ? (
        <UnlockDocumentDialog
          formRecordId={formRecordId}
          fileAttachmentId={unlockTarget.document.fileAttachmentId}
          fileName={unlockTarget.document.originalFileName}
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
      {historyTarget ? <VersionHistoryDialog formRecordId={formRecordId} document={historyTarget} onClose={() => setHistoryTarget(null)} onDownloadVersion={downloadVersion} /> : null}
    </Card>
  );
}

function VersionHistoryDialog({ formRecordId, document, onClose, onDownloadVersion }: { formRecordId: string; document: DocumentSummaryResponse; onClose: () => void; onDownloadVersion: (document: DocumentSummaryResponse, versionNumber: number) => void }) {
  useFormatter();
  const t = useText();
  const api = useApi();
  const detail = useQuery({ queryKey: ["documents", formRecordId, document.fileAttachmentId], queryFn: () => api.documents.get(formRecordId, document.fileAttachmentId).then((r) => r.result) });
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : onClose())} title={t("documents.history.title", { fileName: document.originalFileName })} footer={<Button variant="secondary" onClick={onClose}>{t("documents.history.close")}</Button>}>
      {detail.isPending ? <LoadingBlock label={t("documents.history.loading")} /> : null}
      {detail.isError ? <ErrorPanel error={detail.error} onRetry={() => void detail.refetch()} /> : null}
      {detail.data ? (
        <DataTable
          caption={t("documents.history.caption")}
          rowKey={(row) => row.fileAttachmentVersionId}
          rows={detail.data.versions}
          columns={[
            { key: "v", header: t("documents.column.version"), isRowHeader: true, render: (row) => t("documents.version.short", { version: String(row.versionNumber) }) },
            { key: "name", header: t("documents.column.file"), render: (row) => row.originalFileName },
            { key: "size", header: t("documents.column.size"), render: (row) => formatBytes(row.plaintextSizeBytes) },
            { key: "scan", header: t("documents.column.scanner"), render: (row) => t("documents.scan.withScanner", { verdict: codeText("documents.scan", row.scanVerdict), scanner: row.scannerName }) },
            { key: "state", header: t("documents.column.state"), render: (row) => <Badge tone={row.versionState === "Current" ? "success" : row.versionState === "Processed" ? "warning" : "neutral"}>{codeText("documents.versionState", row.versionState)}</Badge> },
            { key: "uploaded", header: t("documents.column.uploaded"), render: (row) => getActiveFormatter().instant(row.uploadedOn) },
            { key: "dl", header: t("documents.column.actions"), isActions: true, render: (row) => (row.isDisposedByRetention ? <span className="text-sm text-muted">{t("documents.history.disposed")}</span> : row.versionState !== "Processed" ? document.documentSecurityLevel === "Protected" ? <Button size="sm" variant="ghost" onClick={() => onDownloadVersion(document, Number(row.versionNumber))}>{t("documents.history.download", { version: String(row.versionNumber) })}</Button> : <a href={`${resolvePath(DOWNLOAD_PATH, { formRecordId, fileAttachmentId: document.fileAttachmentId })}?versionNumber=${row.versionNumber}`} download={row.originalFileName} className="underline underline-offset-4">{t("documents.history.download", { version: String(row.versionNumber) })}</a> : null) },
          ]}
        />
      ) : null}
    </Dialog>
  );
}
