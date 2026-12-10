import { CloudUpload, FolderOpen } from "lucide-react";
import { useRef, useState, type DragEvent, type ReactNode } from "react";
import { Button } from "./Button";

/** True when a drag carries files (not text or a link dragged from the page). */
const carriesFiles = (event: DragEvent<HTMLElement>) => Array.from(event.dataTransfer?.types ?? []).includes("Files");

/**
 * Drop handling for a whole area (a section card): spread `handlers` on the area and pass `dragging` to its {@link FileDropZone}. Nested
 * drag enter/leave events are counted, so moving over child elements does not flicker the dragging state. Dropped files are passed on as
 * an array; nothing is read from them here.
 */
export function useFileDrop(onFiles: (files: File[]) => void, enabled = true) {
  const [dragging, setDragging] = useState(false);
  const depth = useRef(0);
  const reset = () => {
    depth.current = 0;
    setDragging(false);
  };
  const handlers = {
    onDragEnter: (event: DragEvent<HTMLElement>) => {
      if (!enabled || !carriesFiles(event)) {
        return;
      }
      event.preventDefault();
      depth.current += 1;
      setDragging(true);
    },
    onDragOver: (event: DragEvent<HTMLElement>) => {
      if (!enabled || !carriesFiles(event)) {
        return;
      }
      event.preventDefault();
      event.dataTransfer.dropEffect = "copy";
    },
    onDragLeave: (event: DragEvent<HTMLElement>) => {
      if (!enabled || !carriesFiles(event)) {
        return;
      }
      depth.current = Math.max(0, depth.current - 1);
      if (depth.current === 0) {
        setDragging(false);
      }
    },
    onDrop: (event: DragEvent<HTMLElement>) => {
      if (!enabled || !carriesFiles(event)) {
        return;
      }
      event.preventDefault();
      reset();
      const files = Array.from(event.dataTransfer.files);
      if (files.length > 0) {
        onFiles(files);
      }
    },
  };
  return { dragging, handlers };
}

export interface FileDropZoneProps {
  /** `large`: the empty state's centred zone. `compact`: one line above an existing list. */
  size: "large" | "compact";
  dragging?: boolean | undefined;
  /** Large: "Drag and drop your documents here". Compact: "Drop files here or". */
  title: string;
  /** Shown instead of the title while files are dragged over the area. */
  draggingTitle: string;
  /** Large only: a line under the title. */
  subtitle?: string | undefined;
  browseLabel: string;
  /** The browse button's accessible name when the visible label alone is ambiguous on the page (for example "Browse files for Evidence"). */
  browseAccessibleLabel?: string | undefined;
  /** A name for the native file input. The input is `hidden` (out of the accessibility tree), so this is not announced; it keeps the
   * input addressable by automation, for example "Choose files for Evidence". */
  inputLabel?: string | undefined;
  /** Accepted types, size and count, in plain words. */
  limits?: ReactNode;
  accept?: string | undefined;
  multiple?: boolean | undefined;
  onFiles: (files: File[]) => void;
}

/**
 * A file drop zone with one keyboard stop: the Browse button. The native file input is not rendered as a control (`hidden`); the button
 * opens it, so there is no second, invisible tab stop. Dropping is handled by the surrounding area through {@link useFileDrop}, so the
 * zone is a visual target and the whole section accepts files. It never uploads anything itself: the files go to `onFiles`.
 */
export function FileDropZone({ size, dragging = false, title, draggingTitle, subtitle, browseLabel, browseAccessibleLabel, inputLabel, limits, accept, multiple = true, onFiles }: FileDropZoneProps) {
  const input = useRef<HTMLInputElement>(null);
  const frame = `rounded-panel border-2 border-dashed transition-colors ${dragging ? "border-primary bg-page" : "border-input"}`;
  const picker = (
    <input
      ref={input}
      type="file"
      hidden
      tabIndex={-1}
      aria-label={inputLabel}
      multiple={multiple}
      accept={accept || undefined}
      onChange={(event) => {
        const files = Array.from(event.target.files ?? []);
        event.target.value = "";
        if (files.length > 0) {
          onFiles(files);
        }
      }}
    />
  );
  const browse = (variant: "primary" | "secondary", buttonSize: "md" | "sm") => (
    <Button variant={variant} size={buttonSize} icon={FolderOpen} aria-label={browseAccessibleLabel} onClick={() => input.current?.click()}>
      {browseLabel}
    </Button>
  );
  if (size === "compact") {
    return (
      <div className={`${frame} flex flex-col items-center gap-2 px-4 py-3 text-center sm:flex-row sm:flex-wrap sm:justify-center sm:gap-3`}>
        <span className="flex items-center gap-2 text-control font-medium">
          <CloudUpload aria-hidden="true" focusable="false" strokeWidth={1.75} className="h-5 w-5 shrink-0" />
          {dragging ? draggingTitle : title}
        </span>
        {browse("secondary", "sm")}
        {limits ? <span className="w-full text-xs text-muted">{limits}</span> : null}
        {picker}
      </div>
    );
  }
  return (
    <div className={`${frame} flex flex-col items-center gap-3 px-6 py-10 text-center`}>
      <CloudUpload aria-hidden="true" focusable="false" strokeWidth={1.75} className="h-10 w-10 shrink-0 text-muted" />
      <p className="text-lg font-semibold leading-snug">{dragging ? draggingTitle : title}</p>
      {subtitle ? <p className="text-sm text-muted">{subtitle}</p> : null}
      {browse("primary", "md")}
      {limits ? <p className="max-w-prose text-xs text-muted">{limits}</p> : null}
      {picker}
    </div>
  );
}
