/**
 * The one client-side date, time and number formatting resolver (C8 M3, CLAUDE.md §4E).
 *
 * Presentation only: stored instants are UTC and date-only values are `yyyy-MM-dd`; nothing here changes, shifts or
 * reinterprets stored data. This is the ONLY module allowed to call `Intl.DateTimeFormat`, `Intl.NumberFormat` or
 * `toLocale*String` (an ESLint rule enforces it), so every screen resolves organization → personal → browser identically.
 *
 * Resolution, independently for time zone, date format, number format and language:
 *   Explicit (a catalog key the user chose) > OrganizationDefault (the active organization's setting) > BrowserDefault
 *   (the browser's own value, never mistaken for an organization value) > invariant fallback.
 * A mode of BrowserDefault uses the browser; a missing preference row means OrganizationDefault.
 */

import { SUPPORTED_LANGUAGES, matchSupportedLanguage, readBrowserLanguages, renderedInterfaceLanguage, type LanguageSource } from "@enterpriseforms/i18n";

export type PreferenceMode = "OrganizationDefault" | "BrowserDefault" | "Explicit";

/** Structured date/time options of a catalog preset: every client formats from the same locale tag and options (never a free-form pattern). */
export type DatePresetSpec = { intlLocaleTag: string; monthStyle: "2-digit" | "short"; hourCycle: "h23" | "h12" };

export type FormattingSettings = {
  /** Valid IANA zone, e.g. America/Toronto. */
  timeZone: string;
  datePreset: DatePresetSpec;
  /** BCP 47 locale tag for digit grouping and the decimal separator. */
  numberLocale: string;
  /** One of the ten supported UI languages (BCP 47). */
  language: string;
};

export type RegionalPreferenceInput = {
  timeZonePreferenceMode: string;
  ianaTimeZoneId?: string | null;
  dateFormatPreferenceMode: string;
  dateFormatPresetKey?: string | null;
  numberFormatPreferenceMode: string;
  numberFormatPresetKey?: string | null;
  languagePreferenceMode: string;
  languageCode?: string | null;
};

export type OrganizationRegionalDefaults = {
  defaultIanaTimeZoneId: string;
  defaultLanguageCode: string;
  defaultDateFormatPresetKey: string;
  defaultNumberFormatPresetKey: string;
};

export type FormattingCatalogs = {
  datePresets: ReadonlyArray<{ dateFormatPresetKey: string; intlLocaleTag: string; monthStyle: string; hourCycle: string }>;
  numberPresets: ReadonlyArray<{ numberFormatPresetKey: string; intlLocaleTag: string }>;
};

export type BrowserEnvironment = { timeZone?: string | undefined; languages: readonly string[] };

/** The ten supported languages (one list, owned by `packages/i18n`). */
export { SUPPORTED_LANGUAGES };

/** Invariant fallback when nothing else resolves: Canada-first, unambiguous ISO order, 24-hour clock. */
export const FALLBACK_SETTINGS: FormattingSettings = {
  timeZone: "America/Toronto",
  datePreset: { intlLocaleTag: "en-CA", monthStyle: "2-digit", hourCycle: "h23" },
  numberLocale: "en-CA",
  language: "en",
};

export function isValidTimeZone(id: string | null | undefined): id is string {
  // Area/Location identifiers only: the runtime also accepts legacy aliases such as "EST" and "PST8PDT", which are not valid choices.
  // "UTC" itself is what many browsers and servers report for Coordinated Universal Time and is a valid choice.
  if (!id || !(id === "UTC" || /^[A-Z][A-Za-z_]*\/[A-Za-z0-9_+\-/]+$/.test(id))) {
    return false;
  }
  try {
    new Intl.DateTimeFormat("en", { timeZone: id }).format(0);
    return true;
  } catch {
    return false;
  }
}

/** What the browser itself reports. Isolated so tests can supply it; never persisted. */
export function readBrowserEnvironment(): BrowserEnvironment {
  let timeZone: string | undefined;
  try {
    timeZone = new Intl.DateTimeFormat().resolvedOptions().timeZone || undefined;
  } catch {
    timeZone = undefined;
  }
  return { timeZone, languages: readBrowserLanguages() };
}

function browserHourCycle(locale: string): "h23" | "h12" {
  try {
    const cycle = new Intl.DateTimeFormat(locale, { hour: "numeric" }).resolvedOptions().hourCycle;
    return cycle === "h11" || cycle === "h12" ? "h12" : "h23";
  } catch {
    return "h23";
  }
}

/** The browser's first supported language, else `en` (the single matching rule of `packages/i18n`). */
function supportedLanguageFor(languages: readonly string[]): string {
  return matchSupportedLanguage(languages);
}

function specFor(catalogs: FormattingCatalogs | undefined, key: string | null | undefined): DatePresetSpec | undefined {
  const preset = catalogs?.datePresets.find((p) => p.dateFormatPresetKey === key);
  if (!preset) {
    return undefined;
  }
  return { intlLocaleTag: preset.intlLocaleTag, monthStyle: preset.monthStyle === "short" ? "short" : "2-digit", hourCycle: preset.hourCycle === "h12" ? "h12" : "h23" };
}

function numberLocaleFor(catalogs: FormattingCatalogs | undefined, key: string | null | undefined): string | undefined {
  return catalogs?.numberPresets.find((p) => p.numberFormatPresetKey === key)?.intlLocaleTag;
}

/** The four independently resolved settings (CLAUDE.md §4E/§4F). */
export type FormattingSetting = "timeZone" | "dateFormat" | "numberFormat" | "language";

/**
 * Organization availability of the formatting choices (Phase C14b, CLAUDE.md §4G). Each set holds the organization-enabled
 * values of one setting (IANA zone ids, date and number preset keys, language codes); an absent set means no availability
 * information (nothing is restricted). `explicitStatuses` are the server's availability statuses of the user's stored Explicit
 * values (`UserPreferencesResponse.*AvailabilityStatus`).
 */
export type FormattingAvailability = {
  timeZones?: ReadonlySet<string> | undefined;
  dateFormatPresetKeys?: ReadonlySet<string> | undefined;
  numberFormatPresetKeys?: ReadonlySet<string> | undefined;
  languages?: ReadonlySet<string> | undefined;
  explicitStatuses?: Partial<Record<FormattingSetting, string | null | undefined>> | undefined;
};

/**
 * A setting whose chosen value cannot be used because the organization disabled it (§4G): an Explicit value, or the value the
 * browser reports under BrowserDefault. The stored mode and value are unchanged; formatting uses the organization default meanwhile.
 */
export type FormattingNotice = { setting: FormattingSetting; source: "Explicit" | "BrowserDefault"; status: string };

const isUnavailable = (status: string | null | undefined) => status !== null && status !== undefined && status !== "" && status !== "Available";

type ResolveInput = {
  preferences?: RegionalPreferenceInput | null | undefined;
  organization?: OrganizationRegionalDefaults | null | undefined;
  catalogs?: FormattingCatalogs | undefined;
  browser?: BrowserEnvironment | undefined;
  availability?: FormattingAvailability | undefined;
};

/**
 * Resolves the four settings. `preferences` null means "no row": every mode is OrganizationDefault. A value that is not valid
 * (an unknown key, a zone this runtime cannot format) never wins: resolution falls through to the next source.
 */
export function resolveFormatting(input: ResolveInput): FormattingSettings {
  return resolveFormattingWithNotices(input).settings;
}

/**
 * `resolveFormatting` plus the notices of Phase C14b (§4G, WP-0 §3.6): an Explicit value the organization disabled, or a
 * BrowserDefault that resolves to a disabled zone, preset or language, is not used — the organization default formats meanwhile —
 * and a notice names the setting. The stored preference is never changed here. A browser locale is "disabled" for date or number
 * formatting when the catalogue has presets of that locale tag and none of them is enabled; a locale no preset describes is not a
 * catalogue choice and keeps the browser behaviour.
 */
export function resolveFormattingWithNotices(input: ResolveInput): { settings: FormattingSettings; notices: FormattingNotice[] } {
  const preferences = input.preferences ?? null;
  const org = input.organization ?? null;
  const browser = input.browser ?? readBrowserEnvironment();
  const browserLocale = browser.languages[0] ?? FALLBACK_SETTINGS.numberLocale;
  const availability = input.availability;
  const notices: FormattingNotice[] = [];
  const explicitDisabled = (setting: FormattingSetting, value: string | null | undefined, enabled: ReadonlySet<string> | undefined) =>
    isUnavailable(availability?.explicitStatuses?.[setting]) || (enabled !== undefined && value !== null && value !== undefined && !enabled.has(value));
  const explicitStatus = (setting: FormattingSetting) => {
    const status = availability?.explicitStatuses?.[setting];
    return isUnavailable(status) ? (status as string) : "DisabledByOrganization";
  };
  const note = (setting: FormattingSetting, source: FormattingNotice["source"], status: string) => notices.push({ setting, source, status });

  const orgZone = isValidTimeZone(org?.defaultIanaTimeZoneId) ? org.defaultIanaTimeZoneId : undefined;
  const timeZone = ((): string => {
    const mode = preferences?.timeZonePreferenceMode ?? "OrganizationDefault";
    if (mode === "Explicit" && isValidTimeZone(preferences?.ianaTimeZoneId)) {
      if (explicitDisabled("timeZone", preferences.ianaTimeZoneId, availability?.timeZones)) {
        note("timeZone", "Explicit", explicitStatus("timeZone"));
        return orgZone ?? FALLBACK_SETTINGS.timeZone;
      }
      return preferences.ianaTimeZoneId;
    }
    if (mode === "BrowserDefault" && isValidTimeZone(browser.timeZone)) {
      if (availability?.timeZones !== undefined && !availability.timeZones.has(browser.timeZone)) {
        note("timeZone", "BrowserDefault", "DisabledByOrganization");
        return orgZone ?? FALLBACK_SETTINGS.timeZone;
      }
      return browser.timeZone;
    }
    return orgZone ?? (isValidTimeZone(browser.timeZone) ? browser.timeZone : FALLBACK_SETTINGS.timeZone);
  })();

  // A browser locale is a disabled catalogue choice when presets of that tag exist and none is enabled.
  const browserPresetDisabled = (presets: ReadonlyArray<{ key: string; intlLocaleTag: string }>, enabled: ReadonlySet<string> | undefined) => {
    if (enabled === undefined) {
      return false;
    }
    const matching = presets.filter((preset) => preset.intlLocaleTag.toLowerCase() === browserLocale.toLowerCase());
    return matching.length > 0 && !matching.some((preset) => enabled.has(preset.key));
  };

  const orgDate = specFor(input.catalogs, org?.defaultDateFormatPresetKey);
  const datePreset = ((): DatePresetSpec => {
    const mode = preferences?.dateFormatPreferenceMode ?? "OrganizationDefault";
    const explicit = mode === "Explicit" ? specFor(input.catalogs, preferences?.dateFormatPresetKey) : undefined;
    if (explicit) {
      if (explicitDisabled("dateFormat", preferences?.dateFormatPresetKey, availability?.dateFormatPresetKeys)) {
        note("dateFormat", "Explicit", explicitStatus("dateFormat"));
        return orgDate ?? FALLBACK_SETTINGS.datePreset;
      }
      return explicit;
    }
    if (mode === "BrowserDefault") {
      if (browserPresetDisabled((input.catalogs?.datePresets ?? []).map((p) => ({ key: p.dateFormatPresetKey, intlLocaleTag: p.intlLocaleTag })), availability?.dateFormatPresetKeys)) {
        note("dateFormat", "BrowserDefault", "DisabledByOrganization");
        return orgDate ?? FALLBACK_SETTINGS.datePreset;
      }
      return { intlLocaleTag: browserLocale, monthStyle: "2-digit", hourCycle: browserHourCycle(browserLocale) };
    }
    return orgDate ?? FALLBACK_SETTINGS.datePreset;
  })();

  const orgNumber = numberLocaleFor(input.catalogs, org?.defaultNumberFormatPresetKey);
  const numberLocale = ((): string => {
    const mode = preferences?.numberFormatPreferenceMode ?? "OrganizationDefault";
    const explicit = mode === "Explicit" ? numberLocaleFor(input.catalogs, preferences?.numberFormatPresetKey) : undefined;
    if (explicit) {
      if (explicitDisabled("numberFormat", preferences?.numberFormatPresetKey, availability?.numberFormatPresetKeys)) {
        note("numberFormat", "Explicit", explicitStatus("numberFormat"));
        return orgNumber ?? FALLBACK_SETTINGS.numberLocale;
      }
      return explicit;
    }
    if (mode === "BrowserDefault") {
      if (browserPresetDisabled((input.catalogs?.numberPresets ?? []).map((p) => ({ key: p.numberFormatPresetKey, intlLocaleTag: p.intlLocaleTag })), availability?.numberFormatPresetKeys)) {
        note("numberFormat", "BrowserDefault", "DisabledByOrganization");
        return orgNumber ?? FALLBACK_SETTINGS.numberLocale;
      }
      return browserLocale;
    }
    return orgNumber ?? FALLBACK_SETTINGS.numberLocale;
  })();

  const orgLanguage = SUPPORTED_LANGUAGES.includes(org?.defaultLanguageCode as (typeof SUPPORTED_LANGUAGES)[number]) ? (org!.defaultLanguageCode as string) : FALLBACK_SETTINGS.language;
  const language = ((): string => {
    const mode = preferences?.languagePreferenceMode ?? "OrganizationDefault";
    if (mode === "Explicit" && SUPPORTED_LANGUAGES.includes(preferences?.languageCode as (typeof SUPPORTED_LANGUAGES)[number])) {
      if (explicitDisabled("language", preferences?.languageCode, availability?.languages)) {
        note("language", "Explicit", explicitStatus("language"));
        return orgLanguage;
      }
      return preferences!.languageCode as string;
    }
    if (mode === "BrowserDefault") {
      const matched = supportedLanguageFor(browser.languages);
      if (availability?.languages !== undefined && !availability.languages.has(matched)) {
        note("language", "BrowserDefault", "DisabledByOrganization");
        return orgLanguage;
      }
      return matched;
    }
    return orgLanguage;
  })();

  return { settings: { timeZone, datePreset, numberLocale, language }, notices };
}

export type InstantStyle = "dateTime" | "date" | "time";

export type Formatter = {
  readonly settings: FormattingSettings;
  /** An exact instant (ISO 8601 with offset, epoch ms or Date) shown in the effective time zone. Invalid input returns the empty marker. */
  instant(value: string | number | Date | null | undefined, style?: InstantStyle, options?: { seconds?: boolean }): string;
  /** The calendar date an instant falls on in the effective time zone. */
  date(value: string | number | Date | null | undefined): string;
  /** A date-only value (`yyyy-MM-dd`) shown with the date preset's order. It is never shifted by any time zone. */
  dateOnly(value: string | null | undefined): string;
  /** Long human date (weekday, month name) for headings, in the effective zone and the rendered interface language (C14 §3.1). */
  longDate(value: string | number | Date): string;
  /** A short calendar label for a chart axis (`yyyy-MM-dd` already in its zone). Never shifted. */
  calendarDate(isoDate: string, style?: "short" | "long"): string;
  number(value: number | string | null | undefined, options?: { minimumFractionDigits?: number; maximumFractionDigits?: number }): string;
};

const EMPTY = "—";

function toDate(value: string | number | Date | null | undefined): Date | null {
  if (value === null || value === undefined || value === "") {
    return null;
  }
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}

export function createFormatter(settings: FormattingSettings): Formatter {
  const { timeZone, datePreset, numberLocale } = settings;
  const dateParts: Intl.DateTimeFormatOptions = { year: "numeric", month: datePreset.monthStyle, day: "2-digit" };
  const timeParts = (seconds: boolean): Intl.DateTimeFormatOptions => ({ hour: datePreset.hourCycle === "h12" ? "numeric" : "2-digit", minute: "2-digit", ...(seconds ? { second: "2-digit" } : {}), hourCycle: datePreset.hourCycle });
  const cache = new Map<string, Intl.DateTimeFormat>();
  const build = (key: string, options: Intl.DateTimeFormatOptions, locale = datePreset.intlLocaleTag) => {
    const cacheKey = `${locale}|${key}`;
    let format = cache.get(cacheKey);
    if (!format) {
      try {
        format = new Intl.DateTimeFormat(locale, { ...options, timeZone });
      } catch {
        format = new Intl.DateTimeFormat(FALLBACK_SETTINGS.datePreset.intlLocaleTag, { ...options, timeZone });
      }
      cache.set(cacheKey, format);
    }
    return format;
  };
  const numberCache = new Map<string, Intl.NumberFormat>();

  return {
    settings,
    instant(value, style = "dateTime", options) {
      const date = toDate(value);
      if (!date) {
        return EMPTY;
      }
      const seconds = options?.seconds === true;
      if (style === "date") {
        return build("date", dateParts).format(date);
      }
      if (style === "time") {
        return build(`time${seconds}`, timeParts(seconds)).format(date);
      }
      return build(`dateTime${seconds}`, { ...dateParts, ...timeParts(seconds) }).format(date);
    },
    date(value) {
      const date = toDate(value);
      return date ? build("date", dateParts).format(date) : EMPTY;
    },
    dateOnly(value) {
      const match = value ? /^(\d{4})-(\d{2})-(\d{2})$/.exec(value) : null;
      if (!match) {
        return value || EMPTY;
      }
      // Noon UTC formatted in UTC: the calendar date is identical in every zone and at every DST boundary.
      const noon = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3]), 12));
      return new Intl.DateTimeFormat(datePreset.intlLocaleTag, { ...dateParts, timeZone: "UTC" }).format(noon);
    },
    longDate(value) {
      const date = toDate(value);
      return date ? build("longDate", { weekday: "long", year: "numeric", month: "long", day: "numeric" }, renderedInterfaceLanguage(settings.language)).format(date) : EMPTY;
    },
    calendarDate(isoDate, style = "short") {
      const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(isoDate);
      if (!match) {
        return isoDate;
      }
      const noon = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3]), 12));
      return new Intl.DateTimeFormat(datePreset.intlLocaleTag, style === "short" ? { month: "short", day: "numeric", timeZone: "UTC" } : { year: "numeric", month: "short", day: "numeric", timeZone: "UTC" }).format(noon);
    },
    number(value, options) {
      if (value === null || value === undefined || value === "") {
        return "";
      }
      const numeric = typeof value === "number" ? value : Number(value);
      if (!Number.isFinite(numeric)) {
        return String(value);
      }
      const key = `${options?.minimumFractionDigits ?? ""}|${options?.maximumFractionDigits ?? ""}`;
      let format = numberCache.get(key);
      if (!format) {
        try {
          format = new Intl.NumberFormat(numberLocale, options);
        } catch {
          format = new Intl.NumberFormat(FALLBACK_SETTINGS.numberLocale, options);
        }
        numberCache.set(key, format);
      }
      return format.format(numeric);
    },
  };
}

// ---------------------------------------------------------------------------------------------------------------------
// Time zones: offsets for display, and local date-time entry with explicit DST gap / fold handling.
// ---------------------------------------------------------------------------------------------------------------------

/** The zone's UTC offset in minutes at an instant (positive east of UTC). Derived from tzdb through Intl, never from a stored offset. */
export function zoneOffsetMinutes(timeZone: string, instant: Date): number {
  const parts = new Intl.DateTimeFormat("en-US", { timeZone, hourCycle: "h23", year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit" }).formatToParts(instant);
  const get = (type: string) => Number(parts.find((p) => p.type === type)?.value);
  const asUtc = Date.UTC(get("year"), get("month") - 1, get("day"), get("hour") % 24, get("minute"), get("second"));
  return Math.round((asUtc - Math.floor(instant.getTime() / 1000) * 1000) / 60000);
}

/**
 * The localized generic name of a time zone (e.g. "Eastern Time" / « heure de l'Est ») in `language` (default: the rendered
 * interface language), from the browser's own CLDR data (no service); undefined when the runtime has none. Display only: the stored
 * value is always the IANA id, which callers show beside the name (C14 §3.3).
 */
export function timeZoneGenericName(ianaTimeZoneId: string, language: string = renderedInterfaceLanguage(active.settings.language), instant: Date = new Date()): string | undefined {
  if (!isValidTimeZone(ianaTimeZoneId)) {
    return undefined;
  }
  try {
    const part = new Intl.DateTimeFormat(language, { timeZone: ianaTimeZoneId, timeZoneName: "longGeneric" }).formatToParts(instant).find((p) => p.type === "timeZoneName");
    return part?.value || undefined;
  } catch {
    return undefined;
  }
}

/** Display-only label such as "UTC−05:00" for the offset in force at the reference instant (it changes with DST, so it is never stored). */
export function zoneOffsetLabel(timeZone: string, instant: Date): string {
  const minutes = zoneOffsetMinutes(timeZone, instant);
  const sign = minutes < 0 ? "−" : "+";
  const abs = Math.abs(minutes);
  return `UTC${sign}${String(Math.floor(abs / 60)).padStart(2, "0")}:${String(abs % 60).padStart(2, "0")}`;
}

export type LocalDateTime = { year: number; month: number; day: number; hour: number; minute: number; second?: number };

export type LocalToInstant =
  | { kind: "ok"; instant: Date }
  /** The wall-clock time does not exist (spring-forward gap): the caller must reject it with a helpful message. */
  | { kind: "gap" }
  /** The wall-clock time occurs twice (fall-back fold): the caller must disambiguate; it is never chosen silently. */
  | { kind: "ambiguous"; earlier: Date; later: Date };

/** Converts a local wall-clock time in an IANA zone to an exact instant, reporting DST gaps and folds explicitly. */
export function localDateTimeToInstant(local: LocalDateTime, timeZone: string): LocalToInstant {
  const wall = Date.UTC(local.year, local.month - 1, local.day, local.hour, local.minute, local.second ?? 0);
  const offsets = new Set<number>();
  for (const probe of [-36, -12, 12, 36]) {
    offsets.add(zoneOffsetMinutes(timeZone, new Date(wall + probe * 3600_000)));
  }
  const valid = [...offsets]
    .map((offset) => new Date(wall - offset * 60_000))
    .filter((candidate) => zoneOffsetMinutes(timeZone, candidate) * 60_000 === wall - candidate.getTime())
    .sort((a, b) => a.getTime() - b.getTime());
  if (valid.length === 0) {
    return { kind: "gap" };
  }
  if (valid.length === 1) {
    return { kind: "ok", instant: valid[0]! };
  }
  return { kind: "ambiguous", earlier: valid[0]!, later: valid[valid.length - 1]! };
}

/** The wall-clock fields an instant has in a zone (for an edit field that shows an exact instant). */
export function instantToLocalDateTime(instant: Date, timeZone: string): LocalDateTime {
  const parts = new Intl.DateTimeFormat("en-US", { timeZone, hourCycle: "h23", year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit" }).formatToParts(instant);
  const get = (type: string) => Number(parts.find((p) => p.type === type)?.value);
  return { year: get("year"), month: get("month"), day: get("day"), hour: get("hour") % 24, minute: get("minute"), second: get("second") };
}

// ---------------------------------------------------------------------------------------------------------------------
// The active formatter for the current session. The app shell sets it; components read it with `useFormatter` (a store).
// ---------------------------------------------------------------------------------------------------------------------

let active: Formatter = createFormatter(FALLBACK_SETTINGS);
let version = 0;
const listeners = new Set<() => void>();

/** Replaces the session's effective settings (called by the app shell when preferences or organization defaults change). */
export function setActiveFormatting(settings: FormattingSettings): void {
  const current = active.settings;
  if (JSON.stringify(current) === JSON.stringify(settings)) {
    return;
  }
  active = createFormatter(settings);
  version += 1;
  for (const listener of listeners) {
    listener();
  }
}

export function getActiveFormatter(): Formatter {
  return active;
}

export function subscribeFormatting(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export function getFormattingVersion(): number {
  return version;
}

/**
 * Settings before a signed-in user's preferences are known (pre-sign-in pages, loading, a new organization context): the
 * invariant fallback with the browser's first supported language, so pre-sign-in pages follow the browser (C14 §3.1) and a
 * browser with no supported language renders English (AC-C14-24).
 */
export function browserFallbackSettings(browser: BrowserEnvironment = readBrowserEnvironment()): FormattingSettings {
  return { ...FALLBACK_SETTINGS, language: supportedLanguageFor(browser.languages) };
}

/**
 * The formatting store as the interface-language source of `packages/i18n` (C14 §3.1): the rendered interface language is
 * derived from the one resolved language preference held here, so there is no second language state. The web app shell binds
 * it once with `setLanguageSource(formattingLanguageSource)`; plural counts use the shared number formatter.
 */
export const formattingLanguageSource: LanguageSource = {
  getLanguage: () => active.settings.language,
  subscribe: subscribeFormatting,
  formatNumber: (value) => active.number(value),
  formatInstant: (value) => active.instant(value),
};

// ---------------------------------------------------------------------------------------------------------------------
// Locale-aware numeric input (Phase C14b, OD-C14b-7, CLAUDE.md §11 #44): strict and unambiguous. Stored and wire values stay
// invariant (`-1234.5`); only what a person types and sees in an input follows the effective number preset.
// ---------------------------------------------------------------------------------------------------------------------

/** The separators and digit grouping of a number locale, derived from `Intl.NumberFormat#formatToParts` (never hand-written). */
export type NumberSeparators = {
  group: string;
  decimal: string;
  /** Size of the group nearest the decimal separator (3 almost everywhere) and of the groups before it (2 in en-IN). */
  primaryGroupSize: number;
  secondaryGroupSize: number;
};

const separatorCache = new Map<string, NumberSeparators>();

export function numberSeparators(locale: string): NumberSeparators {
  const cached = separatorCache.get(locale);
  if (cached) {
    return cached;
  }
  let parts: Intl.NumberFormatPart[];
  try {
    parts = new Intl.NumberFormat(locale, { useGrouping: true, numberingSystem: "latn", maximumFractionDigits: 1 }).formatToParts(123456789.5);
  } catch {
    parts = new Intl.NumberFormat(FALLBACK_SETTINGS.numberLocale, { useGrouping: true, maximumFractionDigits: 1 }).formatToParts(123456789.5);
  }
  const integers = parts.filter((part) => part.type === "integer").map((part) => part.value);
  const primary = integers.length > 1 ? integers[integers.length - 1]!.length : 3;
  const result: NumberSeparators = {
    group: parts.find((part) => part.type === "group")?.value ?? ",",
    decimal: parts.find((part) => part.type === "decimal")?.value ?? ".",
    primaryGroupSize: primary,
    secondaryGroupSize: integers.length > 2 ? integers[integers.length - 2]!.length : primary,
  };
  separatorCache.set(locale, result);
  return result;
}

export type NumberParseResult =
  | { ok: true; value: string }
  /** `invalid`: not a number in this preset; `ambiguous`: a single "," or "." followed by exactly three digits could mean two numbers. */
  | { ok: false; problem: "invalid" | "ambiguous" };

const SPACE_LIKE = /[    ]/g;
const isSpaceLike = (character: string) => character === " " || character === " " || character === " " || character === " ";

/**
 * Parses what a person typed into a number input under a number locale, strictly (§11 #44):
 * - only ASCII digits, an optional leading minus (`-` or `−`), the locale's decimal separator and its digit-group separator;
 *   a space-like group separator (fr-CA, fr-FR) also accepts an ordinary space, and a typographic apostrophe group accepts `'`;
 * - digit groups must sit exactly where the locale puts them (`1,234,567`; `12,34,567` in en-IN); a misplaced group is invalid;
 * - the input is AMBIGUOUS — and refused — when its only separator is a single "," or "." followed by exactly three digits after
 *   one to three leading digits (`1,234`, `1.234`, `123,456`): read with another preset it would be a different number. Nothing is
 *   ever reinterpreted silently; write it without the separator, or with another digit after the decimal separator;
 * - `kind: "Integer"` refuses a decimal part. The result is the invariant wire form (`-1234.5`), or "" for empty input.
 */
export function parseLocaleNumber(input: string, locale: string, kind: "Integer" | "Decimal" = "Decimal"): NumberParseResult {
  const separators = numberSeparators(locale);
  let text = input.trim().replace(/−/g, "-");
  if (text === "") {
    return { ok: true, value: "" };
  }
  const group = isSpaceLike(separators.group) ? " " : separators.group === "’" ? "'" : separators.group;
  if (group === " ") {
    text = text.replace(SPACE_LIKE, " ");
  } else if (group === "'") {
    text = text.replace(/’/g, "'");
  }
  const decimal = separators.decimal;
  const negative = text.startsWith("-");
  const body = negative ? text.slice(1) : text;
  const allowed = new Set(["0", "1", "2", "3", "4", "5", "6", "7", "8", "9", group, decimal]);
  if (body === "" || [...body].some((character) => !allowed.has(character))) {
    return { ok: false, problem: "invalid" };
  }
  // Ambiguity first: a lone "," or "." with three digits after it reads differently under another preset.
  const separatorsUsed = [...body].filter((character) => character === group || character === decimal);
  const lone = separatorsUsed.length === 1 ? separatorsUsed[0] : undefined;
  if (lone === "," || lone === ".") {
    const [before = "", after = ""] = body.split(lone);
    if (/^[1-9]\d{0,2}$/.test(before) && /^\d{3}$/.test(after)) {
      return { ok: false, problem: "ambiguous" };
    }
  }
  const pieces = body.split(decimal);
  if (pieces.length > 2) {
    return { ok: false, problem: "invalid" };
  }
  const integerPart = pieces[0]!;
  const fractionPart = pieces.length === 2 ? pieces[1]! : undefined;
  if (integerPart === "" || (fractionPart !== undefined && !/^\d+$/.test(fractionPart))) {
    return { ok: false, problem: "invalid" };
  }
  let digits = integerPart;
  if (integerPart.includes(group)) {
    const groups = integerPart.split(group);
    const first = groups[0]!;
    const last = groups[groups.length - 1]!;
    const middle = groups.slice(1, -1);
    const firstLimit = groups.length > 2 ? separators.secondaryGroupSize : separators.primaryGroupSize;
    const wellPlaced = last.length === separators.primaryGroupSize && middle.every((piece) => piece.length === separators.secondaryGroupSize) && first.length >= 1 && first.length <= firstLimit && !first.startsWith("0");
    if (!wellPlaced || !/^\d+$/.test(groups.join(""))) {
      return { ok: false, problem: "invalid" };
    }
    digits = groups.join("");
  } else if (!/^\d+$/.test(integerPart)) {
    return { ok: false, problem: "invalid" };
  }
  if (kind === "Integer" && fractionPart !== undefined) {
    return { ok: false, problem: "invalid" };
  }
  return { ok: true, value: `${negative ? "-" : ""}${digits}${fractionPart !== undefined ? `.${fractionPart}` : ""}` };
}

/**
 * The text an input shows for an invariant wire number under a locale: the locale's decimal separator and NO digit grouping, so
 * what is shown parses back to the same value unambiguously. Anything that is not an invariant number is returned unchanged.
 */
export function formatNumberForInput(value: string, locale: string): string {
  const match = /^(-?)(\d+)(?:\.(\d+))?$/.exec(value);
  if (!match) {
    return value;
  }
  const { decimal } = numberSeparators(locale);
  // A lone separator with exactly three digits after one to three digits would read as ambiguous: one trailing zero (the same
  // number) keeps the shown text unambiguous.
  const fraction = match[3] !== undefined && match[3].length === 3 && /^[1-9]\d{0,2}$/.test(match[2]!) ? `${match[3]}0` : match[3];
  return `${match[1]}${match[2]}${fraction !== undefined ? `${decimal}${fraction}` : ""}`;
}

/** Whether two invariant number strings denote the same number (`4.794` and `4.7940`). */
export function sameInvariantNumber(left: string, right: string): boolean {
  // Linear parsing (no overlapping quantifiers; CodeQL js/polynomial-redos): one regex without backtracking ambiguity, then
  // explicit trimming of leading and trailing zeros.
  const trimLeadingZeros = (text: string) => {
    let start = 0;
    while (start < text.length && text[start] === "0") start += 1;
    return text.slice(start);
  };
  const trimTrailingZeros = (text: string) => {
    let end = text.length;
    while (end > 0 && text[end - 1] === "0") end -= 1;
    return text.slice(0, end);
  };
  const normalize = (value: string) => {
    const match = /^(-?)(\d*)(?:\.(\d*))?$/.exec(value);
    if (!match) {
      return value;
    }
    const integerDigits = trimLeadingZeros(match[2]!);
    const integer = integerDigits === "" ? "0" : integerDigits;
    const fraction = trimTrailingZeros(match[3] ?? "");
    const zero = integer === "0" && fraction === "";
    return `${zero ? "" : match[1]}${integer}${fraction ? `.${fraction}` : ""}`;
  };
  return normalize(left) === normalize(right);
}
