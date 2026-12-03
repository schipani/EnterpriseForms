import { expect, type Page } from "@playwright/test";
import { text, type InterfaceLanguage } from "../e2e/c14-catalogs";

/**
 * Phase C14b Console onboarding support (OD-C14b-8 A): the new-organization request needs an explicit country and the regional
 * defaults proposed for it (PG-073 `OnboardingDefaultsCard`). Texts come from the Console catalogs.
 */

const escape = (value: string) => value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

export const countryPicker = (page: Page, language: InterfaceLanguage = "en") => page.getByRole("combobox", { name: new RegExp("^" + escape(text(language, "console.onboardingNew.country"))) });

/** Chooses the country by pointer and waits for the proposed, editable defaults (the Console proposes zone, language and presets). */
export async function chooseOnboardingCountry(page: Page, countryName: string | RegExp = "Canada", language: InterfaceLanguage = "en"): Promise<void> {
  const picker = countryPicker(page, language);
  await expect(picker).toBeVisible({ timeout: 60_000 });
  await picker.click();
  await page.getByRole("option", { name: countryName, exact: typeof countryName === "string" }).click();
  await expect(page.getByText(text(language, "console.onboardingNew.defaults.editable"))).toBeVisible({ timeout: 30_000 });
}

/** The same by keyboard only: focus the country list, open it, type the name, choose with Enter. */
export async function chooseOnboardingCountryByKeyboard(page: Page, typeahead = "Canada", language: InterfaceLanguage = "en"): Promise<void> {
  const picker = countryPicker(page, language);
  await expect(picker).toBeVisible({ timeout: 60_000 });
  await picker.focus();
  await page.keyboard.press("Space");
  await page.keyboard.type(typeahead);
  await page.keyboard.press("Enter");
  await expect(page.getByText(text(language, "console.onboardingNew.defaults.editable"))).toBeVisible({ timeout: 30_000 });
}
