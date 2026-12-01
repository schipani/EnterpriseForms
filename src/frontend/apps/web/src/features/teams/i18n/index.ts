import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The teams feature's interface text (Phase C14 §3.1): `useText()` in components, `t` in helpers. */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type TeamsText = TextFunction<typeof en>;
