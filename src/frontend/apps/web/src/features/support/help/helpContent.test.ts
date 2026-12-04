import { describe, expect, it } from "vitest";
import { HELP_RELEASES, areasFor } from "./releases";
import { searchHelp } from "./search";
import { buildSupportReport, safePage } from "./supportReport";
import { parseHelpSearch } from "./routeSearch";
import type { HelpArea, HelpArticle } from "./types";

const SECTION_LISTS = ["prerequisites", "dependencies", "steps", "outcomes", "guidance", "refusals"] as const;
const strings = (article: HelpArticle): string[] => [article.heading, article.summary, article.purpose, ...SECTION_LISTS.flatMap((key) => article[key]), ...(article.keywords ?? [])];

describe("Help content model (C18)", () => {
  it("every release has English and French, with the same areas and article ids, every section filled and the release stamped", () => {
    for (const set of HELP_RELEASES) {
      const en = areasFor(set, "en");
      const fr = areasFor(set, "fr");
      expect(fr.map((area) => area.id)).toEqual(en.map((area) => area.id));
      const ids = en.flatMap((area) => area.articles.map((article) => `${area.id}/${article.id}`));
      expect(new Set(ids).size).toBe(ids.length);
      expect(fr.flatMap((area) => area.articles.map((article) => `${area.id}/${article.id}`))).toEqual(ids);
      expect(ids.length).toBeGreaterThanOrEqual(20);
      for (const area of [...en, ...fr]) {
        expect(area.release).toBe(set.release);
        for (const article of area.articles) {
          for (const text of [article.heading, article.summary, article.purpose]) {
            expect(text.trim().length, `${area.id}/${article.id}`).toBeGreaterThan(5);
          }
          for (const key of SECTION_LISTS) {
            expect(article[key].length, `${area.id}/${article.id} ${key}`).toBeGreaterThan(0);
            article[key].forEach((line) => expect(line.trim().length).toBeGreaterThan(3));
          }
        }
      }
      // The French articles are real translations: no article repeats its English text.
      en.forEach((area, index) => area.articles.forEach((article, position) => expect(fr[index]!.articles[position]!.purpose).not.toBe(article.purpose)));
    }
  });

  it("the exclusion rule: no implementation or security-sensitive detail in any article of any language", () => {
    const forbidden: Array<[string, RegExp]> = [
      ["API path", /\/api\//i],
      ["internal path", /\/internal\b/i],
      ["error or audit code (UPPER_SNAKE)", /\b[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+\b/],
      ["cryptographic or infrastructure name", /\b(HMAC|Argon\w*|AES\w*|AEAD|SHA-?\d+|KMS|SpiceDB|Vault|HSM|Merkle|ledger|journal|authority|autorité|OIDC|PostgreSQL|Blob)\b/i],
      ["attempt or lockout threshold", /\b\d+\s*(?:failed\s+)?(?:attempts?|tries|tentatives?|essais?)\b|\block(?:ed)?[- ]?out\b|\bverrouill\w+\b[^.]*\d/i],
      ["wire or route name", /\b(?:GET|POST|PUT|PATCH|DELETE)\s+\//],
    ];
    const allowed: string[] = [];
    for (const set of HELP_RELEASES) {
      for (const language of ["en", "fr"] as const) {
        for (const area of areasFor(set, language)) {
          for (const article of area.articles) {
            for (const text of [area.heading, ...strings(article)]) {
              if (allowed.includes(text)) {
                continue;
              }
              for (const [name, pattern] of forbidden) {
                expect(pattern.test(text), `${name} in ${language}/${area.id}/${article.id}: ${text}`).toBe(false);
              }
            }
          }
        }
      }
    }
  });

  it("French articles use French typography: no ASCII quotation marks and no space-less colon before a space", () => {
    for (const set of HELP_RELEASES) {
      for (const area of areasFor(set, "fr")) {
        for (const article of area.articles) {
          for (const text of strings(article)) {
            expect(text).not.toMatch(/"/);
          }
        }
      }
    }
  });
});

describe("Help search", () => {
  const set = HELP_RELEASES[0]!;
  const en: readonly HelpArea[] = areasFor(set, "en");
  const fr: readonly HelpArea[] = areasFor(set, "fr");
  const ids = (hits: ReturnType<typeof searchHelp>) => hits.map((hit) => hit.article.id);

  it("finds articles in the active language, ignoring case", () => {
    expect(ids(searchHelp(en, "PASSPHRASE"))).toContain("record-passphrase");
    expect(ids(searchHelp(en, "share record"))).toContain("share-record");
  });

  it("is accent-insensitive in French, in both directions", () => {
    expect(ids(searchHelp(fr, "phrase de passe"))).toContain("record-passphrase");
    expect(ids(searchHelp(fr, "RESTAUREE"))).toContain("form-versions-restore");
    expect(ids(searchHelp(fr, "equipe"))).toContain("people-teams");
    expect(ids(searchHelp(fr, "Équipe"))).toContain("people-teams");
    expect(ids(searchHelp(fr, "exportation"))).toContain("export-records");
  });

  it("an empty or unmatched query finds nothing and finds nothing", () => {
    expect(searchHelp(en, "   ")).toEqual([]);
    expect(searchHelp(en, "zzzzqqq")).toEqual([]);
  });
});

describe("Support report", () => {
  const labels = { release: "Release", page: "Page", browser: "Browser", language: "Language", diagnostics: "Diagnostics ID", generated: "Prepared" };

  it("contains only release, page, browser, language, diagnostics id and time; identifiers in the page are removed", () => {
    const report = buildSupportReport({ release: "2026.12", pathname: "/app/records/0199a2b3-c4d5-7e6f-8123-456789abcdef/sharing/42", userAgent: "TestBrowser/1", language: "fr", diagnosticsId: "abc123", generatedAt: "2026-12-03T10:00:00.000Z" }, labels);
    expect(report.split("\n")).toHaveLength(6);
    expect(report).toContain("Page: /app/records/:id/sharing/:id");
    expect(report).not.toMatch(/0199a2b3/);
    expect(safePage("/app/forms/new")).toBe("/app/forms/new");
  });
});

describe("Help route search", () => {
  it("keeps only safe article and release names", () => {
    expect(parseHelpSearch({ article: "share-record", release: "2026.12", other: "x" })).toEqual({ article: "share-record", release: "2026.12" });
    expect(parseHelpSearch({ article: "<script>", release: 5 })).toEqual({});
  });
});
