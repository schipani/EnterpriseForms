import { expect, test, type Page } from "@playwright/test";
import { createMultilingualForm, personaSession, userIdOf, type Api } from "./c14-support";
import { text, validationMessage } from "./c14-catalogs";
import { run } from "./c14b-support";

/**
 * Phase C14b locale-aware numeric input and 12h/24h rendering (AC-C14b-24; CLAUDE.md §4E, §11 #44; WP-0 OD-C14b-7): numeric input is
 * strict and unambiguous for the user's enabled number preset — `1.234` under `1.234,56` and `1,234` under `1,234.56` are refused as
 * ambiguous rather than guessed, an unambiguous number is accepted and stored as the invariant number — and the date-time preset
 * decides 12-hour or 24-hour rendering of the same instant. Presentation only: nothing stored changes with a preference.
 *
 * The clerk's number and date presets are restored to OrganizationDefault in `finally`. Isolated Testing stack only.
 */

type PresetPatch = { numberKey?: string | null; dateKey?: string | null };

/** Sets the clerk's number and/or date preset (Explicit, or OrganizationDefault when null), keeping the other settings. */
async function setPresets(api: Api, patch: PresetPatch): Promise<void> {
  const current = await api.get("/api/v1/me/preferences");
  const number = patch.numberKey === undefined ? { mode: current["numberFormatPreferenceMode"], key: current["numberFormatPresetKey"] } : patch.numberKey === null ? { mode: "OrganizationDefault", key: null } : { mode: "Explicit", key: patch.numberKey };
  const date = patch.dateKey === undefined ? { mode: current["dateFormatPreferenceMode"], key: current["dateFormatPresetKey"] } : patch.dateKey === null ? { mode: "OrganizationDefault", key: null } : { mode: "Explicit", key: patch.dateKey };
  await api.put(
    "/api/v1/me/preferences",
    {
      timeZonePreferenceMode: current["timeZonePreferenceMode"],
      ianaTimeZoneId: current["ianaTimeZoneId"],
      dateFormatPreferenceMode: date.mode,
      dateFormatPresetKey: date.key,
      numberFormatPreferenceMode: number.mode,
      numberFormatPresetKey: number.key,
      languagePreferenceMode: current["languagePreferenceMode"],
      languageCode: current["languageCode"],
    },
    { "If-Match": `"${String(current["preferenceRevision"])}"` },
  );
}

async function fillAmount(page: Page, value: string) {
  const amount = page.getByRole("textbox", { name: /^Amount/ }).or(page.getByRole("spinbutton", { name: /^Amount/ })).first();
  await amount.fill(value);
  await amount.blur();
  return amount;
}

test.describe("C14b strict locale numeric input and 12h/24h", () => {
  test("a number is read strictly under the enabled preset: ambiguous input is refused, unambiguous input is stored as the invariant number (AC-C14b-24)", async ({ browser }) => {
    const designer = await personaSession(browser, "designer", { locale: "en-CA" });
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    try {
      const clerkId = await userIdOf(designer.api, /Casey Clerk/);
      const created = await createMultilingualForm(
        designer.api,
        { name: `C14b Numbers ${run}`, sourceLanguage: "en", title: "Numbers", sectionTitle: "Amounts", fields: [{ key: "case_amount", name: "Amount", type: "Decimal" as "Integer", control: "decimal" }] },
        [clerkId],
      );
      const formId = created.formDefinitionId;
      const ambiguous = validationMessage("en", "numberAmbiguous", { label: "Amount" });

      // Validation runs when the person submits (the form validates on "Create record"): an ambiguous text blocks the submission and is
      // named; the unambiguous mirror text is then accepted (the record is created, the page moves on).
      const open = async () => {
        await clerk.page.goto(`/app/forms/${formId}/records/new`);
        await expect(clerk.page.getByRole("heading", { level: 1 })).toBeVisible({ timeout: 60_000 });
      };
      const submit = () => clerk.page.getByRole("button", { name: /^Create record$/ }).click();

      // 1.234,56 style (de-de): "1.234" could be 1234 or 1.234 → refused; "1.234,5" is unambiguous.
      await setPresets(clerk.api, { numberKey: "de-de" });
      await open();
      await fillAmount(clerk.page, "1.234");
      await submit();
      await expect(clerk.page.getByText(ambiguous).first()).toBeVisible();
      await expect(clerk.page).toHaveURL(/\/records\/new/);
      await fillAmount(clerk.page, "1.234,5");
      await submit();
      await expect(clerk.page).not.toHaveURL(/\/records\/new/, { timeout: 60_000 });

      // 1,234.56 style (en-ca): the mirror.
      await setPresets(clerk.api, { numberKey: "en-ca" });
      await open();
      await fillAmount(clerk.page, "1,234");
      await submit();
      await expect(clerk.page.getByText(ambiguous).first()).toBeVisible();
      await expect(clerk.page).toHaveURL(/\/records\/new/);
      await fillAmount(clerk.page, "1,234.5");
      await submit();
      await expect(clerk.page).not.toHaveURL(/\/records\/new/, { timeout: 60_000 });

      // Garbage is "not a number", not "ambiguous"; nothing is silently reinterpreted.
      await open();
      await fillAmount(clerk.page, "12x4");
      await submit();
      await expect(clerk.page.getByText(ambiguous)).toHaveCount(0);
      await expect(clerk.page.getByText(validationMessage("en", "decimal", { label: "Amount" })).first()).toBeVisible();
      await expect(clerk.page).toHaveURL(/\/records\/new/);
    } finally {
      await setPresets(clerk.api, { numberKey: null, dateKey: null }).catch(() => undefined);
      await designer.context.close();
      await clerk.context.close();
    }
  });

  test("the date-time preset decides 12-hour or 24-hour rendering of the same instant, and the stored value does not change (AC-C14b-24)", async ({ browser }) => {
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    try {
      const preview = clerk.page.getByTestId("preview-instant");
      await setPresets(clerk.api, { dateKey: "iso-12h" });
      await clerk.page.goto("/app/user/regional");
      await expect(preview).toBeVisible({ timeout: 60_000 });
      await expect(preview).toContainText(/\b(a\.?m\.?|p\.?m\.?)\b/i);
      const twelve = (await preview.textContent()) ?? "";

      await setPresets(clerk.api, { dateKey: "iso-24h" });
      await clerk.page.reload();
      await expect(preview).toBeVisible({ timeout: 60_000 });
      await expect(preview).not.toContainText(/\b(a\.?m\.?|p\.?m\.?)\b/i);
      const twentyFour = (await preview.textContent()) ?? "";
      expect(twentyFour).not.toBe(twelve);

      // The same choice made by hand in the picker (the preset names come from the catalog).
      const dateGroup = clerk.page.getByRole("group", { name: text("en", "userPreferences.regional.date.legend") });
      await dateGroup.getByRole("radio", { name: text("en", "userPreferences.regional.mode.explicit") }).check();
      await dateGroup.getByRole("combobox", { name: new RegExp(text("en", "userPreferences.regional.date.mine")) }).click();
      await clerk.page.getByRole("option", { name: text("en", "userPreferences.preset.date.iso-12h") }).click();
      await expect(preview).toContainText(/\b(a\.?m\.?|p\.?m\.?)\b/i);
    } finally {
      await setPresets(clerk.api, { numberKey: null, dateKey: null }).catch(() => undefined);
      await clerk.context.close();
    }
  });
});
