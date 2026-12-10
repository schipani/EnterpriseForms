import { TextInput } from "@enterpriseforms/ui";
import { DOCUMENT_PIN_MAXIMUM_LENGTH } from "../api/documentPinApi";
import { digitsOnly } from "../model/documentSecurity";

/**
 * BL-DOCSEC-01 DS-2b: the one masked PIN entry of the documents feature (a shared TextInput): digits only, never autofilled or
 * spell-checked, never remembered by the browser. The value is held by the caller's dialog state only, and cleared by it.
 */
export function PinInput({ label, value, onValueChange, helpText, error, disabled }: { label: string; value: string; onValueChange: (next: string) => void; helpText?: string | undefined; error?: string | undefined; disabled?: boolean | undefined }) {
  return (
    <TextInput
      label={label}
      type="password"
      inputMode="numeric"
      autoComplete="off"
      autoCapitalize="off"
      autoCorrect="off"
      spellCheck={false}
      maxLength={DOCUMENT_PIN_MAXIMUM_LENGTH}
      required
      value={value}
      {...(disabled ? { disabled: true } : {})}
      onChange={(event) => onValueChange(digitsOnly(event.target.value))}
      {...(helpText ? { helpText } : {})}
      {...(error ? { error } : {})}
    />
  );
}
