import { createText, type ParamArgs, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The search feature's interface text (Phase C14 §3.1): `useText()` in components, `t` in pure helpers (reads the current language). */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type SearchText = TextFunction<typeof en>;
export type SearchTextKey = keyof typeof en & string;
/** Keys of messages without parameters (usable in tables of codes → text). */
export type SearchPlainKey = { [K in SearchTextKey]: ParamArgs<(typeof en)[K]> extends [] ? K : never }[SearchTextKey];
