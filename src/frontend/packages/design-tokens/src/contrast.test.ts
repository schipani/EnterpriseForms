import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { CONTRAST_PAIR_KEYS, PRODUCT_PAIR_KEYS, contrastRatio, darkProductTokens, darkTheme, defaultTheme, lightProductTokens, meetsContrast, validateProductPairs, validateThemePairs } from "./contrast";

describe("WCAG contrast utilities", () => {
  it("computes the canonical black-on-white ratio", () => {
    expect(contrastRatio("#000000", "#ffffff")).toBeCloseTo(21, 5);
    expect(contrastRatio("#ffffff", "#000000")).toBeCloseTo(21, 5);
  });

  it("accepts the approved near-black primary button", () => {
    expect(meetsContrast("#ffffff", "#111111", "normal-text")).toBe(true);
    expect(contrastRatio("#ffffff", "#111111")).toBeGreaterThan(17);
  });

  it("rejects insufficient text contrast", () => {
    expect(meetsContrast("#777777", "#ffffff", "normal-text")).toBe(false);
    expect(meetsContrast("#777777", "#ffffff", "large-text")).toBe(true);
  });

  it("rejects non-opaque or malformed colors", () => {
    expect(() => contrastRatio("#fff", "#000000")).toThrow();
    expect(() => contrastRatio("#11111180", "#000000")).toThrow();
    expect(() => contrastRatio("red", "#000000")).toThrow();
  });

  it("validates the approved default theme with no failures", () => {
    expect(validateThemePairs(defaultTheme)).toEqual([]);
  });

  it("rejects the PB-14 reference divider colour as a form-control boundary", () => {
    const failures = validateThemePairs({ ...defaultTheme, inputBorder: "#cbd5e1" });
    expect(failures.map((f) => f.pair)).toEqual(["input border vs surface", "input border vs page"]);
  });

  it("reports every failing pair for an inaccessible organization theme", () => {
    const failures = validateThemePairs({ ...defaultTheme, primaryBackground: "#ffcc00", primaryForeground: "#ffffff", focus: "#f8fafc" });
    const pairs = failures.map((f) => f.pair);
    expect(pairs).toContain("primary button label");
    expect(pairs).toContain("focus ring vs surface");
    expect(pairs).toContain("focus ring vs page");
    for (const failure of failures) {
      expect(failure.ratio).toBeLessThan(failure.required);
    }
  });

  it("reports a stable pair key for every failing pair (C14), never only the English name", () => {
    const worst = { ...defaultTheme, primaryForeground: defaultTheme.primaryBackground, secondaryForeground: "#f0f0f0", secondaryBorder: "#f0f0f0", bodyText: "#f0f0f0", mutedText: "#f0f0f0", inputBorder: "#f0f0f0", focus: "#f0f0f0" } as const;
    const failures = validateThemePairs(worst);
    expect(failures.map((f) => f.pairKey)).toEqual([...CONTRAST_PAIR_KEYS]);
    expect(new Set(CONTRAST_PAIR_KEYS).size).toBe(CONTRAST_PAIR_KEYS.length);
  });
});

describe("dark theme (C16)", () => {
  const css = readFileSync(join(import.meta.dirname, "tokens.css"), "utf8");
  const block = (selector: string) => css.slice(css.indexOf(selector)).split("}")[0]!;
  const variables = (selector: string) => Object.fromEntries([...block(selector).matchAll(/--ui-([a-z-]+):\s*(#[0-9a-fA-F]{6})/g)].map((m) => [m[1]!, m[2]!.toLowerCase()]));
  const dark = variables(':root[data-theme="dark"]');
  const light = variables(":root {");

  it("validates every required pair", () => {
    expect(validateThemePairs(darkTheme)).toEqual([]);
  });

  it("keeps the TypeScript dark theme identical to the stylesheet", () => {
    expect(dark["primary-bg"]).toBe(darkTheme.primaryBackground);
    expect(dark["primary-fg"]).toBe(darkTheme.primaryForeground);
    expect(dark["secondary-bg"]).toBe(darkTheme.secondaryBackground);
    expect(dark["secondary-fg"]).toBe(darkTheme.secondaryForeground);
    expect(dark["secondary-border"]).toBe(darkTheme.secondaryBorder);
    expect(dark["page"]).toBe(darkTheme.page);
    expect(dark["surface"]).toBe(darkTheme.surface);
    expect(dark["body-text"]).toBe(darkTheme.bodyText);
    expect(dark["muted-text"]).toBe(darkTheme.mutedText);
    expect(dark["input-border"]).toBe(darkTheme.inputBorder);
    expect(dark["focus"]).toBe(darkTheme.focus);
  });

  it.each([
    ["light", light],
    ["dark", dark],
  ])("keeps danger text, danger fill labels and status tones readable in the %s theme", (_name, v) => {
    expect(meetsContrast(v["danger-text"]!, v["surface"]!, "normal-text")).toBe(true);
    expect(meetsContrast(v["danger-text"]!, v["page"]!, "normal-text")).toBe(true);
    // Danger button: label on the danger-text fill.
    expect(meetsContrast(v["danger-fg"]!, v["danger-text"]!, "normal-text")).toBe(true);
    for (const tone of ["info", "success", "warning", "danger"]) {
      const text = tone === "danger" ? v["danger-surface-text"]! : v[`${tone}-text`]!;
      expect(meetsContrast(text, v[`${tone}-bg`]!, "normal-text")).toBe(true);
      expect(meetsContrast(v[`${tone}-border`]!, v[`${tone}-bg`]!, "essential-nontext")).toBe(true);
    }
  });

  it("rejects the approved light branding default's secondary border in the dark theme", () => {
    // Why branding is validated per theme: the light default (#111111 border on the white surface) disappears on the dark surface.
    expect(validateThemePairs({ ...darkTheme, secondaryBorder: defaultTheme.secondaryBorder }).map((f) => f.pairKey)).toContain("secondaryButtonBorder");
  });
});

describe("UX modernization P0 product roles (hairline, hover, selected, security)", () => {
  const css = readFileSync(join(import.meta.dirname, "tokens.css"), "utf8");
  const block = (selector: string) => css.slice(css.indexOf(selector)).split("}")[0]!;
  const variables = (selector: string) => Object.fromEntries([...block(selector).matchAll(/--ui-([a-z-]+):\s*(#[0-9a-fA-F]{6})/g)].map((m) => [m[1]!, m[2]!.toLowerCase()]));
  const dark = variables(':root[data-theme="dark"]');
  const light = variables(":root {");

  it.each([
    ["light", defaultTheme, lightProductTokens],
    ["dark", darkTheme, darkProductTokens],
  ])("validates every product pair in the %s theme", (_name, theme, product) => {
    expect(validateProductPairs(theme, product)).toEqual([]);
  });

  it.each([
    ["light", light, lightProductTokens],
    ["dark", dark, darkProductTokens],
  ])("keeps the TypeScript %s product tokens identical to the stylesheet", (_name, v, product) => {
    expect(v["hairline"]).toBe(product.hairline);
    expect(v["hover"]).toBe(product.hover);
    expect(v["selected"]).toBe(product.selected);
    expect(v["security"]).toBe(product.security);
    expect(v["security-bg"]).toBe(product.securityBackground);
  });

  it("keeps the hover background distinct from the surface in both themes (a hover that equals the surface is invisible)", () => {
    expect(lightProductTokens.hover).not.toBe(defaultTheme.surface);
    expect(darkProductTokens.hover).not.toBe(darkTheme.surface);
  });

  it("reports a stable pair key for every failing product pair", () => {
    const worst = { ...defaultTheme, bodyText: "#f1f5f9", mutedText: "#f1f5f9", inputBorder: "#f1f5f9", focus: "#f1f5f9" } as const;
    const failures = validateProductPairs(worst, { ...lightProductTokens, security: lightProductTokens.securityBackground, selected: "#f1f5f9" });
    expect(failures.map((f) => f.pairKey)).toEqual([...PRODUCT_PAIR_KEYS]);
    expect(new Set(PRODUCT_PAIR_KEYS).size).toBe(PRODUCT_PAIR_KEYS.length);
  });

  it("the security pair is about 10:1 in light, as the standard states", () => {
    expect(contrastRatio(lightProductTokens.security, lightProductTokens.securityBackground)).toBeGreaterThan(9.5);
  });

  it("every P0 token exists in the light block and the theme-dependent ones in the dark block", () => {
    for (const name of ["text-title", "text-section", "text-body", "space-1", "space-6", "elevation-menu", "z-sticky", "z-panel", "z-dialog", "z-toast", "motion-fast"]) {
      expect(block(":root {")).toContain(`--ui-${name}:`);
    }
    for (const name of ["hairline", "hover", "selected", "security", "security-bg", "elevation-menu"]) {
      expect(block(':root[data-theme="dark"]')).toContain(`--ui-${name}:`);
    }
  });
});
