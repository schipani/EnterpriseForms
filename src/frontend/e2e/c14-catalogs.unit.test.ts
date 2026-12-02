import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { en as designerEn } from "../apps/web/src/features/form-designer/i18n/en";
import { fr as designerFr } from "../apps/web/src/features/form-designer/i18n/fr";
import { en as consoleEn } from "../apps/platform-console/src/i18n/en";
import { fr as consoleFr } from "../apps/platform-console/src/i18n/fr";
import { en as errorsEn } from "../packages/i18n/src/catalogs/errors/en";
import { fr as errorsFr } from "../packages/i18n/src/catalogs/errors/fr";
import { en as shellEn } from "../packages/i18n/src/catalogs/shell/en";
import { fr as shellFr } from "../packages/i18n/src/catalogs/shell/fr";
import { en as uiEn } from "../packages/i18n/src/catalogs/ui/en";
import { fr as uiFr } from "../packages/i18n/src/catalogs/ui/fr";
import { englishOnlyTexts, fill, frenchFor, frenchOnlyTexts, frenchForTemplate, interfaceCatalogFiles, interfaceCatalogs, messagePattern, parseCatalogFile, parseCatalogSource, text } from "./c14-catalogs";

/**
 * The C14 browser specs read their English and French texts from the catalog sources at run time (`c14-catalogs.ts`). This proves the
 * reader returns exactly what the application imports, for the shared and Console catalogs, and that it reads every catalog pair.
 */
const source = (path: string) => readFileSync(new URL(path, import.meta.url), "utf8");

const asMap = (catalog: Record<string, unknown>) => new Map(Object.entries(catalog));

describe("C14 e2e catalog reader", () => {
  it.each([
    ["../packages/i18n/src/catalogs/shell/en.ts", "en", shellEn],
    ["../packages/i18n/src/catalogs/shell/fr.ts", "fr", shellFr],
    ["../packages/i18n/src/catalogs/ui/en.ts", "en", uiEn],
    ["../packages/i18n/src/catalogs/ui/fr.ts", "fr", uiFr],
    ["../packages/i18n/src/catalogs/errors/en.ts", "en", errorsEn],
    ["../packages/i18n/src/catalogs/errors/fr.ts", "fr", errorsFr],
    ["../apps/platform-console/src/i18n/en.ts", "en", consoleEn],
    ["../apps/platform-console/src/i18n/fr.ts", "fr", consoleFr],
  ] as const)("parses %s exactly as the module exports it", (path, name, expected) => {
    expect(parseCatalogSource(source(path), name)).toEqual(asMap(expected as Record<string, unknown>));
  });

  it("reads quoted and bare keys, escapes, comments and plural objects", () => {
    const parsed = parseCatalogSource(
      `// header
export const en = {
  /* block */ "a.b": "Say \\"hi\\"\\u00a0now", // trailing
  plain: 'single \\'quoted\\'',
  "a.count": { one: "{count} item", other: "{count} items" },
  "a.long":
    "wrapped value",
} as const satisfies Catalog;`,
      "en",
    );
    expect(Object.fromEntries(parsed)).toEqual({ "a.b": 'Say "hi" now', plain: "single 'quoted'", "a.count": { one: "{count} item", other: "{count} items" }, "a.long": "wrapped value" });
  });

  it.each([
    ["../apps/web/src/features/form-designer/i18n/en.ts", "en", designerEn],
    ["../apps/web/src/features/form-designer/i18n/fr.ts", "fr", designerFr],
  ] as const)("follows spreads of local and imported area catalogs in %s", (path, name, expected) => {
    expect(parseCatalogFile(fileURLToPath(new URL(path, import.meta.url)), name)).toEqual(asMap(expected as Record<string, unknown>));
  });

  it("resolves spreads of local objects and through the resolver, later entries winning", () => {
    const parsed = parseCatalogSource(
      `const localEn = { "a.one": "One", "a.two": "Two" } as const;
export const en = { ...localEn, ...importedEn, "a.two": "Second" } as const satisfies Catalog;`,
      "en",
      (identifier) => new Map([[`b.${identifier}`, "Imported"]]),
    );
    expect(Object.fromEntries(parsed)).toEqual({ "a.one": "One", "a.two": "Second", "b.importedEn": "Imported" });
    expect(() => parseCatalogSource(`export const en = { ...missing } as const;`, "en")).toThrow(/cannot resolve the spread/);
  });

  it("finds every catalog pair, including the shared, Console and package catalogs", () => {
    const files = interfaceCatalogFiles().map((pair) => pair.en.replace(/\\/g, "/"));
    expect(files.some((file) => file.endsWith("packages/i18n/src/catalogs/shell/en.ts"))).toBe(true);
    expect(files.some((file) => file.endsWith("apps/platform-console/src/i18n/en.ts"))).toBe(true);
    expect(files.some((file) => file.endsWith("packages/form-designer/src/i18n/en.ts"))).toBe(true);
    expect(files.some((file) => /validationCatalog/.test(file))).toBe(false);
    const { en, fr } = interfaceCatalogs();
    expect([...en.keys()].filter((key) => !fr.has(key))).toEqual([]);
  });

  it("fills parameters and plural forms, and builds patterns", () => {
    expect(text("fr", "shell.menu.account", { name: "Casey" })).toBe(shellFr["shell.menu.account"].replace("{name}", "Casey"));
    expect(fill({ one: "{count} file", other: "{count} files" }, { count: 2 })).toBe("2 files");
    expect(fill({ one: "{count} fichier", other: "{count} fichiers" }, { count: 1 }, "fr")).toBe("1 fichier");
    expect(messagePattern("fr", "shell.menu.account").test(text("fr", "shell.menu.account", { name: "N'importe qui" }))).toBe(true);
    expect(frenchFor("Sign out").test(shellFr["shell.menu.signOut"])).toBe(true);
    expect(frenchForTemplate(/^Account menu for \{\w+\}$/).test(text("fr", "shell.menu.account", { name: "Avery" }))).toBe(true);
    expect(() => frenchFor("No catalog has this English text 7f3a")).toThrow(/no catalog entry/);
  });

  it("lists English-only texts: translated, literal and not a French text elsewhere", () => {
    const english = englishOnlyTexts();
    expect(english.has(shellEn["shell.nav.dashboard"])).toBe(true);
    expect(english.has(shellEn["shell.notifications.link"])).toBe(false); // identical in French
    expect([...english].some((value) => value.includes("{"))).toBe(false);
  });

  it("lists French-only texts, the mirror of the English-only list (English page matrix, AC-C14-15)", () => {
    const french = frenchOnlyTexts();
    expect(french.has(shellFr["shell.nav.dashboard"])).toBe(true);
    expect(french.has(shellFr["shell.notifications.link"])).toBe(false); // identical in English
    expect([...french].some((value) => value.includes("{"))).toBe(false);
    const english = englishOnlyTexts();
    expect([...french].filter((value) => english.has(value))).toEqual([]);
  });
});
