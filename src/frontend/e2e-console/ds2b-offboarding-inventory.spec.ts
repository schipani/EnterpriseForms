import { expect, test } from "@playwright/test";
import { expectNoAxeViolations, expectNoHorizontalPageScroll, operatorPage } from "./support";

/**
 * BL-DOCSEC-01 DS-2b Platform Console acceptance, PREPARED, NOT RUN. Runs only against the isolated console (playwright.console.config.ts
 * refuses 8092, 8095, 5173, 5195 and the other persistent ports, and its global setup proves the target). The acceptance stack's seeding
 * leaves an offboarding case at stage AuthorizeDisposition (access revoked, binding inventory stored, Partial, destruction acknowledgement
 * required) in E2E_DS2B_OFFBOARDING_CASE_ID, and a case whose export retained-version evidence is unverified at stage Revoke in
 * E2E_DS2B_OFFBOARDING_UNVERIFIED_CASE_ID. Skipped unless E2E_DS2B_ACCEPTANCE=1.
 *
 * Two operators act in separate browser contexts (two people, two browsers).
 */
const enabled = process.env["E2E_DS2B_ACCEPTANCE"] === "1";
const caseId = process.env["E2E_DS2B_OFFBOARDING_CASE_ID"];
const unverifiedCaseId = process.env["E2E_DS2B_OFFBOARDING_UNVERIFIED_CASE_ID"];

const VIEWPORTS = [
  { width: 320, height: 900 },
  { width: 768, height: 1000 },
  { width: 1440, height: 900 },
  { width: 640, height: 900 },
  { width: 320, height: 450 },
];

test.describe("DS-2b offboarding exclusion inventory", () => {
  test.skip(!enabled || !caseId, "needs the seeded acceptance stack (E2E_DS2B_ACCEPTANCE=1, E2E_DS2B_OFFBOARDING_CASE_ID)");

  test("both operators acknowledge destruction without transfer on their own, each bound to the inventory digest", async ({ browser }) => {
    const first = await operatorPage(browser, "dana");
    const second = await operatorPage(browser, "ellis");
    const digests: string[] = [];
    for (const [index, { page }] of [first, second].entries()) {
      await page.goto(`/platform/offboarding/${caseId}`);
      await expect(page.getByRole("heading", { name: "Exclusion inventory" })).toBeVisible();
      await expect(page.getByText(/Export fidelity: Partial/)).toBeVisible();
      digests.push((await page.getByText("Inventory digest (SHA-256)").locator("xpath=following::code[1]").innerText()).trim());
      const approve = page.getByRole("button", { name: "Approve stage: Authorize disposition" });
      await page.getByRole("textbox", { name: /Your justification/ }).fill(`Operator ${index + 1} reviewed the exclusion inventory.`);
      await expect(approve).toBeDisabled();
      await page.getByRole("checkbox", { name: /I acknowledge that \d+ items will be destroyed without transfer/ }).check();
      await expect(approve).toBeEnabled();
      await approve.click();
      const dialog = page.getByRole("dialog");
      await expect(dialog.getByText(/You acknowledge the destruction without transfer/)).toBeVisible();
      await dialog.getByRole("checkbox", { name: /I have reviewed/ }).check();
      await dialog.getByRole("button", { name: "Approve", exact: true }).click();
      await expect(page.getByText(/Your approval was recorded|The stage was completed/)).toBeVisible();
    }
    expect(digests[0]).toBe(digests[1]);
    await first.page.goto(`/platform/offboarding/${caseId}`);
    await expect(first.page.getByText(/Acknowledged destruction without transfer/).first()).toBeVisible();
    await first.context.close();
    await second.context.close();
  });

  test("the inventory page is accessible and contained at every viewport", async ({ browser }) => {
    const { page, context } = await operatorPage(browser, "dana");
    await page.goto(`/platform/offboarding/${caseId}`);
    await expect(page.getByRole("heading", { name: "Exclusion inventory" })).toBeVisible();
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize(viewport);
      await expectNoAxeViolations(page, `offboarding inventory at ${viewport.width}x${viewport.height}`);
      await expectNoHorizontalPageScroll(page);
    }
    await context.close();
  });

  test("Revoke is refused while the retained document versions are unverified", async ({ browser }) => {
    test.skip(!unverifiedCaseId, "needs E2E_DS2B_OFFBOARDING_UNVERIFIED_CASE_ID");
    const { page, context } = await operatorPage(browser, "dana");
    await page.goto(`/platform/offboarding/${unverifiedCaseId}`);
    await expect(page.getByText(/has not verified the export's retained document versions/)).toBeVisible();
    await expect(page.getByRole("button", { name: /^Approve stage: Revoke/ })).toBeDisabled();
    await context.close();
  });
});
