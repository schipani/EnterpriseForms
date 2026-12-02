import { useMemo } from "react";
import type { Catalog, CatalogSet, Message, ParamArgs, ParameterParity, PluralCategory, PluralForms, Translation } from "./catalog";
import { SOURCE_INTERFACE_LANGUAGE, type InterfaceLanguage } from "./language";
import { formatCount, getRenderedLanguage, useRenderedLanguage } from "./source";

/** A text function bound to one language: typed keys, typed parameters. */
export type TextFunction<E extends Catalog> = <K extends keyof E & string>(key: K, ...params: ParamArgs<E[K]>) => string;

export type TextApi<E extends Catalog> = {
  /** Text in the interface language rendered right now (for code outside React render, e.g. a validation function). */
  readonly t: TextFunction<E>;
  /** React: the text function of the rendered interface language; the component re-renders when the language changes. */
  useText(): TextFunction<E>;
  /** The text function of an explicit interface language. */
  textIn(language: InterfaceLanguage): TextFunction<E>;
  /** Whether `key` exists in the source catalog (for server codes and other keys known only at run time). */
  has(key: string): key is keyof E & string;
  /**
   * Text for a key known only at run time (a server code), or `undefined` when the source catalog has no such key, so the
   * caller can show its own explicit fallback (never the key itself). Parameters are inserted as text.
   */
  lookup(key: string, params?: Readonly<Record<string, string | number>>, language?: InterfaceLanguage): string | undefined;
};

const PLACEHOLDER = /\{([A-Za-z_][A-Za-z0-9_]*)\}/g;

/** Inserts named parameters as text. A placeholder without a value stays visible as `{name}` (a programming error, never silent). */
export function interpolate(template: string, params?: Readonly<Record<string, string | number>>): string {
  if (!params) {
    return template;
  }
  return template.replace(PLACEHOLDER, (whole, name: string) => {
    const value = Object.prototype.hasOwnProperty.call(params, name) ? params[name] : undefined;
    return value === undefined ? whole : String(value);
  });
}

const pluralRulesCache = new Map<string, Intl.PluralRules>();

/** The CLDR plural category of `count` in `language`; French `many` (large round numbers) is rendered with `other` (§8). */
export function pluralCategory(language: InterfaceLanguage, count: number): PluralCategory {
  let rules = pluralRulesCache.get(language);
  if (!rules) {
    rules = new Intl.PluralRules(language);
    pluralRulesCache.set(language, rules);
  }
  const category = rules.select(count) as PluralCategory;
  return language === "fr" && category === "many" ? "other" : category;
}

function selectPlural(forms: PluralForms, language: InterfaceLanguage, count: number): string {
  if (count === 0 && forms.zero !== undefined) {
    return forms.zero;
  }
  const category = pluralCategory(language, count);
  return forms[category] ?? forms.other;
}

function render(message: Message, language: InterfaceLanguage, params: Readonly<Record<string, string | number>> | undefined): string {
  if (typeof message === "string") {
    return interpolate(message, params);
  }
  const raw = params?.["count"];
  const count = typeof raw === "number" ? raw : Number(raw);
  const template = selectPlural(message, language, Number.isFinite(count) ? count : 0);
  return interpolate(template, params ? { ...params, count: Number.isFinite(count) ? formatCount(count) : String(raw ?? "") } : params);
}

/**
 * Creates the text API of one catalog owner. Fallback is explicit (§3.6): the rendered language's message, else the `en`
 * source message. `fr` must have exactly the `en` keys (type error otherwise) and the same placeholders per key.
 *
 * ```ts
 * export const { t, useText } = createText({ en, fr });
 * ```
 */
export function createText<const E extends Catalog, const F extends Translation<E>>(catalogs: CatalogSet<E, F> & { readonly fr: ParameterParity<E, F> }): TextApi<E> {
  const tables: Record<InterfaceLanguage, Catalog> = { en: catalogs.en, fr: catalogs.fr as unknown as Catalog };
  const source = tables[SOURCE_INTERFACE_LANGUAGE];

  const messageFor = (language: InterfaceLanguage, key: string): Message | undefined => {
    const own = Object.prototype.hasOwnProperty.call(tables[language], key) ? tables[language][key] : undefined;
    if (own !== undefined) {
      return own;
    }
    return Object.prototype.hasOwnProperty.call(source, key) ? source[key] : undefined;
  };

  const lookup = (key: string, params?: Readonly<Record<string, string | number>>, language: InterfaceLanguage = getRenderedLanguage()): string | undefined => {
    const message = messageFor(language, key);
    return message === undefined ? undefined : render(message, language, params);
  };

  const cache = new Map<InterfaceLanguage, TextFunction<E>>();
  const textIn = (language: InterfaceLanguage): TextFunction<E> => {
    let fn = cache.get(language);
    if (!fn) {
      fn = ((key: string, ...rest: unknown[]) => {
        const params = rest[0] as Readonly<Record<string, string | number>> | undefined;
        // Typed keys always exist in `en`; the key itself is only returned if a caller bypassed the types.
        return lookup(key, params, language) ?? key;
      }) as TextFunction<E>;
      cache.set(language, fn);
    }
    return fn;
  };

  const t = ((key: string, ...rest: unknown[]) => (textIn(getRenderedLanguage()) as (k: string, ...r: unknown[]) => string)(key, ...rest)) as TextFunction<E>;

  return {
    t,
    useText() {
      const language = useRenderedLanguage();
      return useMemo(() => textIn(language), [language]);
    },
    textIn,
    has: (key: string): key is keyof E & string => Object.prototype.hasOwnProperty.call(source, key),
    lookup,
  };
}

/** One parity problem between a source catalog and its French translation. */
export type ParityProblem = { key: string; problem: "missing" | "extra" | "shape" | "parameters" | "empty" };

function placeholdersOf(message: Message): string[] {
  const texts = typeof message === "string" ? [message] : Object.values(message).filter((v): v is string => typeof v === "string");
  const names = new Set<string>(typeof message === "string" ? [] : ["count"]);
  for (const text of texts) {
    for (const match of text.matchAll(PLACEHOLDER)) {
      names.add(match[1]!);
    }
  }
  return [...names].sort();
}

/**
 * Run-time parity check (the source-scan test applies it to every catalog in the repository): same keys, same message shape,
 * same placeholder names, no empty message.
 */
export function catalogParityProblems(en: Catalog, fr: Catalog): ParityProblem[] {
  const problems: ParityProblem[] = [];
  for (const key of Object.keys(en)) {
    const source = en[key]!;
    if (!Object.prototype.hasOwnProperty.call(fr, key)) {
      problems.push({ key, problem: "missing" });
      continue;
    }
    const target = fr[key]!;
    if (typeof source !== typeof target) {
      problems.push({ key, problem: "shape" });
      continue;
    }
    const texts = typeof target === "string" ? [target] : [target.one, target.other];
    if (texts.some((text) => typeof text !== "string" || text.trim() === "")) {
      problems.push({ key, problem: "empty" });
      continue;
    }
    if (placeholdersOf(source).join(",") !== placeholdersOf(target).join(",")) {
      problems.push({ key, problem: "parameters" });
    }
  }
  for (const key of Object.keys(fr)) {
    if (!Object.prototype.hasOwnProperty.call(en, key)) {
      problems.push({ key, problem: "extra" });
    }
  }
  return problems;
}
