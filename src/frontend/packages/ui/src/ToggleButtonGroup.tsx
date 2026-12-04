import { useId, type ReactNode } from "react";
import { Button } from "./Button";
import { helpTextClass, legendClass } from "./Field";

export interface ToggleButtonOption<T extends string = string> {
  value: T;
  label: ReactNode;
  disabled?: boolean | undefined;
}

export interface ToggleButtonGroupProps<T extends string = string> {
  /** Names the group (the fieldset legend); styled like a field label so the group lines up with fields beside it. */
  legend: ReactNode;
  value: T;
  onValueChange: (value: T) => void;
  options: readonly ToggleButtonOption<T>[];
  helpText?: ReactNode | undefined;
  disabled?: boolean | undefined;
  /** Keep the legend for assistive technology only (for example in a card header that already says what the group is for). */
  hideLegend?: boolean | undefined;
  /** Buttons share the row's width equally (for example a pane switch on a phone). */
  stretch?: boolean | undefined;
  className?: string | undefined;
}

/**
 * A single choice among a few short options shown as buttons (for example Phone | Tablet | Desktop): a fieldset whose legend
 * uses the field label style and spacing (docs/ui/FORM_CONTROL_LAYOUT_STANDARD.md), so in an `items-start` row (FieldRow) its
 * buttons line up with a neighbouring Select or TextInput. Buttons are control height (`md`), the chosen one is primary and
 * `aria-pressed`; every button is a native button in the tab order. Logical spacing only, so it mirrors correctly right to left.
 */
export function ToggleButtonGroup<T extends string = string>({ legend, value, onValueChange, options, helpText, disabled, hideLegend = false, stretch = false, className = "" }: ToggleButtonGroupProps<T>) {
  const id = useId();
  const helpId = `${id}-help`;
  return (
    <fieldset className={`m-0 min-w-0 border-0 p-0 ${className}`} aria-describedby={helpText ? helpId : undefined} disabled={disabled} data-toggle-button-group="">
      <legend className={hideLegend ? "sr-only" : `mb-1.5 p-0 ${legendClass}`}>{legend}</legend>
      <div className="flex flex-wrap items-start gap-2">
        {options.map((option) => {
          const pressed = option.value === value;
          return (
            <Button key={option.value} variant={pressed ? "primary" : "secondary"} aria-pressed={pressed} disabled={disabled || option.disabled} onClick={() => (pressed ? undefined : onValueChange(option.value))} className={stretch ? "flex-1" : ""}>
              {option.label}
            </Button>
          );
        })}
      </div>
      {helpText ? (
        <p id={helpId} className={`mt-1 ${helpTextClass}`}>
          {helpText}
        </p>
      ) : null}
    </fieldset>
  );
}
