import { interpolate, languageDirection, type TextDirection } from "@enterpriseforms/i18n";
import { ar } from "./ar";
import { de } from "./de";
import { en } from "./en";
import { es } from "./es";
import { fr } from "./fr";
import { hi } from "./hi";
import { it } from "./it";
import { pt } from "./pt";
import { ru } from "./ru";
import type { ValidationMessage, ValidationMessageKey, ValidationTranslation } from "./types";
import { zhHans } from "./zh-Hans";

export type { ValidationMessage, ValidationMessageKey, ValidationTranslation } from "./types";

/**
 * The platform renderer validation-message catalog in all ten form languages (Phase C14 §3.4, §9.1 CF-C14-1; AC-C14-23). The
 * French is Claude-drafted Development/Test text, AI-reviewed with automated checks (C-233), not human-certified; the eight languages beyond
 * English and French are Claude-drafted Development/Test text whose human review before production stays with C19. Keys are identical in every language (parity test).
 */
export const VALIDATION_CATALOGS: Readonly<Record<string, ValidationTranslation>> = { en, fr, es, it, "zh-Hans": zhHans, de, pt, ar, hi, ru };

const pluralRules = new Map<string, Intl.PluralRules>();

function pluralCategoryIn(language: string, count: number): string {
  let rules = pluralRules.get(language);
  if (!rules) {
    rules = new Intl.PluralRules(language);
    pluralRules.set(language, rules);
  }
  return rules.select(count);
}

function select(message: ValidationMessage, language: string, count: number | undefined): string {
  if (typeof message === "string") {
    return message;
  }
  if (count === 0 && message.zero !== undefined) {
    return message.zero;
  }
  const category = pluralCategoryIn(language, count ?? 0) as keyof typeof message;
  return message[category] ?? message.other;
}

/** A built-in validation message: its text and the language (with direction) it is actually in. */
export interface ValidationText {
  text: string;
  lang: string;
  dir: TextDirection;
}

/**
 * The message `key` in `language` (a form display language), falling back by the §4F chain (the language, a base or regional
 * match, then English). Parameters are inserted as text; `count` (numeric) selects the plural form of the language shown and is
 * inserted as `countText` when given (the number as formatted for the viewer).
 */
export function validationText(language: string, key: ValidationMessageKey, params: Readonly<Record<string, string | number>> & { count?: number; countText?: string } = {}): ValidationText {
  const primary = (code: string) => (code.split("-")[0] ?? "").toLowerCase();
  const chain = [language, ...Object.keys(VALIDATION_CATALOGS).filter((code) => code !== language && primary(code) === primary(language)), "en"];
  const shown = chain.find((code) => VALIDATION_CATALOGS[code]?.[key] !== undefined) ?? "en";
  const message = VALIDATION_CATALOGS[shown]![key];
  const { count, countText, ...rest } = params;
  const values: Record<string, string | number> = { ...rest };
  if (count !== undefined) {
    values["count"] = countText ?? count;
  }
  return { text: interpolate(select(message, shown, count), values), lang: shown, dir: languageDirection(shown) };
}
