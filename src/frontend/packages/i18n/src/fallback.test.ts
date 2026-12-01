import { describe, expect, it } from "vitest";
import { selectByFallbackChain } from "./fallback";
import { SUPPORTED_LANGUAGES } from "./language";

describe("selectByFallbackChain (§4F chain, AC-C14-10/19)", () => {
  const all = Object.fromEntries(SUPPORTED_LANGUAGES.map((code) => [code, `text-${code}`]));

  it("shows each of the ten languages when it is translated, marked with its own lang and dir", () => {
    for (const code of SUPPORTED_LANGUAGES.filter((c) => c !== "es")) {
      const selected = selectByFallbackChain("texto", "es", all, code);
      expect(selected).toEqual({ text: `text-${code}`, lang: code, dir: code === "ar" ? "rtl" : "ltr", isFallback: false });
    }
    expect(selectByFallbackChain("texto", "es", all, "es")).toEqual({ text: "texto", lang: "es", dir: "ltr", isFallback: false });
  });

  it("matches base and regional variants by primary subtag", () => {
    expect(selectByFallbackChain("Name", "en", { fr: "Nom" }, "fr-CA")).toMatchObject({ text: "Nom", lang: "fr", isFallback: false });
    expect(selectByFallbackChain("Name", "en", { "fr-CA": "Nom" }, "fr")).toMatchObject({ text: "Nom", lang: "fr-CA" });
    expect(selectByFallbackChain("Name", "en", { "zh-Hans": "名称" }, "zh")).toMatchObject({ text: "名称", lang: "zh-Hans" });
    expect(selectByFallbackChain("Nom", "fr-CA", { en: "Name" }, "fr")).toMatchObject({ text: "Nom", lang: "fr-CA", isFallback: false });
  });

  it("falls back to English, then to the source; blank translations do not count", () => {
    // A Spanish-source text viewed in French with only an English translation shows English, marked en.
    expect(selectByFallbackChain("Acusado", "es", { en: "Accused", fr: "  " }, "fr")).toEqual({ text: "Accused", lang: "en", dir: "ltr", isFallback: true });
    expect(selectByFallbackChain("Acusado", "es", { de: "Angeklagter" }, "fr")).toEqual({ text: "Acusado", lang: "es", dir: "ltr", isFallback: true });
    expect(selectByFallbackChain("متهم", "ar", null, "fr")).toEqual({ text: "متهم", lang: "ar", dir: "rtl", isFallback: true });
    expect(selectByFallbackChain("Accused", "en", { fr: "" }, "fr")).toMatchObject({ text: "Accused", lang: "en", isFallback: true });
  });

  it("never shows a translation in the source language itself and handles a missing preference or source language", () => {
    expect(selectByFallbackChain("Nom", "fr", { fr: "Autre", en: "Name" }, "fr")).toMatchObject({ text: "Nom", lang: "fr" });
    expect(selectByFallbackChain("Acusado", "es", { en: "Accused" }, null)).toMatchObject({ text: "Accused", lang: "en", isFallback: false });
    expect(selectByFallbackChain("Name", undefined, { fr: "Nom" }, "fr")).toMatchObject({ text: "Nom", lang: "fr" });
    expect(selectByFallbackChain("Name", undefined, {}, "fr")).toEqual({ text: "Name", lang: undefined, dir: "auto", isFallback: true });
  });
});
