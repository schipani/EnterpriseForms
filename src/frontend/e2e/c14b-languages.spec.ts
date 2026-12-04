import { expect, test, type Page } from "@playwright/test";
import { choose, createMultilingualForm, createRecord, openPage, personaSession, userIdOf } from "./c14-support";
import { text } from "./c14-catalogs";
import { rawApi, readPolicies, run, setAvailability, snapshotOrganization } from "./c14b-support";

/**
 * Phase C14b disabled form languages (AC-C14b-17; WP-0 §3.10): a language the organization disables disappears from the new
 * pickers — the personal language picker and the form display-language selector — while the form's existing translations are kept
 * unchanged and shown read-only in PG-036 as "Disabled by organization"; adding a translation in a disabled language is refused
 * server-side; re-enabling restores everything. English cannot be disabled.
 *
 * The form is created per run; the LANGUAGE policy and the organization defaults are restored in `finally`. Isolated Testing stack only.
 */

const DISABLED = "de";

/** The form display-language selector is the shared Select: open its list, read each option's language, close it again. */
async function offeredFormLanguages(page: Page): Promise<string[]> {
  await page.locator("[data-form-language-selector]").getByRole("combobox").first().click();
  await expect(page.getByRole("option").first()).toBeVisible();
  const offered = await page.getByRole("option").evaluateAll((options) => options.map((option) => option.getAttribute("lang") ?? ""));
  await page.keyboard.press("Escape");
  await expect(page.getByRole("option")).toHaveCount(0);
  return offered;
}

test("a disabled form language leaves the pickers, its translations stay read-only, re-enabling restores it (AC-C14b-17)", async ({ browser }) => {
  const designer = await personaSession(browser, "designer", { locale: "en-CA" });
  const owner = await personaSession(browser, "owner", { locale: "en-CA" });
  const ownerApi = await rawApi(owner.page);
  const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
  const snapshot = await snapshotOrganization(ownerApi, ["LANGUAGE"]);
  try {
    const clerkId = await userIdOf(designer.api, /Casey Clerk/);
    const created = await createMultilingualForm(
      designer.api,
      {
        name: `C14b Languages ${run}`,
        sourceLanguage: "en",
        title: "Languages",
        titleTranslations: { fr: "Langues", de: "Sprachen" },
        sectionTitle: "Case",
        sectionTranslations: { fr: "Dossier", de: "Fall" },
        fields: [{ key: "subject_line", name: "Subject", type: "String", translations: { fr: { label: "Objet" }, de: { label: "Betreff" } } }],
        nameTranslations: { fr: `C14b Langues ${run}`, de: `C14b Sprachen ${run}` },
      },
      [clerkId],
    );
    const formId = created.formDefinitionId;
    const recordId = await createRecord(clerk.api, formId, { subject_line: `Languages ${run}` });

    const german = snapshot.policies[0]!.entries.find((entry) => entry.optionKey === DISABLED)!;
    expect(german.isOptionEnabled, "fixture: German starts enabled").toBe(true);
    await setAvailability(ownerApi, "LANGUAGE", new Map([[german.catalogOptionId, false]]), `disable a form language ${run}`);

    // The personal language picker: German is gone, French stays.
    await openPage(clerk.page, "/app/user/language");
    await clerk.page.locator('main input[type="radio"][value="Explicit"]').check();
    await expect(clerk.page.locator(`main input[type="radio"][value="${DISABLED}"]`)).toHaveCount(0);
    await expect(clerk.page.locator('main input[type="radio"][value="fr"]')).toHaveCount(1);

    // The form display-language selector of the record: German is not offered; the form still renders (fallback chain).
    await clerk.page.goto(`/app/records/${recordId}`);
    await expect(clerk.page.locator("[data-form-language]").first()).toBeVisible({ timeout: 60_000 });
    const offered = await offeredFormLanguages(clerk.page);
    expect(offered).toContain("en");
    expect(offered).toContain("fr");
    expect(offered).not.toContain(DISABLED);

    // PG-036: the retained German translation is shown read-only, marked, and unchanged.
    await openPage(designer.page, `/app/forms/${formId}/translations`);
    await expect(designer.page.getByText(text("en", "presentation.availability.DisabledByOrganization")).filter({ visible: true }).first()).toBeVisible({ timeout: 60_000 });
    await choose(designer.page, designer.page.getByLabel(text("en", "translationEditor.language.target")), { value: DISABLED, name: /Deutsch/ });
    // The retained German label is shown in a read-only field (a disabled language is viewed, never edited).
    const retained = designer.page.getByRole("textbox", { name: /Field label.*Deutsch/ }).first();
    await expect(retained).toHaveValue("Betreff");
    await expect(retained).not.toBeEditable();

    // Server side: adding or editing a translation in the disabled language is refused; the retained ones never block a draft save.
    const rawDesigner = await rawApi(designer.page);
    const names = await rawDesigner.get(`/api/v1/form-definitions/${formId}/name-translations`);
    expect(names.status, names.text).toBe(200);
    const refused = await rawDesigner.put(
      `/api/v1/form-definitions/${formId}/name-translations`,
      { nameSourceLanguage: "en", translations: [{ languageCode: DISABLED, formDefinitionName: `C14b Sprachen geändert ${run}`, formDefinitionDescription: null, refreshSourceDigest: false }] },
      { "If-Match": `"${String(names.body["nameTranslationsRevision"])}"` },
    );
    expect(refused.status).toBeGreaterThanOrEqual(400);
    expect(refused.status).toBeLessThan(500);
    const form = await rawDesigner.get(`/api/v1/form-definitions/${formId}`);
    const draft = form.body["draft"] as { draftRevision: number | string; layoutJson: string } | null;
    if (draft) {
      const saved = await rawDesigner.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: Number(draft.draftRevision), layoutJson: draft.layoutJson });
      expect(saved.status, `a draft with retained translations in a disabled language saves: ${saved.text}`).toBeLessThan(300);
    }

    // English cannot be disabled (the translation fallback).
    const english = snapshot.policies[0]!.entries.find((entry) => entry.optionKey === "en")!;
    const refusal = await ownerApi.put("/api/v1/organization/catalog-options/LANGUAGE/policies", { changes: [{ entryId: english.catalogOptionId, isOptionEnabled: false }], reasonText: `try ${run}` }, { "If-Match": `"${(await readPolicies(ownerApi, "LANGUAGE")).revision}"` });
    expect(refusal.status).toBeGreaterThanOrEqual(400);

    // Re-enabling restores the language in the pickers.
    await setAvailability(ownerApi, "LANGUAGE", new Map([[german.catalogOptionId, true]]), `enable a form language ${run}`);
    await openPage(clerk.page, "/app/user/language");
    await clerk.page.locator('main input[type="radio"][value="Explicit"]').check();
    await expect(clerk.page.locator(`main input[type="radio"][value="${DISABLED}"]`)).toHaveCount(1);
    await clerk.page.goto(`/app/records/${recordId}`);
    await expect(clerk.page.locator("[data-form-language]").first()).toBeVisible({ timeout: 60_000 });
    const restored = await offeredFormLanguages(clerk.page);
    expect(restored).toContain(DISABLED);
  } finally {
    await snapshot.restore().catch(() => undefined);
    await designer.context.close();
    await owner.context.close();
    await clerk.context.close();
  }
});
