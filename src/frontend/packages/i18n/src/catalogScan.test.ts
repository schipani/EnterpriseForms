import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { describe, expect, it } from "vitest";
import type { Catalog, Message } from "./catalog";
import { catalogParityProblems } from "./text";

/**
 * Source scan (Phase C14 §3.1, AC-C14-03): every interface-text catalog in the repository — each feature's or package's
 * `i18n/en.ts` with its `i18n/fr.ts` — is found automatically and checked for parity (same keys, same message shapes, same
 * placeholder names, nothing empty), key naming (`feature.area.name`), the per-file size limit (≤ 1 000 entries) and the
 * Canadian French typography of the glossary (non-breaking space before « : ; ? ! », guillemets instead of English quotes).
 * Also checks this package's own boundary: no business, API-client or UI dependency.
 */

const here = dirname(fileURLToPath(import.meta.url));
const frontendRoot = resolve(here, "../../..");
const KEY = /^[a-z][A-Za-z0-9]*(\.[A-Za-z0-9_-]+){2,}$/;

function findCatalogDirectories(directory: string, found: string[] = []): string[] {
  for (const entry of readdirSync(directory)) {
    if (entry === "node_modules" || entry === "dist" || entry.startsWith(".")) {
      continue;
    }
    const path = join(directory, entry);
    if (!statSync(path).isDirectory()) {
      continue;
    }
    if (entry === "i18n" && existsSync(join(path, "en.ts"))) {
      found.push(path);
    }
    findCatalogDirectories(path, found);
  }
  return found;
}

/** The shared catalogs of this package live in `src/catalogs/<name>/{en,fr}.ts` (not in an `i18n` folder). */
function sharedCatalogDirectories(): string[] {
  const base = join(here, "catalogs");
  return readdirSync(base)
    .map((entry) => join(base, entry))
    .filter((path) => statSync(path).isDirectory() && existsSync(join(path, "en.ts")));
}

const catalogDirectories = [...findCatalogDirectories(join(frontendRoot, "apps")), ...findCatalogDirectories(join(frontendRoot, "packages")), ...sharedCatalogDirectories()].sort();

function textsOf(message: Message): string[] {
  return typeof message === "string" ? [message] : Object.values(message).filter((v): v is string => typeof v === "string");
}

describe("interface-text catalogs", () => {
  it("every catalog directory has both en.ts and fr.ts", () => {
    for (const directory of catalogDirectories) {
      expect(existsSync(join(directory, "fr.ts")), `${relative(frontendRoot, directory)}/fr.ts`).toBe(true);
    }
  });

  it("every French catalog has exactly the English keys, shapes and placeholders; keys are well formed; files stay small", async () => {
    for (const directory of catalogDirectories) {
      const name = relative(frontendRoot, directory).replaceAll("\\", "/");
      const en = ((await import(pathToFileURL(join(directory, "en.ts")).href)) as { en?: Catalog }).en;
      const fr = ((await import(pathToFileURL(join(directory, "fr.ts")).href)) as { fr?: Catalog }).fr;
      expect(en, `${name}/en.ts must export \`en\``).toBeDefined();
      expect(fr, `${name}/fr.ts must export \`fr\``).toBeDefined();
      expect(catalogParityProblems(en!, fr!), name).toEqual([]);
      const keys = Object.keys(en!);
      expect(keys.length, `${name}: at most 1 000 entries per catalog file`).toBeLessThanOrEqual(1000);
      expect(keys.filter((key) => !KEY.test(key)), `${name}: keys follow feature.area.name`).toEqual([]);
    }
  });

  it("French text follows the glossary's Canadian typography", async () => {
    for (const directory of catalogDirectories) {
      const name = relative(frontendRoot, directory).replaceAll("\\", "/");
      const fr = ((await import(pathToFileURL(join(directory, "fr.ts")).href)) as { fr: Catalog }).fr;
      const offending = Object.entries(fr).flatMap(([key, message]) =>
        textsOf(message)
          .filter((text) => / [:;?!](\s|$)/.test(text) || /[A-Za-zÀ-ÿ}][:;?!](\s|$)/.test(text) || /["“”]/.test(text))
          .map(() => key),
      );
      expect(offending, `${name}: use a non-breaking space before : ; ? ! and « » quotes`).toEqual([]);
    }
  });
});

/**
 * Coverage of the backend handoff lists (Phase C14 §3.3, §10 message handoff; AC-C14-03): every code and every reason of
 * `docs/architecture/c14-handoff/*-codes.md` (`be-text-codes.md`, and `be-forms-codes.md` once it lands) has an English and a
 * French entry with exactly the listed parameters, and every record history change kind has its entries. Fails the
 * integration build until the catalogs are complete.
 */
describe("handoff coverage", () => {
  const handoffDirectory = resolve(frontendRoot, "../../docs/architecture/c14-handoff");
  const lists = existsSync(handoffDirectory) ? readdirSync(handoffDirectory).filter((file) => /-codes\.md$/.test(file)) : [];
  type Row = { list: string; code: string; reason: string | null; parameters: string[] };
  const rows: Row[] = [];
  const kinds: Array<{ kind: string; parameters: string[] }> = [];
  for (const list of lists) {
    const text = readFileSync(join(handoffDirectory, list), "utf8");
    const codesStart = text.indexOf("## Codes and reasons");
    const kindsStart = text.indexOf("## Record history change kinds");
    const codeSection = codesStart < 0 ? "" : text.slice(codesStart, kindsStart > codesStart ? kindsStart : undefined);
    for (const match of codeSection.matchAll(/^\| `([A-Z][A-Z0-9_]*)` \| (—|`[A-Z][A-Z0-9_]*`) \| ([^|]*) \|/gm)) {
      const parameters = match[3]!.trim() === "—" ? [] : match[3]!.split(",").map((p) => p.trim().split(":")[0]!.trim()).filter(Boolean);
      rows.push({ list, code: match[1]!, reason: match[2] === "—" ? null : match[2]!.replaceAll("`", ""), parameters });
    }
    if (kindsStart >= 0) {
      for (const match of text.slice(kindsStart).matchAll(/^\| `([A-Za-z]+)` \| ([^|]*) \|/gm)) {
        const parameters = match[2]!.trim() === "—" ? [] : match[2]!.split(",").map((p) => p.trim().split(":")[0]!.trim()).filter(Boolean);
        kinds.push({ kind: match[1]!, parameters });
      }
    }
  }

  async function shared(name: string): Promise<{ en: Catalog; fr: Catalog }> {
    const en = ((await import(pathToFileURL(join(here, "catalogs", name, "en.ts")).href)) as { en: Catalog }).en;
    const fr = ((await import(pathToFileURL(join(here, "catalogs", name, "fr.ts")).href)) as { fr: Catalog }).fr;
    return { en, fr };
  }

  function placeholderNames(message: Message | undefined): string[] {
    if (message === undefined) return [];
    const names = new Set<string>();
    for (const text of textsOf(message)) for (const m of text.matchAll(/\{([A-Za-z_][A-Za-z0-9_]*)\}/g)) names.add(m[1]!);
    return [...names].sort();
  }

  it("reads the handoff lists", () => {
    expect(lists).toContain("be-text-codes.md");
    expect(rows.length).toBeGreaterThan(300);
    expect(kinds.length).toBeGreaterThanOrEqual(11);
  });

  it("every listed code and reason has en and fr entries with exactly the listed parameters", async () => {
    const { en, fr } = await shared("errors");
    const missing: string[] = [];
    for (const row of rows) {
      const key = row.reason ? `errors.reason.${row.code}.${row.reason}` : `errors.code.${row.code}`;
      if (!(key in en) || !(key in fr)) {
        missing.push(`${row.list}: ${key}`);
      } else if (row.reason && placeholderNames(en[key]).join(",") !== [...row.parameters].sort().join(",")) {
        missing.push(`${row.list}: ${key} parameters ${placeholderNames(en[key]).join(",")} != ${row.parameters.join(",")}`);
      }
    }
    expect(missing).toEqual([]);
  });

  it("every record history change kind has en and fr entries", async () => {
    const { en, fr } = await shared("history");
    const missing: string[] = [];
    for (const { kind, parameters } of kinds) {
      for (const key of [`history.changeKind.${kind}`, ...(parameters.length > 0 ? [`history.changeKind.${kind}.withParameters`] : [])]) {
        if (!(key in en) || !(key in fr)) missing.push(key);
      }
      if (parameters.length > 0 && placeholderNames(en[`history.changeKind.${kind}.withParameters`]).join(",") !== [...parameters].sort().join(",")) {
        missing.push(`${kind} parameters`);
      }
    }
    expect(missing).toEqual([]);
  });
});

describe("packages/i18n boundary", () => {
  it("depends on React only", () => {
    const manifest = JSON.parse(readFileSync(resolve(here, "../package.json"), "utf8")) as { dependencies?: Record<string, string> };
    expect(Object.keys(manifest.dependencies ?? {})).toEqual(["react"]);
  });

  it("imports nothing but React, its own modules and (in tests) the test toolchain and Node built-ins", () => {
    const violations: string[] = [];
    const files = [...readdirSync(here).filter((f) => /\.tsx?$/.test(f)), ...readdirSync(join(here, "catalogs"), { recursive: true }).map(String).filter((f) => /\.tsx?$/.test(f)).map((f) => join("catalogs", f))];
    for (const file of files) {
      const source = readFileSync(join(here, file), "utf8");
      for (const match of source.matchAll(/(?:^|\n)\s*(?:import|export)[^"';]*?from\s+["']([^"']+)["']/g)) {
        const specifier = match[1]!;
        const isTest = file.includes(".test.");
        const allowed = specifier === "react" || specifier.startsWith("./") || (file.startsWith("catalogs") && specifier.startsWith("../")) || (isTest && (specifier === "vitest" || specifier.startsWith("@testing-library/") || specifier.startsWith("node:")));
        if (!allowed) {
          violations.push(`${file}: ${specifier}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });
});
