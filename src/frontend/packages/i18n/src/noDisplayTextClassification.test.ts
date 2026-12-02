import { readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";

/**
 * Source scan (Phase C14 AC-C14-04 and AC-C14-06, client part; WP-0 §3.3): no frontend code classifies an error, an audit or history
 * entry, a regional catalogue item or any other server-produced item by its DISPLAY TEXT. Classification uses stable codes
 * (Problem Details `title` = code, `reason`, `changeKind`, audit action codes, catalogue keys and ids); display text is presentation
 * and may be translated, so a decision taken on it breaks in French and silently changes behaviour when wording changes.
 *
 * The rule, precisely. In every non-test source file of `apps/*\/src` and `packages/*\/src` (interface-text catalogs, generated API
 * clients and declaration files excluded), a TEXT-BEARING VALUE must never be
 *   (R1) compared (`===`, `!==`, `==`, `!=`) with a natural-language string literal,
 *   (R2) searched with `includes`/`startsWith`/`endsWith`/`indexOf`/`lastIndexOf`/`match`/`matchAll`/`search` for a natural-language
 *        string literal,
 *   (R3) tested by a regular-expression literal that contains a word (three or more letters outside a character class),
 *   (R4) switched on with a natural-language `case` literal,
 * and (R5) nothing may be compared with an interface-catalog lookup (`t(…)`, `text(…)`, `lookup(…)`), whatever it is compared with.
 *
 * A text-bearing value is a property or variable named `title`, `detail`, `message`, `label`, `text`, `textContent`, `innerText`,
 * `statusText`, `description`, or any name ending in `DisplayName`, `DisplayText`, `Description`, `Label`, `Title` or `Message`
 * (e.g. `fieldDisplayName`, `optionDisplayText`, `eventDescription`, `countryDisplayName`). A natural-language literal is one with a
 * lower-case letter or a space between letters; a stable code (`"TOO_MANY_RESULTS"`, `"INTEGRITY_QUARANTINE"`), a punctuation or
 * whitespace literal (`"﻿"`, `"<"`) and the empty string are not display text. `typeof x.label === "string"` is a type test.
 * Comments are ignored. The scan is line-based (conservative): a hit that is not classification at all is added to ALLOWLIST below
 * with a justification, never silenced in the code.
 */

const here = dirname(fileURLToPath(import.meta.url));
const frontendRoot = resolve(here, "../../..");

/** Justified exceptions: `<file>:<trimmed source line>` → why it is not classification by display text. Keep empty when possible. */
const ALLOWLIST: ReadonlyMap<string, string> = new Map<string, string>([]);

const TEXT_NAME = String.raw`(?:title|detail|message|label|text|textContent|innerText|statusText|description|[A-Za-z0-9_$]*(?:DisplayName|DisplayText|Description|Label|Title|Message))`;
const STRING = String.raw`(?:"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*'|\x60(?:[^\x60\\$]|\\.)*\x60)`;
const SEARCH = String.raw`(?:includes|startsWith|endsWith|indexOf|lastIndexOf|match|matchAll|search)`;
const NORMALIZE = String.raw`(?:\??\.(?:toLowerCase|toUpperCase|toLocaleLowerCase|toLocaleUpperCase|trim|trimStart|trimEnd|normalize)\(\))*`;

/** `x.title === "…"`, `label !== '…'` (the text-bearing name as the last segment of a member chain, or a bare variable). */
const R1_LEFT = new RegExp(String.raw`(?<![A-Za-z0-9_$])(?:[A-Za-z0-9_$\]\)]\??\.)?(${TEXT_NAME})${NORMALIZE}\s*(?:===|!==|==|!=)\s*(${STRING})`, "g");
/** `"…" === x.title` */
const R1_RIGHT = new RegExp(String.raw`(${STRING})\s*(?:===|!==|==|!=)\s*(?:[A-Za-z0-9_$.?\[\]()]*\.)?(${TEXT_NAME})(?![A-Za-z0-9_$(])`, "g");
/** `x.detail.includes("…")`, `title?.toLowerCase().startsWith('…')` */
const R2 = new RegExp(String.raw`(?<![A-Za-z0-9_$])(${TEXT_NAME})${NORMALIZE}\??\.${SEARCH}\(\s*(${STRING})`, "g");
/** `/not found/i.test(x.message)` */
const R3 = new RegExp(String.raw`(\/(?![*/])(?:[^/\\\n[]|\\.|\[(?:[^\]\\\n]|\\.)*\])+\/[dgimsuyv]*)\.test\(\s*[A-Za-z0-9_$.?\[\]()]*?(${TEXT_NAME})${NORMALIZE}\s*\)`, "g");
/** `x.message.match(/…/)` and friends */
const R3_SEARCH = new RegExp(String.raw`(?<![A-Za-z0-9_$])(${TEXT_NAME})${NORMALIZE}\??\.(?:match|matchAll|search|replace)\(\s*(\/(?![*/])(?:[^/\\\n[]|\\.|\[(?:[^\]\\\n]|\\.)*\])+\/[dgimsuyv]*)`, "g");
const R4_SWITCH = new RegExp(String.raw`switch\s*\(\s*(?:[A-Za-z0-9_$.?\[\]()]*\.)?(${TEXT_NAME})${NORMALIZE}\s*\)`);
const R4_CASE = new RegExp(String.raw`^\s*case\s+(${STRING})\s*:`);
const R5 = /(?:===|!==|==|!=)\s*(?:t|text|lookup)\(\s*["'`]|(?<![A-Za-z0-9_$.])(?:t|text|lookup)\(\s*["'`][^"'`]*["'`]\s*(?:,[^)]*)?\)\s*(?:===|!==|==|!=)/;

/** A literal's value without its quotes. */
function literalValue(literal: string): string {
  // Escape sequences (a byte-order mark, a newline …) are characters, not words.
  return literal.slice(1, -1).replace(/\\(?:u\{[0-9A-Fa-f]+\}|u[0-9A-Fa-f]{4}|x[0-9A-Fa-f]{2}|.)/g, " ");
}

/** Display text: a lower-case letter, or letters separated by a space; codes, punctuation and empty strings are not display text. */
function isNaturalLanguage(value: string): boolean {
  return /\p{Ll}/u.test(value) || /\p{L}\s+\p{L}/u.test(value);
}

/** A regular-expression literal that matches words (three or more letters outside character classes and escapes). */
function regexMatchesWords(literal: string): boolean {
  const body = literal.slice(1, literal.lastIndexOf("/"));
  const flags = literal.slice(literal.lastIndexOf("/") + 1);
  const outside = body.replace(/\\./g, " ").replace(/\[(?:[^\]\\]|\\.)*\]/g, " ");
  return flags.includes("i") ? /\p{L}{3,}/u.test(outside) : /\p{Ll}{3,}|\p{Lu}\p{Ll}{2,}/u.test(outside);
}

/** Removes comments (block, JSX block and line comments), keeping line numbers; `//` inside strings (URLs) is kept. */
function stripComments(source: string): string {
  let out = "";
  let i = 0;
  let quote: string | null = null;
  while (i < source.length) {
    const c = source[i]!;
    const next = source[i + 1];
    if (quote) {
      out += c;
      if (c === "\\") {
        out += next ?? "";
        i += 2;
        continue;
      }
      if (c === quote || (c === "\n" && quote !== "`")) {
        quote = null;
      }
      i++;
      continue;
    }
    if (c === "/" && next === "*") {
      const end = source.indexOf("*/", i + 2);
      const comment = source.slice(i, end === -1 ? source.length : end + 2);
      out += comment.replace(/[^\n]/g, " ");
      i += comment.length;
      continue;
    }
    if (c === "/" && next === "/" && !/[:\\]$/.test(out)) {
      while (i < source.length && source[i] !== "\n") {
        out += " ";
        i++;
      }
      continue;
    }
    if (c === '"' || c === "'" || c === "`") {
      quote = c;
    }
    out += c;
    i++;
  }
  return out;
}

type Finding = { line: number; rule: string; source: string };

/** The classification-by-display-text findings of one source text (pure; exercised by the self-test below). */
function scanSource(source: string): Finding[] {
  const lines = stripComments(source).split("\n");
  const original = source.split("\n");
  const findings: Finding[] = [];
  const add = (index: number, rule: string) => findings.push({ line: index + 1, rule, source: (original[index] ?? "").trim() });
  let switchIndent: number | null = null;
  lines.forEach((line, index) => {
    for (const match of line.matchAll(R1_LEFT)) {
      const before = line.slice(0, match.index);
      if (/typeof\s+[A-Za-z0-9_$.?\[\]()]*$/.test(before)) {
        continue;
      }
      if (isNaturalLanguage(literalValue(match[2]!))) {
        add(index, "R1");
      }
    }
    for (const match of line.matchAll(R1_RIGHT)) {
      if (isNaturalLanguage(literalValue(match[1]!))) {
        add(index, "R1");
      }
    }
    for (const match of line.matchAll(R2)) {
      if (isNaturalLanguage(literalValue(match[2]!))) {
        add(index, "R2");
      }
    }
    for (const match of line.matchAll(R3)) {
      if (regexMatchesWords(match[1]!)) {
        add(index, "R3");
      }
    }
    for (const match of line.matchAll(R3_SEARCH)) {
      if (regexMatchesWords(match[2]!)) {
        add(index, "R3");
      }
    }
    if (R5.test(line)) {
      add(index, "R5");
    }
    if (R4_SWITCH.test(line)) {
      switchIndent = line.search(/\S/);
      return;
    }
    if (switchIndent !== null) {
      const indent = line.search(/\S/);
      if (indent !== -1 && indent <= switchIndent && line.trim().startsWith("}")) {
        switchIndent = null;
        return;
      }
      const label = R4_CASE.exec(line);
      if (label && isNaturalLanguage(literalValue(label[1]!))) {
        add(index, "R4");
      }
    }
  });
  return findings;
}

/** Non-test source files of the frontend workspaces, without interface-text catalogs, generated clients and declarations. */
function sourceFiles(): string[] {
  const roots = ["apps", "packages"].flatMap((top) =>
    readdirSync(join(frontendRoot, top))
      .map((name) => join(frontendRoot, top, name, "src"))
      .filter((path) => {
        try {
          return statSync(path).isDirectory();
        } catch {
          return false;
        }
      }),
  );
  const files: string[] = [];
  const walk = (directory: string) => {
    for (const entry of readdirSync(directory)) {
      const path = join(directory, entry);
      if (statSync(path).isDirectory()) {
        // Interface-text catalogs are display text by definition; generated clients are not hand-written classification code.
        if (entry === "node_modules" || entry === "generated" || entry === "i18n" || entry === "catalogs" || entry === "validationCatalog") {
          continue;
        }
        walk(path);
        continue;
      }
      if (/\.(ts|tsx)$/.test(entry) && !/\.test\.tsx?$/.test(entry) && !entry.endsWith(".d.ts")) {
        files.push(path);
      }
    }
  };
  roots.forEach(walk);
  return files.sort();
}

describe("no classification by display text (AC-C14-04, AC-C14-06)", () => {
  it("the scanner finds each forbidden pattern and accepts code comparisons (self-test)", () => {
    const forbidden = [
      `if (problem.title === "Not Found") {}`,
      `const stale = error.message.includes("precondition failed");`,
      `const denied = presented.detail?.toLowerCase().startsWith("access denied");`,
      `if (/not found/i.test(error.message)) {}`,
      `const hit = entry.eventDescription.match(/Share revoked/);`,
      `const canada = countries.find((country) => country.countryDisplayName === "Canada");`,
      `if ("Record created" === item.label) {}`,
      `if (option.label === t("formRecords.common.documents")) {}`,
      `switch (change.message) {\n  case "Value changed":\n    break;\n}`,
    ];
    for (const sample of forbidden) {
      expect(scanSource(sample), sample).not.toEqual([]);
    }
    const allowed = [
      `if (problem.title === "INTEGRITY_QUARANTINE") {}`,
      `const tooMany = error instanceof Error && error.message === "TOO_MANY_RESULTS";`,
      `const ok = typeof o.displayName === "string";`,
      `const code = typeof problem?.title === "string" && /^[A-Z][A-Z0-9_]{1,80}$/.test(problem.title) ? problem.title : "UNEXPECTED";`,
      `if (/[<>]/.test(values.label)) {}`,
      `const input = text.startsWith("\\uFEFF") ? text.slice(1) : text;`,
      `const index = text.indexOf(SLOT);`,
      `if (text.includes("<")) {}`,
      `// a comment: if (label === "Other") {}`,
      `const url = "https://example.test/path"; // label === "Other"`,
      `if (entry.changeKind === "Created") {}`,
      `if (detail.aspect === "SourceLanguage") {}`,
    ];
    for (const sample of allowed) {
      expect(scanSource(sample), sample).toEqual([]);
    }
  });

  it("no frontend source classifies by display text (explicit, justified allowlist)", () => {
    const files = sourceFiles();
    expect(files.length, "frontend sources found").toBeGreaterThan(100);
    const violations: string[] = [];
    const allowlisted = new Set<string>();
    for (const file of files) {
      const name = relative(frontendRoot, file).replaceAll("\\", "/");
      for (const finding of scanSource(readFileSync(file, "utf8"))) {
        const key = `${name}:${finding.source}`;
        if (ALLOWLIST.has(key)) {
          allowlisted.add(key);
          continue;
        }
        violations.push(`${name}:${finding.line} [${finding.rule}] ${finding.source}`);
      }
    }
    expect(violations, "classification by display text — use the stable code (Problem Details title/reason, changeKind, action code, catalogue key)").toEqual([]);
    // An allowlist entry that no longer matches anything is stale and must be removed.
    expect([...ALLOWLIST.keys()].filter((key) => !allowlisted.has(key)), "stale allowlist entries").toEqual([]);
  });
});
