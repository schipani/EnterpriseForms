import { getLanguageSource, getRenderedLanguage, resetLanguageSource, subscribeRenderedLanguage } from "@enterpriseforms/i18n";
import { act, renderHook } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  bindConsoleLanguage,
  browserConsoleLanguage,
  chooseConsoleLanguage,
  CONSOLE_LANGUAGE_CHANNEL,
  CONSOLE_LANGUAGE_STORAGE_KEY,
  consoleLanguageSource,
  consoleLocale,
  formatConsoleNumber,
  getConsoleLanguage,
  getConsoleLanguageChoice,
  parseConsoleLanguage,
  readStoredConsoleLanguage,
  reloadConsoleLanguageChoice,
  useConsoleLanguageSync,
} from "./language";

/** In-memory BroadcastChannel: delivers to every other open channel of the same name (never to the sender), like browsers do. */
class FakeBroadcastChannel {
  static open: FakeBroadcastChannel[] = [];
  readonly name: string;
  readonly sent: unknown[] = [];
  private readonly listeners = new Set<(event: MessageEvent) => void>();
  constructor(name: string) {
    this.name = name;
    FakeBroadcastChannel.open.push(this);
  }
  addEventListener(_type: "message", listener: (event: MessageEvent) => void) {
    this.listeners.add(listener);
  }
  removeEventListener(_type: "message", listener: (event: MessageEvent) => void) {
    this.listeners.delete(listener);
  }
  postMessage(data: unknown) {
    this.sent.push(data);
    for (const other of FakeBroadcastChannel.open) {
      if (other !== this && other.name === this.name) {
        for (const listener of other.listeners) listener({ data } as MessageEvent);
      }
    }
  }
  close() {
    FakeBroadcastChannel.open = FakeBroadcastChannel.open.filter((c) => c !== this);
  }
}

function stubBrowser(languages: string[]) {
  vi.stubGlobal("navigator", { ...navigator, languages, language: languages[0] ?? "" });
}

beforeEach(() => {
  window.localStorage.clear();
  FakeBroadcastChannel.open = [];
  vi.stubGlobal("BroadcastChannel", FakeBroadcastChannel);
  stubBrowser(["en-CA"]);
  reloadConsoleLanguageChoice();
});
afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  reloadConsoleLanguageChoice();
  resetLanguageSource();
});

describe("Console language choice: validation", () => {
  it("accepts exactly en and fr", () => {
    expect(parseConsoleLanguage("en")).toBe("en");
    expect(parseConsoleLanguage("fr")).toBe("fr");
    for (const value of ["FR", "fr-CA", "fr ", "de", "es", "", null, undefined, 1, { language: "fr" }]) {
      expect(parseConsoleLanguage(value)).toBeNull();
    }
  });

  it("ignores an invalid stored value and falls back to the browser language", () => {
    for (const stored of ["FR", "fr-CA", "de", "zh-Hans", "<script>", "{\"language\":\"fr\"}"]) {
      window.localStorage.setItem(CONSOLE_LANGUAGE_STORAGE_KEY, stored);
      reloadConsoleLanguageChoice();
      expect(readStoredConsoleLanguage()).toBeNull();
      expect(getConsoleLanguageChoice()).toBeNull();
      expect(getConsoleLanguage()).toBe("en");
    }
  });

  it("treats a storage failure as no choice (read) and still applies a choice in this tab (write)", () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new Error("SecurityError");
    });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("QuotaExceededError");
    });
    reloadConsoleLanguageChoice();
    expect(readStoredConsoleLanguage()).toBeNull();
    expect(getConsoleLanguage()).toBe("en");
    expect(() => chooseConsoleLanguage("fr")).not.toThrow();
    expect(getConsoleLanguage()).toBe("fr");
  });
});

describe("Console language choice: browser default", () => {
  it("defaults from the browser: fr and fr-* render French, anything else English", () => {
    expect(browserConsoleLanguage(["fr-CA", "en"])).toBe("fr");
    expect(browserConsoleLanguage(["fr"])).toBe("fr");
    expect(browserConsoleLanguage(["fr-FR"])).toBe("fr");
    expect(browserConsoleLanguage(["en-US", "fr"])).toBe("en");
    expect(browserConsoleLanguage(["ja"])).toBe("en");
    expect(browserConsoleLanguage([])).toBe("en");
    // The platform's one matching rule: the first supported browser language decides (Spanish renders the English interface).
    expect(browserConsoleLanguage(["es", "fr"])).toBe("en");
  });

  it("uses the browser language while there is no explicit choice, and follows a browser change", () => {
    stubBrowser(["fr-CA"]);
    expect(getConsoleLanguage()).toBe("fr");
    stubBrowser(["ja"]);
    expect(getConsoleLanguage()).toBe("en");
  });

  it("an explicit choice overrides the browser language", () => {
    stubBrowser(["fr-CA"]);
    chooseConsoleLanguage("en");
    expect(getConsoleLanguage()).toBe("en");
  });
});

describe("Console language choice: persistence and switching", () => {
  it("persists the validated code per browser and re-reads it in a fresh tab", () => {
    chooseConsoleLanguage("fr");
    expect(window.localStorage.getItem(CONSOLE_LANGUAGE_STORAGE_KEY)).toBe("fr");
    reloadConsoleLanguageChoice(); // a fresh tab
    expect(getConsoleLanguage()).toBe("fr");
    chooseConsoleLanguage("not-a-language");
    expect(window.localStorage.getItem(CONSOLE_LANGUAGE_STORAGE_KEY)).toBe("fr");
  });

  it("stores only the language code (no other Console value reaches browser storage)", () => {
    chooseConsoleLanguage("fr");
    expect(Object.keys(window.localStorage)).toEqual([CONSOLE_LANGUAGE_STORAGE_KEY]);
  });

  it("drives the rendered language of @enterpriseforms/i18n and notifies subscribers at once", () => {
    bindConsoleLanguage();
    expect(getLanguageSource()).toBe(consoleLanguageSource);
    const listener = vi.fn();
    const unsubscribe = subscribeRenderedLanguage(listener);
    expect(getRenderedLanguage()).toBe("en");
    chooseConsoleLanguage("fr");
    expect(getRenderedLanguage()).toBe("fr");
    expect(listener).toHaveBeenCalled();
    unsubscribe();
  });

  it("formats numbers and picks the locale in the rendered language", () => {
    bindConsoleLanguage();
    stubBrowser(["en-US"]);
    expect(consoleLocale("en")).toBe("en-US");
    expect(consoleLocale("fr")).toBe("fr-CA");
    expect(consoleLocale("fr", ["fr-FR", "en"])).toBe("fr-FR");
    expect(consoleLocale("en", ["fr-CA"])).toBe("en-CA");
    chooseConsoleLanguage("fr");
    expect(formatConsoleNumber(1234.5)).toBe(new Intl.NumberFormat("fr-CA").format(1234.5));
  });
});

describe("Console language choice: cross-tab", () => {
  it("applies a choice announced by another Console tab and ignores anything that is not exactly en or fr", () => {
    const { unmount } = renderHook(() => useConsoleLanguageSync());
    const otherTab = new FakeBroadcastChannel(CONSOLE_LANGUAGE_CHANNEL);
    act(() => otherTab.postMessage("fr"));
    expect(getConsoleLanguage()).toBe("fr");
    for (const message of ["de", "FR", { language: "en" }, { kind: "preferences-changed", organizationId: "x", revision: "1" }, null]) {
      act(() => otherTab.postMessage(message));
      expect(getConsoleLanguage()).toBe("fr");
    }
    act(() => otherTab.postMessage("en"));
    expect(getConsoleLanguage()).toBe("en");
    unmount();
    expect(FakeBroadcastChannel.open.filter((c) => c !== otherTab)).toHaveLength(0);
  });

  it("announces this tab's choice as the bare code on the Console-only channel (no organization scope)", () => {
    renderHook(() => useConsoleLanguageSync());
    const mine = FakeBroadcastChannel.open[0]!;
    expect(mine.name).toBe("ef-console-language");
    chooseConsoleLanguage("fr");
    expect(mine.sent).toEqual(["fr"]);
  });

  it("works without BroadcastChannel (the choice still applies in this tab)", () => {
    vi.stubGlobal("BroadcastChannel", undefined);
    const { unmount } = renderHook(() => useConsoleLanguageSync());
    chooseConsoleLanguage("fr");
    expect(getConsoleLanguage()).toBe("fr");
    unmount();
  });
});
