import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The sharing feature's interface text (Phase C14 §3.1): `useText()` in components, `t` in helpers outside render. */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type SharingText = TextFunction<typeof en>;

/** Text for a server code with a catalog entry under `prefix` (roles, states, reason codes); the code itself when the catalog has none. */
export function codeText(prefix: string, code: string | null | undefined): string {
  if (!code) {
    return "";
  }
  return lookup(`${prefix}.${code}`) ?? code;
}
