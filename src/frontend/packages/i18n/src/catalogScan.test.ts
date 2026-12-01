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
  const texts = Object.fromEntries(lists.map((list) => [list, readFileSync(join(handoffDirectory, list), "utf8")]));

  /** The body of a `## heading` section, up to the next `## ` heading. */
  function sectionOf(text: string, heading: string): string {
    const start = text.indexOf(`\n## ${heading}`);
    if (start < 0) return "";
    const next = text.indexOf("\n## ", start + 4);
    return next < 0 ? text.slice(start) : text.slice(start, next);
  }
  const parametersOf = (cell: string) => (cell.trim() === "—" ? [] : cell.replaceAll("`", "").split(",").map((p) => p.trim().split(":")[0]!.trim()).filter((p) => /^[a-z][A-Za-z0-9]*$/.test(p)));
  const backticked = (text: string) => [...text.matchAll(/`([A-Za-z][A-Za-z0-9_]*)`/g)].map((m) => m[1]!);

  type Row = { list: string; code: string; reason: string | null; parameters: string[] };
  const rows: Row[] = [];
  const kinds: Array<{ kind: string; parameters: string[] }> = [];
  /** Every required catalog key with the catalog it lives in. */
  const required: Array<{ catalog: string; key: string; source: string }> = [];
  for (const list of lists) {
    const text = texts[list]!;
    for (const match of sectionOf(text, "Codes and reasons").matchAll(/^\| `([A-Z][A-Z0-9_]*)` \| (—|`[A-Z][A-Z0-9_]*`) \| ([^|]*) \|/gm)) {
      rows.push({ list, code: match[1]!, reason: match[2] === "—" ? null : match[2]!.replaceAll("`", ""), parameters: parametersOf(match[3]!) });
    }
    for (const match of sectionOf(text, "Record history change kinds").matchAll(/^\| `([A-Za-z]+)` \| ([^|]*) \|/gm)) {
      kinds.push({ kind: match[1]!, parameters: parametersOf(match[2]!) });
    }
    for (const match of sectionOf(text, "Audit actions").matchAll(/^\| `([A-Z][A-Z0-9_]*)` \|/gm)) {
      required.push({ catalog: "audit", key: `audit.action.${match[1]}.label`, source: list }, { catalog: "audit", key: `audit.action.${match[1]}.description`, source: list });
    }
    for (const match of sectionOf(text, "Audit metadata keys").matchAll(/^\| `([A-Za-z0-9_.]+)` \| (—|`[A-Z][A-Z0-9_]*`) \|/gm)) {
      const key = match[2] === "—" ? `audit.metadata.${match[1]}` : `audit.action.${match[2]!.replaceAll("`", "")}.metadata.${match[1]}`;
      required.push({ catalog: "audit", key, source: list });
    }
    const presentationKind: Record<string, [string, string]> = {
      withheldPolicy: ["audit", "audit.policy."],
      descriptionSource: ["audit", "audit.descriptionSource."],
      auditActorName: ["audit", "audit.actorName."],
      historyActorName: ["history", "history.actorName."],
      memberDirectory: ["presentation", "presentation.statement."],
      teamDirectory: ["presentation", "presentation.statement."],
      organizationOverview: ["presentation", "presentation.statement."],
      searchScope: ["presentation", "presentation.statement."],
      formAccess: ["presentation", "presentation.statement."],
    };
    for (const match of sectionOf(text, "Audit and history presentation codes").matchAll(/^\| `([A-Za-z_]+)` \| (\w+) \|/gm)) {
      const code = match[1]!;
      const kind = match[2]!;
      const [catalog, prefix] = kind === "statement" ? (code.startsWith("AUDIT_") || code.startsWith("COMMAND_TIMELINE_") ? ["audit", "audit.statement."] : ["presentation", "presentation.statement."]) : (presentationKind[kind] ?? ["presentation", `presentation.${kind}.`]);
      required.push({ catalog, key: `${prefix}${code}`, source: list });
    }
    for (const match of sectionOf(text, "Authority and Platform Console text codes").matchAll(/^\| `([A-Za-z_]+)` \| (\w+) \|/gm)) {
      required.push({ catalog: "presentation", key: `presentation.authority.${match[2]}.${match[1]}`, source: list });
    }
    const timelineKind: Record<string, string> = { timelineDetailKey: "detailKey", timelineWithheldField: "withheldField", timelineSource: "source", timelineEvidenceBasis: "evidenceBasis", timelineReportedBy: "reportedBy", timelineArchiveState: "archiveState", timelineCommandState: "commandState", timelineKind: "kind", auditReceiptState: "receiptState" };
    for (const match of sectionOf(text, "Security-command timeline and record activity codes").matchAll(/^\| `([A-Za-z0-9_]+)` \| (\w+) \|/gm)) {
      const kind = match[2]!;
      required.push(kind === "statement" ? { catalog: "presentation", key: `presentation.statement.${match[1]}`, source: list } : { catalog: "timeline", key: `timeline.${timelineKind[kind] ?? kind}.${match[1]}`, source: list });
    }
    const forms = sectionOf(text, "Presentation codes (not errors)");
    if (forms) {
      for (const match of forms.matchAll(/^\| `[^`]+`(?:, `[^`]+`)* \| `([A-Z][A-Z0-9_]*)` \|/gm)) {
        required.push({ catalog: "presentation", key: `presentation.publish.${match[1]}`, source: list });
      }
      const notices = /Publish-impact notice codes([\s\S]*?)severities([\s\S]*?)\.\s*\n/.exec(forms);
      for (const code of backticked(notices?.[1] ?? "").filter((c) => /^[A-Z_]+$/.test(c) && c !== "PublishImpactNoticeResponse")) required.push({ catalog: "presentation", key: `presentation.publishNotice.${code}`, source: list });
      for (const code of backticked(notices?.[2] ?? "")) required.push({ catalog: "presentation", key: `presentation.noticeSeverity.${code}`, source: list });
      const comparison = forms.slice(forms.indexOf("Comparison (D9-9a"));
      const targets = /Targets ([\s\S]*?);\s*change types ([\s\S]*?);\s*significance ([\s\S]*?)\./.exec(comparison);
      for (const [index, kind] of [[1, "target"], [2, "changeType"], [3, "significance"]] as const) {
        for (const code of backticked(targets?.[index] ?? "")) required.push({ catalog: "presentation", key: `presentation.comparison.${kind}.${code}`, source: list });
      }
      const aspects = comparison.slice(comparison.indexOf("- Aspects:"), comparison.indexOf("- Value kinds"));
      for (const code of backticked(aspects).filter((c) => c !== "languageCode")) required.push({ catalog: "presentation", key: `presentation.comparison.aspect.${code}`, source: list });
      for (const match of comparison.slice(comparison.indexOf("- Value kinds")).matchAll(/`([A-Z_]+)` \[/g)) required.push({ catalog: "presentation", key: `presentation.comparison.valueKind.${match[1]}`, source: list });
      if (comparison.includes("labelMissing")) required.push({ catalog: "presentation", key: "presentation.comparison.labelMissing", source: list });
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

  it("reads both handoff lists and every section", () => {
    expect(lists).toEqual(expect.arrayContaining(["be-text-codes.md", "be-forms-codes.md"]));
    expect(rows.filter((row) => row.reason !== null).length).toBeGreaterThan(200);
    expect(kinds.length).toBeGreaterThanOrEqual(11);
    for (const prefix of ["audit.action.", "audit.metadata.", "audit.policy.", "audit.statement.", "history.actorName.", "presentation.statement.", "presentation.authority.", "presentation.publish.", "presentation.publishNotice.", "presentation.comparison.aspect.", "presentation.comparison.valueKind.", "timeline.kind.", "timeline.detailKey."]) {
      expect(required.some((item) => item.key.startsWith(prefix)), prefix).toBe(true);
    }
  });

  it("every listed code and reason has en and fr entries; a reason's placeholders are among its listed parameters", async () => {
    const { en, fr } = await shared("errors");
    const missing: string[] = [];
    for (const row of rows) {
      const key = row.reason ? `errors.reason.${row.code}.${row.reason}` : `errors.code.${row.code}`;
      if (!(key in en) || !(key in fr)) {
        missing.push(`${row.list}: ${key}`);
      } else if (row.reason && placeholderNames(en[key]).some((name) => !row.parameters.includes(name))) {
        missing.push(`${row.list}: ${key} uses ${placeholderNames(en[key]).join(",")} but lists ${row.parameters.join(",")}`);
      }
    }
    expect(missing).toEqual([]);
  });

  it("every listed value of a named code parameter (filter codes, contrast pair keys) has an en and fr display name", async () => {
    const { en, fr } = await shared("errors");
    const missing: string[] = [];
    for (const list of lists) {
      for (const match of sectionOf(texts[list]!, "Codes and reasons").matchAll(/^\| `[A-Z][A-Z0-9_]*` \| `[A-Z][A-Z0-9_]*` \| [^|]* \| ([^|]*) \|/gm)) {
        const meaning = match[1]!;
        const lists: Array<[string, string]> = [];
        const filters = /\(filter codes?: (.*)\)\s*$/.exec(meaning.trim());
        if (filters) lists.push(["filter", filters[1]!]);
        const pairs = /pairKey: ([A-Za-z, ]+)$/.exec(meaning.trim());
        if (pairs) lists.push(["pairKey", pairs[1]!]);
        for (const [name, raw] of lists) {
          const codes = raw.replace(/\([^()]*\)/g, "").split(/[,;]/).map((code) => code.trim()).filter((code) => /^[a-z][A-Za-z]*$/.test(code));
          for (const code of codes) {
            const key = `errors.parameter.${name}.${code}`;
            if (!(key in en) || !(key in fr)) missing.push(key);
          }
        }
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

  it("every audit action, metadata key, presentation, statement and Authority text code has en and fr entries", async () => {
    const catalogs: Record<string, { en: Catalog; fr: Catalog }> = {};
    for (const name of new Set(required.map((item) => item.catalog))) catalogs[name] = await shared(name);
    const missing = required.filter(({ catalog, key }) => !(key in catalogs[catalog]!.en) || !(key in catalogs[catalog]!.fr)).map(({ source, key }) => `${source}: ${key}`);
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
