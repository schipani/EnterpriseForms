import { createText } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** PG-036 and translation-aspect interface text (Phase C14 §3.1). */
export const { t, useText, has } = createText({ en, fr });
