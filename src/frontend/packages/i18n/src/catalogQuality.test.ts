import { readFileSync, readdirSync, statSync } from "node:fs";
import { join, relative } from "node:path";
import { describe, expect, it } from "vitest";
import type { Message } from "./catalog";
import { comparable, containsTerm, frontendRoot, glossaryFrenchAvoidTerms, hasLetters, i18nSourceDirectory, loadCataloguePairs, textsOf } from "./catalogQuality.helpers.test";
import { pluralCategory } from "./text";

/**
 * Automated checks of the C-233 French quality process (docs/governance/CANADIAN_LANGUAGE_STANDARD.md §9):
 * - M1 (step 6) static English-leak scan: a French text equal to its English source is a leak unless reviewed in the allowlist;
 * - M2 glossary avoid-term scan: a French text must not contain a term the glossary lists under "Avoid in French";
 * - M3 (step 7) plural completeness: every plural message has the forms its language can select; French 0 and 1 are singular;
 * - M7 header guard: no French catalogue claims a pending or required human review.
 * These are automated checks and an AI-review aid; they do not make the French human-certified.
 */

type AvoidEntry = {
  readonly status: "justified" | "open-finding";
  readonly term: string;
  readonly catalogue?: string;
  readonly key?: string;
  readonly frenchPattern?: string;
  readonly englishPattern?: string;
  readonly reason: string;
};
type Allowlist = {
  readonly identicalValues: { readonly entries: ReadonlyArray<{ readonly value: string; readonly reason: string }> };
  readonly avoidTerms: { readonly entries: ReadonlyArray<AvoidEntry> };
};

const allowlist = JSON.parse(readFileSync(join(i18nSourceDirectory, "catalogQuality.allowlist.json"), "utf8")) as Allowlist;
const identicalAllowed = new Set(allowlist.identicalValues.entries.map((entry) => comparable(entry.value)));
const pairsPromise = loadCataloguePairs();

const stripPlaceholders = (text: string): string => text.replace(/\{[^}]*\}/g, " ").replace(/<[^>]*>/g, " ");

describe("M0 allowlist hygiene", () => {
  it("every entry states a reason and avoid entries are scoped", () => {
    for (const entry of allowlist.identicalValues.entries) {
      expect(entry.reason.length, `identical value "${entry.value}" needs a reason`).toBeGreaterThan(10);
    }
    for (const entry of allowlist.avoidTerms.entries) {
      expect(entry.reason.length, `avoid entry "${entry.term}" needs a reason`).toBeGreaterThan(10);
      const scoped = (entry.catalogue !== undefined && entry.key !== undefined) || entry.frenchPattern !== undefined || entry.englishPattern !== undefined;
      expect(scoped, `avoid entry "${entry.term}" must be scoped by key or pattern`).toBe(true);
    }
  });

  it("an allowlisted identical value is already in comparable form (lower case, no placeholders)", () => {
    for (const entry of allowlist.identicalValues.entries) {
      expect(entry.value, entry.value).toBe(comparable(entry.value));
    }
  });
});

describe("M1 static English-leak scan of the French catalogues", () => {
  it("no French text equals its English source unless the word is reviewed in the allowlist", async () => {
    const leaks: string[] = [];
    for (const pair of await pairsPromise) {
      for (const [key, frMessage] of Object.entries(pair.fr)) {
        const enMessage = pair.en[key];
        if (enMessage === undefined) continue;
        const english = new Set(textsOf(enMessage).map(comparable));
        for (const text of textsOf(frMessage)) {
          const normalized = comparable(text);
          if (hasLetters(normalized) && english.has(normalized) && !identicalAllowed.has(normalized)) {
            leaks.push(`${pair.name} ${key}: "${text}"`);
          }
        }
      }
    }
    expect(leaks, "French text identical to English and not reviewed; translate it or add a justified allowlist entry").toEqual([]);
  });
});

describe("M2 glossary avoid-term scan of the French catalogues", () => {
  const { hard } = glossaryFrenchAvoidTerms();

  it("the glossary yields the unqualified avoid terms the scan relies on", () => {
    const terms = hard.map((entry) => entry.term);
    for (const expected of ["e-mail", "courrier électronique", "uploader", "télécharger", "réconciliation", "essai à blanc", "login"]) {
      expect(terms, expected).toContain(expected);
    }
  });

  it("no French text contains an avoided term, except reviewed allowlist entries", async () => {
    const hits: string[] = [];
    for (const pair of await pairsPromise) {
      for (const [key, frMessage] of Object.entries(pair.fr)) {
        const english = pair.en[key] === undefined ? "" : textsOf(pair.en[key] as Message).join(" ");
        for (const text of textsOf(frMessage)) {
          const prose = stripPlaceholders(text);
          for (const { term } of hard) {
            if (!containsTerm(prose, term)) continue;
            const allowed = allowlist.avoidTerms.entries.some(
              (entry) =>
                entry.term === term &&
                (entry.catalogue === undefined || (entry.catalogue === pair.name && entry.key === key)) &&
                (entry.frenchPattern === undefined || new RegExp(entry.frenchPattern, "u").test(prose)) &&
                (entry.englishPattern === undefined || new RegExp(entry.englishPattern, "i").test(english)),
            );
            if (!allowed) hits.push(`${pair.name} ${key}: avoided "${term}" in "${text}"`);
          }
        }
      }
    }
    expect(hits, "French text uses a term the glossary says to avoid").toEqual([]);
  });
});

describe("M3 plural completeness", () => {
  it("French treats 0 and 1 as singular and English only 1, in the product's categories and in the raw fr-CA / en-CA rules", () => {
    const fr = new Intl.PluralRules("fr-CA");
    const en = new Intl.PluralRules("en-CA");
    expect(fr.select(0)).toBe("one");
    expect(fr.select(1)).toBe("one");
    expect(fr.select(2)).toBe("other");
    expect(en.select(0)).toBe("other");
    expect(en.select(1)).toBe("one");
    expect(pluralCategory("fr", 0)).toBe("one");
    expect(pluralCategory("fr", 1)).toBe("one");
    expect(pluralCategory("en", 0)).toBe("other");
    expect(pluralCategory("en", 1)).toBe("one");
  });

  it("the product renders the French many category (large round numbers) as other, so a catalogue needs only one and other", () => {
    const counts = [0, 1, 2, 5, 11, 100, 1000, 1_000_000, 2_000_000, 1_000_000_000];
    expect([...new Set(counts.map((count) => pluralCategory("fr", count)))].sort()).toEqual(["one", "other"]);
    expect([...new Set(counts.map((count) => pluralCategory("en", count)))].sort()).toEqual(["one", "other"]);
  });

  it("every plural message has non-empty one and other forms in both languages and no unknown category; plural kinds match", async () => {
    const problems: string[] = [];
    const known = ["zero", "one", "two", "few", "many", "other"];
    for (const pair of await pairsPromise) {
      for (const [language, catalogue] of [["en", pair.en] as const, ["fr", pair.fr] as const]) {
        for (const [key, message] of Object.entries(catalogue)) {
          if (typeof message === "string") continue;
          const forms = message as Record<string, unknown>;
          for (const category of ["one", "other"]) {
            const text = forms[category];
            if (typeof text !== "string" || text.trim() === "") problems.push(`${pair.name} ${language} ${key}: missing "${category}"`);
          }
          for (const category of Object.keys(forms)) {
            if (!known.includes(category)) problems.push(`${pair.name} ${language} ${key}: unknown category "${category}"`);
          }
        }
      }
      for (const [key, message] of Object.entries(pair.en)) {
        if (typeof message !== "string" && typeof pair.fr[key] === "string") problems.push(`${pair.name} ${key}: English is plural, French is not`);
      }
    }
    expect(problems).toEqual([]);
  });
});

describe("M7 French catalogue header guard", () => {
  const FORBIDDEN = [/human review required/i, /pending human review/i, /pending the C19/i, /human Canadian French (language )?review/i];

  function frenchCatalogueFiles(directory: string, found: string[] = []): string[] {
    for (const entry of readdirSync(directory)) {
      if (entry === "node_modules" || entry === "dist" || entry.startsWith(".")) continue;
      const path = join(directory, entry);
      if (statSync(path).isDirectory()) frenchCatalogueFiles(path, found);
      else if (/(^|\.)fr\.ts$/.test(entry)) found.push(path);
    }
    return found;
  }
  const files = () => [...frenchCatalogueFiles(join(frontendRoot, "apps")), ...frenchCatalogueFiles(join(frontendRoot, "packages"))];

  it("finds the French catalogue files", () => {
    expect(files().length).toBeGreaterThan(25);
  });

  it("no French catalogue file claims a pending or required human review (C-233: AI-reviewed plus automated checks)", () => {
    const offenders: string[] = [];
    for (const path of files()) {
      const text = readFileSync(path, "utf8");
      for (const pattern of FORBIDDEN) {
        if (pattern.test(text)) offenders.push(`${relative(frontendRoot, path).replaceAll("\\", "/")}: ${pattern}`);
      }
    }
    expect(offenders, "French catalogues are AI-reviewed with automated checks under C-233 and must not say a human review is pending or required").toEqual([]);
  });
});

describe("catalogQuality helpers", () => {
  it("comparable strips placeholders, markup and spacing", () => {
    expect(comparable("{count}\u00a0Documents <b>x</b>")).toBe("documents x");
    expect(hasLetters(comparable("{n} 1,5"))).toBe(false);
  });

  it("containsTerm is word-bounded, case-insensitive and accent-aware", () => {
    expect(containsTerm("Envoyer un E-mail", "e-mail")).toBe(true);
    expect(containsTerm("Chargement en cours", "charger")).toBe(false);
    expect(containsTerm("Une réconciliation", "réconciliation")).toBe(true);
    expect(containsTerm("Une reconciliation", "réconciliation")).toBe(false);
    expect(containsTerm("un essai\u00a0à blanc", "essai à blanc")).toBe(true);
  });

  it("the glossary avoid-term parser separates unqualified from qualified terms", () => {
    const { hard, qualified } = glossaryFrenchAvoidTerms();
    expect(hard.map((entry) => entry.term)).toContain("uploader");
    expect(qualified.map((entry) => entry.term)).toContain("enregistrement");
    expect(hard.map((entry) => entry.term)).not.toContain("enregistrement");
  });
});
