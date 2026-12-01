import type { PluralForms } from "@enterpriseforms/i18n";
import type { en } from "./en";

export type ValidationMessageKey = keyof typeof en;

/** A validation message in one form language: a string, or plural forms of that language (`one`/`other` required). */
export type ValidationMessage = string | PluralForms;

/** One language's validation catalog: exactly the source keys (a missing or extra key is a type error). */
export type ValidationTranslation = { readonly [K in ValidationMessageKey]: ValidationMessage };
