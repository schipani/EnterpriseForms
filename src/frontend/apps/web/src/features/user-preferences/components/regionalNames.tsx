import { langAttributes, useRenderedLanguage, type InterfaceLanguage } from "@enterpriseforms/i18n";
import { timeZoneGenericName, zoneOffsetLabel } from "@enterpriseforms/ui";
import type { ReactNode } from "react";
import { t, has, lookup } from "../i18n";

/**
 * Regional catalog names in the rendered interface language (Phase C14 §3.3). The server keeps codes; the client names them:
 * - countries through `Intl.DisplayNames` (browser data, no service);
 * - time zones by their IANA id (never translated) with a name: the server's English name in English, the shared formatter's
 *   localized generic zone name otherwise;
 * - date and number presets from catalog messages keyed by the preset key;
 * - languages by their NATIVE name (data, never translated), each marked with its own `lang`/`dir`, optionally followed by the
 *   interface-language name from `Intl.DisplayNames`.
 * In the English interface the server's English names are kept unchanged (English behaviour is unchanged). A code the catalog
 * or `Intl` cannot name falls back to the server's name, else the code itself.
 */

const displayNamesCache = new Map<string, Intl.DisplayNames | null>();

function displayNames(language: InterfaceLanguage, type: "region" | "language"): Intl.DisplayNames | null {
  const key = `${language}|${type}`;
  if (!displayNamesCache.has(key)) {
    let names: Intl.DisplayNames | null = null;
    try {
      names = new Intl.DisplayNames([language], { type, fallback: "none" });
    } catch {
      names = null;
    }
    displayNamesCache.set(key, names);
  }
  return displayNamesCache.get(key) ?? null;
}

function displayName(language: InterfaceLanguage, type: "region" | "language", code: string): string | undefined {
  try {
    return displayNames(language, type)?.of(code) ?? undefined;
  } catch {
    return undefined;
  }
}

/** A country (ISO 3166-1 code) named in the interface language. */
export function countryName(code: string, serverName: string | undefined, language: InterfaceLanguage): string {
  if (language === "en" && serverName) {
    return serverName;
  }
  return displayName(language, "region", code) ?? serverName ?? code;
}

/** A country option label; a European country carries the region in parentheses (Europe is a region, not a country). */
export function countryLabel(code: string, serverName: string | undefined, regionCode: string | null | undefined, language: InterfaceLanguage): string {
  const name = countryName(code, serverName, language);
  return regionCode === "Europe" ? t("userPreferences.regionalNames.europeanCountry", { country: name }) : name;
}

/**
 * A time zone named in the interface language, with its IANA id. English keeps the server's English name (English behaviour is
 * unchanged). Other interface languages use the shared formatter's localized generic zone name (`timeZoneGenericName`, C14 §3.3)
 * followed by the IANA id; when `Intl` cannot name the zone, the IANA id and its current UTC offset (language-neutral).
 */
export function timeZoneName(id: string, serverName: string | undefined, language: InterfaceLanguage): string {
  if (language === "en" && serverName) {
    return serverName;
  }
  const generic = timeZoneGenericName(id, language);
  if (generic && generic !== id) {
    return t("userPreferences.regionalNames.zoneWithId", { zone: `${generic.charAt(0).toLocaleUpperCase(language)}${generic.slice(1)}`, id });
  }
  let offset: string | undefined;
  try {
    offset = zoneOffsetLabel(id, new Date());
  } catch {
    offset = undefined;
  }
  return offset ? t("userPreferences.regionalNames.zoneWithOffset", { id, offset }) : id;
}

/** A time zone option: the localized name followed by the IANA id. */
export function timeZoneOptionLabel(id: string, serverName: string | undefined, language: InterfaceLanguage): string {
  if (language === "en" && serverName) {
    return t("userPreferences.regionalNames.zoneWithId", { zone: serverName, id });
  }
  return timeZoneName(id, serverName, language);
}

/** A date or number preset named from the catalog by its key; the server's name only for a key the client does not know. */
export function presetLabel(kind: "date" | "number", key: string, serverName: string | undefined, language: InterfaceLanguage): string {
  const catalogKey = `userPreferences.preset.${kind}.${key}`;
  if (has(catalogKey)) {
    return lookup(catalogKey, undefined, language) ?? serverName ?? key;
  }
  return serverName ?? key;
}

/** The interface-language name of a language, when it differs from its native name (e.g. « Español » → « espagnol »). */
export function interfaceLanguageName(code: string, nativeName: string, language: InterfaceLanguage): string | undefined {
  const name = displayName(language, "language", code);
  return name && name.toLocaleLowerCase(language) !== nativeName.toLocaleLowerCase(code) ? name : undefined;
}

/**
 * A language in a language picker (AC-C14-26): the native name in its own language and direction, then (in the interface
 * language) its name when that differs. The native name is catalog data and never translated.
 */
export function LanguageName({ code, nativeName, withInterfaceName = true }: { code: string; nativeName: string; withInterfaceName?: boolean }) {
  const language = useRenderedLanguage();
  const other = withInterfaceName ? interfaceLanguageName(code, nativeName, language) : undefined;
  return (
    <>
      <span {...langAttributes(code)}>{nativeName}</span>
      {other ? ` ${t("userPreferences.regionalNames.languageInInterface", { name: other })}` : null}
    </>
  );
}

const SLOT = "\u0000";

/** Inserts a node into a catalog sentence at its `{value}` placeholder (for text that must keep its own `lang`). */
export function sentenceWith(sentence: (slot: string) => string, node: ReactNode): ReactNode {
  const [before = "", after = ""] = sentence(SLOT).split(SLOT);
  return (
    <>
      {before}
      {node}
      {after}
    </>
  );
}

/** The ten languages in the catalog's database sort order (the server's `displaySortOrder`, then its order). */
export function sortedLanguages<T extends { displaySortOrder: number | string }>(languages: readonly T[]): T[] {
  return languages
    .map((entry, index) => ({ entry, index }))
    .sort((a, b) => Number(a.entry.displaySortOrder) - Number(b.entry.displaySortOrder) || a.index - b.index)
    .map(({ entry }) => entry);
}
