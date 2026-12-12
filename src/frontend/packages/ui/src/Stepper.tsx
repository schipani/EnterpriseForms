import { Check } from "lucide-react";
import type { ReactNode } from "react";
import { useText } from "./i18n";

export interface StepperStep {
  key: string;
  label: ReactNode;
  description?: ReactNode | undefined;
}

export interface StepperProps {
  steps: StepperStep[];
  /** Zero-based index of the current step. */
  current: number;
  /** Accessible name of the `nav` landmark; default from the catalogue ("Progress"). */
  label?: string | undefined;
  /** When given, completed steps are buttons that return to that step; the current and future steps are never buttons. */
  onStepSelect?: ((index: number) => void) | undefined;
}

/**
 * Wizard progress (UX modernization P0, standard section 11): a named `nav` with an ordered list, `aria-current="step"` on the current
 * step, a check mark plus the word "completed" for finished steps (never colour alone), "Step n of m" for assistive technology. Stacks
 * vertically below `sm`, horizontal with connectors above. Completed steps become buttons only when `onStepSelect` is supplied.
 */
export function Stepper({ steps, current, label, onStepSelect }: StepperProps) {
  const t = useText();
  return (
    <nav aria-label={label ?? t("uiShared.stepper.label")}>
      <ol className="flex flex-col gap-3 sm:flex-row sm:items-start sm:gap-0">
        {steps.map((step, index) => {
          const completed = index < current;
          const isCurrent = index === current;
          const state = completed ? t("uiShared.stepper.completed") : isCurrent ? t("uiShared.stepper.current") : null;
          const marker = (
            <span
              aria-hidden="true"
              className={`flex h-7 w-7 shrink-0 items-center justify-center rounded-full border text-label font-semibold tabular-nums ${isCurrent ? "border-primary bg-primary text-primary-foreground" : completed ? "border-primary text-body" : "border-input text-muted"} forced-colors:border-[CanvasText]`}
            >
              {completed ? <Check focusable="false" strokeWidth={2.5} className="h-4 w-4" /> : index + 1}
            </span>
          );
          const text = (
            <span className="min-w-0">
              <span className={`block text-control ${isCurrent ? "font-semibold text-body" : completed ? "font-medium text-body" : "text-muted"}`}>
                {step.label}
                {state ? <span className="sr-only"> ({state})</span> : null}
              </span>
              <span className="sr-only">{t("uiShared.stepper.step", { number: index + 1, total: steps.length })}</span>
              {step.description ? <span className="block text-help text-muted">{step.description}</span> : null}
            </span>
          );
          return (
            <li key={step.key} aria-current={isCurrent ? "step" : undefined} className="flex min-w-0 flex-1 items-start gap-2 sm:pr-3">
              {completed && onStepSelect ? (
                <button type="button" onClick={() => onStepSelect(index)} className="flex min-w-0 items-start gap-2 rounded-control text-left hover:bg-hover">
                  {marker}
                  {text}
                </button>
              ) : (
                <>
                  {marker}
                  {text}
                </>
              )}
              {index < steps.length - 1 ? <span aria-hidden="true" className="mt-3.5 hidden h-px min-w-4 flex-1 bg-hairline sm:block" /> : null}
            </li>
          );
        })}
      </ol>
    </nav>
  );
}
