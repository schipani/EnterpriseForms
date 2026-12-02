import { readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";

/**
 * Phase C14 AC-C14-18 (logical spacing; WP-0 §3.4 "Right-to-left form content"): the form content region mirrors in a right-to-left
 * form language because everything drawn inside it uses LOGICAL inline properties — Tailwind `ms-/me-/ps-/pe-/start-/end-/
 * border-s/border-e/rounded-s/rounded-e/text-start/text-end` and CSS `margin-inline-*`, `padding-inline-*`, `inset-inline-*`,
 * `border-inline-*`, `text-align: start|end` — never PHYSICAL left/right ones (`ml-`, `pr-`, `left-`, `border-l`, `rounded-r`,
 * `text-left`, `float-right`, `marginLeft`, `paddingRight`, `textAlign: "left"`, …), which would stay on the same side.
 *
 * Scope: every source of the renderer package (the form region, its controls, repeating sections, the form-language selector), the
 * designer canvas, the shared field controls the renderer draws inside the region (Button, Checkbox, Select, TextInput/TextArea/
 * RequiredMarker in Field) and the web app's in-region message component. Comments are ignored. Exceptions are listed in ALLOWLIST
 * with a justification. Interface chrome outside the form region (the application stays left-to-right, §3.4) and portalled menus
 * and lists (rendered outside the region, in the interface language) are not in scope.
 */

const here = dirname(fileURLToPath(import.meta.url));
const frontendRoot = resolve(here, "../../..");

const SCOPE_DIRECTORIES = ["packages/form-renderer/src"];
const SCOPE_FILES = [
  "packages/form-designer/src/DesignerCanvas.tsx",
  "packages/ui/src/Button.tsx",
  "packages/ui/src/Checkbox.tsx",
  "packages/ui/src/Field.tsx",
  "packages/ui/src/Select.tsx",
  "apps/web/src/features/form-records/components/RegionMessage.tsx",
];

/** `<file>|<utility or property>` → justification. */
const ALLOWLIST: ReadonlyMap<string, string> = new Map([
  // The busy spinner is a circle with one transparent quarter that rotates continuously: which side the gap starts on is invisible.
  ["packages/ui/src/Button.tsx|border-r-transparent", "rotating busy spinner; direction-neutral"],
]);

/** Physical Tailwind utilities (after stripping variants such as `sm:` / `hover:` and a leading `-` or `!`). */
const PHYSICAL_UTILITY = /^(?:m[lr]-|p[lr]-|left-|right-|scroll-[mp][lr]-|border-[lr](?:-|$)|rounded-(?:l|r|tl|tr|bl|br)(?:-|$)|text-(?:left|right)$|float-(?:left|right)$|clear-(?:left|right)$|origin-(?:left|right|top-left|top-right|bottom-left|bottom-right)$|bg-(?:left|right)(?:-|$))/;
/** Physical CSS properties written in JavaScript style objects or CSS text. */
const PHYSICAL_STYLE = /\b(?:margin|padding|border|scrollMargin|scrollPadding|inset)(?:Left|Right)\b|\b(?:margin|padding|border|scroll-margin|scroll-padding)-(?:left|right)\s*:|\btext-?[Aa]lign\s*:\s*["']?(?:left|right)\b|\bfloat\s*:\s*["']?(?:left|right)\b/;
/** `left:`/`right:` keys inside an inline `style={{ … }}` object (positioning). */
const STYLE_OBJECT = /style=\{\{([^}]*)\}\}/g;

function stripComments(source: string): string {
  return source.replace(/\/\*[\s\S]*?\*\//g, (comment) => comment.replace(/[^\n]/g, " ")).replace(/(^|[^:"'`\\])\/\/[^\n]*/g, "$1");
}

/** Class-like tokens: every whitespace-separated word of every string and template literal. */
function utilityTokens(source: string): string[] {
  const tokens: string[] = [];
  for (const literal of source.matchAll(/"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\.)*`/g)) {
    for (const word of literal[0].slice(1, -1).split(/[\s"'`{}$]+/)) {
      const utility = (word.split(":").pop() ?? "").replace(/^[-!]+/, "");
      if (utility) {
        tokens.push(utility);
      }
    }
  }
  return tokens;
}

function physicalUses(source: string): string[] {
  const code = stripComments(source);
  const found = new Set<string>();
  for (const token of utilityTokens(code)) {
    if (PHYSICAL_UTILITY.test(token)) {
      found.add(token);
    }
  }
  for (const line of code.split("\n")) {
    const style = PHYSICAL_STYLE.exec(line);
    if (style) {
      found.add(style[0]);
    }
  }
  for (const match of code.matchAll(STYLE_OBJECT)) {
    const positioned = /\b(left|right)\s*:/.exec(match[1] ?? "");
    if (positioned) {
      found.add(`style ${positioned[1]}:`);
    }
  }
  return [...found];
}

function scopedFiles(): string[] {
  const files: string[] = [...SCOPE_FILES];
  const walk = (directory: string) => {
    for (const entry of readdirSync(join(frontendRoot, directory))) {
      const path = `${directory}/${entry}`;
      if (statSync(join(frontendRoot, path)).isDirectory()) {
        walk(path);
      } else if (/\.(tsx?|css)$/.test(entry) && !/\.test\.tsx?$/.test(entry)) {
        files.push(path);
      }
    }
  };
  SCOPE_DIRECTORIES.forEach(walk);
  return files.sort();
}

describe("right-to-left form content uses logical spacing (AC-C14-18)", () => {
  it("the scanner recognizes physical and logical utilities and styles (self-test)", () => {
    expect(physicalUses(`<p className="ml-2 sm:pr-4 -left-1 hover:border-l-2 rounded-tr-lg text-right float-left" />`).sort()).toEqual(["border-l-2", "float-left", "left-1", "ml-2", "pr-4", "rounded-tr-lg", "text-right"].sort());
    expect(physicalUses(`<div style={{ marginLeft: 4, left: 0 }} />`).sort()).toEqual(["marginLeft", "style left:"].sort());
    expect(physicalUses(`const css = "padding-left: 4px; text-align: right";`).length).toBeGreaterThan(0);
    expect(physicalUses(`<p className="ms-2 pe-4 start-0 end-1 border-s-2 border-line rounded-lg rounded-s-md text-start px-3 space-x-2 prose" />`)).toEqual([]);
    expect(physicalUses(`// a left-to-right comment with ml-2\nconst rule = { left: a, right: b };`)).toEqual([]);
  });

  it("the renderer, the designer canvas and the in-region controls use no physical left/right spacing", () => {
    const files = scopedFiles();
    expect(files.length).toBeGreaterThan(10);
    const violations: string[] = [];
    const used = new Set<string>();
    for (const file of files) {
      for (const use of physicalUses(readFileSync(join(frontendRoot, file), "utf8"))) {
        const key = `${file}|${use}`;
        if (ALLOWLIST.has(key)) {
          used.add(key);
        } else {
          violations.push(`${relative(".", file)}: ${use}`);
        }
      }
    }
    expect(violations, "physical left/right spacing inside the form region — use the logical equivalent (ms-/me-/ps-/pe-/start-/end-/text-start …)").toEqual([]);
    expect([...ALLOWLIST.keys()].filter((key) => !used.has(key)), "stale allowlist entries").toEqual([]);
  });

  it("the renderer marks the region's direction itself and never mirrors with CSS order (§4I, AC-C14-18)", () => {
    const renderer = stripComments(readFileSync(join(frontendRoot, "packages/form-renderer/src/FormRenderer.tsx"), "utf8"));
    expect(renderer).toMatch(/dir=\{text\.region\.dir\}/);
    const tokens = utilityTokens(renderer).filter((token) => /^(?:order-|flex-row-reverse$|flex-col-reverse$|direction-)/.test(token));
    expect(tokens, "no visual reordering or forced direction utilities").toEqual([]);
    expect(renderer).not.toMatch(/\border\s*:/);
  });
});
