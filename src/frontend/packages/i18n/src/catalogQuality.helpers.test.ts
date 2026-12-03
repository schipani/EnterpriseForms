import { describe, expect, it } from "vitest";
import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import type { Catalog, Message } from "./catalog";

/**
 * Shared loader for the automated French-quality checks of the C-233 process (CANADIAN_LANGUAGE_STANDARD.md §9 steps 6, 7):
 * discovers every `en`/`fr` catalogue pair exactly like `catalogScan.test.ts` and adds the form-renderer validation catalogue
 * (English and French only; the eight other validation languages keep their C19 human review, outside C-233).
 */

const here = dirname(fileURLToPath(import.meta.url));
export const frontendRoot = resolve(here, "../../..");
export const i18nSourceDirectory = here;

function findCatalogDirectories(directory: string, found: string[] = []): string[] {
  for (const entry of readdirSync(directory)) {
    if (entry === "node_modules" || entry === "dist" || entry.startsWith(".")) continue;
    const path = join(directory, entry);
    if (!statSync(path).isDirectory()) continue;
    if (entry === "i18n" && existsSync(join(path, "en.ts"))) found.push(path);
    findCatalogDirectories(path, found);
  }
  return found;
}

function sharedCatalogDirectories(): string[] {
  const base = join(here, "catalogs");
  return readdirSync(base)
    .map((entry) => join(base, entry))
    .filter((path) => statSync(path).isDirectory() && existsSync(join(path, "en.ts")));
}

export type CataloguePair = { readonly name: string; readonly en: Catalog; readonly fr: Catalog };

export async function loadCataloguePairs(): Promise<CataloguePair[]> {
  const directories = [...findCatalogDirectories(join(frontendRoot, "apps")), ...findCatalogDirectories(join(frontendRoot, "packages")), ...sharedCatalogDirectories()].sort();
  const pairs: CataloguePair[] = [];
  for (const directory of directories) {
    const name = relative(frontendRoot, directory).replaceAll("\\", "/");
    const en = ((await import(pathToFileURL(join(directory, "en.ts")).href)) as { en: Catalog }).en;
    const fr = ((await import(pathToFileURL(join(directory, "fr.ts")).href)) as { fr: Catalog }).fr;
    pairs.push({ name, en, fr });
  }
  const validation = join(frontendRoot, "packages/form-renderer/src/validationCatalog");
  const en = ((await import(pathToFileURL(join(validation, "en.ts")).href)) as { en: Catalog }).en;
  const fr = ((await import(pathToFileURL(join(validation, "fr.ts")).href)) as { fr: Catalog }).fr;
  pairs.push({ name: "packages/form-renderer/src/validationCatalog", en, fr });
  return pairs;
}

export function textsOf(message: Message): string[] {
  return typeof message === "string" ? [message] : Object.values(message).filter((v): v is string => typeof v === "string");
}

/** The comparable form of a message text: placeholders and markup removed, whitespace (incl. non-breaking) collapsed, lower case. */
export function comparable(text: string): string {
  return text
    .replace(/\{[^}]*\}/g, " ")
    .replace(/<[^>]*>/g, " ")
    .replace(/[\s\u00a0\u202f]+/g, " ")
    .trim()
    .normalize("NFC")
    .toLowerCase();
}

export const hasLetters = (text: string): boolean => /\p{L}/u.test(text);

export type GlossaryAvoid = { readonly term: string; readonly english: string };

/** The unqualified terms of the glossary's "Avoid in French" column (a term carrying a parenthetical qualifier is context-dependent and not machine-checkable). */
export function glossaryFrenchAvoidTerms(): { readonly hard: GlossaryAvoid[]; readonly qualified: GlossaryAvoid[] } {
  const text = readFileSync(join(here, "../GLOSSARY.md"), "utf8");
  const hard: GlossaryAvoid[] = [];
  const qualified: GlossaryAvoid[] = [];
  for (const line of text.split(/\r?\n/)) {
    if (!line.startsWith("| ")) continue;
    // Split on unescaped pipes; the glossary has no pipes inside cells.
    const cells = line.split("|").slice(1, -1).map((cell) => cell.trim());
    if (cells.length < 5 || cells[0] === "English (en-CA)" || /^-+$/.test(cells[0]!)) continue;
    for (const match of cells[3]!.matchAll(/`([^`]+)`/g)) {
      const raw = match[1]!.trim();
      const bare = raw.replace(/\s*\([^)]*\)\s*$/, "").trim();
      (raw === bare ? hard : qualified).push({ term: bare, english: cells[0]! });
    }
  }
  return { hard, qualified };
}

/** Word-boundary, case-insensitive, accent-aware match of `term` in `text`. */
export function containsTerm(text: string, term: string): boolean {
  const escaped = term.replace(/[.*+?^${}()|[\]\\]/g, "\\$&").replace(/ /g, "[\\s\\u00a0\\u202f]+");
  return new RegExp(`(?<![\\p{L}\\p{N}])${escaped}(?![\\p{L}\\p{N}])`, "iu").test(text);
}

describe("catalogQuality helpers module", () => {
  it("discovers the catalogue pairs", async () => {
    expect((await loadCataloguePairs()).length).toBeGreaterThan(25);
  });
});
