import { createText } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The user-preferences feature's interface text (Phase C14 §3.1): `useText()` in components, `t` outside render. */
export const { t, useText, has, lookup } = createText({ en, fr });
