/**
 * Catalog types (Phase C14 §3.1). A catalog is a flat `key → message` map. A message is either a string with named `{param}`
 * placeholders or a plural form object (`one` and `other` required; `zero`/`two`/`few`/`many` optional) selected by
 * `Intl.PluralRules` from the `count` parameter. This shape converts mechanically to FormatJS / i18next messages if a later
 * phase adopts a library: `{name}` is already their placeholder syntax and a plural object becomes `{count, plural, …}`.
 *
 * `en` is the source catalog and must be declared `as const satisfies Catalog`, so message literals carry their placeholder
 * names into the types. A `fr` catalog is declared `as const satisfies Translation<typeof en>`: a missing or extra key, or a
 * plural/string mismatch, is a compile error; `createText` additionally rejects a different placeholder set at compile time.
 */

export type PluralCategory = "zero" | "one" | "two" | "few" | "many" | "other";

export type PluralForms = {
  readonly one: string;
  readonly other: string;
  readonly zero?: string;
  readonly two?: string;
  readonly few?: string;
  readonly many?: string;
};

export type Message = string | PluralForms;

export type Catalog = { readonly [key: string]: Message };

/** A translation of the source catalog `E`: exactly its keys, a string where `E` has a string and plural forms where `E` has them. */
export type Translation<E extends Catalog> = { readonly [K in keyof E]: E[K] extends string ? string : PluralForms };

/** Placeholder names in a message literal (`"Row {row} of {total}"` → `"row" | "total"`). */
export type Placeholders<S extends string> = S extends `${string}{${infer Name}}${infer Rest}` ? Name | Placeholders<Rest> : never;

/** Every placeholder of a message; a plural message always has `count`. */
export type MessagePlaceholders<M> = M extends string
  ? Placeholders<M>
  : M extends PluralForms
    ? Placeholders<Extract<M[keyof M], string>> | "count"
    : never;

/** A safe parameter value: inserted as text, never as HTML. Dates and other numbers are formatted by the caller. */
export type ParamValue = string | number;

export type MessageParams<M> = M extends string
  ? { readonly [P in Placeholders<M>]: ParamValue }
  : { readonly count: number } & { readonly [P in Exclude<MessagePlaceholders<M>, "count">]: ParamValue };

/** The rest-argument tuple of `t(key, …)`: nothing for a message without placeholders, otherwise the typed parameters. */
export type ParamArgs<M> = [MessagePlaceholders<M>] extends [never] ? [] : [params: MessageParams<M>];

/** Keys of `E` whose translation in `F` uses a different placeholder set (never when every key matches). */
export type ParameterMismatch<E extends Catalog, F extends Translation<E>> = {
  [K in keyof E]: [MessagePlaceholders<E[K]>] extends [MessagePlaceholders<F[K]>]
    ? [MessagePlaceholders<F[K]>] extends [MessagePlaceholders<E[K]>]
      ? never
      : K
    : K;
}[keyof E];

/** Compile-time guard used by `createText`: resolves to `unknown` when the parameter sets match, else to an impossible property naming the keys. */
export type ParameterParity<E extends Catalog, F extends Translation<E>> = [ParameterMismatch<E, F>] extends [never]
  ? unknown
  : { readonly "French translation uses different parameters for these keys": ParameterMismatch<E, F> };

/** The catalogs of one owner (a feature, a package, the Console or the shared catalogs). */
export type CatalogSet<E extends Catalog, F extends Translation<E>> = { readonly en: E; readonly fr: F };
