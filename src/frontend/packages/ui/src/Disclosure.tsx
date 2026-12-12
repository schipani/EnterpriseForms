import { ChevronRight } from "lucide-react";
import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { IconButton } from "./Button";

/**
 * Native `details`/`summary` disclosure: Enter and Space toggle it natively and the state is exposed by the browser. The chevron is
 * decorative; `detail` is a one-line hint shown only while closed. `level` wraps the summary text in a heading for page structure.
 */
export function Disclosure({ summary, detail, defaultOpen = false, open, onToggle, level, children }: { summary: ReactNode; detail?: ReactNode; defaultOpen?: boolean; open?: boolean; onToggle?: (open: boolean) => void; level?: 3 | 4; children?: ReactNode }) {
  const [inner, setInner] = useState(defaultOpen);
  const isOpen = open ?? inner;
  const Heading = level === 4 ? "h4" : "h3";
  const text = (
    <>
      <span className="font-medium">{summary}</span>
      {detail && !isOpen ? <span className="text-help text-muted">{detail}</span> : null}
    </>
  );
  return (
    <details
      open={isOpen}
      onToggle={(event) => {
        const next = (event.currentTarget as HTMLDetailsElement).open;
        if (next === isOpen) return;
        setInner(next);
        onToggle?.(next);
      }}
      className="group border-b border-hairline"
    >
      <summary className="flex min-h-control cursor-pointer list-none items-center gap-2 py-2 text-body-copy text-body marker:hidden [&::-webkit-details-marker]:hidden">
        <ChevronRight aria-hidden="true" focusable="false" strokeWidth={2} className="h-4 w-4 shrink-0 motion-safe:transition-transform group-open:rotate-90" />
        {level ? <Heading className="flex min-w-0 flex-wrap items-baseline gap-x-2">{text}</Heading> : <span className="flex min-w-0 flex-wrap items-baseline gap-x-2">{text}</span>}
      </summary>
      <div className="pb-3 ps-6">{children}</div>
    </details>
  );
}

/**
 * A short explanation behind a small info button (WCAG 1.4.13): opens on hover, focus or click; stays open while hovered or focused;
 * Esc or focus leaving closes it. Disclosure pattern: the button carries `aria-expanded`/`aria-controls` and the panel is plain
 * content (not a `tooltip`, which would mix two ARIA patterns).
 */
export function InfoPopover({ label, children }: { label: string; children: ReactNode }) {
  const id = useId();
  const [hover, setHover] = useState(false);
  const [pinned, setPinned] = useState(false);
  const [focused, setFocused] = useState(false);
  const wrapper = useRef<HTMLSpanElement>(null);
  const open = hover || pinned || focused;
  useEffect(() => {
    if (!open) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setHover(false);
        setPinned(false);
        setFocused(false);
      }
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [open]);
  return (
    <span
      ref={wrapper}
      className="relative inline-flex"
      onMouseEnter={() => setHover(true)}
      onMouseLeave={() => setHover(false)}
      onFocus={() => setFocused(true)}
      onBlur={(event) => {
        if (!wrapper.current?.contains(event.relatedTarget as Node | null)) {
          setFocused(false);
          setPinned(false);
        }
      }}
    >
      <IconButton label={label} size="sm" aria-expanded={open} aria-controls={id} onClick={() => setPinned((value) => !value)}>
        <svg aria-hidden="true" focusable="false" viewBox="0 0 16 16" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="1.5">
          <circle cx="8" cy="8" r="6.5" />
          <path d="M8 7.25v4M8 4.75v.01" strokeLinecap="round" />
        </svg>
      </IconButton>
      <span id={id} hidden={!open} className="absolute start-0 top-full z-[var(--ui-z-panel)] mt-1 w-max max-w-[20rem] whitespace-normal break-words rounded-control border border-line bg-surface p-3 text-help font-normal text-body shadow-menu">
        {children}
      </span>
    </span>
  );
}
