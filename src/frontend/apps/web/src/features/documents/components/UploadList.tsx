import { uploadFailureText, type UploadItem } from "@enterpriseforms/upload-manager";
import { ActionIcons, Button, FileTypeIcons, IconButton, ProgressBar, SecurityIcons, StatusIcons, fileKindOf, useFormatter, type ActionIconComponent } from "@enterpriseforms/ui";
import { useEffect, useReducer, useRef } from "react";
import { useText } from "../i18n";
import { DOCUMENT_PIN_CHANGED, DOCUMENT_PIN_REQUIRED, DOCUMENT_PIN_RULE_CODES } from "../model/documentSecurity";
import { formatBytes, timeLeftText } from "../model/format";
import { estimateOf, observeTransfer, type TransferTracker } from "../model/transferEstimate";
import { FileName } from "./DocumentRow";

// UX modernization P0 (A8): the same glyphs from the shared icon sets of @enterpriseforms/ui, unchanged.
const CircleCheck = StatusIcons.success;
const FolderOpen = StatusIcons.folder;
const KeyRound = SecurityIcons.key;
const LoaderCircle = StatusIcons.busy;
const LockKeyholeOpen = SecurityIcons.unlocked;
const Pause = ActionIcons.pause;
const Play = ActionIcons.resume;
const RefreshCw = ActionIcons.refresh;
const TriangleAlert = StatusIcons.warning;
const X = ActionIcons.cancel;

/** A file refused in the browser before any upload (too large, a type the field does not accept, no room left). */
export interface ClientRejection {
  id: string;
  fileName: string;
  contentType: string;
  message: string;
}

/** How a failed upload can be recovered; decided from its stable code and whether this tab still holds its bytes. */
export type UploadRecovery = "anotherPin" | "pinAgain" | "unlockAgain" | "retry" | "chooseAgain" | "none";

/** Error codes the upload manager records when the server session itself ended, as opposed to a transfer that can be resumed. */
const TERMINAL_SESSION_CODES = new Set(["Expired", "Cancelled", "Failed"]);

export function recoveryOf(item: UploadItem, canUnlockTarget: boolean): UploadRecovery {
  if (item.phase !== "Failed") {
    return "none";
  }
  // A session the server ended (expired, cancelled, failed in processing) cannot be resumed: a retry would read the same ended session.
  if (!item.hasBytes || TERMINAL_SESSION_CODES.has(item.errorCode ?? "")) {
    return "chooseAgain";
  }
  if (item.replacesFileAttachmentId && (item.errorCode === DOCUMENT_PIN_REQUIRED || item.errorCode === DOCUMENT_PIN_CHANGED)) {
    return canUnlockTarget ? "unlockAgain" : "retry";
  }
  if (item.requestedDocumentSecurityLevel === "Protected") {
    // The PIN of a Protected upload is never kept after its begin request, so every retry asks for it; a refused PIN rule asks for another.
    return (DOCUMENT_PIN_RULE_CODES as readonly string[]).includes(item.errorCode ?? "") ? "anotherPin" : "pinAgain";
  }
  return "retry";
}

export interface UploadListHandlers {
  onPause: (item: UploadItem) => void;
  onResume: (item: UploadItem) => void;
  onCancel: (item: UploadItem) => void;
  onRecover: (item: UploadItem, recovery: UploadRecovery) => void;
  onDismiss: (item: UploadItem) => void;
  onDismissRejection: (rejection: ClientRejection) => void;
  onRefreshList: () => void;
}

const failedPhases = new Set(["Failed", "Rejected"]);
const activePhases = new Set(["Queued", "Starting", "Transferring", "Paused", "Finalizing", "Processing", "Committing", "Ready"]);

function Glyph({ icon: Icon, className = "h-5 w-5", spin = false }: { icon: ActionIconComponent; className?: string; spin?: boolean }) {
  return <Icon aria-hidden="true" focusable="false" strokeWidth={1.75} className={`shrink-0 ${spin ? "animate-spin motion-reduce:animate-none" : ""} ${className}`} />;
}

/**
 * Smoothed speed and time left per upload (OD-DUX-6): trackers follow the bytes the server acknowledged; a one-second tick while anything
 * transfers lets a stall be noticed without new events. See model/transferEstimate.ts.
 */
function useTransferEstimates(items: readonly UploadItem[]) {
  const trackers = useRef(new Map<string, TransferTracker>());
  const [, tick] = useReducer((value: number) => value + 1, 0);
  const now = Date.now();
  for (const id of trackers.current.keys()) {
    if (!items.some((item) => item.clientUploadId === id)) {
      trackers.current.delete(id);
    }
  }
  for (const item of items) {
    trackers.current.set(item.clientUploadId, observeTransfer(trackers.current.get(item.clientUploadId), item, item.phase === "Transferring" ? Math.max(item.updatedAt, 0) || now : now));
  }
  const transferring = items.some((item) => item.phase === "Transferring");
  useEffect(() => {
    if (!transferring) {
      return undefined;
    }
    const timer = setInterval(tick, 1000);
    return () => clearInterval(timer);
  }, [transferring]);
  return (item: UploadItem) => estimateOf(trackers.current.get(item.clientUploadId), item, now);
}

/**
 * The uploads of the Documents section: one card per file, newest last, with the transfer as a full-width bar under the name and controls,
 * the server-side stages in words (checking and encrypting, adding to the record), and failures as neutral cards with a red icon and red
 * status (owner refinement 1) carrying the recovery that applies. A finished upload stays until the record lists its document (the caller
 * passes it with `waitingForList`).
 */
export function UploadList({ items, rejections, waitingLong, canUnlockTarget, handlers }: { items: readonly UploadItem[]; rejections: readonly ClientRejection[]; waitingLong: ReadonlySet<string>; canUnlockTarget: (item: UploadItem) => boolean; handlers: UploadListHandlers }) {
  useFormatter();
  const t = useText();
  const estimate = useTransferEstimates(items);
  const active = items.filter((item) => activePhases.has(item.phase)).length;
  const failedNames = [...rejections.map((rejection) => rejection.fileName), ...items.filter((item) => failedPhases.has(item.phase)).map((item) => item.fileName)];
  const failed = failedNames.length;
  const summary = [active > 0 ? t("documents.uploads.summaryActive", { count: active }) : null, failed > 0 ? t("documents.uploads.summaryFailed", { count: failed }) : null].filter(Boolean).join(" · ");
  // One polite live region, mounted even while there are no uploads and always the first node, so React keeps it and the first change is
  // announced (WCAG 4.1.3). It says the counts and which files failed; the visible counts are hidden from screen readers so they are read once.
  const announcement = [summary, failed > 0 ? t("documents.uploads.failedNames", { fileNames: failedNames.join(", ") }) : null].filter(Boolean).join(". ");
  const status = (
    <p role="status" className="sr-only">
      {announcement}
    </p>
  );
  if (items.length === 0 && rejections.length === 0) {
    return <>{status}</>;
  }
  return (
    <>
      {status}
      <section aria-label={t("documents.uploads.heading")} className="flex flex-col gap-2">
        <h3 className="flex flex-wrap items-baseline gap-x-2 font-semibold">
          {t("documents.uploads.heading")}
          {summary ? (
            <span aria-hidden="true" className="text-sm font-normal text-muted">
              {summary}
            </span>
          ) : null}
        </h3>
        <ul className="flex flex-col gap-2">
          {rejections.map((rejection) => (
            <FailedCard key={rejection.id} fileName={rejection.fileName} message={rejection.message} onDismiss={() => handlers.onDismissRejection(rejection)} />
          ))}
          {items.map((item) =>
            failedPhases.has(item.phase) ? (
              <FailedCard key={item.clientUploadId} fileName={item.fileName} size={item.sizeBytes} protectedUpload={item.requestedDocumentSecurityLevel === "Protected"} newVersion={Boolean(item.replacesFileAttachmentId)} message={uploadFailureText(item.errorCode ?? "UPLOAD_FAILED", item.scanVerdict)} recovery={recoveryOf(item, canUnlockTarget(item))} onRecover={(recovery) => handlers.onRecover(item, recovery)} onDismiss={() => handlers.onDismiss(item)} />
            ) : (
              <UploadRow key={item.clientUploadId} item={item} estimate={estimate(item)} waitingLong={waitingLong.has(item.clientUploadId)} handlers={handlers} />
            ),
          )}
        </ul>
      </section>
    </>
  );
}

function Notes({ protectedUpload, newVersion }: { protectedUpload?: boolean | undefined; newVersion?: boolean | undefined }) {
  const t = useText();
  return (
    <>
      {protectedUpload ? <span className="ms-2 whitespace-nowrap text-xs font-normal text-muted">{t("documents.uploads.protectedNote")}</span> : null}
      {newVersion ? <span className="ms-2 whitespace-nowrap text-xs font-normal text-muted">{t("documents.uploads.newVersion")}</span> : null}
    </>
  );
}

function UploadRow({ item, estimate, waitingLong, handlers }: { item: UploadItem; estimate: ReturnType<typeof estimateOf>; waitingLong: boolean; handlers: UploadListHandlers }) {
  const t = useText();
  const total = formatBytes(item.sizeBytes);
  const transferPhase = item.phase === "Queued" || item.phase === "Starting" || item.phase === "Transferring" || item.phase === "Paused";
  const progress = t("documents.uploads.progress", { done: formatBytes(item.transferredBytes), total });
  let status: string;
  let statusIcon: ActionIconComponent | null = null;
  let spinning = false;
  switch (item.phase) {
    case "Queued":
      status = t("documents.uploads.waiting");
      break;
    case "Starting":
      status = t("documents.uploads.starting");
      break;
    case "Transferring":
      status = [progress, estimate.kind === "estimate" ? t("documents.uploads.speed", { speed: formatBytes(estimate.bytesPerSecond) }) : null, estimate.kind === "estimate" ? timeLeftText(estimate.secondsRemaining) : estimate.kind === "stalled" ? t("documents.uploads.stalled") : null].filter(Boolean).join(" · ");
      break;
    case "Paused":
      status = item.hasBytes ? `${progress} · ${t("documents.uploads.pausedStatus")}` : t("documents.uploads.chooseFileAgain");
      break;
    case "Finalizing":
    case "Processing":
      status = `${total} · ${t("documents.uploads.checking")}`;
      statusIcon = LoaderCircle;
      spinning = true;
      break;
    case "Committing":
      status = `${total} · ${t("documents.uploads.adding")}`;
      statusIcon = LoaderCircle;
      spinning = true;
      break;
    case "Ready":
      status = waitingLong ? t("documents.uploads.notListedYet") : `${total} · ${t("documents.uploads.adding")}`;
      statusIcon = waitingLong ? CircleCheck : LoaderCircle;
      spinning = !waitingLong;
      break;
    default:
      status = t("documents.uploads.cancelledStatus");
  }
  const name = item.fileName;
  return (
    <li className="rounded-control border border-line bg-surface p-3">
      <div className="flex items-start gap-3">
        <Glyph icon={FileTypeIcons[fileKindOf(item.contentType, name)]} className="mt-0.5 h-6 w-6 text-muted" />
        <div className="min-w-0 flex-1">
          <span className="flex flex-wrap items-baseline">
            <FileName name={name} />
            <Notes protectedUpload={item.requestedDocumentSecurityLevel === "Protected"} newVersion={Boolean(item.replacesFileAttachmentId)} />
          </span>
          <p className="mt-0.5 flex items-center gap-2 text-sm text-muted">
            {statusIcon ? <Glyph icon={statusIcon} spin={spinning} className="h-4 w-4" /> : null}
            <span>{status}</span>
          </p>
        </div>
        <div className="-me-1 -mt-1 flex shrink-0 items-center gap-1">
          {item.phase === "Queued" || item.phase === "Starting" || item.phase === "Transferring" ? (
            <IconButton label={t("documents.uploads.pauseFile", { fileName: name })} onClick={() => handlers.onPause(item)}>
              <Glyph icon={Pause} />
            </IconButton>
          ) : null}
          {item.phase === "Paused" && item.hasBytes ? (
            <IconButton label={t("documents.uploads.resumeFile", { fileName: name })} onClick={() => handlers.onResume(item)}>
              <Glyph icon={Play} />
            </IconButton>
          ) : null}
          {transferPhase ? (
            <IconButton label={t("documents.uploads.cancelFile", { fileName: name })} onClick={() => handlers.onCancel(item)}>
              <Glyph icon={X} />
            </IconButton>
          ) : null}
          {item.phase === "Cancelled" ? (
            <IconButton label={t("documents.uploads.removeFromListFile", { fileName: name })} onClick={() => handlers.onDismiss(item)}>
              <Glyph icon={X} />
            </IconButton>
          ) : null}
        </div>
      </div>
      {transferPhase ? (
        // Owner refinement 2: the bar spans the card's full width beneath the name and controls, at every width.
        <div className="mt-3">
          <ProgressBar labelHidden label={t("documents.uploads.progressLabel", { fileName: name })} value={item.transferredBytes} max={item.sizeBytes} />
        </div>
      ) : null}
      {item.phase === "Ready" && waitingLong ? (
        <div className="mt-2 flex flex-wrap items-center justify-between gap-2">
          <Button variant="secondary" size="sm" icon={RefreshCw} onClick={handlers.onRefreshList}>
            {t("documents.uploads.refreshList")}
          </Button>
          <Button variant="ghost" size="sm" aria-label={t("documents.uploads.removeFromListFile", { fileName: name })} onClick={() => handlers.onDismiss(item)}>
            {t("documents.uploads.removeFromList")}
          </Button>
        </div>
      ) : null}
    </li>
  );
}

/** A failed upload or a refused file: a neutral card, a red warning icon and red status, the reason in body text, and its recovery. */
function FailedCard({ fileName, size, message, protectedUpload, newVersion, recovery = "none", onRecover, onDismiss }: { fileName: string; size?: number; message: string; protectedUpload?: boolean; newVersion?: boolean; recovery?: UploadRecovery; onRecover?: (recovery: UploadRecovery) => void; onDismiss: () => void }) {
  const t = useText();
  const recoveryButton =
    recovery === "anotherPin" ? { label: t("documents.uploads.choosePin"), icon: KeyRound } : recovery === "pinAgain" ? { label: t("documents.uploads.enterPin"), icon: KeyRound } : recovery === "unlockAgain" ? { label: t("documents.actions.unlockAgain"), icon: LockKeyholeOpen } : recovery === "retry" ? { label: t("documents.uploads.tryAgain"), icon: RefreshCw } : recovery === "chooseAgain" ? { label: t("documents.uploads.chooseFile"), icon: FolderOpen } : null;
  return (
    <li className="rounded-control border border-line bg-surface p-3">
      <div className="flex items-start gap-3">
        <Glyph icon={TriangleAlert} className="mt-0.5 h-6 w-6 text-danger" />
        <div className="min-w-0 flex-1">
          <span className="flex flex-wrap items-baseline">
            <FileName name={fileName} />
            <Notes protectedUpload={protectedUpload} newVersion={newVersion} />
          </span>
          <p className="mt-0.5 text-sm">
            {size !== undefined ? <span className="text-muted">{formatBytes(size)} · </span> : null}
            <span className="font-medium text-danger">{t("documents.uploads.failedStatus")}</span>
          </p>
          <p className="mt-2 text-sm">{message}</p>
          {recovery === "chooseAgain" ? <p className="mt-1 text-sm text-muted">{t("documents.uploads.chooseFileAgain")}</p> : null}
          <div className="mt-3 flex flex-wrap items-center justify-between gap-2">
            {recoveryButton && onRecover ? (
              <Button variant="secondary" size="sm" icon={recoveryButton.icon} onClick={() => onRecover(recovery)}>
                {recoveryButton.label}
              </Button>
            ) : (
              <span />
            )}
            <Button variant="ghost" size="sm" aria-label={t("documents.uploads.removeFromListFile", { fileName })} onClick={onDismiss}>
              {t("documents.uploads.removeFromList")}
            </Button>
          </div>
        </div>
      </div>
    </li>
  );
}
