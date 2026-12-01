import { createText } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/**
 * The Platform Console's interface text (Phase C14 §3.1). `useText()` in components (re-renders on a language change); `t` outside
 * render reads the language rendered right now; `lookup`/`has` for keys built from server codes (never show the key itself).
 */
export const { t, useText, has, lookup, textIn } = createText({ en, fr });

export type ConsoleTextKey = keyof typeof en;
