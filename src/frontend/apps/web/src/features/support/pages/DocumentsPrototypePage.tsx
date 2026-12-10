import { Badge, Button, Card, Dialog, IconButton, OverflowMenu, RadioGroup, TextInput, type OverflowMenuItem } from "@enterpriseforms/ui";
import {
  ArrowDownUp,
  CircleCheck,
  CloudUpload,
  Download,
  EllipsisVertical,
  File,
  FileArchive,
  FileImage,
  FileLock2,
  FileText,
  FileVideo,
  Files,
  FolderOpen,
  History,
  KeyRound,
  ListFilter,
  LoaderCircle,
  LockKeyhole,
  LockKeyholeOpen,
  Pause,
  Play,
  RefreshCw,
  ShieldCheck,
  Trash2,
  TriangleAlert,
  UserRoundCheck,
  X,
  type LucideIcon,
} from "lucide-react";
import { useEffect, useState, type DragEvent, type ReactNode } from "react";

/**
 * DOCUMENTS UX PROTOTYPE (docs/ui/DOCUMENTS_SECTION_REDESIGN.md) — development gallery only (PG-069, ADR-PB-014): never a production
 * route, synthetic data only, no API calls, no upload manager, no security behaviour. It renders the owner-approved visual direction
 * with the shared EnterpriseForms components and design tokens so the design can be reviewed before the production section changes.
 * Query: ?state=empty|populated|dragging|uploading|failed|protected-upload|menu|security|history and &theme=dark.
 * English only in the prototype; the implementation ships en and fr catalogue text with identical keys.
 */

type Kind = "pdf" | "image" | "video" | "archive" | "other";
type SyntheticDocument = { id: string; name: string; kind: Kind; size: string; version: number; added: string; level: "Secured" | "Protected"; locked?: boolean; unlockedUntil?: string; attention?: "processing" | "notVerified" | "scanFailed" };

const documents: SyntheticDocument[] = [
  { id: "d1", name: "Supporting evidence.pdf", kind: "pdf", size: "24.8 MB", version: 2, added: "2026-12-09, 14:12", level: "Secured" },
  { id: "d2", name: "Confidential correspondence.pdf", kind: "pdf", size: "8.6 MB", version: 1, added: "2026-12-09, 15:40", level: "Protected", locked: true },
  { id: "d3", name: "Interview recording.mp4", kind: "video", size: "48.2 MB", version: 1, added: "2026-12-10, 08:03", level: "Secured" },
  { id: "d4", name: "Photographic evidence.zip", kind: "archive", size: "31.5 MB", version: 1, added: "2026-12-10, 08:31", level: "Secured" },
  { id: "d5", name: "Scene photo 0042 taken at the north entrance of the parking structure, looking south toward the loading dock.jpg", kind: "image", size: "3.1 MB", version: 3, added: "2026-12-10, 09:05", level: "Protected", unlockedUntil: "09:42" },
  { id: "d6", name: "Witness statement (signed).pdf", kind: "pdf", size: "412 KB", version: 1, added: "2026-12-10, 09:11", level: "Secured", attention: "notVerified" },
];

const kindIcon: Record<Kind, LucideIcon> = { pdf: FileText, image: FileImage, video: FileVideo, archive: FileArchive, other: File };
const kindName: Record<Kind, string> = { pdf: "PDF", image: "JPEG image", video: "Video", archive: "ZIP archive", other: "File" };
const limits = "PDF, JPEG, PNG, MP4 or ZIP · up to 50 MB each · up to 20 files";

function Icon({ icon: Glyph, className = "h-5 w-5" }: { icon: LucideIcon; className?: string }) {
  return <Glyph aria-hidden="true" focusable="false" strokeWidth={1.75} className={`shrink-0 ${className}`} />;
}

/** Large drop zone (empty section) and compact drop zone (populated section): one button tab stop; the whole section accepts drops. */
function DropZone({ compact, dragging }: { compact: boolean; dragging: boolean }) {
  const frame = `rounded-panel border-2 border-dashed transition-colors ${dragging ? "border-primary bg-page" : "border-input"}`;
  if (compact) {
    return (
      <div className={`${frame} flex flex-col items-center gap-1 px-4 py-3 sm:flex-row sm:justify-center sm:gap-3`}>
        <span className="flex items-center gap-2 text-control font-medium">
          <Icon icon={CloudUpload} />
          {dragging ? "Release to upload" : "Drop files here or"}
        </span>
        {dragging ? null : (
          <Button variant="secondary" size="sm" icon={FolderOpen}>
            Browse files
          </Button>
        )}
        <span className="text-xs text-muted sm:hidden">{limits}</span>
      </div>
    );
  }
  return (
    <div className={`${frame} flex flex-col items-center gap-3 px-6 py-10 text-center`}>
      <Icon icon={CloudUpload} className="h-10 w-10 text-muted" />
      <p className="text-lg font-semibold leading-snug">{dragging ? "Release to upload your documents" : "Drag and drop your documents here"}</p>
      <p className="text-sm text-muted">Upload one or more files</p>
      <Button icon={FolderOpen}>Browse files</Button>
      <p className="max-w-prose text-xs text-muted">
        {limits}. Files are scanned and encrypted before they become available.
      </p>
    </div>
  );
}

function EmptyDocuments() {
  return (
    <div className="flex flex-col items-center gap-1 py-6 text-center">
      <Icon icon={Files} className="h-7 w-7 text-muted" />
      <p className="mt-1 font-semibold">No documents yet</p>
      <p className="text-sm text-muted">Documents added to this record will appear here.</p>
    </div>
  );
}

function Toolbar() {
  const menuItem = (label: string) => ({ key: label, content: <button type="button">{label}</button> });
  return (
    <TextInput
      label={<span className="sr-only">Search documents</span>}
      type="search"
      placeholder="Search documents"
      actions={
        <>
          <OverflowMenu
            label="Filter documents"
            items={[menuItem("All documents"), menuItem("Protected"), menuItem("Needs attention"), menuItem("PDF"), menuItem("Images"), menuItem("Video")]}
            trigger={
              <Button variant="secondary" icon={ListFilter}>
                Filter
              </Button>
            }
          />
          <OverflowMenu
            label="Sort documents"
            items={[menuItem("Newest first"), menuItem("Oldest first"), menuItem("Name A to Z"), menuItem("Largest first")]}
            trigger={
              <IconButton label="Sort documents" className="border border-secondary-border bg-secondary">
                <Icon icon={ArrowDownUp} />
              </IconButton>
            }
          />
        </>
      }
    />
  );
}

function DocumentRow({ document, onMenu }: { document: SyntheticDocument; onMenu?: (key: string, document: SyntheticDocument) => void }) {
  const locked = document.level === "Protected" && document.locked;
  const glyph = document.level === "Protected" ? FileLock2 : kindIcon[document.kind];
  const item = (key: string, label: string, icon: LucideIcon, danger = false): OverflowMenuItem => ({
    key,
    content: (
      <button type="button" className={`gap-2 ${danger ? "text-danger" : ""}`} onClick={() => onMenu?.(key, document)}>
        <Icon icon={icon} className="h-4 w-4" />
        {label}
      </button>
    ),
  });
  const menu: OverflowMenuItem[] = [
    locked ? item("unlock", "Unlock", LockKeyholeOpen) : item("download", "Download", Download),
    item("replace", "Replace with a new version", RefreshCw),
    item("history", "Version history", History),
    item("security", document.level === "Protected" ? "Security and PIN" : "Security", ShieldCheck),
    item("remove", "Remove", Trash2, true),
  ];
  return (
    <li className="flex items-start gap-3 py-4 first:pt-1">
      <Icon icon={glyph} className="mt-0.5 h-6 w-6 text-muted" />
      <div className="min-w-0 flex-1">
        <p className="font-medium leading-snug [overflow-wrap:anywhere]">{document.name}</p>
        <p className="mt-0.5 text-sm text-muted">
          <span className="whitespace-nowrap">{kindName[document.kind]}</span> · <span className="whitespace-nowrap">{document.size}</span> · <span className="whitespace-nowrap">Version {document.version}</span>
          <span className="hidden sm:inline"> · Added {document.added}</span>
        </p>
        {document.level === "Protected" ? (
          <p className="mt-1 flex items-center gap-1.5 text-sm">
            <Icon icon={locked ? LockKeyhole : LockKeyholeOpen} className="h-4 w-4" />
            {locked ? "Protected · Locked" : `Protected · Unlocked until ${document.unlockedUntil}`}
          </p>
        ) : null}
        {document.attention === "notVerified" ? (
          <p className="mt-1.5">
            <Badge tone="warning">Not yet verified</Badge>
          </p>
        ) : null}
      </div>
      <div className="-me-2 -mt-2 flex shrink-0 flex-col items-center sm:me-0 sm:mt-0 sm:flex-row sm:gap-1">
        {locked ? (
          <IconButton label={`Unlock ${document.name}`}>
            <Icon icon={LockKeyholeOpen} />
          </IconButton>
        ) : document.attention ? null : (
          <IconButton label={`Download ${document.name}`}>
            <Icon icon={Download} />
          </IconButton>
        )}
        <OverflowMenu
          label={`More actions for ${document.name}`}
          items={menu}
          trigger={
            <IconButton label={`More actions for ${document.name}`}>
              <Icon icon={EllipsisVertical} />
            </IconButton>
          }
        />
      </div>
    </li>
  );
}

type UploadState = { name: string; kind: Kind; phase: "transferring" | "paused" | "checking" | "adding" | "done" | "failed"; done?: string; total: string; percent?: number; error?: string; recovery?: ReactNode; protectedUpload?: boolean };

function UploadRow({ upload }: { upload: UploadState }) {
  const failed = upload.phase === "failed";
  return (
    <li className={`flex items-start gap-3 rounded-control border p-3 ${failed ? "border-[var(--ui-danger-border)] bg-[var(--ui-danger-bg)]" : "border-line bg-surface"}`}>
      <Icon icon={failed ? TriangleAlert : kindIcon[upload.kind]} className={`mt-0.5 h-6 w-6 ${failed ? "text-danger" : "text-muted"}`} />
      <div className="min-w-0 flex-1">
        <p className={`font-medium leading-snug [overflow-wrap:anywhere] ${failed ? "text-[var(--ui-danger-surface-text)]" : ""}`}>
          {upload.name}
          {upload.protectedUpload ? <span className="ms-2 text-xs font-normal text-muted">Protected</span> : null}
        </p>
        {upload.phase === "transferring" || upload.phase === "paused" ? (
          <div className="mt-2 flex flex-col gap-1">
            <div className="flex justify-between gap-2 text-sm text-muted">
              <span>
                {upload.done} of {upload.total}
                {upload.phase === "paused" ? " · Paused" : ""}
              </span>
              <span aria-hidden="true">{upload.percent}%</span>
            </div>
            <div role="progressbar" aria-label={`Uploading ${upload.name}`} aria-valuemin={0} aria-valuemax={100} aria-valuenow={upload.percent} className="h-2 w-full overflow-hidden rounded bg-page ring-1 ring-input">
              <div className="h-full bg-primary" style={{ width: `${upload.percent}%` }} />
            </div>
          </div>
        ) : null}
        {upload.phase === "checking" || upload.phase === "adding" ? (
          <p className="mt-1 flex items-center gap-2 text-sm text-muted" role="status">
            <Icon icon={LoaderCircle} className="h-4 w-4 animate-spin motion-reduce:animate-none" />
            {upload.total} · {upload.phase === "checking" ? "Checking and encrypting…" : "Adding to the record…"}
          </p>
        ) : null}
        {upload.phase === "done" ? (
          <p className="mt-1 flex items-center gap-2 text-sm" role="status">
            <Icon icon={CircleCheck} className="h-4 w-4" />
            {upload.total} · Upload complete
          </p>
        ) : null}
        {failed ? (
          <>
            <p className="mt-0.5 text-sm text-[var(--ui-danger-surface-text)]">{upload.total} · Upload failed</p>
            <p className="mt-2 text-sm text-[var(--ui-danger-surface-text)]">{upload.error}</p>
            <div className="mt-3 flex flex-col items-start gap-2 sm:flex-row sm:flex-wrap sm:items-center sm:justify-between">
              {upload.recovery ?? <span />}
              <Button variant="ghost" size="sm">
                Remove from list
              </Button>
            </div>
          </>
        ) : null}
      </div>
      {upload.phase === "transferring" || upload.phase === "paused" ? (
        <div className="flex shrink-0 items-center gap-1">
          <IconButton label={upload.phase === "paused" ? `Resume ${upload.name}` : `Pause ${upload.name}`}>
            <Icon icon={upload.phase === "paused" ? Play : Pause} />
          </IconButton>
          <IconButton label={`Cancel ${upload.name}`}>
            <Icon icon={X} />
          </IconButton>
        </div>
      ) : null}
    </li>
  );
}

function UploadPanel({ uploads, summary }: { uploads: UploadState[]; summary: string }) {
  return (
    <section aria-label="Uploads" className="flex flex-col gap-2">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h3 className="font-semibold">{summary}</h3>
      </div>
      <ul className="flex flex-col gap-2">
        {uploads.map((upload) => (
          <UploadRow key={upload.name} upload={upload} />
        ))}
      </ul>
    </section>
  );
}

const activeUploads: UploadState[] = [
  { name: "Supporting evidence (revised).pdf", kind: "pdf", phase: "transferring", done: "15.9 MB", total: "24.8 MB", percent: 64 },
  { name: "Interview recording, second session.mp4", kind: "video", phase: "transferring", done: "21.7 MB", total: "47.2 MB", percent: 46 },
  { name: "Site plan.png", kind: "image", phase: "paused", done: "1.2 MB", total: "4.0 MB", percent: 30 },
  { name: "Statement, page 2.pdf", kind: "pdf", phase: "checking", total: "880 KB" },
  { name: "Statement, page 1.pdf", kind: "pdf", phase: "adding", total: "912 KB" },
];

const failedUploads: UploadState[] = [
  { name: "Confidential report.pdf", kind: "pdf", phase: "failed", total: "24.8 MB", protectedUpload: true, error: "The PIN cannot be a run of consecutive digits. Choose a less predictable PIN.", recovery: <Button variant="secondary" size="sm" icon={KeyRound}>Choose another PIN</Button> },
  { name: "Meeting notes.docx", kind: "other", phase: "failed", total: "88 KB", error: "Word documents are not accepted in this field. Accepted: PDF, JPEG, PNG, MP4 or ZIP." },
  { name: "Body camera export.mp4", kind: "video", phase: "failed", total: "47.9 MB", error: "The connection was interrupted. Your other uploads were not affected.", recovery: <Button variant="secondary" size="sm" icon={RefreshCw}>Try again</Button> },
  { name: "Evidence log.pdf", kind: "pdf", phase: "done", total: "1.4 MB" },
];

function ProtectedUploadDialog() {
  return (
    <Dialog
      open
      onOpenChange={() => undefined}
      title="Choose the document security"
      description="This applies to 1 file: Confidential report.pdf."
      footer={
        <>
          <Button variant="secondary">Cancel</Button>
          <Button>Upload 1 file</Button>
        </>
      }
    >
      <RadioGroup
        legend="Security level"
        value="Protected"
        onValueChange={() => undefined}
        options={[
          {
            value: "Secured",
            label: (
              <span className="flex flex-col">
                <span className="flex items-center gap-2 font-medium">
                  <Icon icon={ShieldCheck} className="h-4 w-4" />
                  Secured
                </span>
                <span className="text-sm text-muted">Encrypted. Anyone with access to this record can open it.</span>
              </span>
            ),
          },
          {
            value: "Protected",
            label: (
              <span className="flex flex-col">
                <span className="flex items-center gap-2 font-medium">
                  <Icon icon={LockKeyhole} className="h-4 w-4" />
                  Protected
                </span>
                <span className="text-sm text-muted">Encrypted and locked with a PIN. Each person enters the PIN to open it.</span>
              </span>
            ),
            details: (
              <div className="flex flex-col gap-3">
                <TextInput label="PIN" type="password" inputMode="numeric" defaultValue="482915" required helpText="6 to 12 digits. Avoid dates, one repeated digit and runs such as 123456." />
                <TextInput label="Confirm the PIN" type="password" inputMode="numeric" defaultValue="482915" required />
                <p className="text-sm text-muted">The PIN is not stored. Share it with the people who need to open the document.</p>
              </div>
            ),
          },
        ]}
      />
    </Dialog>
  );
}

function SecurityDialog({ onClose }: { onClose: () => void }) {
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : onClose())} title="Security and PIN" description="Confidential correspondence.pdf" footer={<Button variant="secondary" onClick={onClose}>Close</Button>}>
      <div className="flex flex-col gap-5">
        <div className="flex items-start gap-3 rounded-control border border-line bg-page p-4">
          <Icon icon={LockKeyhole} className="mt-0.5 h-6 w-6" />
          <div className="min-w-0 flex-1">
            <p className="font-semibold">Protected · Locked for you</p>
            <p className="mt-0.5 text-sm text-muted">Encrypted and locked with a PIN. Enter the PIN to open it; the unlock applies to you, in this session only.</p>
            <div className="mt-3">
              <Button icon={LockKeyholeOpen}>Unlock</Button>
            </div>
          </div>
        </div>
        <section aria-labelledby="pin-management" className="flex flex-col gap-1">
          <h3 id="pin-management" className="text-sm font-semibold">
            Manage the PIN
          </h3>
          <ul className="flex flex-col divide-y divide-[var(--ui-border)]">
            <li className="flex flex-wrap items-center justify-between gap-2 py-3">
              <span className="min-w-0">
                <span className="block font-medium">Change PIN</span>
                <span className="block text-sm text-muted">Everyone will need the new PIN. Current unlocks end.</span>
              </span>
              <Button variant="secondary" size="sm" icon={KeyRound}>
                Change PIN
              </Button>
            </li>
            <li className="flex flex-wrap items-center justify-between gap-2 py-3">
              <span className="min-w-0">
                <span className="block font-medium">Readmit a person</span>
                <span className="block text-sm text-muted">Lets a person who was blocked after too many wrong PINs try again.</span>
              </span>
              <Button variant="secondary" size="sm" icon={UserRoundCheck}>
                Readmit a person
              </Button>
            </li>
          </ul>
        </section>
        <section aria-labelledby="danger-zone" className="flex flex-col gap-2 rounded-control border border-[var(--ui-danger-border)] p-4">
          <h3 id="danger-zone" className="text-sm font-semibold text-danger">
            Remove protection
          </h3>
          <p className="text-sm">The document stays encrypted, but anyone with access to this record can then open it without a PIN.</p>
          <div>
            <Button variant="danger" size="sm">
              Remove PIN protection
            </Button>
          </div>
        </section>
      </div>
    </Dialog>
  );
}

function HistoryDialog({ onClose }: { onClose: () => void }) {
  const versions = [
    { version: 3, current: true, name: "Scene photo 0042.jpg", size: "3.1 MB", date: "2026-12-10, 09:05", note: "Scanned: no threats found" },
    { version: 2, current: false, name: "Scene photo 0042.jpg", size: "3.0 MB", date: "2026-12-08, 16:20", note: "Scanned: no threats found" },
    { version: 1, current: false, name: "IMG_0042.jpg", size: "5.9 MB", date: "2026-12-02, 10:47", note: "Removed by the retention policy", disposed: true },
  ];
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : onClose())} title="Version history" description="Scene photo 0042 taken at the north entrance….jpg" footer={<Button variant="secondary" onClick={onClose}>Close</Button>}>
      <ol className="flex flex-col divide-y divide-[var(--ui-border)]">
        {versions.map((v) => (
          <li key={v.version} className="flex flex-wrap items-start justify-between gap-3 py-3">
            <div className="min-w-0">
              <p className="flex flex-wrap items-center gap-2 font-medium">
                Version {v.version}
                {v.current ? <Badge tone="success">Current</Badge> : null}
              </p>
              <p className="text-sm text-muted [overflow-wrap:anywhere]">
                {v.name} · {v.size} · {v.date}
              </p>
              <p className="text-sm text-muted">{v.note}</p>
            </div>
            {v.disposed ? null : (
              <IconButton label={`Download version ${v.version}`}>
                <Icon icon={Download} />
              </IconButton>
            )}
          </li>
        ))}
      </ol>
    </Dialog>
  );
}

export function DocumentsPrototypePage() {
  const params = new URLSearchParams(window.location.search);
  const state = params.get("state") ?? "populated";
  const theme = params.get("theme");
  const [dialog, setDialog] = useState<"security" | "history" | null>(state === "security" ? "security" : state === "history" ? "history" : null);
  const [dragging, setDragging] = useState(state === "dragging");

  useEffect(() => {
    if (theme !== "dark" && theme !== "light") {
      return undefined;
    }
    const root = window.document.documentElement;
    const previous = root.getAttribute("data-theme");
    root.setAttribute("data-theme", theme);
    return () => (previous === null ? root.removeAttribute("data-theme") : root.setAttribute("data-theme", previous));
  }, [theme]);

  const empty = state === "empty" || (state === "dragging" && params.get("compact") !== "true");
  const shown = empty ? [] : documents;
  const prevent = (event: DragEvent<HTMLElement>) => event.preventDefault();

  return (
    <div className="mx-auto flex max-w-4xl flex-col gap-4 p-4 sm:p-6">
      <p className="text-xs text-muted">Documents section prototype · synthetic data · development gallery only</p>
      <Card
        title="Documents"
        actions={<span className="text-sm text-muted">{shown.length === 0 ? "0 documents" : `${shown.length} of 20 documents`}</span>}
        onDragOver={(event) => {
          prevent(event);
          setDragging(true);
        }}
        onDrop={(event) => {
          prevent(event);
          setDragging(false);
        }}
      >
        <DropZone compact={shown.length > 0} dragging={dragging} />
        {state === "uploading" ? <UploadPanel uploads={activeUploads} summary="Uploading 5 files · 2 transferring, 1 paused, 2 finishing" /> : null}
        {state === "failed" ? <UploadPanel uploads={failedUploads} summary="1 of 4 uploaded · 3 failed" /> : null}
        {shown.length === 0 ? (
          <EmptyDocuments />
        ) : (
          <>
            <Toolbar />
            <ul aria-label="Documents" className="flex flex-col divide-y divide-[var(--ui-border)]">
              {shown.map((document) => (
                <DocumentRow key={document.id} document={document} onMenu={(key) => (key === "security" ? setDialog("security") : key === "history" ? setDialog("history") : undefined)} />
              ))}
            </ul>
          </>
        )}
      </Card>
      {state === "protected-upload" ? <ProtectedUploadDialog /> : null}
      {dialog === "security" ? <SecurityDialog onClose={() => setDialog(null)} /> : null}
      {dialog === "history" ? <HistoryDialog onClose={() => setDialog(null)} /> : null}
    </div>
  );
}
