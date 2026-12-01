import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The form renderer package's interface text (Phase C14 §3.1): `useText()` in components, `t` in pure helpers. */
export const { t, useText, textIn, has } = createText({ en, fr });

export type RendererText = TextFunction<typeof en>;
