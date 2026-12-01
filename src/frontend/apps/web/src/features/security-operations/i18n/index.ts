import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The security-operations feature's interface text (Phase C14 §3.1): `useText()` in components, `t`/`lookup` in model helpers. */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type SecurityOperationsText = TextFunction<typeof en>;
export type SecurityOperationsTextKey = keyof typeof en & string;
