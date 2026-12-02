import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The identity feature's interface text (Phase C14 §3.1): `useText()` in components, `t` in helpers outside render. */
export const { t, useText, has, lookup } = createText({ en, fr });

export type IdentityText = TextFunction<typeof en>;
export type IdentityTextKey = keyof typeof en & string;
