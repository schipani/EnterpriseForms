import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The form designer package's text (Phase C14 §3.1): `useText()` in components, `t` in pure helpers. */
export const { t, useText, textIn, has } = createText({ en, fr });

export type DesignerText = TextFunction<typeof en>;
export type DesignerTextKey = keyof typeof en & string;
