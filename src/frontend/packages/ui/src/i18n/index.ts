import { createText, type TextFunction } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** Interface text of the shared catalogue controls (Phase C14b): `useText()` in components, `t` in pure helpers. */
export const { t, useText, textIn, has } = createText({ en, fr });

export type CatalogueUiText = TextFunction<typeof en>;
