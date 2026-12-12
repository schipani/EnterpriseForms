import type { DocumentSummaryResponse, DocumentVersionResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { ActionIcons, Badge, Button, Dialog, IconButton, LoadingBlock, SecurityIcons, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { isOpenable, type DocumentSecurityView } from "../model/documentSecurity";
import { formatBytes } from "../model/format";

// UX modernization P0 (A8): the same glyphs from the shared icon sets of @enterpriseforms/ui, unchanged.
const Download = ActionIcons.download;
const LockKeyhole = SecurityIcons.pin;
const LockKeyholeOpen = SecurityIcons.unlocked;

/** Why a version cannot be downloaded, or null when it can (subject to the document's security and the server's decision). */
export function versionBlock(version: DocumentVersionResponse): "disposed" | "processed" | "scan" | null {
  if (version.isDisposedByRetention) return "disposed";
  if (version.versionState === "Processed") return "processed";
  if (version.scanVerdict !== "Clean") return "scan";
  return null;
}

/**
 * The versions of one document (owner refinement 11): each version says what it is and whether it can be downloaded. A version removed
 * under the retention policy, one never added to the record, or one that did not pass the security scan has no download action. The
 * document's security applies to every version: a Protected document's versions need the person's current unlock, so while it is locked
 * the dialogue offers Unlock instead of per-version downloads.
 */
export function VersionHistoryDialog({ formRecordId, document, security, onClose, onDownloadVersion, onUnlock, returnFocusTo }: { formRecordId: string; document: DocumentSummaryResponse; security: DocumentSecurityView; onClose: () => void; onDownloadVersion: (document: DocumentSummaryResponse, versionNumber: number) => void; onUnlock?: (() => void) | undefined; returnFocusTo?: (() => HTMLElement | null) | undefined }) {
  useFormatter();
  const t = useText();
  const api = useApi();
  const detail = useQuery({ queryKey: ["documents", formRecordId, document.fileAttachmentId], queryFn: () => api.documents.get(formRecordId, document.fileAttachmentId).then((r) => r.result) });
  const isProtected = security.level === "Protected";
  const locked = isProtected && !isOpenable(security);
  const scanText = (verdict: string) => (verdict === "Clean" ? t("documents.history.scanClean") : verdict === "Pending" ? t("documents.history.scanPending") : verdict === "Infected" ? t("documents.history.scanInfected") : t("documents.history.scanError"));
  const versions = [...(detail.data?.versions ?? [])].sort((a, b) => Number(b.versionNumber) - Number(a.versionNumber));
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : onClose())} returnFocusTo={returnFocusTo} title={t("documents.history.dialogTitle")} description={document.originalFileName} footer={<Button variant="secondary" onClick={onClose}>{t("documents.history.close")}</Button>}>
      <div className="flex items-start gap-2 rounded-control border border-line bg-page p-3 text-sm">
        {isProtected ? <LockKeyhole aria-hidden="true" focusable="false" strokeWidth={1.75} className="mt-0.5 h-4 w-4 shrink-0" /> : null}
        <p className="min-w-0 flex-1">{isProtected ? (locked ? t("documents.history.protectedLockedNote") : t("documents.history.protectedNote")) : t("documents.history.securedNote")}</p>
        {locked && onUnlock ? (
          <Button size="sm" variant="secondary" icon={LockKeyholeOpen} onClick={onUnlock}>
            {t("documents.history.unlockToDownload")}
          </Button>
        ) : null}
      </div>
      {detail.isPending ? <LoadingBlock label={t("documents.history.loading")} /> : null}
      {detail.isError ? <ErrorPanel error={detail.error} onRetry={() => void detail.refetch()} /> : null}
      {detail.data ? (
        <ol aria-label={t("documents.history.caption")} className="flex flex-col divide-y divide-line">
          {versions.map((version) => {
            const block = versionBlock(version);
            const number = Number(version.versionNumber);
            return (
              <li key={version.fileAttachmentVersionId} className="flex items-start justify-between gap-3 py-3">
                <div className="min-w-0">
                  <p className="flex flex-wrap items-center gap-2 font-medium">
                    {t("documents.history.version", { version: String(version.versionNumber) })}
                    {version.versionState === "Current" ? <Badge tone="success">{t("documents.history.current")}</Badge> : null}
                  </p>
                  <p className="text-sm text-muted [overflow-wrap:anywhere]">{t("documents.history.meta", { fileName: version.originalFileName, size: formatBytes(version.plaintextSizeBytes), time: getActiveFormatter().instant(version.uploadedOn) })}</p>
                  <p className={`text-sm ${block === "scan" ? "text-danger" : "text-muted"}`}>{block === "disposed" ? t("documents.history.disposedShort") : block === "processed" ? t("documents.history.processed") : scanText(version.scanVerdict)}</p>
                </div>
                {block === null && !locked ? (
                  <IconButton label={t("documents.history.downloadVersion", { version: String(version.versionNumber) })} onClick={() => onDownloadVersion(document, number)}>
                    <Download aria-hidden="true" focusable="false" strokeWidth={1.75} className="h-5 w-5" />
                  </IconButton>
                ) : null}
              </li>
            );
          })}
        </ol>
      ) : null}
    </Dialog>
  );
}
