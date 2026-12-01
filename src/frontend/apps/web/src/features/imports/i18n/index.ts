import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The imports feature's interface text (Phase C14 §3.1): `useText()` in components, `t` in helpers called at render time. */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type ImportsText = TextFunction<typeof en>;
