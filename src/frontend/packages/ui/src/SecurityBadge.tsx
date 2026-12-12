import { uiText } from "@enterpriseforms/i18n";
import type { ReactNode } from "react";
import { SecurityIcons } from "./securityIcons";
import { useFormatter } from "./useFormatter";

export type SecurityBadgeKind = "pin" | "encrypted" | "unlocked" | "protected" | "classification";

const iconFor = { pin: SecurityIcons.pin, encrypted: SecurityIcons.encrypted, unlocked: SecurityIcons.unlocked, protected: SecurityIcons.protectedDocument, classification: SecurityIcons.classification } as const;
const textKey = { pin: "ui.security.pin", encrypted: "ui.security.encrypted", unlocked: "ui.security.unlocked", protected: "ui.security.protected", classification: "ui.security.classification" } as const satisfies Record<SecurityBadgeKind, string>;

/**
 * Protection indicator in the security colour role: icon (decorative) plus text, so the state never relies on colour alone.
 * `unlocked` can show the time left as "until {time}" in the user's own time format.
 */
export function SecurityBadge({ kind, label, detail, expiresAt, size = "md" }: { kind: SecurityBadgeKind; label?: ReactNode; detail?: ReactNode; expiresAt?: Date; size?: "sm" | "md" }) {
  const t = uiText.useText();
  const formatter = useFormatter();
  const Icon = iconFor[kind];
  const until = kind === "unlocked" && expiresAt ? t("ui.security.until", { time: formatter.instant(expiresAt, "time") }) : undefined;
  const extra = detail ?? until;
  return (
    <span className={`inline-flex max-w-full items-center gap-1.5 rounded-control border border-security bg-security-bg px-2 py-0.5 font-medium text-security text-label ${size === "sm" ? "min-h-6" : "min-h-7"}`}>
      <Icon aria-hidden="true" focusable="false" strokeWidth={2} className="h-4 w-4 shrink-0" />
      <span className="min-w-0 break-words">{label ?? t(textKey[kind])}</span>
      {extra ? <span className="min-w-0 break-words font-normal">· {extra}</span> : null}
    </span>
  );
}
