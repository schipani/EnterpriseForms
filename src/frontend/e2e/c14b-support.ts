import { expect, type Locator, type Page } from "@playwright/test";
import { messagePattern, text, type InterfaceLanguage } from "./c14-catalogs";
import { createMultilingualForm, openPage, run, type Api, type CreatedForm, type Json } from "./c14-support";

/**
 * Phase C14b browser-test support (organization catalogues and availability policies, PG-043/044/045; WP-0 §3.11, §6, §11).
 * Language-independent like `c14-support.ts`: interface texts come from the catalogs (`text`, `messagePattern`), ids and `data-*`
 * hooks are used where they exist. Every helper that changes the shared organization has a restoring counterpart; each spec calls
 * the restore in `finally` so the shared test organization never keeps a policy, default, list or dependency a spec set.
 *
 * Runs only on the isolated Testing stack (the Playwright config and the global setup refuse anything else).
 */

export { run };

export type CatalogType = "REGION" | "COUNTRY" | "ADMINISTRATIVE_DIVISION" | "TIME_ZONE" | "LANGUAGE" | "DATE_FORMAT" | "NUMBER_FORMAT" | "LIST_OPTION" | "FIELD_OPTION";

export type PolicyEntry = {
  catalogOptionId: string;
  optionKey: string;
  label: string;
  databaseSortOrder: number;
  isGloballyActive: boolean;
  isOptionEnabled: boolean;
  isDefault: boolean;
  availabilityStatus: string;
  optionListId: string | null;
  formDefinitionId: string | null;
};

export type PolicySnapshot = { catalogType: CatalogType; query: Record<string, string>; revision: number; entries: PolicyEntry[]; unreadableFormRestrictionCount: number | null };

type RawResult = { status: number; body: Json; text: string };

/** The signed-in persona's session as the SPA uses it, with raw access (status codes are data here, not failures). */
export async function rawApi(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string; userId: string };
  const headers = (extra: Record<string, string> = {}) => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": `e2e-c14b-${run}-${Math.random().toString(36).slice(2)}`, ...extra });
  const read = async (response: Awaited<ReturnType<Page["request"]["get"]>>): Promise<RawResult> => {
    const body = await response.text();
    let parsed: Json = {};
    try {
      parsed = body ? (JSON.parse(body) as Json) : {};
    } catch {
      parsed = {};
    }
    return { status: response.status(), body: parsed, text: body };
  };
  return {
    userId: session.userId,
    get: async (path: string) => read(await page.request.get(path)),
    post: async (path: string, data: unknown, extra: Record<string, string> = {}) => read(await page.request.post(path, { data, headers: headers(extra) })),
    put: async (path: string, data: unknown, extra: Record<string, string> = {}) => read(await page.request.put(path, { data, headers: headers(extra) })),
  };
}

export type RawApi = Awaited<ReturnType<typeof rawApi>>;

const sleep = (milliseconds: number) => new Promise((resolve) => setTimeout(resolve, milliseconds));

function queryString(query: Record<string, string>): string {
  const entries = Object.entries(query);
  return entries.length === 0 ? "" : "&" + entries.map(([name, value]) => `${encodeURIComponent(name)}=${encodeURIComponent(value)}`).join("&");
}

/** Every entry of one catalogue type's policy list (all pages, bounded), with the type's head revision. */
export async function readPolicies(api: RawApi, catalogType: CatalogType, query: Record<string, string> = {}): Promise<PolicySnapshot> {
  const entries: PolicyEntry[] = [];
  let revision = 0;
  let unreadable: number | null = null;
  let cursor: string | null = null;
  for (let page = 0; page < 20; page++) {
    const response: RawResult = await api.get(`/api/v1/organization/catalog-options/${catalogType}/policies?pageSize=200${queryString(query)}${cursor ? `&cursor=${encodeURIComponent(cursor)}` : ""}`);
    expect(response.status, `policies ${catalogType}: ${response.text}`).toBe(200);
    revision = Number(response.body["policyRevision"]);
    unreadable = response.body["unreadableFormRestrictionCount"] === null || response.body["unreadableFormRestrictionCount"] === undefined ? null : Number(response.body["unreadableFormRestrictionCount"]);
    for (const raw of response.body["policies"] as Json[]) {
      entries.push({
        catalogOptionId: String(raw["catalogOptionId"]),
        optionKey: String(raw["optionKey"]),
        label: String(raw["label"]),
        databaseSortOrder: Number(raw["databaseSortOrder"]),
        isGloballyActive: raw["isGloballyActive"] === true,
        isOptionEnabled: raw["isOptionEnabled"] === true,
        isDefault: raw["isDefault"] === true,
        availabilityStatus: String(raw["availabilityStatus"]),
        optionListId: (raw["optionListId"] as string | null) ?? null,
        formDefinitionId: (raw["formDefinitionId"] as string | null) ?? null,
      });
    }
    cursor = (response.body["nextCursor"] as string | null) ?? null;
    if (!cursor) {
      break;
    }
  }
  return { catalogType, query, revision, entries, unreadableFormRestrictionCount: unreadable };
}

/**
 * Sets the enabled state of the given entries (by catalogue option id) as one command, re-reading the head revision and retrying
 * (bounded) while another command is pending or the revision moved. Entries already in the wanted state are not sent.
 */
export async function setAvailability(api: RawApi, catalogType: CatalogType, wanted: ReadonlyMap<string, boolean>, reason: string, query: Record<string, string> = {}): Promise<void> {
  let last = "";
  for (let attempt = 0; attempt < 40; attempt++) {
    const current = await readPolicies(api, catalogType, query);
    const changes = current.entries.filter((entry) => wanted.has(entry.catalogOptionId) && wanted.get(entry.catalogOptionId) !== entry.isOptionEnabled).map((entry) => ({ entryId: entry.catalogOptionId, isOptionEnabled: wanted.get(entry.catalogOptionId)! }));
    if (changes.length === 0) {
      return;
    }
    const response = await api.put(`/api/v1/organization/catalog-options/${catalogType}/policies`, { changes, reasonText: reason }, { "If-Match": `"${current.revision}"` });
    if (response.status >= 200 && response.status < 300) {
      return;
    }
    last = `${response.status} ${response.text}`;
    if (![409, 412, 423, 428, 503].includes(response.status)) {
      break;
    }
    await sleep(1500);
  }
  throw new Error(`catalogue policy change of ${catalogType} failed: ${last}`);
}

/** Restores one type to a snapshot (only entries whose state differs are sent). */
export async function restorePolicies(api: RawApi, snapshot: PolicySnapshot): Promise<void> {
  await setAvailability(api, snapshot.catalogType, new Map(snapshot.entries.map((entry) => [entry.catalogOptionId, entry.isOptionEnabled])), `e2e restore ${run}`, snapshot.query);
}

export type OrganizationSettings = { defaultCountryCode: string; defaultIanaTimeZoneId: string; defaultLanguageCode: string; defaultDateFormatPresetKey: string; defaultNumberFormatPresetKey: string; revision: number; defaultRegionId: string | null; headRevisions: Record<string, number> };

export async function readSettings(api: RawApi): Promise<OrganizationSettings> {
  const response = await api.get("/api/v1/organization/settings");
  expect(response.status, response.text).toBe(200);
  const body = response.body;
  return {
    defaultCountryCode: String(body["defaultCountryCode"]),
    defaultIanaTimeZoneId: String(body["defaultIanaTimeZoneId"]),
    defaultLanguageCode: String(body["defaultLanguageCode"]),
    defaultDateFormatPresetKey: String(body["defaultDateFormatPresetKey"]),
    defaultNumberFormatPresetKey: String(body["defaultNumberFormatPresetKey"]),
    // If-Match of a settings save is the ORGANIZATION_DEFAULTS catalogue head revision (C14b); the other heads go in expectedHeadRevisions.
    revision: Number((body["headRevisions"] as Record<string, number> | undefined)?.["ORGANIZATION_DEFAULTS"] ?? body["organizationSettingRevision"]),
    headRevisions: Object.fromEntries(Object.entries((body["headRevisions"] as Record<string, number> | undefined) ?? {}).map(([key, value]) => [key, Number(value)])),
    defaultRegionId: (body["defaultRegionId"] as string | null) ?? null,
  };
}

/** Writes the organization defaults (all five values), retrying (bounded) while a catalogue command is pending. */
export async function writeSettings(api: RawApi, values: Omit<OrganizationSettings, "revision" | "headRevisions">, reason = `e2e ${run}`): Promise<void> {
  let last = "";
  for (let attempt = 0; attempt < 40; attempt++) {
    const current = await readSettings(api);
    const unchanged = (Object.keys(values) as Array<keyof typeof values>).every((key) => values[key] === current[key]);
    if (unchanged) {
      return;
    }
    const response = await api.put("/api/v1/organization/settings", { ...values, reasonText: reason, expectedHeadRevisions: Object.fromEntries(Object.entries(current.headRevisions).filter(([key]) => key !== "ORGANIZATION_DEFAULTS")) }, { "If-Match": `"${current.revision}"` });
    if (response.status >= 200 && response.status < 300) {
      return;
    }
    last = `${response.status} ${response.text}`;
    if (![409, 412, 423, 428, 503].includes(response.status)) {
      break;
    }
    await sleep(1500);
  }
  throw new Error(`organization settings change failed: ${last}`);
}

export function withoutRevision(settings: OrganizationSettings): Omit<OrganizationSettings, "revision" | "headRevisions"> {
  const rest: Partial<OrganizationSettings> = { ...settings };
  delete rest.revision;
  delete rest.headRevisions;
  return rest as Omit<OrganizationSettings, "revision" | "headRevisions">;
}

/** A policy snapshot, the organization defaults and the personas' language, to restore in one call. */
export async function snapshotOrganization(api: RawApi, types: readonly CatalogType[]) {
  const policies = await Promise.all(types.map((type) => readPolicies(api, type)));
  const settings = await readSettings(api);
  return {
    policies,
    settings,
    async restore(): Promise<void> {
      // Re-enable first (a default can only be restored once it is enabled again), then the defaults.
      for (const snapshot of policies) {
        await restorePolicies(api, snapshot);
      }
      await writeSettings(api, withoutRevision(settings), `e2e restore ${run}`);
    },
  };
}

// ---------------------------------------------------------------------------------------------------------------------------------
// The catalogue pages (PG-044 / PG-045)

export const CATALOGUES_PATH = "/app/organization/catalogs";
export const DEPENDENCIES_PATH = "/app/organization/catalogs/dependencies";
// BL-UX-02 follow-up: PG-045 sections (the base path above redirects to the first).
export const DEPENDENCIES_REGION_PATH = `${DEPENDENCIES_PATH}/countries-by-region`;
export const DEPENDENCIES_SUBDIVISION_PATH = `${DEPENDENCIES_PATH}/subdivisions-by-country`;
export const DEPENDENCIES_LISTS_PATH = `${DEPENDENCIES_PATH}/dependent-lists`;

/** One card of PG-045 (the `data-testid` of the card body is `catalog-card-<TYPE>`). PG-044 is the workspace below (BL-UX-02). */
export function cardOf(page: Page, catalogType: CatalogType): Locator {
  return page.getByTestId(`catalog-card-${catalogType}`);
}

/** The address segment of each catalogue's section of PG-044 (BL-UX-02): `/app/organization/catalogs/<segment>`. */
export const SECTION_OF: Record<CatalogType, string> = {
  COUNTRY: "countries",
  LANGUAGE: "languages",
  ADMINISTRATIVE_DIVISION: "provinces-territories",
  TIME_ZONE: "time-zones",
  REGION: "regions",
  DATE_FORMAT: "date-formats",
  NUMBER_FORMAT: "number-formats",
  LIST_OPTION: "lists",
  FIELD_OPTION: "form-options",
};

/** The section of PG-044 that shows one catalogue (the `data-testid` of its body is `catalog-section-<segment>`). */
export function workspaceOf(page: Page, catalogType: CatalogType): Locator {
  return page.getByTestId(`catalog-section-${SECTION_OF[catalogType]}`);
}

export const entryRow = (card: Locator, optionKey: string): Locator => card.locator(`[data-testid="catalog-entry"][data-entry-key="${optionKey}"]`);

/**
 * Opens the section of PG-044 that shows one catalogue and returns the page-wide scope for it: the unsaved-change bar and the review
 * dialog are outside the section's own body, so every helper below works on the whole page. (Without `path` a section; with the path of
 * PG-045 the catalogue's card there, as before.)
 */
export async function openCatalogues(page: Page, catalogType: CatalogType, path?: string): Promise<Locator> {
  if (path !== undefined) {
    await openPage(page, path);
    const card = cardOf(page, catalogType);
    await expect(card).toBeVisible({ timeout: 60_000 });
    await expect(card.locator('[data-testid="catalog-counts"]')).toBeVisible({ timeout: 60_000 });
    return card;
  }
  await openPage(page, `${CATALOGUES_PATH}/${SECTION_OF[catalogType]}`);
  const section = workspaceOf(page, catalogType);
  await expect(section).toBeVisible({ timeout: 60_000 });
  await expect(section.locator('[data-testid="catalog-counts"]')).toBeVisible({ timeout: 60_000 });
  await expect(section.locator('[data-testid="catalog-entry"]').first()).toBeVisible({ timeout: 60_000 });
  return page.locator("body");
}

/**
 * Stages "disabled" for every option of the section except `keep`, page by page: Disable shown changes only the page shown, so the
 * kept options of each page are switched back before the next page is opened (a choice returned to its saved state is no change).
 */
export async function disableAllExcept(page: Page, keep: readonly string[], language: InterfaceLanguage = "en"): Promise<void> {
  const next = page.getByRole("button", { name: text(language, "ui.pager.next"), exact: true });
  for (let guard = 0; guard < 60; guard++) {
    await page.getByRole("button", { name: new RegExp(`^${text(language, "organizations.catalogs.workspace.disableShown")}`) }).click();
    for (const key of keep) {
      const row = entryRow(page.locator("body"), key);
      if ((await row.count()) > 0) {
        await row.getByRole("switch").click();
      }
    }
    if (!(await next.isEnabled())) {
      return;
    }
    await next.click();
    await expect(page.locator('[aria-busy="true"]')).toHaveCount(0, { timeout: 30_000 });
  }
  throw new Error("the catalogue has more pages than the bound");
}

/** Opens the review dialog from the unsaved-change bar (when it is not open already). */
export async function openReview(scope: Locator, language: InterfaceLanguage = "en"): Promise<Locator> {
  const dialog = scope.page().getByRole("dialog");
  if ((await dialog.count()) === 0) {
    await scope.getByRole("button", { name: text(language, "organizations.catalogs.workspace.bar.review"), exact: true }).click();
  }
  await expect(dialog).toBeVisible();
  return dialog;
}

/** Review, the audit reason, then Apply (the one atomic command of the workspace). */
export async function applyReviewed(scope: Locator, reason: string, language: InterfaceLanguage = "en"): Promise<void> {
  const dialog = await openReview(scope, language);
  await dialog.getByRole("textbox", { name: new RegExp(text(language, "organizations.catalogs.review.reason").replace(/[.*+?^${}()|[\]\\]/g, "\\$&")) }).fill(reason);
  await dialog.getByRole("button", { name: messagePattern(language, "organizations.catalogs.review.apply") }).click();
}

export async function expectApplied(card: Locator, language: InterfaceLanguage = "en"): Promise<void> {
  // The status message carries a screen-reader-only tone suffix after the text, so the pattern is anchored at the start only.
  await expect(card.getByText(messagePattern(language, "organizations.catalogs.write.applied", {}, { anchored: false })).first()).toBeVisible({ timeout: 60_000 });
}

/** The availability switch of an entry of PG-044 (a `role="switch"` named "Availability of <entry>"; clicking it turns it over). */
export function toggleOf(row: Locator): Locator {
  return row.getByRole("switch");
}

// ---------------------------------------------------------------------------------------------------------------------------------
// Preferences page (PG-007) picker helpers

/** The option labels of an open catalogue picker (Radix listbox), in order; closes it again. */
export async function pickerOptionLabels(page: Page, trigger: Locator): Promise<string[]> {
  await trigger.click();
  const options = page.getByRole("option");
  await expect(options.first()).toBeVisible();
  const labels = (await options.allTextContents()).map((label) => label.replace(/\s+/g, " ").trim());
  await page.keyboard.press("Escape");
  return labels;
}

// ---------------------------------------------------------------------------------------------------------------------------------
// Organization lists, dependencies and dependent forms (designer / owner APIs)

export type ListItems = Record<string, string>;
export type CreatedList = { optionListId: string; itemIds: Record<string, string> };

/** Creates an organization option list (designer). Names carry the run suffix: list names are unique per organization. */
export async function createList(designer: Api, name: string, items: ListItems): Promise<CreatedList> {
  const created = await designer.post("/api/v1/option-lists", { optionListName: name, optionListDescription: "", items: Object.entries(items).map(([optionKey, optionDisplayText]) => ({ optionKey, optionDisplayText })) });
  const list = (created["optionList"] as Json | undefined) ?? created;
  const source = (list["items"] as Json[]) ?? [];
  return { optionListId: String(list["optionListId"]), itemIds: Object.fromEntries(source.map((item) => [String(item["optionKey"]), String(item["optionListItemId"])])) };
}

/** Replaces the organization's associations of one list map (owner); pairs are `[parentKey, childKey]` in order. */
export async function setDependencies(owner: RawApi, parent: CreatedList, child: CreatedList, pairs: ReadonlyArray<readonly [string, string]>, reason = `e2e ${run}`): Promise<void> {
  let last = "";
  for (let attempt = 0; attempt < 100; attempt++) {
    const read = await owner.get(`/api/v1/organization/list-dependencies?parentOptionListId=${parent.optionListId}&childOptionListId=${child.optionListId}`);
    expect(read.status, read.text).toBe(200);
    const positions = new Map<string, number>();
    const dependencies = pairs.map(([parentKey, childKey]) => {
      const position = (positions.get(parentKey) ?? 0) + 1;
      positions.set(parentKey, position);
      return { parentOptionListItemId: parent.itemIds[parentKey]!, childOptionListItemId: child.itemIds[childKey]!, dependencySortOrder: position };
    });
    const response = await owner.put("/api/v1/organization/list-dependencies", { parentOptionListId: parent.optionListId, childOptionListId: child.optionListId, dependencies, reasonText: reason }, { "If-Match": `"${Number(read.body["policyRevision"])}"` });
    if (response.status >= 200 && response.status < 300) {
      return;
    }
    last = `${response.status} ${response.text}`;
    if (![409, 412, 423, 428, 503].includes(response.status)) {
      break;
    }
    await sleep(1500);
  }
  throw new Error(`list dependency change failed: ${last}`);
}

export type DependentForm = { form: CreatedForm; countries: CreatedList; provinces: CreatedList; formName: string };

export const COUNTRY_ITEMS: ListItems = { canada: "Canada", usa: "United States" };
export const PROVINCE_ITEMS: ListItems = { ontario: "Ontario", quebec: "Quebec", texas: "Texas", ohio: "Ohio" };
export const COUNTRY_PROVINCES: ReadonlyArray<readonly [string, string]> = [
  ["canada", "ontario"],
  ["canada", "quebec"],
  ["usa", "texas"],
  ["usa", "ohio"],
];

/**
 * A published form with a Country → Province pair of list-bound dropdowns (layout v3 `optionDependency`, WP-0 §3.4) over two new
 * organization lists whose associations the owner sets; `userIds` may create records. The form keeps `country_pick` / `province_pick`.
 */
export async function createDependentForm(designer: Api, owner: RawApi, label: string, userIds: string[]): Promise<DependentForm> {
  const countries = await createList(designer, `C14b Countries ${label} ${run}`, COUNTRY_ITEMS);
  const provinces = await createList(designer, `C14b Provinces ${label} ${run}`, PROVINCE_ITEMS);
  await setDependencies(owner, countries, provinces, COUNTRY_PROVINCES);
  const formName = `C14b ${label} ${run}`;
  const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: formName, formDefinitionDescription: `synthetic C14b ${run}`, formUserUserIds: userIds, formUserTeamIds: [] });
  const formDefinitionId = String((created["summary"] as Json)["formDefinitionId"]);
  const fieldIds: Record<string, string> = {};
  const optionIds: Record<string, Record<string, string>> = {};
  const elements: Json[] = [];
  const specs = [
    { key: "country_pick", name: "Country", list: countries },
    { key: "province_pick", name: "Province", list: provinces },
  ];
  for (const spec of specs) {
    const added = await designer.post(`/api/v1/form-definitions/${formDefinitionId}/fields`, { fieldKey: spec.key, fieldDisplayName: spec.name, fieldDescription: "", fieldDataType: "Option", options: null, optionSelectionMode: "Single", optionListId: spec.list.optionListId });
    fieldIds[spec.key] = String(added["fieldDefinitionId"]);
    const catalog = (added["options"] as Array<{ fieldOptionId: string; optionKey: string; optionDisplayText: string }>) ?? [];
    optionIds[spec.key] = Object.fromEntries(catalog.map((option) => [option.optionKey, option.fieldOptionId]));
    elements.push({
      kind: "field",
      fieldDefinitionId: fieldIds[spec.key],
      control: "select",
      label: spec.name,
      required: false,
      layout: { columnSpan: 2, startOnNewRow: false },
      validation: {},
      options: catalog.map((option, index) => ({ fieldOptionId: option.fieldOptionId, optionKey: option.optionKey, label: option.optionDisplayText, sortOrder: index + 1, isActive: true })),
      ...(spec.key === "province_pick" ? { optionDependency: { parentFieldDefinitionId: fieldIds["country_pick"] } } : {}),
    });
  }
  const layout = { layoutSchemaVersion: 3, sourceLanguage: "en", title: formName, sections: [{ sectionKey: "main", title: "Location", gridColumns: 4, elements }] };
  const draft = (await designer.get(`/api/v1/form-definitions/${formDefinitionId}`))["draft"] as Json | null;
  const saved = await designer.put(`/api/v1/form-definitions/${formDefinitionId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify(layout) });
  await designer.post(`/api/v1/form-definitions/${formDefinitionId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: `C14b dependent e2e ${run}` });
  return { form: { formDefinitionId, fieldIds, optionIds, relationshipIds: {} }, countries, provinces, formName };
}

/** A published form with one list-bound single-select dropdown "Status" (+ a text field "Subject") over a new organization list. */
export async function createListBoundForm(designer: Api, label: string, items: ListItems, userIds: string[]): Promise<{ form: CreatedForm; list: CreatedList; formName: string }> {
  const list = await createList(designer, `C14b List ${label} ${run}`, items);
  const formName = `C14b ${label} ${run}`;
  const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: formName, formDefinitionDescription: `synthetic C14b ${run}`, formUserUserIds: userIds, formUserTeamIds: [] });
  const formDefinitionId = String((created["summary"] as Json)["formDefinitionId"]);
  const fieldIds: Record<string, string> = {};
  const optionIds: Record<string, Record<string, string>> = {};
  const elements: Json[] = [];
  for (const spec of [
    { key: "subject_line", name: "Subject", type: "String" },
    { key: "status_pick", name: "Status", type: "Option" },
  ]) {
    const option = spec.type === "Option";
    const added = await designer.post(`/api/v1/form-definitions/${formDefinitionId}/fields`, {
      fieldKey: spec.key,
      fieldDisplayName: spec.name,
      fieldDescription: "",
      fieldDataType: spec.type,
      options: null,
      ...(option ? { optionSelectionMode: "Single", optionListId: list.optionListId } : {}),
    });
    fieldIds[spec.key] = String(added["fieldDefinitionId"]);
    const catalog = option ? ((added["options"] as Array<{ fieldOptionId: string; optionKey: string; optionDisplayText: string }>) ?? []) : [];
    optionIds[spec.key] = Object.fromEntries(catalog.map((entry) => [entry.optionKey, entry.fieldOptionId]));
    elements.push({
      kind: "field",
      fieldDefinitionId: fieldIds[spec.key],
      control: option ? "select" : "text",
      label: spec.name,
      required: false,
      layout: { columnSpan: 2, startOnNewRow: false },
      validation: {},
      ...(option ? { options: catalog.map((entry, index) => ({ fieldOptionId: entry.fieldOptionId, optionKey: entry.optionKey, label: entry.optionDisplayText, sortOrder: index + 1, isActive: true })) } : {}),
    });
  }
  const layout = { layoutSchemaVersion: 3, sourceLanguage: "en", title: formName, sections: [{ sectionKey: "main", title: "Case", gridColumns: 4, elements }] };
  const draft = (await designer.get(`/api/v1/form-definitions/${formDefinitionId}`))["draft"] as Json | null;
  const saved = await designer.put(`/api/v1/form-definitions/${formDefinitionId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify(layout) });
  await designer.post(`/api/v1/form-definitions/${formDefinitionId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: `C14b list e2e ${run}` });
  return { form: { formDefinitionId, fieldIds, optionIds, relationshipIds: {} }, list, formName };
}

/** The list item entries of one organization list as policy entries (LIST_OPTION), by option key. */
export async function listPolicyEntries(owner: RawApi, list: CreatedList): Promise<Map<string, PolicyEntry>> {
  const snapshot = await readPolicies(owner, "LIST_OPTION", { optionListId: list.optionListId });
  return new Map(snapshot.entries.map((entry) => [entry.optionKey, entry]));
}

export { createMultilingualForm };

/** Moves the keyboard focus to `target` with Tab or Shift+Tab (whichever direction the target lies in DOM order; bounded). */
export async function keyboardTo(page: Page, target: Locator, maximum = 200): Promise<void> {
  const handle = await target.elementHandle();
  const forward = await page.evaluate((element) => {
    const active = document.activeElement;
    return !active || !element || Boolean(active.compareDocumentPosition(element) & Node.DOCUMENT_POSITION_FOLLOWING);
  }, handle);
  for (let i = 0; i < maximum; i++) {
    if (await page.evaluate((element) => document.activeElement === element, handle)) {
      return;
    }
    await page.keyboard.press(forward ? "Tab" : "Shift+Tab");
  }
  throw new Error("the keyboard never reached the target element");
}
