/**
 * Pure WCAG 2.x contrast utilities (from docs/ui/PB14_COLOR_CONTRAST.reference.ts). Algorithmic validation is one
 * acceptance step only; focus visibility, forced-colors, reflow and human assistive-technology review remain required
 * (ADR-PB-014). This module is not a WCAG/AODA certifier.
 */
export type OpaqueHex = `#${string}`;

export type ContrastKind = "normal-text" | "large-text" | "essential-nontext";

function channelToLinear(value: number): number {
  const normalized = value / 255;
  return normalized <= 0.04045 ? normalized / 12.92 : ((normalized + 0.055) / 1.055) ** 2.4;
}

function rgb(hex: string): [number, number, number] {
  if (!/^#[0-9a-fA-F]{6}$/.test(hex)) {
    throw new Error("Only #RRGGBB opaque colors are permitted");
  }
  return [1, 3, 5].map((offset) => parseInt(hex.slice(offset, offset + 2), 16)) as [number, number, number];
}

export function luminance(hex: string): number {
  const [red, green, blue] = rgb(hex).map(channelToLinear) as [number, number, number];
  return 0.2126 * red + 0.7152 * green + 0.0722 * blue;
}

export function contrastRatio(foregroundHex: string, backgroundHex: string): number {
  const foreground = luminance(foregroundHex);
  const background = luminance(backgroundHex);
  const high = Math.max(foreground, background);
  const low = Math.min(foreground, background);
  return (high + 0.05) / (low + 0.05);
}

export function requiredRatio(kind: ContrastKind): number {
  return kind === "normal-text" ? 4.5 : 3;
}

export function meetsContrast(foreground: string, background: string, kind: ContrastKind): boolean {
  return contrastRatio(foreground, background) + 1e-10 >= requiredRatio(kind);
}

/** Token names an organization theme may override. Anything else is rejected before validation. */
export interface ThemeTokens {
  primaryBackground: OpaqueHex;
  primaryForeground: OpaqueHex;
  secondaryBackground: OpaqueHex;
  secondaryForeground: OpaqueHex;
  secondaryBorder: OpaqueHex;
  page: OpaqueHex;
  surface: OpaqueHex;
  bodyText: OpaqueHex;
  mutedText: OpaqueHex;
  /** Decorative divider; not relied on as a component boundary, so no contrast requirement. */
  border: OpaqueHex;
  /** Boundary of form controls; must reach 3:1 against the surface (WCAG 1.4.11). */
  inputBorder: OpaqueHex;
  focus: OpaqueHex;
}

export const defaultTheme: ThemeTokens = {
  primaryBackground: "#111111",
  primaryForeground: "#ffffff",
  secondaryBackground: "#ffffff",
  secondaryForeground: "#111111",
  secondaryBorder: "#111111",
  page: "#f8fafc",
  surface: "#ffffff",
  bodyText: "#111827",
  mutedText: "#334155",
  border: "#cbd5e1",
  inputBorder: "#64748b",
  focus: "#1d4ed8",
};

/** The approved dark theme (C16); the same values as `:root[data-theme="dark"]` in tokens.css (a test keeps them in step). */
export const darkTheme: ThemeTokens = {
  primaryBackground: "#f8fafc",
  primaryForeground: "#111111",
  secondaryBackground: "#111827",
  secondaryForeground: "#f3f4f6",
  secondaryBorder: "#94a3b8",
  page: "#0b1220",
  surface: "#111827",
  bodyText: "#f3f4f6",
  mutedText: "#cbd5e1",
  border: "#334155",
  inputBorder: "#94a3b8",
  focus: "#93c5fd",
};

export interface ContrastFailure {
  /** Stable code of the pair (C14); the client labels it from its catalog. */
  pairKey: ContrastPairKey;
  /** English description of the pair (deprecated as display text; use `pairKey`). */
  pair: string;
  foreground: string;
  background: string;
  kind: ContrastKind;
  ratio: number;
  required: number;
}

/**
 * Required pairs for any accepted theme. The server performs the same validation before persisting a theme.
 * The focus ring is rendered with a 2px offset (styles.css), so it is evaluated against the surrounding page and
 * surface, not against the button fill. Phase 0 finding: the PB-14 reference `--ui-border` (#cbd5e1) is 1.48:1 on
 * white and cannot be the sole form-control boundary; `inputBorder` was added for that role (design approval pending).
 */
/** Stable codes of the checked pairs (C14); they match the branding catalog keys `organizations.branding.pair.<pairKey>`. */
export const CONTRAST_PAIR_KEYS = [
  "primaryButtonLabel",
  "secondaryButtonLabel",
  "secondaryButtonBorder",
  "bodyTextOnPage",
  "bodyTextOnSurface",
  "mutedTextOnSurface",
  "mutedTextOnPage",
  "inputBorderSurface",
  "inputBorderPage",
  "focusRingSurface",
  "focusRingPage",
] as const;

export type ContrastPairKey = (typeof CONTRAST_PAIR_KEYS)[number];

export function validateThemePairs(theme: ThemeTokens): ContrastFailure[] {
  const checks: Array<[ContrastPairKey, string, string, string, ContrastKind]> = [
    ["primaryButtonLabel", "primary button label", theme.primaryForeground, theme.primaryBackground, "normal-text"],
    ["secondaryButtonLabel", "secondary button label", theme.secondaryForeground, theme.secondaryBackground, "normal-text"],
    ["secondaryButtonBorder", "secondary button border vs surface", theme.secondaryBorder, theme.surface, "essential-nontext"],
    ["bodyTextOnPage", "body text on page", theme.bodyText, theme.page, "normal-text"],
    ["bodyTextOnSurface", "body text on surface", theme.bodyText, theme.surface, "normal-text"],
    ["mutedTextOnSurface", "muted text on surface", theme.mutedText, theme.surface, "normal-text"],
    ["mutedTextOnPage", "muted text on page", theme.mutedText, theme.page, "normal-text"],
    ["inputBorderSurface", "input border vs surface", theme.inputBorder, theme.surface, "essential-nontext"],
    ["inputBorderPage", "input border vs page", theme.inputBorder, theme.page, "essential-nontext"],
    ["focusRingSurface", "focus ring vs surface", theme.focus, theme.surface, "essential-nontext"],
    ["focusRingPage", "focus ring vs page", theme.focus, theme.page, "essential-nontext"],
  ];
  const failures: ContrastFailure[] = [];
  for (const [pairKey, pair, foreground, background, kind] of checks) {
    const ratio = contrastRatio(foreground, background);
    const required = requiredRatio(kind);
    if (ratio + 1e-10 < required) {
      failures.push({ pairKey, pair, foreground, background, kind, ratio, required });
    }
  }
  return failures;
}

/**
 * Fixed product roles added by the UX modernization P0 (proposal 03-visual-design-standard.md section 2). They are never
 * organization-themeable: hover and selected backgrounds carry body and muted text and form-control borders; the security pair
 * marks protection indicators only. One set per theme; `validateProductPairs` checks them against the theme in effect.
 */
export interface ProductTokens {
  hairline: OpaqueHex;
  hover: OpaqueHex;
  selected: OpaqueHex;
  security: OpaqueHex;
  securityBackground: OpaqueHex;
}

export const lightProductTokens: ProductTokens = { hairline: "#e2e8f0", hover: "#f1f5f9", selected: "#eef2ff", security: "#4c1d95", securityBackground: "#f5f3ff" };
export const darkProductTokens: ProductTokens = { hairline: "#1f2937", hover: "#1f2937", selected: "#1e1b4b", security: "#ddd6fe", securityBackground: "#2e1065" };

export const PRODUCT_PAIR_KEYS = [
  "bodyTextOnHover",
  "bodyTextOnSelected",
  "mutedTextOnHover",
  "mutedTextOnSelected",
  "inputBorderHover",
  "inputBorderSelected",
  "focusRingHover",
  "focusRingSelected",
  "securityTextOnSecurityBackground",
  "securityTextOnSurface",
  "securityTextOnPage",
  "securityBorderSecurityBackground",
] as const;

export type ProductPairKey = (typeof PRODUCT_PAIR_KEYS)[number];

export interface ProductContrastFailure {
  pairKey: ProductPairKey;
  foreground: string;
  background: string;
  kind: ContrastKind;
  ratio: number;
  required: number;
}

/** The product roles against a theme (default or an accepted organization theme): every pair must pass in light and in dark. */
export function validateProductPairs(theme: ThemeTokens, product: ProductTokens): ProductContrastFailure[] {
  const checks: Array<[ProductPairKey, string, string, ContrastKind]> = [
    ["bodyTextOnHover", theme.bodyText, product.hover, "normal-text"],
    ["bodyTextOnSelected", theme.bodyText, product.selected, "normal-text"],
    ["mutedTextOnHover", theme.mutedText, product.hover, "normal-text"],
    ["mutedTextOnSelected", theme.mutedText, product.selected, "normal-text"],
    ["inputBorderHover", theme.inputBorder, product.hover, "essential-nontext"],
    ["inputBorderSelected", theme.inputBorder, product.selected, "essential-nontext"],
    ["focusRingHover", theme.focus, product.hover, "essential-nontext"],
    ["focusRingSelected", theme.focus, product.selected, "essential-nontext"],
    ["securityTextOnSecurityBackground", product.security, product.securityBackground, "normal-text"],
    ["securityTextOnSurface", product.security, theme.surface, "normal-text"],
    ["securityTextOnPage", product.security, theme.page, "normal-text"],
    ["securityBorderSecurityBackground", product.security, product.securityBackground, "essential-nontext"],
  ];
  const failures: ProductContrastFailure[] = [];
  for (const [pairKey, foreground, background, kind] of checks) {
    const ratio = contrastRatio(foreground, background);
    const required = requiredRatio(kind);
    if (ratio + 1e-10 < required) {
      failures.push({ pairKey, foreground, background, kind, ratio, required });
    }
  }
  return failures;
}
