import { act, render, renderHook } from "@testing-library/react";
import { createElement } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { applyDocumentLanguage, useDocumentLanguage } from "./document";
import { langAttributes, languageDirection, matchSupportedLanguage, renderedInterfaceLanguage, SUPPORTED_LANGUAGES } from "./language";
import { browserLanguageSource, getRenderedLanguage, resetLanguageSource, setLanguageSource, useRenderedLanguage, type LanguageSource } from "./source";

function stubBrowser(languages: string[], language = languages[0] ?? "") {
  vi.stubGlobal("navigator", { ...navigator, languages, language });
}

afterEach(() => {
  vi.unstubAllGlobals();
  resetLanguageSource();
});

describe("language matching and rendering", () => {
  it("lists the ten supported languages in catalog sort order", () => {
    expect(SUPPORTED_LANGUAGES).toEqual(["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"]);
  });

  it("matches the first supported browser language and falls back to English (AC-C14-24)", () => {
    expect(matchSupportedLanguage(["fr-CA", "en"])).toBe("fr");
    expect(matchSupportedLanguage(["ja", "de-AT"])).toBe("de");
    expect(matchSupportedLanguage(["zh-TW"])).toBe("zh-Hans");
    expect(matchSupportedLanguage(["ja"])).toBe("en");
    expect(matchSupportedLanguage([])).toBe("en");
    expect(matchSupportedLanguage(undefined)).toBe("en");
    expect(matchSupportedLanguage(["", "ja-JP"])).toBe("en");
  });

  it("renders French for fr and fr-*, English for everything else", () => {
    expect(renderedInterfaceLanguage("fr")).toBe("fr");
    expect(renderedInterfaceLanguage("fr-CA")).toBe("fr");
    expect(renderedInterfaceLanguage("FR-fr")).toBe("fr");
    for (const other of ["en", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru", "fra", "", null, undefined]) {
      expect(renderedInterfaceLanguage(other)).toBe("en");
    }
  });

  it("gives Arabic a right-to-left direction and every other supported language left-to-right", () => {
    expect(languageDirection("ar")).toBe("rtl");
    expect(languageDirection("ar-EG")).toBe("rtl");
    for (const code of SUPPORTED_LANGUAGES.filter((c) => c !== "ar")) {
      expect(languageDirection(code)).toBe("ltr");
    }
    expect(langAttributes("ar")).toEqual({ lang: "ar", dir: "rtl" });
    expect(langAttributes("fr")).toEqual({ lang: "fr", dir: "ltr" });
  });
});

describe("language source", () => {
  it("uses the browser until an application binds its source; a browser with no supported language renders English", () => {
    stubBrowser(["fr-CA", "en-CA"]);
    expect(getRenderedLanguage()).toBe("fr");
    stubBrowser(["ja"]);
    expect(getRenderedLanguage()).toBe("en");
    stubBrowser([], "");
    expect(getRenderedLanguage()).toBe("en");
    stubBrowser(["es-MX", "fr"]);
    // The browser's first supported language is Spanish, which renders the English interface.
    expect(browserLanguageSource.getLanguage()).toBe("es");
    expect(getRenderedLanguage()).toBe("en");
  });

  it("re-renders subscribers when the bound source changes language and when a new source is bound", () => {
    let language = "en";
    const listeners = new Set<() => void>();
    const source: LanguageSource = { getLanguage: () => language, subscribe: (l) => (listeners.add(l), () => listeners.delete(l)) };
    setLanguageSource(source);
    const { result, unmount } = renderHook(() => useRenderedLanguage());
    expect(result.current).toBe("en");
    act(() => {
      language = "fr";
      for (const listener of listeners) listener();
    });
    expect(result.current).toBe("fr");
    act(() => setLanguageSource({ getLanguage: () => "de", subscribe: () => () => undefined }));
    expect(result.current).toBe("en");
    expect(listeners.size).toBe(0);
    unmount();
  });

  it("keeps <html lang dir> equal to the rendered interface language", () => {
    let language = "fr-CA";
    const listeners = new Set<() => void>();
    setLanguageSource({ getLanguage: () => language, subscribe: (l) => (listeners.add(l), () => listeners.delete(l)) });
    function Shell() {
      useDocumentLanguage();
      return null;
    }
    render(createElement(Shell));
    expect(document.documentElement.lang).toBe("fr");
    expect(document.documentElement.dir).toBe("ltr");
    act(() => {
      language = "ar";
      for (const listener of listeners) listener();
    });
    // An Arabic preference renders the English interface, which is left-to-right.
    expect(document.documentElement.lang).toBe("en");
    expect(document.documentElement.dir).toBe("ltr");
    const element = document.createElement("div");
    applyDocumentLanguage("fr", element);
    expect(element.lang).toBe("fr");
  });
});

describe("language choices (AC-C14-26)", () => {
  it("lists the ten languages in catalog sort order with native names and their own lang/dir", async () => {
    const { languageChoices } = await import("./language");
    const choices = languageChoices();
    expect(choices.map((c) => c.code)).toEqual(["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"]);
    expect(choices.map((c) => c.nativeName)).toEqual(["English", "Français", "Español", "Italiano", "中文（简体）", "Deutsch", "Português", "العربية", "हिन्दी", "Русский"]);
    expect(choices.find((c) => c.code === "ar")).toMatchObject({ lang: "ar", dir: "rtl" });
    expect(languageChoices(["ru", "fr", "xx"]).map((c) => c.code)).toEqual(["fr", "ru"]);
  });
});
