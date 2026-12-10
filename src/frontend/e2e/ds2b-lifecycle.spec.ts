import AxeBuilder from "@axe-core/playwright";
import { expect, test, type Page } from "@playwright/test";
import { signIn, type Persona } from "./support";

/**
 * BL-DOCSEC-01 DS-2b browser acceptance, PREPARED, NOT RUN: the lifecycle surfaces of Protected document security in the web app, through the
 * real API and Authority on the isolated acceptance stack (the playwright.config.ts global setup refuses any other target, and `signIn`
 * refuses an origin it did not verify; nothing here talks to a persistent stack).
 *
 * The acceptance stack's seeding step (run by the main agent, not by this spec) leaves, in the persona's organization:
 *  - E2E_DS2B_EXPORT_JOB_ID: a Ready JSON-archive export, owned by E2E_DS2B_EXPORT_PERSONA (default "clerk"), prepared while one Protected
 *    document was locked, so its job has withheldDocumentCount >= 1 (and fullFidelity false);
 *  - E2E_DS2B_IMPORT_JOB_ID: a record import of a JsonArchive with withheld documents, in state Validated (dry run complete);
 *  - E2E_DS2B_MIGRATION_JOB_ID: a migration import of a package with withheld documents, in state Verified with the mapping saved.
 * Without E2E_DS2B_ACCEPTANCE=1 the specs are skipped, so an ordinary run never depends on that seeding.
 */
const enabled = process.env["E2E_DS2B_ACCEPTANCE"] === "1";
const exportJobId = process.env["E2E_DS2B_EXPORT_JOB_ID"];
const importJobId = process.env["E2E_DS2B_IMPORT_JOB_ID"];
const migrationJobId = process.env["E2E_DS2B_MIGRATION_JOB_ID"];
const exportPersona = (process.env["E2E_DS2B_EXPORT_PERSONA"] ?? "clerk") as Persona;
const importPersona = (process.env["E2E_DS2B_IMPORT_PERSONA"] ?? "designer") as Persona;

const VIEWPORTS = [
  { name: "320", width: 320, height: 900 },
  { name: "768", width: 768, height: 1000 },
  { name: "1440", width: 1440, height: 900 },
  { name: "zoom200", width: 640, height: 900 },
  { name: "zoom400", width: 320, height: 450 },
];

async function expectAccessibleAndContained(page: Page, label: string): Promise<void> {
  const results = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).disableRules(["region"]).analyze();
  expect(results.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(" | ")}`), `${label}: axe violations`).toEqual([]);
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow, `${label}: horizontal scrolling`).toBeLessThanOrEqual(1);
}

test.describe("DS-2b export: withheld document inventory", () => {
  test.skip(!enabled || !exportJobId, "needs the seeded acceptance stack (E2E_DS2B_ACCEPTANCE=1, E2E_DS2B_EXPORT_JOB_ID)");

  test("the export card says which documents were withheld and that the copy is not full fidelity", async ({ page }) => {
    await signIn(page, exportPersona);
    await page.goto("/app/jobs");
    const card = page.getByRole("article").filter({ hasText: /JSON archive export/ }).first();
    await expect(card.getByText(/documents? (was|were) withheld/)).toBeVisible();
    await expect(card.getByText(/not a full-fidelity copy/)).toBeVisible();
    // The list comes with the single-export read (the card's own refresh), never as a file name or label: identifiers and a reason only.
    await card.getByRole("button", { name: /^Refresh JSON archive export/ }).click();
    await card.getByText(/Show the (\d+ )?withheld documents?/).click();
    const list = card.getByRole("list", { name: "Withheld documents" });
    await expect(list.getByRole("listitem").first()).toContainText("protected with a PIN");
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await expectAccessibleAndContained(page, `PG-026 withheld notice at ${viewport.name}`);
    }
  });

  test("the new-export review step tells the person that PIN-protected documents are never exported", async ({ page }) => {
    await signIn(page, exportPersona);
    await page.goto("/app/exports/new");
    await expect(page.getByRole("heading", { name: "Before you export" })).toBeVisible();
    await expect(page.getByText(/Documents protected with a PIN are never part of an export/)).toBeVisible();
    await page.getByRole("checkbox", { name: "Include documents" }).uncheck();
    await expect(page.getByText(/Documents protected with a PIN are never part of an export/)).toBeHidden();
  });
});

test.describe("DS-2b import: partial-source acknowledgement", () => {
  test.skip(!enabled || !importJobId, "needs the seeded acceptance stack (E2E_DS2B_ACCEPTANCE=1, E2E_DS2B_IMPORT_JOB_ID)");

  test("a partial archive cannot be approved until it is acknowledged, by keyboard", async ({ page }) => {
    await signIn(page, importPersona);
    await page.goto(`/app/imports/new?job=${importJobId}`);
    await expect(page.getByText(/This source is partial/)).toBeVisible();
    const approve = page.getByRole("button", { name: "Approve and start the import" });
    await page.getByRole("checkbox", { name: "Confirm with the development-only step-up" }).check();
    await expect(approve).toBeDisabled();
    const acknowledge = page.getByRole("checkbox", { name: "I accept this partial import" });
    await acknowledge.focus();
    await page.keyboard.press("Space");
    await expect(acknowledge).toBeChecked();
    await expect(approve).toBeEnabled();
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await expectAccessibleAndContained(page, `partial import review at ${viewport.name}`);
    }
  });

  test("a partial migration package needs the same acknowledgement before the mapping is approved", async ({ page }) => {
    test.skip(!migrationJobId, "needs E2E_DS2B_MIGRATION_JOB_ID");
    await signIn(page, importPersona);
    await page.goto(`/app/imports/new?migration=${migrationJobId}`);
    await expect(page.getByText(/This source is partial/)).toBeVisible();
    await page.getByRole("checkbox", { name: "Confirm with the development-only step-up" }).check();
    await expect(page.getByRole("button", { name: /^Approve/ })).toBeDisabled();
    await page.getByRole("checkbox", { name: "I accept this partial import" }).check();
    await expect(page.getByRole("button", { name: /^Approve/ })).toBeEnabled();
  });
});
