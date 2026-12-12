import * as RadixDialog from "@radix-ui/react-dialog";
import { PanelRightClose, PanelRightOpen, X } from "lucide-react";
import { useCallback, useId, useLayoutEffect, useRef, useState, type KeyboardEvent as ReactKeyboardEvent, type PointerEvent as ReactPointerEvent, type ReactNode } from "react";
import { Button, IconButton } from "./Button";
import { Dialog } from "./Dialog";
import { useText } from "./i18n";

export interface SidePanelProps {
  open: boolean;
  /** Asked to close (close button, Escape); with `dirty` the panel first asks to discard the changes. */
  onClose: () => void;
  title: ReactNode;
  /** Decorative icon beside the title (rendered aria-hidden). */
  icon?: ReactNode | undefined;
  description?: string | undefined;
  children: ReactNode;
  footer?: ReactNode | undefined;
  /** Unsaved changes inside the panel: closing asks first (standard section 11). */
  dirty?: boolean | undefined;
  /** Desktop width: md = 22rem, lg = 30rem (standard section 4). Below 900px the panel is a bottom sheet. */
  size?: "md" | "lg" | undefined;
  /** Shows a collapse control that reduces the panel to a narrow rail with an expand control; the content is unmounted while collapsed. */
  collapsible?: boolean | undefined;
  /** Shows a keyboard-operable resize handle (a vertical `separator`) on the panel's leading edge; min 20rem, max 50vw. */
  resizable?: boolean | undefined;
  /**
   * Remembers the width and the collapsed state in localStorage under this key (callers include the user id so one person's layout is not
   * another's). Nothing is stored without a key; storage failures are ignored.
   */
  storageKey?: string | undefined;
  /** Where focus goes when the panel closes; default: the control that opened it. */
  returnFocusTo?: (() => HTMLElement | null) | undefined;
}

const REM = 16;
const MIN_WIDTH_REM = 20;
const MAX_WIDTH_VW = 50;
const STEP_PX = 16;

function readStored(key: string | undefined): { width?: number; collapsed?: boolean } {
  if (!key) {
    return {};
  }
  try {
    const raw = window.localStorage.getItem(`ef.sidePanel.${key}`);
    const parsed: unknown = raw ? JSON.parse(raw) : null;
    return parsed && typeof parsed === "object" ? (parsed as { width?: number; collapsed?: boolean }) : {};
  } catch {
    return {};
  }
}

function writeStored(key: string | undefined, value: { width?: number; collapsed?: boolean }): void {
  if (!key) {
    return;
  }
  try {
    window.localStorage.setItem(`ef.sidePanel.${key}`, JSON.stringify({ ...readStored(key), ...value }));
  } catch {
    // Not remembered; the layout still applies for this page.
  }
}

function clampWidth(px: number): number {
  const max = typeof window === "undefined" ? Number.POSITIVE_INFINITY : Math.max(MIN_WIDTH_REM * REM, (window.innerWidth * MAX_WIDTH_VW) / 100);
  return Math.round(Math.min(max, Math.max(MIN_WIDTH_REM * REM, px)));
}

/**
 * Non-modal side panel (UX modernization P0, standard section 11): property editing or a multi-step task that needs the page behind it.
 * A Radix non-modal dialog: `role="dialog"` named by its title, no focus trap, Escape closes, focus returns to the opener. Fixed to the
 * right edge on desktop (22rem or 30rem) and a bottom sheet below 900px (`sheet:` breakpoint). Optional collapse to a rail and a resize
 * handle that is a vertical `separator` with `aria-valuenow` in pixels, moved by pointer drag or the left and right arrow keys (16px steps,
 * Home/End for the bounds); the width is remembered per `storageKey`. `dirty` asks before discarding. Layering uses the panel z-token.
 */
export function SidePanel({ open, onClose, title, icon, description, children, footer, dirty = false, size = "md", collapsible = false, resizable = false, storageKey, returnFocusTo }: SidePanelProps) {
  const t = useText();
  const stored = useRef(readStored(storageKey));
  const [collapsed, setCollapsed] = useState<boolean>(collapsible && stored.current.collapsed === true);
  const [width, setWidth] = useState<number | null>(() => (resizable && typeof stored.current.width === "number" ? clampWidth(stored.current.width) : null));
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const opener = useRef<HTMLElement | null>(null);
  const panel = useRef<HTMLDivElement | null>(null);
  const hintId = useId();

  // Layout effect: the opener must be captured before Radix moves focus into the panel in its own (later) effects.
  useLayoutEffect(() => {
    if (open) {
      opener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    }
  }, [open]);

  const requestClose = useCallback(() => {
    if (dirty) {
      setConfirmDiscard(true);
    } else {
      onClose();
    }
  }, [dirty, onClose]);

  const toggleCollapsed = () => {
    const next = !collapsed;
    setCollapsed(next);
    writeStored(storageKey, { collapsed: next });
  };

  const applyWidth = (px: number, persist: boolean) => {
    const next = clampWidth(px);
    setWidth(next);
    if (persist) {
      writeStored(storageKey, { width: next });
    }
  };

  const currentWidth = () => width ?? panel.current?.getBoundingClientRect().width ?? (size === "lg" ? 30 : 22) * REM;

  const onHandleKeyDown = (event: ReactKeyboardEvent<HTMLDivElement>) => {
    // The handle sits on the panel's left edge: moving it left widens the panel.
    const current = currentWidth();
    if (event.key === "ArrowLeft") {
      applyWidth(current + STEP_PX, true);
    } else if (event.key === "ArrowRight") {
      applyWidth(current - STEP_PX, true);
    } else if (event.key === "Home") {
      applyWidth(MIN_WIDTH_REM * REM, true);
    } else if (event.key === "End") {
      applyWidth(Number.MAX_SAFE_INTEGER, true);
    } else {
      return;
    }
    event.preventDefault();
  };

  const onHandlePointerDown = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (event.button !== 0) {
      return;
    }
    const handle = event.currentTarget;
    const startX = event.clientX;
    const startWidth = currentWidth();
    handle.setPointerCapture(event.pointerId);
    const move = (moveEvent: PointerEvent) => applyWidth(startWidth + (startX - moveEvent.clientX), false);
    const up = (upEvent: PointerEvent) => {
      handle.removeEventListener("pointermove", move);
      handle.removeEventListener("pointerup", up);
      handle.removeEventListener("pointercancel", up);
      applyWidth(startWidth + (startX - upEvent.clientX), true);
    };
    handle.addEventListener("pointermove", move);
    handle.addEventListener("pointerup", up);
    handle.addEventListener("pointercancel", up);
    event.preventDefault();
  };

  const desktopWidth = size === "lg" ? "sheet:w-[30rem]" : "sheet:w-[22rem]";
  const maxWidth = typeof window === "undefined" ? undefined : Math.floor((window.innerWidth * MAX_WIDTH_VW) / 100);

  return (
    <>
      <RadixDialog.Root open={open} modal={false} onOpenChange={(next) => (next ? undefined : requestClose())}>
        <RadixDialog.Portal>
          <RadixDialog.Content
            ref={panel}
            onInteractOutside={(event) => event.preventDefault()}
            onEscapeKeyDown={(event) => {
              event.preventDefault();
              requestClose();
            }}
            onCloseAutoFocus={(event) => {
              const requested = returnFocusTo?.() ?? null;
              const target = requested && requested.isConnected ? requested : opener.current;
              if (target && target.isConnected) {
                event.preventDefault();
                target.focus();
              }
            }}
            data-collapsed={collapsed || undefined}
            // The width is a measured value, the one case where an inline style is allowed; nothing else is styled inline.
            style={width !== null && !collapsed ? { width } : undefined}
            className={`fixed inset-x-0 bottom-0 z-[var(--ui-z-panel)] flex max-h-[85vh] flex-col rounded-t-panel border border-hairline bg-surface text-body shadow-menu sheet:inset-x-auto sheet:inset-y-0 sheet:right-0 sheet:max-h-none sheet:rounded-none sheet:border-y-0 sheet:border-r-0 sheet:border-l ${collapsed ? "sheet:w-12" : `${desktopWidth} sheet:min-w-[20rem] sheet:max-w-[50vw]`}`}
          >
            {resizable && !collapsed ? (
              <div
                role="separator"
                aria-orientation="vertical"
                aria-label={t("uiShared.sidePanel.resize")}
                aria-describedby={hintId}
                aria-valuemin={MIN_WIDTH_REM * REM}
                aria-valuemax={maxWidth}
                aria-valuenow={width ?? (size === "lg" ? 30 : 22) * REM}
                tabIndex={0}
                onKeyDown={onHandleKeyDown}
                onPointerDown={onHandlePointerDown}
                className="absolute inset-y-0 left-0 hidden w-2 cursor-col-resize touch-none select-none hover:bg-hover focus-visible:bg-selected sheet:block forced-colors:border-l forced-colors:border-[ButtonText]"
              >
                <span id={hintId} className="sr-only">
                  {t("uiShared.sidePanel.resizeHint")}
                </span>
              </div>
            ) : null}
            {collapsed ? (
              <div className="flex flex-col items-center gap-2 p-2">
                <IconButton label={t("uiShared.sidePanel.expand")} onClick={toggleCollapsed}>
                  <PanelRightOpen aria-hidden="true" focusable="false" className="h-5 w-5" strokeWidth={2} />
                </IconButton>
                <RadixDialog.Title className="sr-only">{title}</RadixDialog.Title>
                <RadixDialog.Description className="sr-only">{description ?? title}</RadixDialog.Description>
              </div>
            ) : (
              <>
                <div className="flex items-start gap-2 border-b border-hairline px-4 py-3">
                  {icon ? (
                    <span aria-hidden="true" className="mt-0.5 flex h-5 w-5 shrink-0 items-center justify-center text-muted">
                      {icon}
                    </span>
                  ) : null}
                  <div className="min-w-0 flex-1">
                    <RadixDialog.Title className="text-section font-semibold">{title}</RadixDialog.Title>
                    {description ? <RadixDialog.Description className="mt-0.5 text-help text-muted">{description}</RadixDialog.Description> : <RadixDialog.Description className="sr-only">{title}</RadixDialog.Description>}
                  </div>
                  {collapsible ? (
                    <IconButton label={t("uiShared.sidePanel.collapse")} size="sm" onClick={toggleCollapsed} className="hidden sheet:inline-flex">
                      <PanelRightClose aria-hidden="true" focusable="false" className="h-4 w-4" strokeWidth={2} />
                    </IconButton>
                  ) : null}
                  <IconButton label={t("uiShared.sidePanel.close")} size="sm" onClick={requestClose}>
                    <X aria-hidden="true" focusable="false" className="h-4 w-4" strokeWidth={2} />
                  </IconButton>
                </div>
                <div className="min-h-0 flex-1 overflow-y-auto px-4 py-3">{children}</div>
                {footer ? <div className="flex flex-wrap justify-end gap-2 border-t border-hairline px-4 py-3">{footer}</div> : null}
              </>
            )}
          </RadixDialog.Content>
        </RadixDialog.Portal>
      </RadixDialog.Root>
      <Dialog
        open={confirmDiscard}
        onOpenChange={setConfirmDiscard}
        title={t("uiShared.sidePanel.dirtyTitle")}
        description={t("uiShared.sidePanel.dirtyBody")}
        footer={
          <>
            <Button variant="secondary" onClick={() => setConfirmDiscard(false)}>
              {t("uiShared.sidePanel.keepEditing")}
            </Button>
            <Button
              variant="danger"
              onClick={() => {
                setConfirmDiscard(false);
                onClose();
              }}
            >
              {t("uiShared.sidePanel.discard")}
            </Button>
          </>
        }
      >
        <span className="sr-only">{t("uiShared.sidePanel.dirtyBody")}</span>
      </Dialog>
    </>
  );
}
