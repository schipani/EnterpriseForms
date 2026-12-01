import { createText } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The exports feature's interface text (Phase C14 §3.1): `useText()` in components, `t`/`lookup` in helpers (read at call time). */
export const { t, useText, textIn, has, lookup } = createText({ en, fr });

/** The text function of the rendered language (a `useText()` result), for helpers called during render. */
export type ExportsText = ReturnType<typeof useText>;
