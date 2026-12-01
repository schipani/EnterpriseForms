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

const catalogDirectories = [...findCatalogDirectories(join(frontendRoot, "apps")), ...findCatalogDirectories(join(frontendRoot, "packages"))].sort();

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

describe("packages/i18n boundary", () => {
  it("depends on React only", () => {
    const manifest = JSON.parse(readFileSync(resolve(here, "../package.json"), "utf8")) as { dependencies?: Record<string, string> };
    expect(Object.keys(manifest.dependencies ?? {})).toEqual(["react"]);
  });

  it("imports nothing but React, its own modules and (in tests) the test toolchain and Node built-ins", () => {
    const violations: string[] = [];
    for (const file of readdirSync(here).filter((f) => /\.tsx?$/.test(f))) {
      const source = readFileSync(join(here, file), "utf8");
      for (const match of source.matchAll(/(?:^|\n)\s*(?:import|export)[^"';]*?from\s+["']([^"']+)["']/g)) {
        const specifier = match[1]!;
        const isTest = file.includes(".test.");
        const allowed = specifier === "react" || specifier.startsWith("./") || (isTest && (specifier === "vitest" || specifier.startsWith("@testing-library/") || specifier.startsWith("node:")));
        if (!allowed) {
          violations.push(`${file}: ${specifier}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });
});
