import { afterEach, describe, expect, it } from "vitest";
import type { Catalog, Translation } from "./catalog";
import { resetLanguageSource, setLanguageSource, type LanguageSource } from "./source";
import { catalogParityProblems, createText, interpolate, pluralCategory } from "./text";

const en = {
  "demo.title": "Records",
  "demo.sharedWith": "Shared with {name}",
  "demo.rowOf": "Row {row} of {total}",
  "demo.count": { one: "{count} record", other: "{count} records" },
  "demo.countIn": { one: "{count} record in {form}", other: "{count} records in {form}" },
  "demo.onlyEnglishAtRuntime": "Only in English",
} as const satisfies Catalog;

const fr = {
  "demo.title": "Fiches",
  "demo.sharedWith": "Partagé avec {name}",
  "demo.rowOf": "Rangée {row} sur {total}",
  "demo.count": { one: "{count} fiche", other: "{count} fiches" },
  "demo.countIn": { one: "{count} fiche dans {form}", other: "{count} fiches dans {form}" },
  "demo.onlyEnglishAtRuntime": "Seulement en anglais",
} as const satisfies Translation<typeof en>;

function fixedSource(language: string): LanguageSource & { set(next: string): void } {
  let current = language;
  const listeners = new Set<() => void>();
  return {
    getLanguage: () => current,
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    formatNumber: (value) => (current.startsWith("fr") ? String(value).replace(/\B(?=(\d{3})+(?!\d))/g, " ") : String(value).replace(/\B(?=(\d{3})+(?!\d))/g, ",")),
    set(next) {
      current = next;
      for (const listener of listeners) listener();
    },
  };
}

afterEach(() => resetLanguageSource());

describe("createText", () => {
  const text = createText({ en, fr });

  it("renders the rendered interface language and interpolates typed parameters as text", () => {
    setLanguageSource(fixedSource("fr-CA"));
    expect(text.t("demo.title")).toBe("Fiches");
    expect(text.t("demo.sharedWith", { name: "<b>Ava</b>" })).toBe("Partagé avec <b>Ava</b>");
    expect(text.t("demo.rowOf", { row: 3, total: 4 })).toBe("Rangée 3 sur 4");
    setLanguageSource(fixedSource("en"));
    expect(text.t("demo.rowOf", { row: 3, total: 4 })).toBe("Row 3 of 4");
  });

  it("renders English for every supported preference language other than French", () => {
    for (const language of ["es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"]) {
      setLanguageSource(fixedSource(language));
      expect(text.t("demo.title")).toBe("Records");
    }
  });

  it("selects plural forms with Intl.PluralRules in English and French and formats the count with the source", () => {
    const enText = text.textIn("en");
    expect(enText("demo.count", { count: 0 })).toBe("0 records");
    expect(enText("demo.count", { count: 1 })).toBe("1 record");
    expect(enText("demo.count", { count: 2 })).toBe("2 records");
    const frText = text.textIn("fr");
    // French: 0 and 1 are singular; large round numbers ("many") use the other form.
    expect(frText("demo.count", { count: 0 })).toBe("0 fiche");
    expect(frText("demo.count", { count: 1 })).toBe("1 fiche");
    expect(frText("demo.count", { count: 2 })).toBe("2 fiches");
    setLanguageSource(fixedSource("fr"));
    expect(text.t("demo.count", { count: 1_000_000 })).toBe("1 000 000 fiches");
    expect(text.t("demo.countIn", { count: 1, form: "Accused" })).toBe("1 fiche dans Accused");
  });

  it("falls back explicitly to the English source message when a French message is absent at run time", () => {
    const partial = { ...fr } as Record<string, unknown>;
    delete partial["demo.onlyEnglishAtRuntime"];
    const skewed = createText({ en, fr: partial as unknown as typeof fr });
    expect(skewed.textIn("fr")("demo.onlyEnglishAtRuntime")).toBe("Only in English");
    expect(skewed.textIn("fr")("demo.title")).toBe("Fiches");
  });

  it("looks up run-time keys without ever returning the key for an unknown one", () => {
    expect(text.has("demo.title")).toBe(true);
    expect(text.has("demo.unknown")).toBe(false);
    expect(text.lookup("demo.sharedWith", { name: "Bo" }, "fr")).toBe("Partagé avec Bo");
    expect(text.lookup("demo.unknown", undefined, "fr")).toBeUndefined();
    expect(text.lookup("toString")).toBeUndefined();
  });

  it("enforces catalog parity and parameter types at compile time", () => {
    // @ts-expect-error a French catalog missing a key is not a Translation of the source
    const missing: Translation<typeof en> = { "demo.title": "Fiches" };
    // @ts-expect-error a French catalog with an extra key is refused
    const extra: Translation<typeof en> = { ...fr, "demo.extra": "En trop" };
    // @ts-expect-error a plural message must stay a plural message
    const shape: Translation<typeof en> = { ...fr, "demo.count": "fiches" };
    const wrongParams = { ...fr, "demo.sharedWith": "Partagé avec {person}" } as const;
    // @ts-expect-error the French message uses a different placeholder
    createText({ en, fr: wrongParams });
    // @ts-expect-error a required parameter is missing
    text.t("demo.sharedWith");
    // @ts-expect-error an unknown parameter name
    text.t("demo.rowOf", { row: 1, of: 2 });
    // @ts-expect-error an unknown key
    text.t("demo.nope");
    // @ts-expect-error a plural message requires a numeric count
    text.t("demo.count", { count: "three" });
    expect([missing, extra, shape].length).toBe(3);
  });
});

describe("interpolate", () => {
  it("leaves a placeholder without a value visible rather than silently empty", () => {
    expect(interpolate("Hello {name} and {other}", { name: "Ann" })).toBe("Hello Ann and {other}");
    expect(interpolate("No params")).toBe("No params");
  });
});

describe("pluralCategory", () => {
  it("maps French many to other", () => {
    expect(pluralCategory("fr", 1_000_000)).toBe("other");
    expect(pluralCategory("fr", 0)).toBe("one");
    expect(pluralCategory("en", 0)).toBe("other");
  });
});

describe("catalogParityProblems", () => {
  it("reports missing, extra, shape, parameter and empty problems", () => {
    const problems = catalogParityProblems(
      { a: "A {x}", b: "B", c: { one: "one", other: "other" }, d: "D", e: "E" },
      { a: "A {y}", b: { one: "1", other: "2" }, c: { one: "un", other: "autres" }, e: "  ", z: "extra" },
    );
    expect(problems).toEqual([
      { key: "a", problem: "parameters" },
      { key: "b", problem: "shape" },
      { key: "d", problem: "missing" },
      { key: "e", problem: "empty" },
      { key: "z", problem: "extra" },
    ]);
    expect(catalogParityProblems(en, fr)).toEqual([]);
  });
});
