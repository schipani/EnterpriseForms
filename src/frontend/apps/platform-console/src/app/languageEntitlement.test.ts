import { describe, expect, it } from "vitest";
import { forcedLanguages, normalizeSelection, sameSelection, toggleLanguage } from "./languageEntitlement";

const ORDER = ["en", "fr", "es", "it", "zh-Hans"];

describe("permitted-language rules (BL-LANG-01)", () => {
  it("always forces English and the default language", () => {
    expect(forcedLanguages("en")).toEqual(["en"]);
    expect(forcedLanguages("fr")).toEqual(["en", "fr"]);
    expect(forcedLanguages("")).toEqual(["en"]);
  });

  it("keeps the catalogue's order, adds the forced languages and drops unknown codes", () => {
    expect(normalizeSelection(ORDER, ["es", "tlh"], ["en", "fr"])).toEqual(["en", "fr", "es"]);
  });

  it("selects and clears a language but never clears a forced one", () => {
    const forced = forcedLanguages("fr");
    expect(toggleLanguage(ORDER, ["en", "fr"], forced, "zh-Hans", true)).toEqual(["en", "fr", "zh-Hans"]);
    expect(toggleLanguage(ORDER, ["en", "fr", "es"], forced, "es", false)).toEqual(["en", "fr"]);
    expect(toggleLanguage(ORDER, ["en", "fr"], forced, "en", false)).toEqual(["en", "fr"]);
    expect(toggleLanguage(ORDER, ["en", "fr"], forced, "fr", false)).toEqual(["en", "fr"]);
  });

  it("compares selections regardless of order", () => {
    expect(sameSelection(["en", "fr"], ["fr", "en"])).toBe(true);
    expect(sameSelection(["en"], ["en", "fr"])).toBe(false);
  });
});
