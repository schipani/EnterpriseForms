import { describe, expect, it } from "vitest";
import { createFormatter, formatNumberForInput, sameInvariantNumber, numberSeparators, parseLocaleNumber, resolveFormattingWithNotices, type FormattingCatalogs, type OrganizationRegionalDefaults } from "./formatting";

/**
 * Phase C14b: availability-aware formatting resolution (§4G, WP-0 §3.6, AC-C14b-08), strict locale-aware numeric input for
 * every number preset (OD-C14b-7, §11 #44, AC-C14b-24) and 12h/24h rendering of every date preset.
 */

/** The seven number presets and six date presets of the reference catalogue (RegionalCatalog.cs). */
const NUMBER_PRESETS = [
  { key: "en-ca", tag: "en-CA" },
  { key: "fr-ca", tag: "fr-CA" },
  { key: "en-us", tag: "en-US" },
  { key: "es-mx", tag: "es-MX" },
  { key: "de-de", tag: "de-DE" },
  { key: "fr-fr", tag: "fr-FR" },
  { key: "en-in", tag: "en-IN" },
] as const;
const DATE_PRESETS = [
  { key: "iso-24h", tag: "en-CA", month: "2-digit", cycle: "h23" },
  { key: "iso-12h", tag: "en-CA", month: "2-digit", cycle: "h12" },
  { key: "dmy-24h", tag: "en-GB", month: "2-digit", cycle: "h23" },
  { key: "mdy-12h", tag: "en-US", month: "2-digit", cycle: "h12" },
  { key: "dmy-text-24h", tag: "en-GB", month: "short", cycle: "h23" },
  { key: "mdy-text-12h", tag: "en-US", month: "short", cycle: "h12" },
] as const;

const catalogs: FormattingCatalogs = {
  datePresets: DATE_PRESETS.map((p) => ({ dateFormatPresetKey: p.key, intlLocaleTag: p.tag, monthStyle: p.month, hourCycle: p.cycle })),
  numberPresets: NUMBER_PRESETS.map((p) => ({ numberFormatPresetKey: p.key, intlLocaleTag: p.tag })),
};
const org: OrganizationRegionalDefaults = { defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca" };

/** Deterministic pseudo-random numbers (mulberry32), so a failing case reproduces. */
function random(seed: number): () => number {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let t = state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

describe("availability-aware formatting resolution (§4G)", () => {
  it("a disabled Explicit value formats with the organization default and keeps a notice; the input is unchanged", () => {
    const preferences = { timeZonePreferenceMode: "Explicit", ianaTimeZoneId: "Europe/Rome", dateFormatPreferenceMode: "Explicit", dateFormatPresetKey: "mdy-12h", numberFormatPreferenceMode: "Explicit", numberFormatPresetKey: "de-de", languagePreferenceMode: "Explicit", languageCode: "es" };
    const { settings, notices } = resolveFormattingWithNotices({
      preferences,
      organization: org,
      catalogs,
      browser: { timeZone: "America/Toronto", languages: ["en-CA"] },
      availability: { timeZones: new Set(["America/Toronto", "America/Winnipeg"]), dateFormatPresetKeys: new Set(["iso-24h"]), numberFormatPresetKeys: new Set(["en-ca"]), languages: new Set(["en", "fr"]) },
    });
    expect(settings).toEqual({ timeZone: "America/Toronto", datePreset: { intlLocaleTag: "en-CA", monthStyle: "2-digit", hourCycle: "h23" }, numberLocale: "en-CA", language: "en" });
    expect(notices.map((notice) => `${notice.setting}:${notice.source}:${notice.status}`)).toEqual(["timeZone:Explicit:DisabledByOrganization", "dateFormat:Explicit:DisabledByOrganization", "numberFormat:Explicit:DisabledByOrganization", "language:Explicit:DisabledByOrganization"]);
    expect(preferences.ianaTimeZoneId).toBe("Europe/Rome");
  });

  it("the server's availability status of a stored Explicit value is honoured even without enabled sets", () => {
    const { settings, notices } = resolveFormattingWithNotices({
      preferences: { timeZonePreferenceMode: "Explicit", ianaTimeZoneId: "Europe/Rome", dateFormatPreferenceMode: "OrganizationDefault", numberFormatPreferenceMode: "OrganizationDefault", languagePreferenceMode: "OrganizationDefault" },
      organization: org,
      catalogs,
      browser: { timeZone: "America/Toronto", languages: ["en-CA"] },
      availability: { explicitStatuses: { timeZone: "DisabledByOrganization" } },
    });
    expect(settings.timeZone).toBe("America/Toronto");
    expect(notices).toEqual([{ setting: "timeZone", source: "Explicit", status: "DisabledByOrganization" }]);
  });

  it("BrowserDefault resolving to a disabled zone, preset locale or language uses the organization default with a notice", () => {
    const { settings, notices } = resolveFormattingWithNotices({
      preferences: { timeZonePreferenceMode: "BrowserDefault", dateFormatPreferenceMode: "BrowserDefault", numberFormatPreferenceMode: "BrowserDefault", languagePreferenceMode: "BrowserDefault" },
      organization: org,
      catalogs,
      browser: { timeZone: "Europe/Rome", languages: ["de-DE"] },
      availability: { timeZones: new Set(["America/Toronto"]), dateFormatPresetKeys: new Set(["iso-24h"]), numberFormatPresetKeys: new Set(["en-ca"]), languages: new Set(["en", "fr"]) },
    });
    expect(settings.timeZone).toBe("America/Toronto");
    expect(settings.numberLocale).toBe("en-CA");
    expect(settings.language).toBe("en");
    // No date preset uses de-DE: the browser locale is not a catalogue choice, so date formatting keeps the browser behaviour.
    expect(settings.datePreset.intlLocaleTag).toBe("de-DE");
    expect(notices.map((notice) => notice.setting)).toEqual(["timeZone", "numberFormat", "language"]);
    expect(notices.every((notice) => notice.source === "BrowserDefault")).toBe(true);
  });

  it("enabled values and absent availability information resolve exactly as before", () => {
    const preferences = { timeZonePreferenceMode: "Explicit", ianaTimeZoneId: "America/Winnipeg", dateFormatPreferenceMode: "Explicit", dateFormatPresetKey: "iso-12h", numberFormatPreferenceMode: "BrowserDefault", languagePreferenceMode: "Explicit", languageCode: "fr" };
    const browser = { timeZone: "America/Toronto", languages: ["fr-CA"] };
    const restricted = resolveFormattingWithNotices({ preferences, organization: org, catalogs, browser, availability: { timeZones: new Set(["America/Winnipeg"]), dateFormatPresetKeys: new Set(["iso-12h"]), numberFormatPresetKeys: new Set(["fr-ca"]), languages: new Set(["en", "fr"]) } });
    const open = resolveFormattingWithNotices({ preferences, organization: org, catalogs, browser });
    expect(restricted.notices).toEqual([]);
    expect(restricted.settings).toEqual(open.settings);
  });
});

describe("number separators come from Intl formatToParts", () => {
  it("derives the separators and grouping of every number preset", () => {
    expect(numberSeparators("en-CA")).toMatchObject({ group: ",", decimal: ".", primaryGroupSize: 3, secondaryGroupSize: 3 });
    expect(numberSeparators("de-DE")).toMatchObject({ group: ".", decimal: "," });
    expect(numberSeparators("fr-CA").decimal).toBe(",");
    expect([" ", " ", " "]).toContain(numberSeparators("fr-FR").group);
    expect(numberSeparators("en-IN")).toMatchObject({ group: ",", decimal: ".", primaryGroupSize: 3, secondaryGroupSize: 2 });
  });
});

describe("strict, unambiguous locale-aware numeric input (§11 #44)", () => {
  it("accepts well-formed input per preset and returns the invariant wire value", () => {
    expect(parseLocaleNumber("1,234,567.89", "en-CA")).toEqual({ ok: true, value: "1234567.89" });
    expect(parseLocaleNumber("1 234 567,89", "fr-CA")).toEqual({ ok: true, value: "1234567.89" });
    expect(parseLocaleNumber("1 234 567,89", "fr-FR")).toEqual({ ok: true, value: "1234567.89" });
    expect(parseLocaleNumber("1.234.567,89", "de-DE")).toEqual({ ok: true, value: "1234567.89" });
    expect(parseLocaleNumber("12,34,567.8", "en-IN")).toEqual({ ok: true, value: "1234567.8" });
    expect(parseLocaleNumber("−42", "en-CA")).toEqual({ ok: true, value: "-42" });
    expect(parseLocaleNumber("3.5", "en-CA")).toEqual({ ok: true, value: "3.5" });
    expect(parseLocaleNumber("3,5", "de-DE")).toEqual({ ok: true, value: "3.5" });
    expect(parseLocaleNumber("0.123", "en-CA")).toEqual({ ok: true, value: "0.123" });
    expect(parseLocaleNumber("1.2340", "en-CA")).toEqual({ ok: true, value: "1.2340" });
    expect(parseLocaleNumber("  ", "en-CA")).toEqual({ ok: true, value: "" });
  });

  it("refuses ambiguous input in every preset instead of guessing (1,234 / 1.234)", () => {
    for (const { tag } of NUMBER_PRESETS) {
      for (const text of ["1,234", "1.234", "12,345", "123.456"]) {
        const result = parseLocaleNumber(text, tag);
        expect(result.ok ? `${tag} accepted ${text}` : result.problem === "ambiguous" || result.problem === "invalid" ? "refused" : "?").toBe("refused");
      }
    }
    expect(parseLocaleNumber("1,234", "en-CA")).toEqual({ ok: false, problem: "ambiguous" });
    expect(parseLocaleNumber("1.234", "en-CA")).toEqual({ ok: false, problem: "ambiguous" });
    expect(parseLocaleNumber("1.234", "de-DE")).toEqual({ ok: false, problem: "ambiguous" });
    expect(parseLocaleNumber("1,234", "fr-CA")).toEqual({ ok: false, problem: "ambiguous" });
    expect(parseLocaleNumber("1,234", "en-US", "Integer")).toEqual({ ok: false, problem: "ambiguous" });
  });

  it("refuses misplaced groups, foreign separators, letters and decimals in whole numbers", () => {
    expect(parseLocaleNumber("1,23,456", "en-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("1,234,567", "en-IN")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("1.234,56", "en-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("1 234", "en-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("1.5", "fr-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("12a", "en-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("1e3", "en-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("12.", "en-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("--1", "en-CA")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("3.5", "en-CA", "Integer")).toEqual({ ok: false, problem: "invalid" });
    expect(parseLocaleNumber("٣", "en-CA")).toEqual({ ok: false, problem: "invalid" });
  });

  it("property: what Intl formats for a preset parses back to the same invariant value, or is refused as ambiguous — never reinterpreted", () => {
    for (const { tag } of NUMBER_PRESETS) {
      const next = random(tag.length * 7919);
      for (let index = 0; index < 400; index += 1) {
        const integer = Math.floor(next() * 10 ** (1 + Math.floor(next() * 9)));
        const fractionDigits = Math.floor(next() * 5);
        const fraction = fractionDigits === 0 ? "" : String(Math.floor(next() * 10 ** fractionDigits)).padStart(fractionDigits, "0");
        const negative = next() < 0.3 && (integer > 0 || fraction !== "");
        const invariant = `${negative ? "-" : ""}${integer}${fraction ? `.${fraction}` : ""}`;
        const shown = new Intl.NumberFormat(tag, { useGrouping: true, minimumFractionDigits: fractionDigits, maximumFractionDigits: fractionDigits, numberingSystem: "latn" }).format(Number(invariant)).replace("−", "-");
        const parsed = parseLocaleNumber(shown, tag);
        if (parsed.ok) {
          expect(parsed.value, `${tag} ${shown}`).toBe(invariant);
        } else {
          expect(parsed.problem, `${tag} ${shown}`).toBe("ambiguous");
          expect(/^-?[1-9]\d{0,2}[,.]\d{3}$/.test(shown), `${tag} ${shown}`).toBe(true);
        }
        // What an input shows (no grouping, the preset's decimal separator) always parses back exactly.
        const back = parseLocaleNumber(formatNumberForInput(invariant, tag), tag);
        expect(back.ok, `${tag} input ${invariant}`).toBe(true);
        expect(back.ok && sameInvariantNumber(back.value, invariant), `${tag} input ${invariant}`).toBe(true);
      }
    }
  });
});

describe("12-hour and 24-hour rendering of every date preset", () => {
  const afternoon = "2026-11-03T18:05:00Z"; // 13:05 in Toronto (EST)
  for (const preset of DATE_PRESETS) {
    it(`${preset.key} renders the time with the ${preset.cycle === "h12" ? "12" : "24"}-hour clock`, () => {
      const formatter = createFormatter({ timeZone: "America/Toronto", datePreset: { intlLocaleTag: preset.tag, monthStyle: preset.month, hourCycle: preset.cycle }, numberLocale: "en-CA", language: "en" });
      const time = formatter.instant(afternoon, "time");
      if (preset.cycle === "h12") {
        expect(time).toMatch(/^1:05\s?(PM|pm|p\.m\.)$/);
      } else {
        expect(time).toBe("13:05");
      }
      const midnight = formatter.instant("2026-11-03T05:00:00Z", "time"); // 00:00 in Toronto
      expect(midnight).toMatch(preset.cycle === "h12" ? /^12:00\s?(AM|am|a\.m\.)$/ : /^00:00$/);
      expect(formatter.instant(afternoon, "dateTime")).toContain(preset.cycle === "h12" ? "1:05" : "13:05");
    });
  }
});
