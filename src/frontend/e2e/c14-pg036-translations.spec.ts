import { expect, test, type Page } from "@playwright/test";
import { messagePattern, text } from "./c14-catalogs";
import {
  VIEWPORTS,
  choose,
  createMultilingualForm,
  createRecord,
  expectFrenchPageAt,
  formRegion,
  languageOf,
  openRecord,
  personaSession,
  run,
  setLanguagePreference,
  tabTo,
  userIdOf,
  type Json,
} from "./c14-support";
import { publish } from "./support";

/**
 * Phase C14 PG-036 form translations (AC-C14-07, -08, -11, -15, -19): a designer translates a published form's texts into French by
 * keyboard, sees invalid texts refused (markup, bidirectional controls) while joiners are accepted, follows per-language completeness,
 * previews the draft in French and in Arabic (right-to-left), saves with the draft revision, publishes, and translates the form name;
 * the clerk then sees the French texts on a record (missing ones fall back to English, marked) and the French form name in lists. The
 * page in French passes axe at every size.
 *
 * Interface texts come from the PG-036 catalog (`features/form-designer/translations/i18n`, keys `translationEditor.*`), read at run
 * time. The page's address is the PG-036 route registered for the designer (`/app/forms/{id}/translations`; the catalogue design
 * lists `/app/designer/{id}/translations`): both are tried.
 */

const formName = `C14 PG-036 ${run}`;
const formNameFr = `C14 PG-036 FR ${run}`;
const ids = { form: "", record: "" };
const en = (key: string, params: Record<string, string | number> = {}) => text("en", key, params);

test.describe.configure({ mode: "serial" });

async function openTranslations(page: Page, formDefinitionId: string, language: "en" | "fr" = "en"): Promise<void> {
  const title = text(language, "translationEditor.page.title");
  for (const path of [`/app/forms/${formDefinitionId}/translations`, `/app/designer/${formDefinitionId}/translations`]) {
    await page.goto(path);
    // The heading is "<title> — <form name>".
    const heading = page.getByRole("heading", { level: 1, name: new RegExp(`^${escapeRegExp(title)}`) });
    // `isVisible()` does not wait (its timeout option is ignored): wait for the lazily loaded page explicitly.
    const found = await expect(heading)
      .toBeVisible({ timeout: 30_000 })
      .then(() => true)
      .catch(() => false);
    if (found) {
      await expect(page.getByRole("list", { name: text(language, "translationEditor.table.caption") })).toBeVisible({ timeout: 30_000 });
      return;
    }
  }
  throw new Error(`PG-036 was not found at /app/forms/${formDefinitionId}/translations or /app/designer/${formDefinitionId}/translations`);
}

const escapeRegExp = (value: string) => value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

/**
 * The row (`li[data-translation-row]`) whose own source text (`p[id$="-source"]`) is exactly `source`. Field and option rows also
 * show their section title and field label as context, so matching any text of the row would be ambiguous.
 */
function row(page: Page, source: string) {
  return page
    .locator("li[data-translation-row]")
    .filter({ has: page.locator('p[id$="-source"]', { hasText: new RegExp(`^${escapeRegExp(source)}$`) }) })
    .first();
}

test.describe("C14 PG-036 form translations", () => {
  test("setup: a published English form without translations; a clerk's record", async ({ browser }) => {
    test.setTimeout(240_000);
    const designer = await personaSession(browser, "designer");
    try {
      const clerkId = await userIdOf(designer.api, /Casey Clerk/);
      ids.form = (
        await createMultilingualForm(
          designer.api,
          {
            name: formName,
            sourceLanguage: "en",
            title: "Witness statement",
            sectionTitle: "Witness",
            fields: [
              { key: "given_name", name: "Given name", type: "String" },
              { key: "family_name", name: "Family name", type: "String" },
              { key: "statement_status", name: "Statement status", type: "Option", options: [{ key: "draft", text: "Draft" }, { key: "signed", text: "Signed" }] },
            ],
          },
          [clerkId],
        )
      ).formDefinitionId;
    } finally {
      await designer.context.close();
    }
    const clerk = await personaSession(browser, "clerk");
    try {
      ids.record = await createRecord(clerk.api, ids.form, { given_name: "Noor", family_name: `Witness ${run}` });
    } finally {
      await clerk.context.close();
    }
  });

  test("translate by keyboard, refuse invalid texts, preview in French and Arabic, save, publish and see it on a record (AC-C14-07, -08, -11)", async ({ browser }) => {
    test.setTimeout(300_000);
    const designer = await personaSession(browser, "designer");
    try {
      await setLanguagePreference(designer.api, "OrganizationDefault");
      const page = designer.page;
      await openTranslations(page, ids.form);
      await choose(page, page.getByLabel(en("translationEditor.language.target"), { exact: true }), { value: "fr", name: /^Français/ });

      // Keyboard: Tab reaches each translation input; typing enters the text.
      for (const [source, translation] of [["Witness statement", "Déclaration de témoin"], ["Witness", "Témoin"], ["Given name", "Prénom"], ["Draft", "Brouillon"]] as const) {
        const input = row(page, source).getByRole("textbox").first();
        await tabTo(page, input, 200);
        await page.keyboard.type(translation);
        await expect(input).toHaveValue(translation);
      }

      // Refused texts: markup and bidirectional controls; joiners (ZWNJ/ZWJ) are accepted. The family-name label stays untranslated.
      const family = row(page, "Family name").getByRole("textbox").first();
      await family.fill("Nom <b>");
      await expect(row(page, "Family name").getByText(en("translationEditor.problem.markup"))).toBeVisible();
      // Saving is blocked while a language has an invalid text, and the page says which.
      await expect(page.getByRole("button", { name: en("translationEditor.save.button") })).toBeDisabled();
      await expect(page.getByRole("alert").filter({ hasText: en("translationEditor.save.invalid") })).toBeVisible();
      await family.fill("Nom‮de famille");
      await expect(row(page, "Family name").getByText(en("translationEditor.problem.invisible"))).toBeVisible();
      await family.fill("Nom‌de famille");
      await expect(row(page, "Family name").getByText(en("translationEditor.problem.invisible"))).toHaveCount(0);
      await family.fill("");
      // R-BF-10 (owner disposition 2026-12-01: preserve and escape): a title translation may contain angle brackets.
      const titleInput = row(page, "Witness statement").getByRole("textbox").first();
      await titleInput.fill("Déclaration <témoin>");
      await expect(row(page, "Witness statement").getByText(en("translationEditor.problem.markup"))).toHaveCount(0);
      await titleInput.fill("Déclaration de témoin");

      // Completeness for French: the four texts translated so far.
      await expect(page.getByText(messagePattern("en", "translationEditor.completeness.value", { translated: 4 })).first()).toBeVisible();

      // Live preview of the unsaved draft: French, then Arabic (right-to-left, falling back to English, marked).
      const previewLanguage = page.getByLabel(en("translationEditor.preview.language"), { exact: true });
      await choose(page, previewLanguage, { value: "fr", name: /^Français/ });
      const preview = formRegion(page);
      await expect(preview).toHaveAttribute("lang", "fr");
      await expect(preview.getByText("Prénom", { exact: true }).first()).toBeVisible();
      expect((await languageOf(preview.getByText("Family name", { exact: true }).first())).lang).toBe("en");
      await choose(page, previewLanguage, { value: "ar", name: /^العربية/ });
      await expect(formRegion(page)).toHaveAttribute("dir", "rtl");
      await expect(formRegion(page).getByText("Given name", { exact: true }).first()).toBeVisible();

      // Save with the draft revision; the notice names it.
      const saved = page.waitForResponse((response) => response.url().endsWith(`/api/v1/form-definitions/${ids.form}/draft`) && response.request().method() === "PUT");
      await page.getByRole("button", { name: en("translationEditor.save.button") }).click();
      const response = await saved;
      expect(response.ok(), `translation save → ${response.status()}: ${await response.text()}`).toBe(true);
      await expect(page.getByText(messagePattern("en", "translationEditor.save.saved")).first()).toBeVisible();

      // Form name (relational, saved at once, If-Match): add French.
      await choose(page, page.getByLabel(en("translationEditor.names.add"), { exact: true }), { value: "fr", name: /^Français/ });
      await page.getByRole("button", { name: en("translationEditor.names.addButton"), exact: true }).click();
      await page.getByLabel(en("translationEditor.names.name")).first().fill(formNameFr);
      const names = page.waitForResponse((response) => response.url().endsWith(`/api/v1/form-definitions/${ids.form}/name-translations`) && response.request().method() === "PUT");
      await page.getByRole("button", { name: en("translationEditor.names.save") }).click();
      const namesResponse = await names;
      expect(namesResponse.ok(), `name translations save → ${namesResponse.status()}: ${await namesResponse.text()}`).toBe(true);
      await expect(page.getByText(en("translationEditor.names.saved"))).toBeVisible();

      // Publish from the designer (a translation-only change is publishable); the version freezes the translations.
      await page.goto(`/app/forms/${ids.form}/design`);
      await publish(page, "C14 PG-036 French translations");
      const detail = await designer.api.get(`/api/v1/form-definitions/${ids.form}`);
      const layout = JSON.parse((detail["currentVersion"] as Json)["layoutJson"] as string) as Json;
      expect(layout["layoutSchemaVersion"]).toBe(3);
      expect(layout["titleTranslations"]).toMatchObject({ fr: { text: "Déclaration de témoin" } });
      const status = ((layout["sections"] as Json[])[0]!["elements"] as Json[]).find((element) => element["label"] === "Statement status")!;
      expect((status["options"] as Json[]).find((option) => option["optionKey"] === "draft")!["translations"]).toMatchObject({ fr: { text: "Brouillon" } });
    } finally {
      await designer.context.close();
    }

    // The clerk: French texts on the record, the untranslated label in English (marked), the French form name.
    const clerk = await personaSession(browser, "clerk");
    try {
      await setLanguagePreference(clerk.api, "Explicit", "fr");
      const region = await openRecord(clerk.page, ids.record);
      await expect(region).toHaveAttribute("lang", "fr");
      await expect(region.getByText("Prénom", { exact: true }).first()).toBeVisible();
      expect((await languageOf(region.getByText("Family name", { exact: true }).first())).lang).toBe("en");
      await expect(region.getByText(`Witness ${run}`, { exact: true })).toBeVisible();
      await clerk.page.goto("/app/forms");
      await expect(clerk.page.getByText(formNameFr, { exact: true }).first()).toBeVisible();
    } finally {
      await setLanguagePreference(clerk.api, "OrganizationDefault").catch(() => undefined);
      await clerk.context.close();
    }
  });

  test("PG-036 in French passes axe at every size, without horizontal scroll or clipped text, and is keyboard-operable (AC-C14-15)", async ({ browser }) => {
    test.setTimeout(400_000);
    const designer = await personaSession(browser, "designer");
    try {
      await setLanguagePreference(designer.api, "Explicit", "fr");
      const page = designer.page;
      for (const viewport of VIEWPORTS) {
        await page.setViewportSize({ width: viewport.width, height: viewport.height });
        await openTranslations(page, ids.form, "fr");
        await expectFrenchPageAt(page, `PG-036 @ ${viewport.name}`);
      }
      await page.setViewportSize({ width: 1440, height: 900 });
      await openTranslations(page, ids.form, "fr");
      const target = page.getByLabel(text("fr", "translationEditor.language.target"), { exact: true });
      await tabTo(page, target, 200);
      await expect(target).toBeFocused();
    } finally {
      await setLanguagePreference(designer.api, "OrganizationDefault").catch(() => undefined);
      await designer.context.close();
    }
  });
});
