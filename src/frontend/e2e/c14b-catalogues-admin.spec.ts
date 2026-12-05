import { expect, test } from "@playwright/test";
import { choose, personaSession, type PersonaSession } from "./c14-support";
import { messagePattern, text } from "./c14-catalogs";
import {
  applyReviewed,
  workspaceOf,
  entryRow,
  expectApplied,
  disableAllExcept,
  keyboardTo,
  openCatalogues,
  openReview,
  pickerOptionLabels,
  rawApi,
  readPolicies,
  readSettings,
  run,
  setAvailability,
  snapshotOrganization,
  toggleOf,
  withoutRevision,
  writeSettings,
  type RawApi,
} from "./c14b-support";

/**
 * Phase C14b PG-044 "Organization Catalogues and Availability" (AC-C14b-03, -07, -09, -10, -21; WP-0 §3.11, §11), as the one-catalogue-at-a-time
 * workspace of BL-UX-02 (a section per catalogue, an availability switch per option, unsaved changes reviewed and saved together): an Ontario
 * organization enables only America/Toronto and America/Winnipeg and every member's picker shows exactly those two, in database order,
 * with the default still selected; re-enabling restores a zone; bulk selection works by keyboard; a stale head shows the conflict
 * prompt; a configured default can only be disabled together with its replacement.
 *
 * The shared test organization is restored in `finally` (policies of the touched types and the organization defaults). Isolated
 * Testing stack only.
 */

const TORONTO = "America/Toronto";
const WINNIPEG = "America/Winnipeg";
const VANCOUVER = "America/Vancouver";

async function ownerSession(browser: Parameters<typeof personaSession>[0]): Promise<{ session: PersonaSession; api: RawApi }> {
  const session = await personaSession(browser, "owner", { locale: "en-CA" });
  return { session, api: await rawApi(session.page) };
}

/** The member-visible time-zone lookup (`organizationContext=true`): option keys in server order and the default's key. */
async function zoneLookup(api: RawApi): Promise<{ keys: string[]; defaultKey: string | null }> {
  const keys: string[] = [];
  let defaultKey: string | null = null;
  let cursor: string | null = null;
  for (let page = 0; page < 10; page++) {
    const response = await api.get(`/api/v1/catalog/time-zones?organizationContext=true&pageSize=100${cursor ? `&cursor=${encodeURIComponent(cursor)}` : ""}`);
    expect(response.status, response.text).toBe(200);
    for (const option of (response.body["effectiveOptions"] as Array<{ key: string; isDefault: boolean }>) ?? []) {
      keys.push(option.key);
      if (option.isDefault) {
        defaultKey = option.key;
      }
    }
    cursor = (response.body["nextCursor"] as string | null) ?? null;
    if (!cursor) {
      break;
    }
  }
  return { keys, defaultKey };
}

test.describe("C14b PG-044 catalogue availability", () => {
  test("an Ontario organization enables only America/Toronto and America/Winnipeg: members see exactly those two, in database order, default kept (AC-C14b-03, AC-C14b-21)", async ({ browser }) => {
    const { session, api } = await ownerSession(browser);
    const member = await personaSession(browser, "clerk", { locale: "en-CA" });
    const snapshot = await snapshotOrganization(api, ["TIME_ZONE"]);
    try {
      await writeSettings(api, { ...withoutRevision(snapshot.settings), defaultIanaTimeZoneId: TORONTO });
      const zones = snapshot.policies[0]!;
      const toronto = zones.entries.find((entry) => entry.optionKey === TORONTO)!;
      const winnipeg = zones.entries.find((entry) => entry.optionKey === WINNIPEG)!;
      expect(toronto && winnipeg, "Toronto and Winnipeg are catalogue zones").toBeTruthy();

      const card = await openCatalogues(session.page, "TIME_ZONE");
      // Disable shown, page by page, with the two zones that stay switched back on each page they appear on.
      await disableAllExcept(session.page, [TORONTO, WINNIPEG]);
      await expect(card.getByTestId("catalog-pending")).toContainText(String(zones.entries.filter((entry) => entry.isOptionEnabled).length - 2));
      await applyReviewed(card, `Ontario organization ${run}`);
      await expectApplied(card);

      // Lookups now: exactly the two, in the persisted order (the same order the policy list reports), default still Toronto.
      const expectedOrder = [toronto, winnipeg].sort((a, b) => a.databaseSortOrder - b.databaseSortOrder).map((entry) => entry.optionKey);
      await expect(async () => {
        const lookup = await zoneLookup(await rawApi(member.page));
        expect(lookup.keys).toEqual(expectedOrder);
        expect(lookup.defaultKey).toBe(TORONTO);
      }).toPass({ timeout: 60_000 });

      // The member's preferences picker shows the same two choices.
      await member.page.goto("/app/user/regional");
      const group = member.page.getByRole("group", { name: text("en", "userPreferences.regional.timeZone.legend") });
      await expect(group).toBeVisible({ timeout: 60_000 });
      await group.getByRole("radio", { name: text("en", "userPreferences.regional.mode.explicit") }).check();
      const labels = await pickerOptionLabels(member.page, group.getByRole("combobox", { name: new RegExp(text("en", "userPreferences.regional.timeZone.mine")) }));
      expect(labels).toHaveLength(2);
      expect(labels[expectedOrder.indexOf(TORONTO)]).toMatch(/Toronto/);
      expect(labels[expectedOrder.indexOf(WINNIPEG)]).toMatch(/Winnipeg/);
      // The organization default is still the organization choice of the group.
      await expect(group.getByRole("radio", { name: /Toronto/ }).first()).toBeVisible();

      // Another section of the workspace loads on its own (the sidebar opens it; BL-UX-02).
      await session.page.goto("/app/organization/catalogs/languages");
      await workspaceOf(session.page, "LANGUAGE").waitFor();
    } finally {
      await snapshot.restore().catch(() => undefined);
      await session.context.close();
      await member.context.close();
    }
  });

  test("re-enabling a zone restores it to the picker and keeps history (AC-C14b-09)", async ({ browser }) => {
    const { session, api } = await ownerSession(browser);
    const snapshot = await snapshotOrganization(api, ["TIME_ZONE"]);
    try {
      const zones = snapshot.policies[0]!;
      const keep = new Set([TORONTO, WINNIPEG]);
      // Fixture: only the two zones enabled (through the API, the UI path is the previous test).
      await setAvailability(api, "TIME_ZONE", new Map(zones.entries.map((entry) => [entry.catalogOptionId, keep.has(entry.optionKey)])), `fixture ${run}`);
      const card = await openCatalogues(session.page, "TIME_ZONE");
      await card.getByRole("searchbox", { name: messagePattern("en", "organizations.catalogs.card.search") }).fill("Vancouver");
      const row = entryRow(card, VANCOUVER);
      await expect(row).toBeVisible({ timeout: 30_000 });
      await expect(row).toContainText(text("en", "organizations.catalogs.workspace.row.disabled"));
      await toggleOf(row).click();
      await expect(row).toContainText(text("en", "organizations.catalogs.row.willEnable"));
      await applyReviewed(card, `Re-enable Vancouver ${run}`);
      await expectApplied(card);
      await expect(async () => {
        expect((await zoneLookup(api)).keys).toContain(VANCOUVER);
      }).toPass({ timeout: 60_000 });
      // The entry is available again in the policy list.
      const after = await readPolicies(api, "TIME_ZONE");
      expect(after.entries.find((entry) => entry.optionKey === VANCOUVER)?.isOptionEnabled).toBe(true);
    } finally {
      await snapshot.restore().catch(() => undefined);
      await session.context.close();
    }
  });

  test("bulk selection is operable by keyboard alone and changes nothing until applied (AC-C14b-21)", async ({ browser }) => {
    const { session, api } = await ownerSession(browser);
    const before = await readPolicies(api, "DATE_FORMAT");
    try {
      const card = await openCatalogues(session.page, "DATE_FORMAT");
      const firstRow = card.locator('[data-testid="catalog-entry"]').first();
      // A switch is a single tab stop operated with Space; the unsaved-change bar then names the change.
      await firstRow.getByRole("switch").focus();
      await session.page.keyboard.press("Space");
      await expect(card.getByTestId("catalog-pending")).toHaveText(text("en", "organizations.catalogs.workspace.bar.summary", { count: 1 }));
      // Review is reachable with Tab and operated with Enter; Escape closes it again and nothing was written.
      const review = card.getByRole("button", { name: text("en", "organizations.catalogs.workspace.bar.review"), exact: true });
      await keyboardTo(session.page, review);
      await session.page.keyboard.press("Enter");
      await expect(card.getByRole("heading", { name: text("en", "organizations.catalogs.review.title") })).toBeVisible();
      await session.page.keyboard.press("Escape");
      await expect(card.getByRole("dialog")).toHaveCount(0);
      // Discarding is also by keyboard; nothing was written.
      const discard = card.getByRole("button", { name: text("en", "organizations.catalogs.review.discard"), exact: true });
      await keyboardTo(session.page, discard);
      await session.page.keyboard.press("Enter");
      await expect(card.getByTestId("catalog-pending")).toHaveCount(0);
      const after = await readPolicies(api, "DATE_FORMAT");
      expect(after.revision).toBe(before.revision);
    } finally {
      await session.context.close();
    }
  });

  test("a change made elsewhere shows the conflict prompt, and reloading clears the stale draft (AC-C14b-10, AC-C14b-11)", async ({ browser }) => {
    const { session, api } = await ownerSession(browser);
    const snapshot = await snapshotOrganization(api, ["DATE_FORMAT"]);
    try {
      const entries = snapshot.policies[0]!.entries.filter((entry) => entry.isOptionEnabled && !entry.isDefault);
      expect(entries.length).toBeGreaterThanOrEqual(2);
      const [mine, theirs] = entries as [typeof entries[number], typeof entries[number]];
      const card = await openCatalogues(session.page, "DATE_FORMAT");
      // Another administrator changes the type first: the head revision this page loaded is now stale.
      await setAvailability(api, "DATE_FORMAT", new Map([[theirs.catalogOptionId, false]]), `elsewhere ${run}`);
      await toggleOf(entryRow(card, mine.optionKey)).click();
      await applyReviewed(card, `Conflict ${run}`);
      const problem = card.getByTestId("catalog-write-problem");
      await expect(problem).toBeVisible({ timeout: 60_000 });
      await expect(problem).toHaveAttribute("data-kind", "stale");
      await expect(problem).toContainText(text("en", "organizations.catalogs.write.staleGuidance"));
      await problem.getByRole("button", { name: text("en", "organizations.catalogs.write.reload") }).click();
      await expect(card.getByTestId("catalog-pending")).toHaveCount(0);
      await expect(card.getByTestId("catalog-write-problem")).toHaveCount(0);
      // Nothing of the refused draft was written; the other administrator's change is what the card shows now.
      const after = await readPolicies(api, "DATE_FORMAT");
      expect(after.entries.find((entry) => entry.optionKey === mine.optionKey)?.isOptionEnabled).toBe(true);
      expect(after.entries.find((entry) => entry.optionKey === theirs.optionKey)?.isOptionEnabled).toBe(false);
      await expect(entryRow(card, theirs.optionKey)).toContainText(text("en", "organizations.catalogs.workspace.row.disabled"));
    } finally {
      await snapshot.restore().catch(() => undefined);
      await session.context.close();
    }
  });

  test("the configured default cannot be disabled without choosing its replacement in the same change (AC-C14b-07, AC-C14b-21)", async ({ browser }) => {
    const { session, api } = await ownerSession(browser);
    const snapshot = await snapshotOrganization(api, ["TIME_ZONE"]);
    try {
      await writeSettings(api, { ...withoutRevision(snapshot.settings), defaultIanaTimeZoneId: TORONTO });
      const card = await openCatalogues(session.page, "TIME_ZONE");
      const toronto = entryRow(card, TORONTO);
      await expect(toronto).toContainText(text("en", "organizations.catalogs.row.default"));
      await expect(toronto).toContainText(text("en", "organizations.catalogs.workspace.row.defaultHelp"));
      await toggleOf(toronto).click();
      // The replacement is mandatory: applying without it (and without a reason) names what is missing and writes nothing.
      const dialog = await openReview(card);
      const replacement = dialog.getByRole("combobox", { name: messagePattern("en", "organizations.catalogs.workspace.review.replacementFor", {}, { anchored: false }) });
      await expect(replacement).toBeVisible();
      await dialog.getByRole("button", { name: messagePattern("en", "organizations.catalogs.review.apply") }).click();
      await expect(dialog.getByText(text("en", "organizations.catalogs.review.replacementMissing"))).toBeVisible();
      await expect(dialog.getByText(text("en", "organizations.catalogs.review.reasonMissing"))).toBeVisible();
      expect((await readSettings(api)).defaultIanaTimeZoneId).toBe(TORONTO);

      await choose(session.page, replacement, { name: /Winnipeg/ });
      await applyReviewed(card, `Replace the default ${run}`);
      await expectApplied(card);
      await expect(async () => {
        const settings = await readSettings(api);
        expect(settings.defaultIanaTimeZoneId).toBe(WINNIPEG);
      }).toPass({ timeout: 60_000 });
      const after = await readPolicies(api, "TIME_ZONE");
      expect(after.entries.find((entry) => entry.optionKey === TORONTO)?.isOptionEnabled).toBe(false);
      expect(after.entries.find((entry) => entry.optionKey === WINNIPEG)?.isOptionEnabled).toBe(true);
    } finally {
      await snapshot.restore().catch(() => undefined);
      await session.context.close();
    }
  });

  test("English cannot be disabled and its toggle says why (AC-C14b-07, WP-0 §3.10)", async ({ browser }) => {
    const { session } = await ownerSession(browser);
    try {
      const card = await openCatalogues(session.page, "LANGUAGE");
      const english = entryRow(card, "en");
      await expect(english).toContainText(text("en", "organizations.catalogs.row.englishLocked"));
      await expect(toggleOf(english)).toBeDisabled();
    } finally {
      await session.context.close();
    }
  });
});
