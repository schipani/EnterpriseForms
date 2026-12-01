import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The audit feature's interface text (Phase C14 §3.1): `useText()` in components, `t` in pure helpers, `lookup` for codes. */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type AuditText = TextFunction<typeof en>;
