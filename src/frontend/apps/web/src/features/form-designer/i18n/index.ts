import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The `form-designer` web feature's interface text (Phase C14 §3.1): `useText()` in components, `t` outside render. */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type DesignerPageText = TextFunction<typeof en>;
export type DesignerPageTextKey = keyof typeof en & string;
