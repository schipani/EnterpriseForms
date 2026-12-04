import { createText } from "@enterpriseforms/i18n";
import { en } from "./en";
import { fr } from "./fr";

/** The organization-offboarding feature's interface text: `useText()` in components, `lookup` for keys built from server codes. */
export const { t, useText, has, lookup } = createText({ en, fr });
