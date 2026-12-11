import { CircleCheck, Circle, type LucideIcon } from "lucide-react";
import { useId, type ReactNode } from "react";
import { RequiredMarker, errorTextClass, helpTextClass, legendClass } from "./Field";

export interface RadioGroupOption {
  value: string;
  label: ReactNode;
  disabled?: boolean | undefined;
  /** Content that belongs to this choice (for example a follow-up selector), shown indented beneath it while it is selected. */
  details?: ReactNode;
  /** Option cards only: a secondary line under the label that explains the choice. */
  description?: ReactNode;
  /** Option cards only: a decorative icon beside the label. */
  icon?: LucideIcon | undefined;
}

export interface RadioGroupProps {
  legend: string;
  value: string | undefined;
  onValueChange: (value: string) => void;
  options: RadioGroupOption[];
  helpText?: string | undefined;
  error?: string | undefined;
  required?: boolean | undefined;
  /** Shared name of the native radios; generated when omitted. */
  name?: string | undefined;
  /**
   * `list` (default): radio buttons in a column. `cards`: each choice is a selectable option card (a bordered card with an icon, the
   * label, a description and a check mark when selected) for a consequential choice among two or three options. Both keep native radio
   * inputs, so arrow keys, the group name and the checked state are announced the same way.
   */
  appearance?: "list" | "cards" | undefined;
}

/**
 * A single choice among a few visible options: native radio inputs (arrow-key navigation, forced-colors support) inside a
 * fieldset whose legend names the group, styled like the other choice controls (Checkbox) and the field standard.
 */
export function RadioGroup({ legend, value, onValueChange, options, helpText, error, required, name, appearance = "list" }: RadioGroupProps) {
  const id = useId();
  const groupName = name ?? `${id}-radio`;
  const helpId = `${id}-help`;
  const errorId = `${id}-error`;
  const describedBy = [helpText ? helpId : null, error ? errorId : null].filter(Boolean).join(" ") || undefined;
  return (
    <fieldset className="flex min-w-0 flex-col gap-1" aria-describedby={describedBy} aria-invalid={error ? true : undefined}>
      <legend className={`mb-1 ${legendClass}`}>
        {legend}
        {required ? <RequiredMarker /> : null}
      </legend>
      {appearance === "cards" ? (
        <OptionCards groupName={groupName} id={id} value={value} onValueChange={onValueChange} options={options} required={required} />
      ) : null}
      {appearance === "cards" ? null : options.map((option) => {
        const optionId = `${id}-${option.value}`;
        return (
          <div key={option.value} className="flex flex-col gap-2">
            <div className="flex min-h-control items-start gap-3 py-2.5">
              <input
                type="radio"
                id={optionId}
                name={groupName}
                value={option.value}
                checked={value === option.value}
                disabled={option.disabled}
                required={required}
                onChange={() => onValueChange(option.value)}
                className="h-5 w-5 shrink-0 accent-primary disabled:cursor-not-allowed"
              />
              <label htmlFor={optionId} className={`text-label font-medium ${option.disabled ? "text-muted" : "text-body"}`}>
                {option.label}
              </label>
            </div>
            {option.details && value === option.value ? <div className="pl-8">{option.details}</div> : null}
          </div>
        );
      })}
      {helpText ? (
        <p id={helpId} className={helpTextClass}>
          {helpText}
        </p>
      ) : null}
      {error ? (
        <p id={errorId} role="alert" className={errorTextClass}>
          {error}
        </p>
      ) : null}
    </fieldset>
  );
}

/**
 * The option-card look of {@link RadioGroup}: the native radio is transparent and stretched over its card-sized label, so the whole card is
 * the hit area of the radio itself (pointer, voice control and automation all reach the input where it is drawn) and the card shows the
 * focus ring (`has-[:focus-visible]`). The selected card has the primary border and a check mark, so the
 * state never depends on colour alone (and survives forced colours, where the icon keeps its shape). Details of the selected choice follow
 * the cards, full width.
 */
function OptionCards({ groupName, id, value, onValueChange, options, required }: { groupName: string; id: string; value: string | undefined; onValueChange: (value: string) => void; options: RadioGroupOption[]; required?: boolean | undefined }) {
  const selected = options.find((option) => option.value === value);
  return (
    <>
      <div className="grid gap-3 sm:grid-cols-2">
        {options.map((option) => {
          const optionId = `${id}-${option.value}`;
          const checked = value === option.value;
          const Glyph = option.icon;
          const Mark = checked ? CircleCheck : Circle;
          return (
            <label
              key={option.value}
              htmlFor={optionId}
              className={`relative flex min-w-0 cursor-pointer items-start gap-3 rounded-control border-2 p-4 has-[:focus-visible]:outline-3 has-[:focus-visible]:outline-offset-2 has-[:focus-visible]:outline-focus has-[:disabled]:cursor-not-allowed has-[:disabled]:opacity-60 ${checked ? "border-primary bg-page" : "border-input bg-surface hover:bg-page"}`}
            >
              {/* The card's title names the radio and its description describes it, so the name stays short (screen readers read both). */}
              <input type="radio" id={optionId} name={groupName} value={option.value} checked={checked} disabled={option.disabled} required={required} aria-labelledby={`${optionId}-title`} aria-describedby={option.description ? `${optionId}-description` : undefined} onChange={() => onValueChange(option.value)} className="absolute inset-0 m-0 h-full w-full cursor-pointer appearance-none rounded-control opacity-0 disabled:cursor-not-allowed" />
              {Glyph ? <Glyph aria-hidden="true" focusable="false" strokeWidth={1.75} className="mt-0.5 h-5 w-5 shrink-0" /> : null}
              <span className="flex min-w-0 flex-1 flex-col gap-1">
                <span id={`${optionId}-title`} className="text-label font-semibold text-body">
                  {option.label}
                </span>
                {option.description ? (
                  <span id={`${optionId}-description`} className="text-sm text-muted">
                    {option.description}
                  </span>
                ) : null}
              </span>
              <Mark aria-hidden="true" focusable="false" strokeWidth={checked ? 2.25 : 1.5} className={`h-5 w-5 shrink-0 ${checked ? "text-body" : "text-muted"}`} />
            </label>
          );
        })}
      </div>
      {selected?.details ? <div className="mt-2">{selected.details}</div> : null}
    </>
  );
}
