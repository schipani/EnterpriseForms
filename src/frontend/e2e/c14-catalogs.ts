import { readdirSync, readFileSync, statSync } from "node:fs";
import { basename, dirname, join, relative } from "node:path";
import { fileURLToPath } from "node:url";

/**
 * Phase C14 browser tests: the interface-text catalogs, read from the repository source at run time.
 *
 * The specs never hard-code French text. They take it from the same `en`/`fr` catalogs the application renders
 * (`apps/web/src/**\/i18n/{en,fr}.ts`, `apps/platform-console/src/i18n`, `packages/*\/src/**\/i18n` and the shared catalogs in
 * `packages/i18n/src/catalogs/*`), so a wording change in a catalog never breaks a spec, and a page that still shows an English
 * catalog text where the French one exists is reported. The catalogs are plain object literals of string or plural-form values
 * (Phase C14 catalog pattern), parsed here without evaluating them. `c14-catalogs.unit.test.ts` proves the parser against the
 * statically imported shared and Console catalogs.
 */

export type Message = string | Readonly<Record<string, string>>;
export type InterfaceLanguage = "en" | "fr";

const FRONTEND_ROOT = join(dirname(fileURLToPath(import.meta.url)), "..");

/** Parses the object literal assigned to `export const <exportName>` (keys quoted or bare; values strings or `{ one, other, … }`). */
export function parseCatalogSource(source: string, exportName: string, resolveSpread?: (identifier: string) => Map<string, Message>): Map<string, Message> {
  const declaration = declarationOf(source, exportName).exec(source);
  if (!declaration) {
    throw new Error(`no "const ${exportName} = {" in catalog source`);
  }
  const scanner = new Scanner(source, declaration.index + declaration[0].length);
  const entries = new Map<string, Message>();
  for (;;) {
    scanner.skipTrivia();
    if (scanner.peek() === "}") {
      return entries;
    }
    if (scanner.peekSpread()) {
      // `...areaCatalog`: an object of the same source, or one the resolver finds (catalogs split by area into sibling files).
      const identifier = scanner.readSpread();
      const spread = declarationOf(source, identifier).test(source) ? parseCatalogSource(source, identifier, resolveSpread) : resolveSpread?.(identifier);
      if (!spread) {
        throw new Error(`catalog parse: cannot resolve the spread "...${identifier}"`);
      }
      for (const [key, message] of spread) {
        entries.set(key, message);
      }
      scanner.skipTrivia();
      if (scanner.peek() === ",") {
        scanner.expect(",");
      }
      continue;
    }
    const key = scanner.readKey();
    scanner.skipTrivia();
    scanner.expect(":");
    scanner.skipTrivia();
    if (scanner.peek() === "{") {
      scanner.expect("{");
      const forms: Record<string, string> = {};
      for (;;) {
        scanner.skipTrivia();
        if (scanner.peek() === "}") {
          scanner.expect("}");
          break;
        }
        const category = scanner.readKey();
        scanner.skipTrivia();
        scanner.expect(":");
        scanner.skipTrivia();
        forms[category] = scanner.readString();
        scanner.skipTrivia();
        if (scanner.peek() === ",") {
          scanner.expect(",");
        }
      }
      entries.set(key, forms);
    } else {
      entries.set(key, scanner.readString());
    }
    scanner.skipTrivia();
    if (scanner.peek() === ",") {
      scanner.expect(",");
    }
  }
}

function declarationOf(source: string, name: string): RegExp {
  return new RegExp(`(?:export\\s+)?const\\s+${name}\\b[^=]*=\\s*\\{`);
}

/**
 * Parses `const <name> = { … }` of a catalog file, following spreads (`...designerEn`) to objects of the same file or to named
 * imports from relative files (`import { designerEn } from "./designer.en"`), recursively.
 */
export function parseCatalogFile(file: string, name: string, seen: ReadonlySet<string> = new Set()): Map<string, Message> {
  const marker = `${file}#${name}`;
  if (seen.has(marker)) {
    throw new Error(`catalog parse: circular spread ${marker}`);
  }
  const visited = new Set([...seen, marker]);
  const source = readFileSync(file, "utf8");
  return parseCatalogSource(source, name, (identifier) => {
    for (const match of source.matchAll(/import\s*(?:type\s*)?\{([^}]*)\}\s*from\s*["'](\.{1,2}\/[^"']+)["']/g)) {
      for (const part of (match[1] ?? "").split(",")) {
        const [imported, local] = part.trim().split(/\s+as\s+/).map((value) => value.trim());
        if (imported && (local ?? imported) === identifier) {
          const specifier = match[2] ?? "";
          return parseCatalogFile(join(dirname(file), specifier.endsWith(".ts") ? specifier : `${specifier}.ts`), imported, visited);
        }
      }
    }
    throw new Error(`catalog parse: "...${identifier}" in ${file} is neither a local object nor a relative named import`);
  });
}

class Scanner {
  constructor(
    private readonly source: string,
    private position: number,
  ) {}

  peek(): string {
    return this.source[this.position] ?? "";
  }

  peekSpread(): boolean {
    return this.source.startsWith("...", this.position);
  }

  readSpread(): string {
    this.position += 3;
    this.skipTrivia();
    return this.readKey();
  }

  expect(character: string): void {
    if (this.peek() !== character) {
      throw new Error(`catalog parse: expected "${character}" at ${this.position}, found ${JSON.stringify(this.source.slice(this.position, this.position + 30))}`);
    }
    this.position++;
  }

  skipTrivia(): void {
    for (;;) {
      const rest = this.source.slice(this.position);
      const space = /^\s+/.exec(rest);
      if (space) {
        this.position += space[0].length;
        continue;
      }
      if (rest.startsWith("//")) {
        const end = this.source.indexOf("\n", this.position);
        this.position = end < 0 ? this.source.length : end + 1;
        continue;
      }
      if (rest.startsWith("/*")) {
        const end = this.source.indexOf("*/", this.position + 2);
        this.position = end < 0 ? this.source.length : end + 2;
        continue;
      }
      return;
    }
  }

  readKey(): string {
    const quote = this.peek();
    if (quote === '"' || quote === "'") {
      return this.readString();
    }
    const identifier = /^[A-Za-z_$][\w$]*/.exec(this.source.slice(this.position));
    if (!identifier) {
      throw new Error(`catalog parse: no key at ${this.position}: ${JSON.stringify(this.source.slice(this.position, this.position + 30))}`);
    }
    this.position += identifier[0].length;
    return identifier[0];
  }

  readString(): string {
    const quote = this.peek();
    if (quote !== '"' && quote !== "'" && quote !== "`") {
      throw new Error(`catalog parse: expected a string at ${this.position}: ${JSON.stringify(this.source.slice(this.position, this.position + 30))}`);
    }
    this.position++;
    let value = "";
    for (;;) {
      const character = this.source[this.position];
      if (character === undefined) {
        throw new Error("catalog parse: unterminated string");
      }
      this.position++;
      if (character === quote) {
        return value;
      }
      if (quote === "`" && character === "$" && this.peek() === "{") {
        throw new Error("catalog parse: template literals with expressions are not catalog messages");
      }
      if (character !== "\\") {
        value += character;
        continue;
      }
      const escaped = this.source[this.position++] ?? "";
      switch (escaped) {
        case "n":
          value += "\n";
          break;
        case "t":
          value += "\t";
          break;
        case "r":
          value += "\r";
          break;
        case "0":
          value += "\0";
          break;
        case "x": {
          value += String.fromCharCode(parseInt(this.source.slice(this.position, this.position + 2), 16));
          this.position += 2;
          break;
        }
        case "u": {
          if (this.peek() === "{") {
            const end = this.source.indexOf("}", this.position);
            value += String.fromCodePoint(parseInt(this.source.slice(this.position + 1, end), 16));
            this.position = end + 1;
          } else {
            value += String.fromCharCode(parseInt(this.source.slice(this.position, this.position + 4), 16));
            this.position += 4;
          }
          break;
        }
        case "\n":
          break; // line continuation
        default:
          value += escaped;
      }
    }
  }
}

function walk(directory: string, visit: (file: string) => void): void {
  let names: string[];
  try {
    names = readdirSync(directory);
  } catch {
    return;
  }
  for (const name of names) {
    if (name === "node_modules" || name === "dist" || name === "generated" || name.startsWith(".")) {
      continue;
    }
    const path = join(directory, name);
    if (statSync(path).isDirectory()) {
      walk(path, visit);
    } else {
      visit(path);
    }
  }
}

/** Every interface catalog pair (`en.ts` beside `fr.ts` in an `i18n` folder or under `packages/i18n/src/catalogs`). */
export function interfaceCatalogFiles(root: string = FRONTEND_ROOT): Array<{ en: string; fr: string }> {
  const pairs: Array<{ en: string; fr: string }> = [];
  for (const base of [join(root, "apps"), join(root, "packages")]) {
    walk(base, (file) => {
      if (basename(file) !== "en.ts") {
        return;
      }
      const folder = dirname(file);
      const inCatalogFolder = basename(folder) === "i18n" || relative(root, folder).split(/[\\/]/).includes("catalogs");
      if (!inCatalogFolder || /[\\/]src[\\/]/.test(file) === false) {
        return;
      }
      const fr = join(folder, "fr.ts");
      try {
        statSync(fr);
      } catch {
        return;
      }
      pairs.push({ en: file, fr });
    });
  }
  return pairs.sort((a, b) => a.en.localeCompare(b.en));
}

type Catalogs = { en: Map<string, Message>; fr: Map<string, Message>; files: string[] };
let cached: Catalogs | null = null;

/** All interface catalogs of the web app, the Console and the packages, merged (keys are globally unique by feature prefix). */
export function interfaceCatalogs(): Catalogs {
  if (cached) {
    return cached;
  }
  const en = new Map<string, Message>();
  const fr = new Map<string, Message>();
  const files: string[] = [];
  for (const pair of interfaceCatalogFiles()) {
    files.push(relative(FRONTEND_ROOT, pair.en));
    for (const [key, message] of parseCatalogFile(pair.en, "en")) {
      if (!en.has(key)) {
        en.set(key, message);
      }
    }
    for (const [key, message] of parseCatalogFile(pair.fr, "fr")) {
      if (!fr.has(key)) {
        fr.set(key, message);
      }
    }
  }
  cached = { en, fr, files };
  return cached;
}

export type Params = Readonly<Record<string, string | number>>;

/** `{name}` placeholders replaced as text; a plural message picks its form by `count` (French `many` → `other`). */
export function fill(message: Message, params: Params = {}, language: string = "en"): string {
  let template: string;
  if (typeof message === "string") {
    template = message;
  } else {
    const count = Number(params["count"] ?? 0);
    let category = new Intl.PluralRules(language).select(count) as string;
    if (category === "many") {
      category = "other";
    }
    template = message[category] ?? message["other"] ?? Object.values(message)[0] ?? "";
  }
  return template.replace(/\{(\w+)\}/g, (whole, name: string) => (name in params ? String(params[name]) : whole));
}

/** The message of `key` in `language`, filled. Throws (naming the key) when the catalogs do not have it. */
export function text(language: InterfaceLanguage, key: string, params: Params = {}): string {
  const message = interfaceCatalogs()[language].get(key);
  if (message === undefined) {
    throw new Error(`C14 e2e: no "${language}" catalog message "${key}" (looked in ${interfaceCatalogs().files.length} catalogs)`);
  }
  return fill(message, params, language);
}

export function hasMessage(language: InterfaceLanguage, key: string): boolean {
  return interfaceCatalogs()[language].has(key);
}

const escapeRegExp = (value: string) => value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

/** A message as an anchored regular expression; placeholders not given in `params` match any text. */
export function messagePattern(language: InterfaceLanguage, key: string, params: Params = {}, options: { anchored?: boolean } = {}): RegExp {
  const message = interfaceCatalogs()[language].get(key);
  if (message === undefined) {
    throw new Error(`C14 e2e: no "${language}" catalog message "${key}"`);
  }
  const templates = typeof message === "string" ? [message] : Object.values(message);
  const alternatives = templates.map((template) =>
    template
      .split(/(\{\w+\})/)
      .map((part) => {
        const name = /^\{(\w+)\}$/.exec(part)?.[1];
        if (name === undefined) {
          return escapeRegExp(part);
        }
        return name in params ? escapeRegExp(String(params[name])) : ".+?";
      })
      .join(""),
  );
  const body = `(?:${alternatives.join("|")})`;
  return new RegExp(options.anchored === false ? body : `^${body}$`);
}

function stringValues(message: Message): string[] {
  return typeof message === "string" ? [message] : Object.values(message);
}

/**
 * The French text(s) of every catalog entry whose English text is exactly `english` (a literal, parameter-free message), as an
 * anchored pattern. Lets a spec keep the English wording the existing English specs use while selecting the French control.
 * Throws when no catalog has that English text.
 */
export function frenchFor(english: string, options: { anchored?: boolean } = {}): RegExp {
  const { en, fr } = interfaceCatalogs();
  const french = new Set<string>();
  for (const [key, message] of en) {
    if (typeof message === "string" && message === english) {
      const translated = fr.get(key);
      if (typeof translated === "string") {
        french.add(translated);
      }
    }
  }
  if (french.size === 0) {
    throw new Error(`C14 e2e: no catalog entry has the English text "${english}"`);
  }
  const body = `(?:${[...french].map(escapeRegExp).join("|")})`;
  return new RegExp(options.anchored === false ? body : `^${body}$`);
}

/**
 * The French pattern(s) of every catalog entry whose English template matches `englishTemplate` (tested against the raw template,
 * placeholders included, e.g. /^Edit name of \{\w+\}$/); placeholders match any text unless given.
 */
export function frenchForTemplate(englishTemplate: RegExp, params: Params = {}): RegExp {
  const { en } = interfaceCatalogs();
  const alternatives: string[] = [];
  for (const [key, message] of en) {
    if (stringValues(message).some((value) => englishTemplate.test(value)) && hasMessage("fr", key)) {
      alternatives.push(messagePattern("fr", key, params, { anchored: false }).source);
    }
  }
  if (alternatives.length === 0) {
    throw new Error(`C14 e2e: no catalog entry has an English template matching ${englishTemplate}`);
  }
  return new RegExp(`^(?:${[...new Set(alternatives)].join("|")})$`);
}

const onlyTexts: Partial<Record<InterfaceLanguage, ReadonlySet<string>>> = {};

/**
 * Catalog texts of `language` that must not appear in a page of the OTHER interface language: literal (parameter-free) messages whose
 * other-language text differs and that are not themselves a text of the other language elsewhere, with at least one letter and three
 * characters.
 */
function textsOnlyIn(language: InterfaceLanguage): ReadonlySet<string> {
  const cached = onlyTexts[language];
  if (cached) {
    return cached;
  }
  const catalogs = interfaceCatalogs();
  const own = catalogs[language];
  const other = catalogs[language === "en" ? "fr" : "en"];
  const otherValues = new Set<string>();
  for (const message of other.values()) {
    for (const value of stringValues(message)) {
      otherValues.add(normalizeSpace(value));
    }
  }
  const result = new Set<string>();
  for (const [key, message] of own) {
    const counterpart = other.get(key);
    if (counterpart === undefined) {
      continue;
    }
    const ownValues = stringValues(message);
    const counterpartValues = stringValues(counterpart);
    ownValues.forEach((value, index) => {
      const shown = normalizeSpace(value);
      if (shown.includes("{") || shown.length < 3 || !/\p{L}/u.test(shown)) {
        return;
      }
      if (normalizeSpace(counterpartValues[index] ?? "") === shown || otherValues.has(shown)) {
        return;
      }
      result.add(shown);
    });
  }
  onlyTexts[language] = result;
  return result;
}

/** English catalog texts that must not appear in a French page (see `textsOnlyIn`). */
export function englishOnlyTexts(): ReadonlySet<string> {
  return textsOnlyIn("en");
}

/** French catalog texts that must not appear in an English page (AC-C14-15 English matrix; the mirror of `englishOnlyTexts`). */
export function frenchOnlyTexts(): ReadonlySet<string> {
  return textsOnlyIn("fr");
}

export function normalizeSpace(value: string): string {
  return value.replace(/[\s  ]+/g, " ").trim();
}

/** The form renderer's ten-language validation catalog (`packages/form-renderer/src/validationCatalog/<code>.ts`). */
export function validationMessage(languageCode: string, kind: string, params: Params = {}): string {
  const exportName = languageCode.replace("-", "");
  const file = join(FRONTEND_ROOT, "packages", "form-renderer", "src", "validationCatalog", `${languageCode}.ts`);
  const source = readFileSync(file, "utf8").replace(new RegExp(`export\\s+const\\s+(?:"${languageCode}"|${exportName})\\b`), "export const catalogExport");
  const message = parseCatalogSource(source, "catalogExport").get(kind);
  if (message === undefined) {
    throw new Error(`C14 e2e: no validation message "${kind}" in ${file}`);
  }
  return fill(message, params, languageCode);
}
