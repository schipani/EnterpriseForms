import { useApi, useRuntime } from "@enterpriseforms/app-runtime";
import type { DateFormatCatalogResponse, EnterpriseFormsV1Components, LanguageCatalogResponse, NumberFormatCatalogResponse, TimeZoneCatalogResponse } from "@enterpriseforms/api-client";
import type { CatalogPickerOption, FormattingAvailability } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";

/** Generated wire types of the C14b catalogue contracts (the typed client does not name them yet; contract gap reported). */
export type CatalogOptionResponse = EnterpriseFormsV1Components["schemas"]["CatalogOptionResponse"];
export type CatalogOptionsResponse = EnterpriseFormsV1Components["schemas"]["CatalogOptionsResponse"];

/**
 * Organization catalogue lookups for pickers (Phase C14b WP-0 §3.5, §3.11). Every picker consumes the server's `effectiveOptions`
 * (globally active AND organization-enabled AND parent-compatible, in the server's order) and never re-sorts them. Servers before
 * C14b answer only the legacy lists: then nothing is known to be disabled and the legacy order is used.
 *
 * The first page comes through the typed API client; further pages follow the server's opaque cursor through the same request
 * coordinator (PB-07) until the whole catalogue is loaded (these catalogues are small and bounded: ≤ 321 zones, 10 languages,
 * 6 date and 7 number presets).
 */

export type CatalogKind = "timeZones" | "languages" | "dateFormats" | "numberFormats";

type CatalogResponse = TimeZoneCatalogResponse | LanguageCatalogResponse | DateFormatCatalogResponse | NumberFormatCatalogResponse;

const ENDPOINT: Record<CatalogKind, string> = { timeZones: "catalog.timeZones", languages: "catalog.languages", dateFormats: "catalog.dateFormats", numberFormats: "catalog.numberFormats" };

/** At most this many follow-up pages are read (a safety bound; the catalogues fit in a few pages). */
const MAX_PAGES = 40;

export type PageReader = <T = { effectiveOptions?: CatalogOptionResponse[] | null; nextCursor?: string | null }>(endpointKey: string, query: Record<string, string | number | boolean | undefined>, signal?: AbortSignal, pathParams?: Record<string, string>) => Promise<T>;

/** Reads a follow-up page through the coordinator (undefined outside a runtime, e.g. in a component test without one). */
export function useCatalogPageReader(): PageReader | undefined {
  let coordinator: ReturnType<typeof useRuntime>["coordinator"] | undefined;
  try {
    coordinator = useRuntime().coordinator;
  } catch {
    coordinator = undefined;
  }
  if (!coordinator) {
    return undefined;
  }
  const execute = coordinator.execute.bind(coordinator);
  return <T,>(endpointKey: string, query: Record<string, string | number | boolean | undefined>, signal?: AbortSignal, pathParams?: Record<string, string>) => execute<T>({ lane: "interactive-read", method: "GET", endpointKey, query, ...(pathParams ? { pathParams } : {}) }, signal).then((r) => r.result);
}

/** The whole catalogue: the first (legacy + effective) response with every page's effective options appended in order. */
export async function readWholeCatalog<T extends CatalogResponse>(first: T, kind: CatalogKind, readPage: PageReader | undefined, signal?: AbortSignal): Promise<T> {
  let options = first.effectiveOptions ?? null;
  let cursor = first.nextCursor ?? null;
  for (let page = 0; options && cursor && readPage && page < MAX_PAGES; page += 1) {
    const next = await readPage(ENDPOINT[kind], { cursor, ...(kind === "timeZones" ? { organizationContext: true } : {}) }, signal);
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

/** One catalogue (whole, all pages) as a React Query read. Cached for the session; policy changes are revalidated on every write. */
export function useCatalog<K extends CatalogKind>(kind: K, options: { enabled?: boolean } = {}) {
  const api = useApi();
  const readPage = useCatalogPageReader();
  return useQuery({
    queryKey: CATALOG_QUERY_KEYS[kind],
    queryFn: async ({ signal }) => {
      const first =
        kind === "timeZones"
          ? (await api.regional.timeZones(true, signal)).result
          : kind === "languages"
            ? (await api.regional.languages(signal)).result
            : kind === "dateFormats"
              ? (await api.regional.dateFormats(signal)).result
              : (await api.regional.numberFormats(signal)).result;
      return readWholeCatalog(first as CatalogResponse, kind, readPage, signal);
    },
    staleTime: 60_000,
    enabled: options.enabled ?? true,
  }) as ReturnType<typeof useQuery<CatalogResponseOf<K>>>;
}

export type CatalogResponseOf<K extends CatalogKind> = K extends "timeZones" ? TimeZoneCatalogResponse : K extends "languages" ? LanguageCatalogResponse : K extends "dateFormats" ? DateFormatCatalogResponse : NumberFormatCatalogResponse;

/**
 * The keys an organization currently enables (`effectiveOptions[].key` with status Available), or undefined when the server sent no
 * effective options (a pre-C14b server: nothing is restricted).
 */
export function enabledKeysOf(response: { effectiveOptions?: CatalogOptionResponse[] | null } | undefined): ReadonlySet<string> | undefined {
  const options = response?.effectiveOptions;
  if (!options) {
    return undefined;
  }
  return new Set(options.filter((option) => !option.availabilityStatus || option.availabilityStatus === "Available").map((option) => option.key));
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
export function pickerOptions(response: { effectiveOptions?: CatalogOptionResponse[] | null } | undefined, legacy: ReadonlyArray<{ key: string; serverLabel: string; contextPriority?: number | string | undefined }>, label: (key: string, serverLabel: string) => CatalogPickerOption["label"], extras?: (key: string) => Partial<CatalogPickerOption>): CatalogPickerOption[] {
  const effective = response?.effectiveOptions;
  if (effective) {
    return effective
      .filter((option) => !option.availabilityStatus || option.availabilityStatus === "Available")
      .map((option) => ({ value: option.key, label: label(option.key, option.label), textValue: typeof label(option.key, option.label) === "string" ? undefined : option.label, contextReason: option.contextReason, isDefault: option.isDefault, ...(extras?.(option.key) ?? {}) }));
  }
  return legacy.map((entry) => ({ value: entry.key, label: label(entry.key, entry.serverLabel), contextReason: entry.contextPriority === undefined ? undefined : Number(entry.contextPriority) === 0 ? "ORGANIZATION_COUNTRY" : "OTHER", ...(extras?.(entry.key) ?? {}) }));
}

/** The status a stored key has in a catalogue (Available, or DisabledByOrganization when the organization does not enable it). */
export function storedKeyStatus(response: { effectiveOptions?: CatalogOptionResponse[] | null } | undefined, key: string | null | undefined, serverStatus?: string | null): string | undefined {
  if (serverStatus && serverStatus !== "Available") {
    return serverStatus;
  }
  const enabled = enabledKeysOf(response);
  return key && enabled && !enabled.has(key) ? "DisabledByOrganization" : undefined;
}

/** Lookup of a list's effective items (`GET /lists/{optionListId}/options`, optionally under a parent item). */
export function readListOptions(readPage: PageReader | undefined, optionListId: string, parentOptionId: string | undefined, signal?: AbortSignal): Promise<CatalogOptionsResponse> {
  if (!readPage) {
    return Promise.reject(new Error("catalogue reads need the request coordinator"));
  }
  return readListPages(readPage, optionListId, parentOptionId, signal);
}

async function readListPages(readPage: PageReader, optionListId: string, parentOptionId: string | undefined, signal?: AbortSignal): Promise<CatalogOptionsResponse> {
  const read = (cursor?: string) => readPage<CatalogOptionsResponse>("lists.options", { ...(parentOptionId ? { parentOptionId } : {}), ...(cursor ? { cursor } : {}) }, signal, { optionListId });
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
