import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, FileTypeIcons, IconButton, OverflowMenu, SecurityIcons, fileKindOf, getActiveFormatter, useFormatter, type ActionIconComponent, type OverflowMenuItem } from "@enterpriseforms/ui";
import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { lookup, useText } from "../i18n";
import { isOpenable, type DocumentSecurityView } from "../model/documentSecurity";
import { formatBytes } from "../model/format";

// UX modernization P0 (A8): the same glyphs from the shared icon sets of @enterpriseforms/ui, unchanged.
const Download = ActionIcons.download;
const EllipsisVertical = ActionIcons.more;
const History = ActionIcons.restoreVersion;
const LockKeyhole = SecurityIcons.pin;
const LockKeyholeOpen = SecurityIcons.unlocked;
const RefreshCw = ActionIcons.refresh;
const ShieldCheck = SecurityIcons.encrypted;
const Trash2 = ActionIcons.delete;

/** What the person may do with one listed document; the server still decides every action. */
export interface DocumentRowActions {
  onDownload?: (() => void) | undefined;
  onUnlock?: (() => void) | undefined;
  onReplace?: (() => void) | undefined;
  onHistory?: (() => void) | undefined;
  onSecurity?: (() => void) | undefined;
  onRemove?: (() => void) | undefined;
}

function Glyph({ icon: Icon, className = "h-5 w-5" }: { icon: ActionIconComponent; className?: string }) {
  return <Icon aria-hidden="true" focusable="false" strokeWidth={1.75} className={`shrink-0 ${className}`} />;
}

/**
 * A file name exactly as stored (never shortened in the text): on a narrow screen it is clamped to two lines visually, and a "show the
 * full name" button appears only when the clamp actually hides part of it. The whole name stays in the page text, so screen readers always
 * read it in full, and it is also the tooltip.
 */
export function FileName({ name, className = "" }: { name: string; className?: string }) {
  const t = useText();
  const ref = useRef<HTMLSpanElement>(null);
  const [expanded, setExpanded] = useState(false);
  const [clamped, setClamped] = useState(false);
  useLayoutEffect(() => {
    const element = ref.current;
    if (!element) {
      return undefined;
    }
    const measure = () => setClamped(element.scrollHeight > element.clientHeight + 1);
    measure();
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(measure);
    observer?.observe(element);
    return () => observer?.disconnect();
  }, [name, expanded]);
  return (
    <span className="flex min-w-0 flex-col items-start">
      <span ref={ref} title={name} className={`max-w-full font-medium leading-snug [overflow-wrap:anywhere] ${expanded ? "" : "line-clamp-2 sm:line-clamp-none"} ${className}`}>
        {name}
      </span>
      {clamped || expanded ? (
        // A standalone control, so at least 24 px high (WCAG 2.5.8); its name carries the file name so each row's toggle is distinct and
        // starts with the visible words (2.5.3).
        <button type="button" aria-expanded={expanded} aria-label={expanded ? t("documents.name.showLessFile", { fileName: name }) : t("documents.name.showFullFile", { fileName: name })} onClick={() => setExpanded((value) => !value)} className="mt-0.5 inline-flex min-h-6 items-center text-sm underline underline-offset-4">
          {expanded ? t("documents.name.showLess") : t("documents.name.showFull")}
        </button>
      ) : null}
    </span>
  );
}

/** The kind of a file in words (the icon is decorative). */
export function kindText(contentType: string | null | undefined, fileName: string): string {
  return lookup(`documents.kind.${fileKindOf(contentType, fileName)}`) ?? fileKindOf(contentType, fileName);
}

/**
 * One document of the Documents section: icon, name, kind · size · version · added, the Protected state in words, what needs attention, one
 * visible primary action (Download, or Unlock for a locked Protected document) and the remaining actions in a menu. Only the actions the
 * caller passes are offered.
 */
export function DocumentRow({ document, security, actions, onUnlockExpired }: { document: DocumentSummaryResponse; security: DocumentSecurityView; actions: DocumentRowActions; onUnlockExpired?: (() => void) | undefined }) {
  useFormatter();
  const t = useText();
  const name = document.originalFileName;
  const isProtected = security.level === "Protected";
  const locked = isProtected && !isOpenable(security);
  const expiresOn = isProtected && security.unlocked ? security.unlockExpiresOn : null;
  // The unlock is time-limited: re-read the document when it ends, so the row shows it locked again.
  useEffect(() => {
    if (!expiresOn || !onUnlockExpired) {
      return undefined;
    }
    const remaining = Date.parse(expiresOn) - Date.now();
    if (Number.isNaN(remaining)) {
      return undefined;
    }
    const timer = setTimeout(onUnlockExpired, Math.max(0, Math.min(remaining, 2_147_000_000)) + 250);
    return () => clearTimeout(timer);
  }, [expiresOn, onUnlockExpired]);

  const icon = isProtected ? FileTypeIcons.protected : FileTypeIcons[fileKindOf(document.detectedContentType, name)];
  const item = (key: string, label: string, glyph: ActionIconComponent, onSelect: (() => void) | undefined, danger = false): OverflowMenuItem | null =>
    onSelect
      ? {
          key,
          content: (
            <button type="button" className={`gap-2 ${danger ? "text-danger" : ""}`} onClick={onSelect}>
              <Glyph icon={glyph} className="h-4 w-4" />
              {label}
            </button>
          ),
        }
      : null;
  const menu = [
    actions.onUnlock ? item("unlock", t("documents.actions.unlock"), LockKeyholeOpen, actions.onUnlock) : item("download", t("documents.actions.download"), Download, actions.onDownload),
    item("replace", t("documents.actions.replaceVersion"), RefreshCw, actions.onReplace),
    item("history", t("documents.actions.history"), History, actions.onHistory),
    item("security", isProtected ? t("documents.actions.securityAndPin") : t("documents.actions.securityOnly"), ShieldCheck, actions.onSecurity),
    item("remove", t("documents.actions.remove"), Trash2, actions.onRemove, true),
  ].filter((entry): entry is OverflowMenuItem => entry !== null);

  const protectedText =
    security.pinProtectionState === "PinResetRequired"
      ? t("documents.row.protectedReset")
      : locked
        ? t("documents.row.protectedLocked")
        : expiresOn
          ? t("documents.row.protectedUnlocked", { time: getActiveFormatter().instant(expiresOn) })
          : t("documents.row.protected");
  const notReady = document.attachmentLifecycleState !== "Ready";
  const scanProblem = document.scanVerdict !== "Clean" && document.scanVerdict !== "Pending";
  return (
    <li data-document-id={document.fileAttachmentId} className="flex items-start gap-3 py-4">
      <Glyph icon={icon} className="mt-0.5 h-6 w-6 text-muted" />
      <div className="min-w-0 flex-1">
        <FileName name={name} />
        <p className="mt-0.5 text-sm text-muted">
          <span className="whitespace-nowrap">{kindText(document.detectedContentType, name)}</span> · <span className="whitespace-nowrap">{formatBytes(document.plaintextSizeBytes)}</span> · <span className="whitespace-nowrap">{t("documents.row.version", { version: String(document.currentVersionNumber) })}</span> · <span className="whitespace-nowrap">{t("documents.row.added", { time: getActiveFormatter().instant(document.uploadedOn) })}</span>
        </p>
        {isProtected ? (
          <p className="mt-1 flex items-center gap-1.5 text-sm">
            <Glyph icon={locked ? LockKeyhole : LockKeyholeOpen} className="h-4 w-4" />
            {protectedText}
          </p>
        ) : null}
        {notReady || scanProblem || !document.inAcceptedManifest ? (
          <p className="mt-1.5 flex flex-wrap gap-2">
            {notReady ? <Badge tone="warning">{lookup(`documents.state.${document.attachmentLifecycleState}`) ?? document.attachmentLifecycleState}</Badge> : null}
            {scanProblem ? <Badge tone="danger">{t("documents.row.scanProblem", { verdict: lookup(`documents.scan.${document.scanVerdict}`) ?? document.scanVerdict })}</Badge> : null}
            {!notReady && !document.inAcceptedManifest ? <Badge tone="warning">{t("documents.row.notVerified")}</Badge> : null}
          </p>
        ) : null}
      </div>
      <div data-row-actions className="-me-2 -mt-2 flex shrink-0 flex-col items-center sm:me-0 sm:mt-0 sm:flex-row sm:gap-1">
        {actions.onUnlock ? (
          <IconButton label={t("documents.actions.unlockFile", { fileName: name })} onClick={actions.onUnlock}>
            <Glyph icon={LockKeyholeOpen} />
          </IconButton>
        ) : actions.onDownload ? (
          <IconButton label={t("documents.actions.downloadFile", { fileName: name })} onClick={actions.onDownload}>
            <Glyph icon={Download} />
          </IconButton>
        ) : null}
        <OverflowMenu
          label={t("documents.actions.more", { fileName: name })}
          items={menu}
          trigger={
            <IconButton label={t("documents.actions.more", { fileName: name })}>
              <Glyph icon={EllipsisVertical} />
            </IconButton>
          }
        />
      </div>
    </li>
  );
}
