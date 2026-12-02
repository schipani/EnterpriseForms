import { useApi, type AppRuntime } from "@enterpriseforms/app-runtime";
import type { CatalogOptionResponse, CatalogOptionsResponse, DateFormatCatalogResponse, LanguageCatalogResponse, NumberFormatCatalogResponse, TimeZoneCatalogResponse } from "@enterpriseforms/api-client";
import type { CatalogPickerOption, FormattingAvailability } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";

/**
 * Organization catalogue lookups for pickers (Phase C14b WP-0 §3.5, §3.11). Every picker consumes the server's `effectiveOptions`
 * (globally active AND organization-enabled AND parent-compatible, in the server's order) and never re-sorts them. Servers before
 * C14b answer only the legacy lists: then nothing is known to be disabled and the legacy order is used.
 *
 * The first page comes through the typed client's legacy read; further pages follow the server's opaque cursor through the typed
 * client's C14b `catalogue.page` (PB-07 coordinator) until the whole catalogue is loaded (these catalogues are small and bounded:
 * ≤ 321 zones, 10 languages, 6 date and 7 number presets).
 */

export type CatalogKind = "timeZones" | "languages" | "dateFormats" | "numberFormats";

type CatalogResponse = TimeZoneCatalogResponse | LanguageCatalogResponse | DateFormatCatalogResponse | NumberFormatCatalogResponse;

type Api = AppRuntime["api"];

const ENDPOINT = { timeZones: "catalog.timeZones", languages: "catalog.languages", dateFormats: "catalog.dateFormats", numberFormats: "catalog.numberFormats" } as const;

/** At most this many follow-up pages are read (a safety bound; the catalogues fit in a few pages). */
const MAX_PAGES = 40;

/** The whole catalogue: the first (legacy + effective) response with every page's effective options appended in order. */
export async function readWholeCatalog<T extends CatalogResponse>(api: Api, first: T, kind: CatalogKind, signal?: AbortSignal): Promise<T> {
  let options = first.effectiveOptions ?? null;
  let cursor = first.nextCursor ?? null;
  for (let page = 0; options && cursor && page < MAX_PAGES; page += 1) {
    const next = (await api.catalogue.page<{ effectiveOptions?: CatalogOptionResponse[] | null; nextCursor?: string | null }>(ENDPOINT[kind], { cursor, ...(kind === "timeZones" ? { organizationContext: true } : {}) }, signal)).result;
    options = [...options, ...(next.effectiveOptions ?? [])];
    cursor = next.nextCursor ?? null;
  }
  return { ...first, effectiveOptions: options, nextCursor: cursor };
}

/** Query keys of the catalogue reads (shared with the app shell's formatting sync). */
export const CATALOG_QUERY_KEYS: Record<CatalogKind, readonly unknown[]> = {
  timeZones: ["catalog", "time-zones", "organization"],
  languages: ["catalog", "languages"],
  dateFormats: ["catalog", "date-formats"],
  numberFormats: ["catalog", "number-formats"],
};

export type CatalogResponseOf<K extends CatalogKind> = K extends "timeZones" ? TimeZoneCatalogResponse : K extends "languages" ? LanguageCatalogResponse : K extends "dateFormats" ? DateFormatCatalogResponse : NumberFormatCatalogResponse;

async function readFirst(api: Api, kind: CatalogKind, signal?: AbortSignal): Promise<CatalogResponse> {
  switch (kind) {
    case "timeZones":
      return (await api.regional.timeZones(true, signal)).result;
    case "languages":
      return (await api.regional.languages(signal)).result;
    case "dateFormats":
      return (await api.regional.dateFormats(signal)).result;
    default:
      return (await api.regional.numberFormats(signal)).result;
  }
}

/** One catalogue (whole, all pages) as a React Query read. Every write revalidates server-side; the cache is advisory only. */
export function useCatalog<K extends CatalogKind>(kind: K, options: { enabled?: boolean } = {}) {
  const api = useApi();
  return useQuery<CatalogResponseOf<K>>({
    queryKey: CATALOG_QUERY_KEYS[kind],
    queryFn: async ({ signal }) => (await readWholeCatalog(api, await readFirst(api, kind, signal), kind, signal)) as CatalogResponseOf<K>,
    staleTime: 60_000,
    enabled: options.enabled ?? true,
  });
}

const isAvailable = (option: Pick<CatalogOptionResponse, "availabilityStatus">) => !option.availabilityStatus || option.availabilityStatus === "Available";

/**
 * The keys an organization currently enables (`effectiveOptions[].key` with status Available), or undefined when the server sent no
 * effective options (a pre-C14b server: nothing is restricted).
 */
export function enabledKeysOf(response: { effectiveOptions?: CatalogOptionResponse[] | null } | undefined): ReadonlySet<string> | undefined {
  const options = response?.effectiveOptions;
  return options ? new Set(options.filter(isAvailable).map((option) => option.key)) : undefined;
}

/** The organization availability of the four formatting settings, for `resolveFormattingWithNotices`. */
export function formattingAvailability(catalogs: { timeZones?: CatalogResponse | undefined; dateFormats?: CatalogResponse | undefined; numberFormats?: CatalogResponse | undefined; languages?: CatalogResponse | undefined }, explicitStatuses?: FormattingAvailability["explicitStatuses"]): FormattingAvailability {
  return {
    timeZones: enabledKeysOf(catalogs.timeZones),
    dateFormatPresetKeys: enabledKeysOf(catalogs.dateFormats),
    numberFormatPresetKeys: enabledKeysOf(catalogs.numberFormats),
    languages: enabledKeysOf(catalogs.languages),
    explicitStatuses,
  };
}

/**
 * Picker options in the server's order: `effectiveOptions` when present (each labelled by `label(key, serverLabel)`), else the legacy
 * entries in their given order with a tier reason derived from the legacy `contextPriority` (time zones) — never re-sorted.
 */
export function pickerOptions(response: { effectiveOptions?: CatalogOptionResponse[] | null } | undefined, legacy: ReadonlyArray<{ key: string; serverLabel: string; contextPriority?: number | string | undefined }>, label: (key: string, serverLabel: string) => CatalogPickerOption["label"]): CatalogPickerOption[] {
  const effective = response?.effectiveOptions;
  if (effective) {
    return effective.filter(isAvailable).map((option) => {
      const shown = label(option.key, option.label);
      return { value: option.key, label: shown, ...(typeof shown === "string" ? {} : { textValue: option.label }), contextReason: option.contextReason, isDefault: option.isDefault };
    });
  }
  return legacy.map((entry) => ({ value: entry.key, label: label(entry.key, entry.serverLabel), contextReason: entry.contextPriority === undefined ? undefined : Number(entry.contextPriority) === 0 ? "ORGANIZATION_COUNTRY" : "OTHER" }));
}

/** The status a stored key has in a catalogue: the server's status when given, else DisabledByOrganization when not enabled now. */
export function storedKeyStatus(response: { effectiveOptions?: CatalogOptionResponse[] | null } | undefined, key: string | null | undefined, serverStatus?: string | null): string | undefined {
  if (serverStatus && serverStatus !== "Available") {
    return serverStatus;
  }
  const enabled = enabledKeysOf(response);
  return key && enabled && !enabled.has(key) ? "DisabledByOrganization" : undefined;
}

/** Every effective item of a list (all pages), optionally only the children of a parent list item (`GET /lists/{id}/options`). */
export async function readListOptions(api: Api, optionListId: string, parentOptionId: string | undefined, signal?: AbortSignal): Promise<CatalogOptionsResponse> {
  const read = async (cursor?: string) => (await api.catalogue.listOptions(optionListId, { ...(parentOptionId ? { parentOptionId } : {}), ...(cursor ? { cursor } : {}) }, signal)).result;
  const first = await read();
  let options = first.effectiveOptions;
  let cursor = first.nextCursor;
  for (let page = 0; cursor && page < MAX_PAGES; page += 1) {
    const next = await read(cursor);
    options = [...options, ...next.effectiveOptions];
    cursor = next.nextCursor;
  }
  return { ...first, effectiveOptions: options, nextCursor: null };
}
