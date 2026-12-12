import { KeyRound, LockKeyhole, LockKeyholeOpen, ShieldAlert, ShieldCheck, UserRoundCheck, type LucideIcon } from "lucide-react";

export type SecurityIconComponent = LucideIcon;

/**
 * The one icon per protection state (UX modernization P0). Add an entry here rather than importing a glyph at a call site; the
 * names `LockKeyhole`, `LockKeyholeOpen`, `ShieldCheck`, `KeyRound` and `UserRoundCheck` match what the Documents feature already uses.
 */
export const SecurityIcons = {
  pin: LockKeyhole,
  encrypted: ShieldCheck,
  unlocked: LockKeyholeOpen,
  protectedDocument: LockKeyhole,
  key: KeyRound,
  classification: ShieldAlert,
  person: UserRoundCheck,
} as const satisfies Record<string, SecurityIconComponent>;
