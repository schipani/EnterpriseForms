import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { IconButton } from "./Button";
import { useText } from "./i18n";

/** Errors never toast (standard section 11): they stay in place as a StatusMessage. The type admits only success and info. */
export type ToastTone = "success" | "info";

export interface ToastOptions {
  tone?: ToastTone | undefined;
  text: string;
  /** One optional link rendered after the text; the caller supplies the anchor or router link. */
  link?: ReactNode | undefined;
  /** Milliseconds before the toast leaves on its own; default 8000. Hover and focus pause the timer. */
  duration?: number | undefined;
}

interface ToastEntry {
  id: number;
  tone: ToastTone;
  text: string;
  duration: number;
  link: ReactNode | undefined;
}

interface ToastApi {
  show: (options: ToastOptions) => number;
  dismiss: (id: number) => void;
}

const ToastContext = createContext<ToastApi | null>(null);

const toneClass: Record<ToastTone, string> = {
  success: "border-[var(--ui-success-border)] bg-[var(--ui-success-bg)] text-[var(--ui-success-text)]",
  info: "border-[var(--ui-info-border)] bg-[var(--ui-info-bg)] text-[var(--ui-info-text)]",
};

// An overlay that owns Escape while it is open: dialogs, menus, listboxes and Radix popper layers (popovers, selects, tooltips).
const OVERLAY_SELECTOR = '[role="dialog"],[role="alertdialog"],[role="menu"],[role="listbox"],[data-radix-popper-content-wrapper]';

/**
 * One toast queue for the whole page (UX modernization P0, standard section 11): a single `role="status"` region that is always present so
 * screen readers announce each message, and one toast visible at a time (the rest queue behind it). A toast stays 8 seconds by default,
 * paused while hovered or focused, and has a Dismiss button and at most one link. Escape dismisses the visible toast, but only when no
 * other overlay is open or has already handled the key (`defaultPrevented`); it never moves focus and never prevents the key's default.
 * Position: bottom of the viewport, right-aligned from `sm`; layering uses the toast z-token. The entry transition is `motion-safe` only.
 */
export function ToastProvider({ children }: { children: ReactNode }) {
  const [queue, setQueue] = useState<ToastEntry[]>([]);
  const nextId = useRef(1);
  const show = useCallback((options: ToastOptions) => {
    const id = nextId.current++;
    setQueue((current) => [...current, { id, tone: options.tone ?? "success", text: options.text, link: options.link, duration: options.duration ?? 8000 }]);
    return id;
  }, []);
  const dismiss = useCallback((id: number) => setQueue((current) => current.filter((entry) => entry.id !== id)), []);
  const api = useMemo<ToastApi>(() => ({ show, dismiss }), [show, dismiss]);
  const currentId = queue[0]?.id;
  useEffect(() => {
    if (currentId === undefined) {
      return;
    }
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== "Escape" || event.defaultPrevented || document.querySelector(OVERLAY_SELECTOR)) {
        return;
      }
      dismiss(currentId);
    };
    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, [currentId, dismiss]);
  return (
    <ToastContext.Provider value={api}>
      {children}
      <ToastRegion current={queue[0]} onDismiss={dismiss} />
    </ToastContext.Provider>
  );
}

function ToastRegion({ current, onDismiss }: { current: ToastEntry | undefined; onDismiss: (id: number) => void }) {
  const t = useText();
  return (
    <div role="status" aria-live="polite" aria-label={t("uiShared.toast.region")} className="pointer-events-none fixed inset-x-4 bottom-4 z-[var(--ui-z-toast)] flex justify-end sm:inset-x-auto sm:right-4 sm:w-96">
      {current ? <ToastView key={current.id} entry={current} onDismiss={() => onDismiss(current.id)} /> : null}
    </div>
  );
}

function ToastView({ entry, onDismiss }: { entry: ToastEntry; onDismiss: () => void }) {
  const t = useText();
  const [paused, setPaused] = useState(false);
  const remaining = useRef(entry.duration);
  const startedAt = useRef<number | null>(null);
  useEffect(() => {
    if (paused) {
      return;
    }
    startedAt.current = Date.now();
    const timer = window.setTimeout(onDismiss, remaining.current);
    return () => {
      window.clearTimeout(timer);
      if (startedAt.current !== null) {
        remaining.current = Math.max(0, remaining.current - (Date.now() - startedAt.current));
      }
    };
  }, [paused, onDismiss]);
  return (
    <div
      data-toast-tone={entry.tone}
      onMouseEnter={() => setPaused(true)}
      onMouseLeave={() => setPaused(false)}
      onFocus={() => setPaused(true)}
      onBlur={(event) => (event.currentTarget.contains(event.relatedTarget as Node | null) ? undefined : setPaused(false))}
      className={`pointer-events-auto flex w-full items-start gap-3 rounded-control border border-l-4 px-4 py-3 shadow-menu forced-colors:border-[CanvasText] ${toneClass[entry.tone]}`}
    >
      <div className="min-w-0 flex-1 text-control">
        <p className="break-words">{entry.text}</p>
        {entry.link ? <p className="mt-1 underline underline-offset-2">{entry.link}</p> : null}
      </div>
      <IconButton label={t("uiShared.toast.dismiss")} size="sm" onClick={onDismiss} className="text-current">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden="true">
          <path d="M18 6L6 18M6 6l12 12" />
        </svg>
      </IconButton>
    </div>
  );
}

/** The toast API; throws outside a ToastProvider so a missing provider is a build-time mistake found by the first test, not a silent no-op. */
export function useToast(): ToastApi {
  const api = useContext(ToastContext);
  if (!api) {
    throw new Error("useToast requires a ToastProvider above it (the app shell mounts one).");
  }
  return api;
}
