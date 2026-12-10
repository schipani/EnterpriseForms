import AxeBuilder from "@axe-core/playwright";
import { expect, test, type Page } from "@playwright/test";
import { addDocumentCollection, addField, openFieldConfig, placeFromPicker, saveAndPublish, signIn, signOut } from "./support";

/**
 * BL-DOCSEC-01 DS-2b browser acceptance of the Protected document UI on the isolated "ds2a-accept" stack (the global setup refuses any other
 * target; run with E2E_EXPECTED_STACK_IDENTITY=ds2a-accept). Screenshots go to artifacts/stage-b/ds2b-ui (not committed).
 */
const run = Date.now().toString(36);
const SHOTS = "../../artifacts/stage-b/ds2b-ui";
const FORM = `DocSec ${run}`;
const PIN = "482915";
const shot = (page: Page, name: string) => page.screenshot({ path: `${SHOTS}/${name}.png`, fullPage: false });

const VIEWPORTS = [
  { name: "320", width: 320, height: 900 },
  { name: "768", width: 768, height: 1000 },
  { name: "1440", width: 1440, height: 900 },
  { name: "zoom200", width: 640, height: 900 },
  { name: "zoom400", width: 320, height: 450 },
];
async function accessibleAndContained(page: Page, label: string) {
  const results = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).disableRules(["region"]).analyze();
  expect(results.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(" | ")}`), `${label}: axe`).toEqual([]);
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow, `${label}: horizontal scroll`).toBeLessThanOrEqual(1);
}

let recordUrl = "";

test.describe.serial("DS-2b document security", () => {
  test("1 organization policy card: permit Protected with impact preview", async ({ page }) => {
    await signIn(page, "owner");
    await page.goto("/app/organization/data-protection");
    const card = page.getByRole("region", { name: "Document security" }).or(page.locator("section", { has: page.getByRole("heading", { name: "Document security" }) })).first();
    await expect(page.getByText("Document security").first()).toBeVisible();
    const protectedBox = page.getByRole("checkbox", { name: /Protected/ });
    await expect(protectedBox).toBeEnabled();
    if (!(await protectedBox.isChecked())) {
      await protectedBox.check();
    }
    await page.getByRole("button", { name: "Preview the impact" }).click();
    await expect(page.getByText("Impact of this change")).toBeVisible();
    await page.getByLabel(/Reason for the change/).fill("Allow PIN protection");
    await page.getByRole("checkbox", { name: /development-only step-up/ }).first().check();
    await shot(page, "01-policy-card");
    await page.getByRole("button", { name: "Save policy" }).click();
    await expect(page.getByText("Policy saved")).toBeVisible();
    void card;
    await signOut(page);
  });

  test("2 designer: File field document security settings and publish", async ({ page }) => {
    await signIn(page, "designer");
    await page.goto("/app/forms/new");
    await page.getByLabel("Form name").fill(FORM);
    await page.getByRole("checkbox", { name: /clerk/i }).check();
    await page.getByRole("button", { name: "Create form" }).click();
    await expect(page.getByRole("heading", { level: 1, name: FORM })).toBeVisible();
    await addField(page, "Title", "String");
    await addDocumentCollection(page, "Evidence");
    await placeFromPicker(page, "Add field", /Title/);
    await placeFromPicker(page, "Add document collection", /Evidence/);
    const modal = await openFieldConfig(page, "Evidence", "Security & Encryption");
    await expect(modal.getByText("Document security", { exact: true })).toBeVisible();
    await expect(modal.getByRole("checkbox", { name: /Protected/ })).toBeChecked();
    await shot(page, "02-designer-settings");
    await modal.getByRole("button", { name: "Apply Changes" }).click();
    await expect(modal).toBeHidden();
    await saveAndPublish(page, "document security form");
    await signOut(page);
  });

  test("3 upload a Protected document: mismatch, rule failure, success", async ({ page }) => {
    await signIn(page, "clerk");
    await page.goto("/app/forms");
    await page.getByRole("row", { name: new RegExp(FORM) }).getByRole("button", { name: "New record" }).click();
    await page.getByLabel(/Title/).fill("Case");
    await page.getByRole("button", { name: "Create record" }).click();
    await expect(page.getByText("Integrity: Verified")).toBeVisible();
    recordUrl = page.url();
    await page.getByRole("tab", { name: "Documents" }).click();
    const input = page.getByLabel(/Choose files for Evidence/);
    await input.setInputFiles([{ name: "secret.txt", mimeType: "text/plain", buffer: Buffer.from(`synthetic secret ${run}`) }]);
    const dialog = page.getByRole("dialog", { name: "Choose the document security" });
    await expect(dialog).toBeVisible();
    await dialog.getByRole("radio", { name: /Protected/ }).check();
    await dialog.getByLabel(/^PIN/).fill("111111");
    await dialog.getByLabel(/^Confirm the PIN/).fill("222222");
    await expect(dialog.getByText("The two PINs do not match")).toBeVisible();
    await expect(dialog.getByRole("button", { name: "Upload" })).toBeDisabled();
    await shot(page, "03a-upload-mismatch");
    await dialog.getByLabel(/^Confirm the PIN/).fill("111111");
    await dialog.getByRole("button", { name: "Upload" }).click();
    // A PIN rule refusal fails the upload (never silently Secured) with the catalogue sentence; retry with a valid PIN.
    await expect(page.getByText(/cannot repeat one digit/).first()).toBeVisible({ timeout: 60_000 });
    await shot(page, "03b-rule-failure");
    await page.getByRole("button", { name: "Retry with PIN" }).click();
    const retry = page.getByRole("dialog", { name: "Enter the PIN again" });
    await retry.getByLabel(/^PIN/).fill(PIN);
    await retry.getByRole("button", { name: "Retry" }).click();
    await expect(page.getByRole("rowheader", { name: "secret.txt" })).toBeVisible({ timeout: 120_000 });
    const row = page.getByRole("row", { name: /secret\.txt/ });
    await expect(row.getByText(/^Protected, (locked|unlocked until)/)).toBeVisible();
    await shot(page, "03c-protected-badge");
  });
});
