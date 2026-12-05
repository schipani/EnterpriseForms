import type { ReactNode } from "react";

export interface SwitchProps {
  /** Accessible name of the switch (what it turns on or off), for example the option's name. Not shown. */
  label: string;
  checked: boolean;
  onCheckedChange: (checked: boolean) => void;
  /** Visible text beside the switch while it is on and off, so the state never relies on colour or position alone (for example Enabled / Disabled). */
  onText?: ReactNode;
  offText?: ReactNode;
  disabled?: boolean | undefined;
  /** Ids of further elements that describe the switch (for example an explanation of why it cannot be turned off). */
  describedBy?: string | undefined;
  /** Id of the status text, so a row can reference it. */
  statusId?: string | undefined;
}

/**
 * An on/off setting that applies at once or is staged by the caller (a native button with `role="switch"`). The state is shown three
 * ways: the knob's side, the track fill with a check mark inside the knob when on, and the visible `onText` / `offText` beside it. The
 * switch is the 40px control height (the track is 44 by 24px inside it), has the shared focus ring and is a single tab stop; Space and
 * Enter toggle it as for any button. Logical spacing only, so it mirrors right to left. Extend this component rather than styling a
 * native control on a page (docs/ui/FORM_CONTROL_LAYOUT_STANDARD.md).
 */
export function Switch({ label, checked, onCheckedChange, onText, offText, disabled, describedBy, statusId }: SwitchProps) {
  const status = checked ? onText : offText;
  return (
    <span className="inline-flex min-h-control items-center gap-3">
      {status ? (
        <span id={statusId} className="text-control text-muted">
          {status}
        </span>
      ) : null}
      <button
        type="button"
        role="switch"
        aria-checked={checked}
        aria-label={label}
        aria-describedby={describedBy}
        disabled={disabled}
        onClick={() => onCheckedChange(!checked)}
        className="group relative inline-flex h-6 w-11 shrink-0 items-center rounded-full border-2 border-input bg-surface transition-colors aria-[checked=true]:border-primary aria-[checked=true]:bg-primary disabled:cursor-not-allowed disabled:opacity-60 motion-reduce:transition-none"
        data-ui-switch=""
      >
        <span
          aria-hidden="true"
          className="pointer-events-none absolute start-0.5 flex h-4 w-4 items-center justify-center rounded-full bg-input transition-[inset-inline-start] group-aria-[checked=true]:start-[1.375rem] group-aria-[checked=true]:bg-primary-foreground motion-reduce:transition-none"
        >
          <svg viewBox="0 0 16 16" className="hidden h-3 w-3 text-primary group-aria-[checked=true]:block" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round">
            <path d="M3 8.5l3.2 3L13 4.5" />
          </svg>
        </span>
      </button>
    </span>
  );
}
