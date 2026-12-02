import { expect, test } from "@playwright/test";
import { apiAs, personaSession, signInAs, type Api } from "./c14-support";
import { text } from "./c14-catalogs";
import { rawApi, run, setAvailability, snapshotOrganization } from "./c14b-support";

/**
 * Phase C14b personal preferences and disabled choices (AC-C14b-08; WP-0 §3.6, §3.11; CLAUDE.md §4G scenario 7): a user's Explicit
 * time zone that the organization later disables stays saved and shows a notice while the organization default is used; saving that
 * area is blocked until another choice is made. A BrowserDefault whose browser zone is disabled shows a notice and uses the organization
 * default, and the stored mode (BrowserDefault) is never changed. Neither can bypass the organization's availability.
 *
 * Restores: the personas' preferences (OrganizationDefault) and the touched policies. Isolated Testing stack only.
 */

const VANCOUVER = "America/Vancouver";
const TORONTO = "America/Toronto";

type Prefs = { timeZonePreferenceMode: string; ianaTimeZoneId: string | null; preferenceRevision: number };

async function readPrefs(api: Api): Promise<Prefs> {
  const current = await api.get("/api/v1/me/preferences");
  return { timeZonePreferenceMode: String(current["timeZonePreferenceMode"]), ianaTimeZoneId: (current["ianaTimeZoneId"] as string | null) ?? null, preferenceRevision: Number(current["preferenceRevision"]) };
}

/** Sets the time-zone preference only (the other settings are kept), through the user's own API as the SPA does. */
async function setZonePreference(api: Api, mode: "OrganizationDefault" | "BrowserDefault" | "Explicit", zone: string | null = null): Promise<void> {
  const current = await api.get("/api/v1/me/preferences");
  await api.put(
    "/api/v1/me/preferences",
    {
      timeZonePreferenceMode: mode,
      ianaTimeZoneId: mode === "Explicit" ? zone : null,
      dateFormatPreferenceMode: current["dateFormatPreferenceMode"],
      dateFormatPresetKey: current["dateFormatPresetKey"],
      numberFormatPreferenceMode: current["numberFormatPreferenceMode"],
      numberFormatPresetKey: current["numberFormatPresetKey"],
      languagePreferenceMode: current["languagePreferenceMode"],
      languageCode: current["languageCode"],
    },
    { "If-Match": `"${String(current["preferenceRevision"])}"` },
  );
}

const zoneSettingName = (language: "en" | "fr") => text(language, "userPreferences.availability.setting.timeZone");

test.describe("C14b disabled choices in personal preferences", () => {
  test("a disabled Explicit time zone stays saved, shows the notice, uses the organization default and blocks saving until replaced (AC-C14b-08)", async ({ browser }) => {
    const owner = await personaSession(browser, "owner", { locale: "en-CA" });
    const ownerApi = await rawApi(owner.page);
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    const snapshot = await snapshotOrganization(ownerApi, ["TIME_ZONE"]);
    try {
      await setZonePreference(clerk.api, "Explicit", VANCOUVER);
      const vancouver = snapshot.policies[0]!.entries.find((entry) => entry.optionKey === VANCOUVER)!;
      expect(vancouver.isOptionEnabled, "fixture: Vancouver starts enabled").toBe(true);
      await setAvailability(ownerApi, "TIME_ZONE", new Map([[vancouver.catalogOptionId, false]]), `disable a saved zone ${run}`);

      await clerk.page.goto("/app/user/regional");
      const group = clerk.page.getByRole("group", { name: text("en", "userPreferences.regional.timeZone.legend") });
      await expect(group).toBeVisible({ timeout: 60_000 });
      await expect(clerk.page.getByText(text("en", "userPreferences.availability.explicitDisabled", { setting: zoneSettingName("en") }))).toBeVisible();
      // The organization default formats meanwhile (the preview is not the disabled zone) ...
      await expect(clerk.page.getByTestId("preview-zone")).not.toContainText(VANCOUVER);
      // ... and the saved choice is untouched (mode and value) and shown as unavailable in the picker.
      const stored = await readPrefs(clerk.api);
      expect(stored.timeZonePreferenceMode).toBe("Explicit");
      expect(stored.ianaTimeZoneId).toBe(VANCOUVER);
      await expect(group.getByRole("combobox", { name: new RegExp(text("en", "userPreferences.regional.timeZone.mine")) })).toHaveAttribute("data-availability", "DisabledByOrganization");

      // Saving the area is blocked (also though only another setting could have changed): the field says what to do, nothing is written.
      await clerk.page.getByRole("button", { name: text("en", "userPreferences.regional.save") }).click();
      await expect(group.getByText(text("en", "userPreferences.availability.blocked"))).toBeVisible();
      expect((await readPrefs(clerk.api)).preferenceRevision).toBe(stored.preferenceRevision);

      // Choosing an available zone clears the block and saves.
      const picker = group.getByRole("combobox", { name: new RegExp(text("en", "userPreferences.regional.timeZone.mine")) });
      await picker.click();
      await clerk.page.getByRole("option", { name: /Winnipeg/ }).click();
      await clerk.page.getByRole("button", { name: text("en", "userPreferences.regional.save") }).click();
      await expect(clerk.page.getByText(text("en", "userPreferences.regional.saved"))).toBeVisible({ timeout: 30_000 });
      expect((await readPrefs(clerk.api)).ianaTimeZoneId).toBe("America/Winnipeg");

      // A forged request cannot choose the disabled zone either (server-side, not only the picker).
      const rawClerk = await rawApi(clerk.page);
      const current = await clerk.api.get("/api/v1/me/preferences");
      const forged = await rawClerk.put(
        "/api/v1/me/preferences",
        { ...Object.fromEntries(["dateFormatPreferenceMode", "dateFormatPresetKey", "numberFormatPreferenceMode", "numberFormatPresetKey", "languagePreferenceMode", "languageCode"].map((key) => [key, current[key]])), timeZonePreferenceMode: "Explicit", ianaTimeZoneId: VANCOUVER },
        { "If-Match": `"${String(current["preferenceRevision"])}"` },
      );
      expect(forged.status).toBeGreaterThanOrEqual(400);
      expect(forged.text).toContain("ORGANIZATION_OPTION_DISABLED");
    } finally {
      await setZonePreference(clerk.api, "OrganizationDefault").catch(() => undefined);
      await snapshot.restore().catch(() => undefined);
      await owner.context.close();
      await clerk.context.close();
    }
  });

  test("a BrowserDefault whose browser zone is disabled shows the notice and uses the organization default; the stored mode never changes (AC-C14b-08)", async ({ browser }) => {
    const owner = await personaSession(browser, "owner", { locale: "en-CA" });
    const ownerApi = await rawApi(owner.page);
    const context = await browser.newContext({ locale: "en-CA", timezoneId: VANCOUVER, viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    const snapshot = await snapshotOrganization(ownerApi, ["TIME_ZONE"]);
    let clerkApi: Api | null = null;
    try {
      await signInAs(page, "clerk");
      clerkApi = await apiAs(page);
      await setZonePreference(clerkApi, "BrowserDefault");
      const vancouver = snapshot.policies[0]!.entries.find((entry) => entry.optionKey === VANCOUVER)!;
      await setAvailability(ownerApi, "TIME_ZONE", new Map([[vancouver.catalogOptionId, false]]), `disable the browser zone ${run}`);

      await page.goto("/app/user/regional");
      const group = page.getByRole("group", { name: text("en", "userPreferences.regional.timeZone.legend") });
      await expect(group).toBeVisible({ timeout: 60_000 });
      await expect(page.getByText(text("en", "userPreferences.availability.browserDisabled", { setting: zoneSettingName("en") }))).toBeVisible();
      await expect(page.getByTestId("preview-zone")).toContainText(TORONTO);
      // The choice to follow the browser stays saved and selected; nothing was written by showing the notice.
      const stored = await readPrefs(clerkApi);
      expect(stored.timeZonePreferenceMode).toBe("BrowserDefault");
      expect(stored.ianaTimeZoneId).toBeNull();
      await expect(group.locator('input[type="radio"][value="BrowserDefault"]')).toBeChecked();

      // Re-enabling the zone removes the notice; the browser zone is used again.
      await setAvailability(ownerApi, "TIME_ZONE", new Map([[vancouver.catalogOptionId, true]]), `enable the browser zone ${run}`);
      await page.reload();
      await expect(page.getByText(text("en", "userPreferences.availability.browserDisabled", { setting: zoneSettingName("en") }))).toHaveCount(0);
      await expect(page.getByTestId("preview-zone")).toContainText(VANCOUVER);
    } finally {
      if (clerkApi) {
        await setZonePreference(clerkApi, "OrganizationDefault").catch(() => undefined);
      }
      await snapshot.restore().catch(() => undefined);
      await owner.context.close();
      await context.close();
    }
  });
});
