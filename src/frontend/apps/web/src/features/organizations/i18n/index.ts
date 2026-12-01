import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The organizations feature's interface text (Phase C14 §3.1): `useText()` in components, `t`/`lookup` outside render. */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

export type OrganizationsText = TextFunction<typeof en>;
export type OrganizationsTextKey = keyof typeof en & string;
