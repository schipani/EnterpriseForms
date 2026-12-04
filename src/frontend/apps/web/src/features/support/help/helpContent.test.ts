import { describe, expect, it } from "vitest";
import { HELP_RELEASES, areasFor } from "./releases";
import { searchHelp } from "./search";
import { buildSupportReport } from "./supportReport";
import { en as supportEn } from "../i18n/en";
import { fr as supportFr } from "../i18n/fr";
import { parseHelpSearch } from "./routeSearch";
import type { HelpArea, HelpArticle } from "./types";

const SECTION_LISTS = ["prerequisites", "dependencies", "steps", "outcomes", "guidance", "refusals"] as const;
const areasFr = (set: (typeof HELP_RELEASES)[number]) => areasFor(set, "fr");
const strings = (article: HelpArticle): string[] => [article.heading, article.summary, article.purpose, ...SECTION_LISTS.flatMap((key) => article[key]), ...(article.keywords ?? [])];

const words = "one|two|three|four|five|six|seven|eight|nine|ten|un|deux|trois|quatre|cinq|sept|huit|neuf|dix|\\d+";
const FORBIDDEN: Array<[string, RegExp]> = [
  ["API path", /\/api\//i],
  ["internal path", /\/internal\b/i],
  ["wire or route name", /\b(?:GET|POST|PUT|PATCH|DELETE)\s+\//],
  ["error or audit code (UPPER_SNAKE)", /\b[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+\b/],
  ["lower-case code (snake_case)", /\b[a-z]+(?:_[a-z0-9]+)+\b/],
  ["permission key or dotted identifier", /\b[a-z]+\.[a-z_]+(?:\.[a-z_]+)*\b/],
  ["cryptographic name", /\b(HMAC|Argon\w*|AES\w*|AEAD|GCM|PBKDF2|bcrypt|SHA-?\d+|RSA|ECDSA|Ed25519|nonce|salt|pepper|KMS)\b/i],
  ["infrastructure or vendor name", /\b(SpiceDB|Vault|Key Vault|HSM|Merkle|ledger|Entra|Azure|RLS|row-level|ZedToken|outbox|Npgsql|PostgreSQL|Blob|OIDC)\b/i],
  ["internal security component", /\b(security journal|journal de sécurité|trust authority|signing key|signing service|clé de signature|service de signature)\b/i],
  ["attempt or lockout count", new RegExp(`\\b(?:${words})\\s+(?:failed\\s+|wrong\\s+|incorrect\\s+)?(?:attempts?|tries|guesses|tentatives?|essais?|saisies?)\\b`, "i")],
  ["lockout duration or length figure", /\b\d+\s*(?:minutes?|hours?|heures?|seconds?|secondes?|characters?|caractères?)\b/i],
  ["lockout wording", /\block(?:ed)?[- ]?out\b/i],
];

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

  it("the exclusion rule: no implementation or security-sensitive detail in any article or help string of any language", () => {
    // Version numbers such as the release stamp are not identifiers.
    const mask = (text: string) => text.replace(/\b\d{4}\.\d{2}\b/g, "RELEASE");
    const helpStrings = (catalog: Record<string, unknown>) => Object.entries(catalog).filter(([key]) => key.startsWith("support.help.")).flatMap(([, value]) => (typeof value === "string" ? [value] : Object.values(value as Record<string, string>)));
    const check = (label: string, text: string) => {
      for (const [name, pattern] of FORBIDDEN) {
        expect(pattern.test(mask(text)), `${name} in ${label}: ${text}`).toBe(false);
      }
    };
    for (const set of HELP_RELEASES) {
      for (const language of ["en", "fr"] as const) {
        for (const area of areasFor(set, language)) {
          check(`${language}/${area.id}`, area.heading);
          for (const article of area.articles) {
            strings(article).forEach((text) => check(`${language}/${area.id}/${article.id}`, text));
          }
        }
      }
    }
    helpStrings(supportEn).forEach((text) => check("en support.help", text));
    helpStrings(supportFr).forEach((text) => check("fr support.help", text));
  });

  it("the scanner itself recognizes what it must forbid and allows user-facing glossary terms", () => {
    const samples: Record<string, string> = {
      "API path": "see /api/v1/forms",
      "lower-case code (snake_case)": "record_challenge_failed",
      "permission key or dotted identifier": "needs records.discover",
      "cryptographic name": "uses PBKDF2 and a nonce",
      "infrastructure or vendor name": "stored in Azure",
      "internal security component": "the signing key",
      "attempt or lockout count": "after five tries",
      "lockout duration or length figure": "wait 15 minutes",
      "lockout wording": "you are locked out",
    };
    for (const [name, text] of Object.entries(samples)) {
      const pattern = FORBIDDEN.find(([label]) => label === name)![1];
      expect(pattern.test(text), name).toBe(true);
    }
    for (const allowed of ["le journal d'audit", "the audit log", "Autorité d'autorisation", "signing out", "you will be signed out"]) {
      FORBIDDEN.forEach(([name, pattern]) => expect(pattern.test(allowed), `${name}: ${allowed}`).toBe(false));
    }
  });

  it("every French article string is a real translation: no field repeats its English text unless it is a reviewed invariant", () => {
    const invariant = new Set(["CSV", "JSON", "Audit", "Administration", "Documents", "csv", "json", "archive", "audit", "document", "documents", "version", "versions", "notifications", "Notifications", "Versions", "Version", "Rôle", "menu", "Menu", "tab", "zoom", "logo", "csv", "validation", "conditions", "options", "protection", "classification", "incident", "Incident", "concept", "migration"]);
    const repeated: string[] = [];
    for (const set of HELP_RELEASES) {
      const en = areasFor(set, "en");
      const fr = areasFor(set, "fr");
      en.forEach((area, index) => {
        const frArea = fr[index]!;
        expect(frArea.heading === area.heading && !invariant.has(area.heading), `heading ${area.id}`).toBe(false);
        area.articles.forEach((article, position) => {
          const frArticle = frArea.articles[position]!;
          const pairs = [article.heading, article.summary, article.purpose, ...SECTION_LISTS.flatMap((key) => article[key]), ...(article.keywords ?? [])].map((text, i) => [text, strings(frArticle).concat(frArticle.keywords ?? [])[i] ?? ""]);
          for (const [source, translated] of pairs) {
            if (source === translated && !invariant.has(source!)) {
              repeated.push(`${area.id}/${article.id}: ${source}`);
            }
          }
        });
      });
    }
    expect(repeated).toEqual([]);
  });

  it("French typography: no ASCII quotation marks; a no-break space before : ; ? ! and inside « »", () => {
    for (const set of HELP_RELEASES) {
      for (const area of areasFr(set)) {
        for (const text of [area.heading, ...area.articles.flatMap(strings)]) {
          expect(text, text).not.toMatch(/"/);
          expect(text, text).not.toMatch(/[^\u00a0\u202f][:;?!](\s|$)/);
          expect(text, text).not.toMatch(/«[^\u00a0\u202f]|[^\u00a0\u202f]»/);
          expect(text, text).not.toMatch(/ - /);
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
  const labels = { release: "Release", browser: "Browser", language: "Language", diagnostics: "Reference", generated: "Prepared", separator: ": " };

  it("contains only release, browser, language, reference and time, one line each", () => {
    const report = buildSupportReport({ release: "2026.12", userAgent: "TestBrowser/1", language: "fr", diagnosticsId: "abc123", generatedAt: "2026-12-03T10:00:00.000Z" }, labels);
    expect(report.split("\n")).toEqual(["Release: 2026.12", "Browser: TestBrowser/1", "Language: fr", "Reference: abc123", "Prepared: 2026-12-03T10:00:00.000Z"]);
  });

  it("uses the separator of the language, so French keeps its no-break space", () => {
    expect(buildSupportReport({ release: "r", userAgent: "u", language: "fr", diagnosticsId: "d", generatedAt: "g" }, { ...labels, separator: "\u00a0: " })).toContain("Release\u00a0: r");
  });
});

describe("Help route search", () => {
  it("keeps only safe article and release names", () => {
    expect(parseHelpSearch({ article: "share-record", release: "2026.12", other: "x" })).toEqual({ article: "share-record", release: "2026.12" });
    expect(parseHelpSearch({ article: "<script>", release: 5 })).toEqual({});
  });
});
