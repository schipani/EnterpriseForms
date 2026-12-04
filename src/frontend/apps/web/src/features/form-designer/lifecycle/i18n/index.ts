import { createText } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** Phase C16: the form lifecycle text (`useText()` in components). */
export const { t, useText } = createText({ en, fr });
