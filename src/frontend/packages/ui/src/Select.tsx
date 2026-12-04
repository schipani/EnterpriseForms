import { langAttributes, uiText, useRenderedLanguage } from "@enterpriseforms/i18n";
import * as RadixSelect from "@radix-ui/react-select";
import type { ReactNode } from "react";
import { FieldShell } from "./Field";

export interface SelectOption {
  value: string;
  label: ReactNode;
  /** Plain text of a node `label`, for typeahead and filtering (C14: labels may carry marked language fragments). */
  textValue?: string | undefined;
  /** Language and direction of the label when it is not in the interface language (e.g. a language's native name, AC-C14-26). */
  lang?: string | undefined;
  dir?: "ltr" | "rtl" | undefined;
  disabled?: boolean | undefined;
  /** Extra content after the label in the open list only (for example a presence indicator); the closed control shows the plain label. */
  trailing?: ReactNode;
}

export interface SelectProps {
  label: ReactNode;
  value: string | undefined;
  onValueChange: (value: string) => void;
  options: SelectOption[];
  placeholder?: string | undefined;
  helpText?: ReactNode | undefined;
  note?: ReactNode | undefined;
  error?: ReactNode | undefined;
  required?: boolean | undefined;
  disabled?: boolean | undefined;
  name?: string | undefined;
  /** Buttons that belong to this control, in the same row (see FieldShell). */
  actions?: ReactNode;
  /** Id of the trigger (the labelled control); generated when omitted. */
  id?: string | undefined;
  /** Called when the list opens or closes (for example to mark a required choice as visited once the list is closed). */
  onOpenChange?: ((open: boolean) => void) | undefined;
  className?: string | undefined;
}

/** Radix Select: keyboard typeahead, roving focus, portal-safe; the trigger is the labelled control. */
export function Select({ label, value, onValueChange, options, placeholder, helpText, note, error, required, disabled, name, actions, id, onOpenChange, className }: SelectProps) {
  const t = uiText.useText();
  const language = useRenderedLanguage();
  // The closed control shows the selected label in that option's own language and direction (a native language name, AC-C14-26).
  const selected = value === undefined ? undefined : options.find((option) => option.value === value);
  return (
    <FieldShell id={id} label={label} helpText={helpText} note={note} error={error} required={required} actions={actions} className={className}>
      {({ inputId, describedBy, invalid }) => (
        <RadixSelect.Root value={value ?? ""} onValueChange={onValueChange} {...(onOpenChange !== undefined ? { onOpenChange } : {})} {...(disabled !== undefined ? { disabled } : {})} {...(name !== undefined ? { name } : {})} {...(required !== undefined ? { required } : {})}>
          <RadixSelect.Trigger
            id={inputId}
            aria-describedby={describedBy}
            aria-invalid={invalid || undefined}
            className="flex min-h-control w-full items-center justify-between gap-2 rounded-control border border-input bg-surface px-3 py-2 text-start text-control text-body data-[placeholder]:text-muted disabled:cursor-not-allowed disabled:bg-page disabled:text-muted aria-[invalid=true]:border-danger"
          >
            {/* The placeholder is interface text: it carries the interface language (C14 M1), also inside a form in another language. */}
            <RadixSelect.Value {...(selected?.lang ? { lang: selected.lang } : {})} {...(selected?.dir ? { dir: selected.dir } : {})} placeholder={<span {...langAttributes(language)}>{placeholder ?? t("ui.select.placeholder")}</span>} />
            <RadixSelect.Icon aria-hidden="true">
              <svg viewBox="0 0 16 16" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="2">
                <path d="M4 6l4 4 4-4" />
              </svg>
            </RadixSelect.Icon>
          </RadixSelect.Trigger>
          <RadixSelect.Portal>
            <RadixSelect.Content position="popper" sideOffset={4} className="z-50 max-h-96 min-w-[var(--radix-select-trigger-width)] overflow-auto rounded-control border border-input bg-surface p-1 shadow-lg">
              <RadixSelect.Viewport>
                {options.map((option) => (
                  <RadixSelect.Item key={option.value} value={option.value} {...(option.disabled !== undefined ? { disabled: option.disabled } : {})} {...(option.textValue !== undefined ? { textValue: option.textValue } : {})} {...(option.lang ? { lang: option.lang } : {})} {...(option.dir ? { dir: option.dir } : {})} className="flex min-h-10 cursor-default select-none items-center rounded-control px-3 py-2 text-control text-body outline-none data-[disabled]:opacity-50 data-[highlighted]:bg-primary data-[highlighted]:text-primary-foreground">
                    <RadixSelect.ItemText {...(option.lang ? { lang: option.lang } : {})} {...(option.dir ? { dir: option.dir } : {})}>
                      {option.label}
                    </RadixSelect.ItemText>
                    {option.trailing ? <span className="ms-3">{option.trailing}</span> : null}
                    <RadixSelect.ItemIndicator className="ms-auto ps-2" aria-hidden="true">
                      <svg viewBox="0 0 16 16" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="3">
                        <path d="M3 8.5l3.2 3L13 4.5" />
                      </svg>
                    </RadixSelect.ItemIndicator>
                  </RadixSelect.Item>
                ))}
              </RadixSelect.Viewport>
            </RadixSelect.Content>
          </RadixSelect.Portal>
        </RadixSelect.Root>
      )}
    </FieldShell>
  );
}
