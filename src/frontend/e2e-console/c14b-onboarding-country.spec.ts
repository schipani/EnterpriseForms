import { expect, test, type Page } from "@playwright/test";
import { messagePattern, text } from "../e2e/c14-catalogs";
import { N, RUN, expectNoAxeViolations, expectNoHorizontalPageScroll, operatorPage } from "./support";

/**
 * Phase C14b Platform Console onboarding with an explicit country (AC-C14b-23; WP-0 §3.12, OD-C14b-8 A; CLAUDE.md §11 #48): the
 * request form asks for the organization's country, which is required; choosing Canada proposes America/Toronto, English and the
 * Canadian date and number presets in an editable preview, every other Canadian zone (and every other zone) stays selectable, the
 * defaults can be edited before the request is created, and changing the country discards the edits and proposes again. The values
 * are validated server-side against the verified reference snapshot (the Authority and Stage B tests prove the audit and the heads).
 *
 * Synthetic operators of the isolated security-test console only. Texts come from the Console catalogs (`console.onboardingNew.*`),
 * so a wording change never breaks the spec. Creating a request creates no organization (it still needs two approvals and key
 * custody), so nothing needs restoring.
 */

const t = (key: string, params: Record<string, string | number> = {}) => text("en", key, params);

const ownerSubject = (label: string, n: number) => `c14b-${RUN}-${label}-owner-${n}`;

async function fillOwners(page: Page, label: string): Promise<void> {
  for (const n of [1, 2, 3]) {
    await page.getByRole("textbox", { name: new RegExp(`Subject identifier \\(owner ${n}\\)`) }).fill(ownerSubject(label, n));
    await page.getByRole("textbox", { name: new RegExp(`Display name \\(owner ${n}\\)`) }).fill(`Owner ${n} ${RUN}`);
    await page.getByRole("combobox", { name: new RegExp(`Verification method \\(owner ${n}\\)`) }).click();
    await page.getByRole("option", { name: "Support call-back" }).click();
    await page.getByRole("textbox", { name: new RegExp(`Verification reference \\(owner ${n}\\)`) }).fill(`TICKET-${RUN}-${n}`);
  }
  await page.getByRole("textbox", { name: /Your justification/ }).fill("New customer contract signed and owners verified by call-back.");
}

async function openNew(page: Page): Promise<void> {
  await page.goto("/platform/onboarding/new");
  await expect(page.getByRole("heading", { name: "New organization", level: 1 })).toBeVisible();
  await expect(page.getByRole("textbox", { name: /Organization name/ })).toBeEnabled();
  // The reference catalogue is loaded (verified) before the country can be chosen.
  await expect(page.getByRole("combobox", { name: new RegExp(`^${t("console.onboardingNew.country")}`) })).toBeVisible({ timeout: 60_000 });
}

const countryPicker = (page: Page) => page.getByRole("combobox", { name: new RegExp(`^${t("console.onboardingNew.country")}`) });
const zonePicker = (page: Page) => page.getByRole("combobox", { name: new RegExp(`^${t("console.onboardingNew.zone")}`) });
const languagePicker = (page: Page) => page.getByRole("combobox", { name: new RegExp(`^${t("console.onboardingNew.language")}`) });
const datePicker = (page: Page) => page.getByRole("combobox", { name: new RegExp(`^${t("console.onboardingNew.datePreset")}`) });
const numberPicker = (page: Page) => page.getByRole("combobox", { name: new RegExp(`^${t("console.onboardingNew.numberPreset")}`) });

async function chooseCountry(page: Page, name: RegExp): Promise<void> {
  await countryPicker(page).click();
  await page.getByRole("option", { name }).first().click();
  // The proposal is prepared from the reference and shown in the editable preview.
  await expect(page.getByText(t("console.onboardingNew.defaults.editable"))).toBeVisible({ timeout: 30_000 });
}

test.describe("C14b onboarding country and regional defaults", () => {
  test("the country is required: creating a request without one names the field and creates nothing (AC-C14b-23)", async ({ browser }) => {
    const { context, page } = await operatorPage(browser, "dana");
    try {
      await openNew(page);
      await page.getByRole("textbox", { name: /Organization name/ }).fill(N("No Country Org"));
      await fillOwners(page, "nocountry");
      await page.getByRole("button", { name: "Create request" }).click();
      await expect(page.getByText(t("console.onboardingNew.country.required")).first()).toBeVisible();
      await expect(page).toHaveURL(/\/platform\/onboarding\/new$/);
    } finally {
      await context.close();
    }
  });

  test("Canada proposes America/Toronto, English and the Canadian presets in an editable preview; other zones stay selectable; a new country proposes again (AC-C14b-23, §11 #48)", async ({ browser }) => {
    const { context, page } = await operatorPage(browser, "ellis");
    try {
      await openNew(page);
      await chooseCountry(page, /^Canada$/);
      // The proposal.
      await expect(zonePicker(page)).toContainText(/Toronto/);
      await expect(languagePicker(page)).toContainText(/English/);
      await expect(datePicker(page)).toContainText(/Canada|2026|en-CA/i);
      await expect(numberPicker(page)).toContainText(/Canada|1,234|en-CA/i);
      await expect(page.getByText(messagePattern("en", "console.onboardingNew.preview.date")).first()).toBeVisible();
      await expect(page.getByText(messagePattern("en", "console.onboardingNew.preview.number")).first()).toBeVisible();

      // Every Canadian zone is selectable, and so is a zone of another country (found by the filter).
      await zonePicker(page).click();
      await expect(page.getByRole("option", { name: /Winnipeg/ })).toBeVisible();
      await page.getByRole("option", { name: /Winnipeg/ }).click();
      await expect(zonePicker(page)).toContainText(/Winnipeg/);
      await page.getByRole("textbox", { name: new RegExp(t("console.onboardingNew.zone.filter")) }).fill("Paris");
      await zonePicker(page).click();
      await expect(page.getByRole("option", { name: /Paris/ })).toBeVisible();
      await page.keyboard.press("Escape");
      await page.getByRole("textbox", { name: new RegExp(t("console.onboardingNew.zone.filter")) }).fill("");
      await expect(zonePicker(page)).toContainText(/Winnipeg/);

      // Changing the country discards the edits and proposes again for the new country.
      await chooseCountry(page, /^Mexico$/);
      await expect(zonePicker(page)).not.toContainText(/Winnipeg/);
      await expect(zonePicker(page)).toContainText(/Mexico/);
      await expectNoHorizontalPageScroll(page);
      await expectNoAxeViolations(page, "PG-073 new organization with regional defaults");
    } finally {
      await context.close();
    }
  });

  test("the edited defaults are carried into the request the approving operators review (AC-C14b-23)", async ({ browser }) => {
    const { context, page } = await operatorPage(browser, "frankie");
    try {
      await openNew(page);
      await page.getByRole("textbox", { name: /Organization name/ }).fill(N("Defaults Org"));
      await fillOwners(page, "defaults");
      await chooseCountry(page, /^Canada$/);
      await zonePicker(page).click();
      await page.getByRole("option", { name: /Winnipeg/ }).click();
      await page.getByRole("button", { name: "Create request" }).click();
      await expect(page.getByRole("heading", { name: "Onboarding request", level: 1 })).toBeVisible({ timeout: 60_000 });
      // The confirmed defaults are shown with the request (what the approvers sign).
      await expect(page.getByText(/Winnipeg/).first()).toBeVisible();
      await expect(page.getByText(/Canada/).first()).toBeVisible();
    } finally {
      await context.close();
    }
  });
});
