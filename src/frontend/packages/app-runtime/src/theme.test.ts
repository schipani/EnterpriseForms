import { afterEach, describe, expect, it, vi } from "vitest";
import type { BrandingResponse } from "@enterpriseforms/api-client";
import { applyBranding } from "./branding";
import { applyTheme, readThemePreference, resolveTheme, setThemePreference } from "./theme";

const branding = { organizationDisplayName: "Org", hasLogo: false, logoAlternativeText: null, primaryButtonBackgroundColor: "#111111", primaryButtonForegroundColor: "#FFFFFF", secondaryButtonBackgroundColor: "#FFFFFF", secondaryButtonForegroundColor: "#111111", secondaryButtonBorderColor: "#111111", organizationDefaultTextScalePercent: 100, organizationColorMode: "Light", brandingRevision: 1 } as BrandingResponse;

afterEach(() => {
  window.localStorage.clear();
  vi.unstubAllGlobals();
});

describe("theme preference (C16)", () => {
  it("defaults to System and remembers an explicit choice locally", () => {
    const root = document.createElement("div");
    expect(readThemePreference()).toBe("system");
    expect(setThemePreference("dark", root)).toBe("dark");
    expect(root.dataset.theme).toBe("dark");
    expect(readThemePreference()).toBe("dark");
    setThemePreference("system", root);
    expect(readThemePreference()).toBe("system");
  });

  it("resolves System from the operating-system setting", () => {
    vi.stubGlobal("matchMedia", () => ({ matches: true }));
    expect(resolveTheme("system")).toBe("dark");
    vi.stubGlobal("matchMedia", () => ({ matches: false }));
    expect(resolveTheme("system")).toBe("light");
  });

  it("applies organization branding in the dark theme only when its pairs pass there", () => {
    const root = document.createElement("div");
    applyTheme("dark", root);
    // The light default (near-black border and primary on the dark surface) fails in dark: the dark defaults stay.
    const outcome = applyBranding(branding, 100, root);
    expect(outcome.applied).toBe(false);
    expect(root.style.getPropertyValue("--ui-primary-bg")).toBe("#f8fafc");
    // A branding set that passes in dark is applied.
    const passing = applyBranding({ ...branding, primaryButtonBackgroundColor: "#bfdbfe", primaryButtonForegroundColor: "#0b1220", secondaryButtonBackgroundColor: "#111827", secondaryButtonForegroundColor: "#f3f4f6", secondaryButtonBorderColor: "#94a3b8" }, 100, root);
    expect(passing.applied).toBe(true);
    expect(root.style.getPropertyValue("--ui-primary-bg")).toBe("#bfdbfe");
    // And in light the same near-black branding is applied.
    applyTheme("light", root);
    expect(applyBranding(branding, 100, root).applied).toBe(true);
  });
});
