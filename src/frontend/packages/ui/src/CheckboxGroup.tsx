import { useId, type ReactNode } from "react";
import { Checkbox } from "./Checkbox";
import { RequiredMarker, errorTextClass, helpTextClass, legendClass } from "./Field";

export interface CheckboxGroupOption {
  value: string;
  /** The choice's name. */
  label: ReactNode;
  /** Secondary text beside the name (for example a language's native name); shown muted, never the only identification. */
  secondary?: ReactNode | undefined;
  checked: boolean;
  disabled?: boolean | undefined;
  /** Explanation under this choice (for example why it cannot be cleared). */
  helpText?: ReactNode | undefined;
}

export interface CheckboxGroupProps {
  /** Names the group (rendered as the fieldset legend). */
  legend: ReactNode;
  options: readonly CheckboxGroupOption[];
  onCheckedChange: (value: string, checked: boolean) => void;
  helpText?: ReactNode | undefined;
  error?: ReactNode | undefined;
  required?: boolean | undefined;
  /** One column always, or two from the small breakpoint (default). */
  columns?: 1 | 2 | undefined;
}

/**
 * Several independent choices as a list of the shared Checkbox control inside a fieldset whose legend names the group, laid out like the
 * other grouped controls (RadioGroup): the same 44px rows, obvious checked state and help/error placement.
 */
export function CheckboxGroup({ legend, options, onCheckedChange, helpText, error, required, columns = 2 }: CheckboxGroupProps) {
  const id = useId();
  const helpId = `${id}-help`;
  const errorId = `${id}-error`;
  const describedBy = [helpText ? helpId : null, error ? errorId : null].filter(Boolean).join(" ") || undefined;
  return (
    <fieldset className="flex min-w-0 flex-col gap-1" aria-describedby={describedBy} aria-invalid={error ? true : undefined}>
      <legend className={`mb-1 ${legendClass}`}>
        {legend}
        {required ? <RequiredMarker /> : null}
      </legend>
      {helpText ? (
        <p id={helpId} className={helpTextClass}>
          {helpText}
        </p>
      ) : null}
      <div className={`grid gap-x-6 ${columns === 2 ? "sm:grid-cols-2" : ""}`}>
        {options.map((option) => (
          <Checkbox
            key={option.value}
            label={
              <>
                {option.label}
                {option.secondary ? <span className="ms-2 text-help font-normal text-muted">{option.secondary}</span> : null}
              </>
            }
            checked={option.checked}
            disabled={option.disabled}
            helpText={option.helpText}
            onCheckedChange={(checked) => onCheckedChange(option.value, checked)}
          />
        ))}
      </div>
      {error ? (
        <p id={errorId} role="alert" className={errorTextClass}>
          {error}
        </p>
      ) : null}
    </fieldset>
  );
}
