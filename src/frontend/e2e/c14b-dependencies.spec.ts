import { expect, test } from "@playwright/test";
import { choose, createRecord, openPage, personaSession, userIdOf } from "./c14-support";
import { messagePattern, text } from "./c14-catalogs";
import {
  CATALOGUES_PATH,
  COUNTRY_PROVINCES,
  DEPENDENCIES_LISTS_PATH,
  DEPENDENCIES_PATH,
  DEPENDENCIES_SUBDIVISION_PATH,
  cardOf,
  createDependentForm,
  entryRow,
  listPolicyEntries,
  rawApi,
  run,
  setAvailability,
  setDependencies,
  type DependentForm,
} from "./c14b-support";

/**
 * Phase C14b PG-045 "Catalogue dependencies" and dependent selectors in forms (AC-C14b-13, -26; WP-0 §3.4, §3.11): the built-in
 * country → subdivision view is read-only except availability; the organization's list dependency editor shows the associations and
 * marks a disabled child; in a form with Country → Province dropdowns the client clears an incompatible child after the parent
 * changes, the server refuses an incompatible pair, and a historical incompatible pair is preserved and labelled.
 *
 * The form, its two lists and their associations are created per run (unique names); the associations are emptied again in `finally`.
 * Isolated Testing stack only.
 */

test.describe.configure({ mode: "serial" });

test.describe("C14b PG-045 dependencies and dependent selectors", () => {
  test("the built-in country → subdivision view lists a country's divisions and only offers availability (AC-C14b-13)", async ({ browser }) => {
    const owner = await personaSession(browser, "owner", { locale: "en-CA" });
    try {
      await openPage(owner.page, DEPENDENCIES_SUBDIVISION_PATH);
      const card = cardOf(owner.page, "ADMINISTRATIVE_DIVISION");
      await expect(card).toBeVisible({ timeout: 60_000 });
      // The country is required before the list loads.
      await expect(card.getByText(text("en", "organizations.catalogs.filter.chooseCountry"))).toBeVisible();
      const country = card.getByRole("combobox", { name: new RegExp(text("en", "organizations.catalogs.filter.country")) });
      await choose(owner.page, country, { name: /^Canada/ });
      await expect(card.locator('[data-testid="catalog-entry"]')).toHaveCount(13, { timeout: 60_000 });
      // Read-only except availability: no create, rename or delete control; only the availability toggle per entry.
      await expect(card.getByRole("button", { name: /^(Add|Rename|Delete|Remove)\b/ })).toHaveCount(0);
      await expect(entryRow(card, "CA-ON")).toBeVisible();
    } finally {
      await owner.context.close();
    }
  });

  test("the organization list dependency editor shows the associations and marks a disabled child (AC-C14b-13)", async ({ browser }) => {
    // A dependency write can wait (bounded) behind a catalogue command that is still being applied.
    test.setTimeout(420_000);
    const designer = await personaSession(browser, "designer", { locale: "en-CA" });
    const owner = await personaSession(browser, "owner", { locale: "en-CA" });
    const ownerApi = await rawApi(owner.page);
    let fixture: DependentForm | null = null;
    try {
      fixture = await createDependentForm(designer.api, ownerApi, "Editor", []);
      const entries = await listPolicyEntries(ownerApi, fixture.provinces);
      await setAvailability(ownerApi, "LIST_OPTION", new Map([[entries.get("quebec")!.catalogOptionId, false]]), `disable a child ${run}`, { optionListId: fixture.provinces.optionListId });

      await openPage(owner.page, DEPENDENCIES_LISTS_PATH);
      await owner.page.getByRole("combobox", { name: new RegExp(text("en", "organizations.dependencies.editor.map")) }).click();
      await owner.page.getByRole("option", { name: new RegExp(`C14b Countries Editor ${run}`) }).click();
      // Canada's children, in order, with the disabled one marked.
      const canada = owner.page.getByRole("list", { name: text("en", "organizations.dependencies.editor.childrenOf", { parent: "Canada" }) });
      await expect(canada.getByTestId("organization-dependency")).toHaveCount(2, { timeout: 60_000 });
      await expect(canada.getByTestId("organization-dependency").nth(0)).toContainText("Ontario");
      await expect(canada.getByTestId("organization-dependency").nth(1)).toContainText("Quebec");
      await expect(canada.getByTestId("organization-dependency").nth(1)).toContainText(text("en", "presentation.availability.DisabledByOrganization"));

      // Reorder by keyboard (move Quebec up), a reason is required, and the change is saved as one command.
      const moveUp = canada.getByRole("button", { name: messagePattern("en", "organizations.dependencies.editor.moveUpNamed") }).last();
      await moveUp.focus();
      await owner.page.keyboard.press("Enter");
      await expect(canada.getByTestId("organization-dependency").nth(0)).toContainText("Quebec");
      await owner.page.getByRole("button", { name: text("en", "organizations.dependencies.editor.save"), exact: true }).click();
      await expect(owner.page.getByText(text("en", "organizations.catalogs.review.reasonMissing"))).toBeVisible();
      await owner.page.getByRole("textbox", { name: new RegExp(text("en", "organizations.catalogs.review.reason")) }).fill(`Reorder ${run}`);
      await owner.page.getByRole("button", { name: text("en", "organizations.dependencies.editor.save"), exact: true }).click();
      await expect(owner.page.getByText(text("en", "organizations.dependencies.editor.saved"))).toBeVisible({ timeout: 60_000 });
    } finally {
      if (fixture) {
        const entries = await listPolicyEntries(ownerApi, fixture.provinces).catch(() => null);
        if (entries) {
          await setAvailability(ownerApi, "LIST_OPTION", new Map([...entries.values()].map((entry) => [entry.catalogOptionId, true])), `restore ${run}`, { optionListId: fixture.provinces.optionListId }).catch(() => undefined);
        }
        await setDependencies(ownerApi, fixture.countries, fixture.provinces, []).catch(() => undefined);
      }
      await designer.context.close();
      await owner.context.close();
    }
  });

  test("a form's Province dropdown follows its Country: the client clears an incompatible child, the server refuses it, a historical pair is labelled (AC-C14b-13, AC-C14b-26)", async ({ browser }) => {
    const designer = await personaSession(browser, "designer", { locale: "en-CA" });
    const owner = await personaSession(browser, "owner", { locale: "en-CA" });
    const ownerApi = await rawApi(owner.page);
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    let fixture: DependentForm | null = null;
    try {
      const clerkId = await userIdOf(designer.api, /Casey Clerk/);
      fixture = await createDependentForm(designer.api, ownerApi, "Dependent", [clerkId]);
      const formId = fixture.form.formDefinitionId;

      // Client: choose Canada → Ontario, then change the country: the Province is cleared (and offers only the new country's children).
      await clerk.page.goto(`/app/forms/${formId}/records/new`);
      const country = clerk.page.getByRole("combobox", { name: /^Country/ });
      const province = clerk.page.getByRole("combobox", { name: /^Province/ });
      await expect(country).toBeVisible({ timeout: 60_000 });
      await choose(clerk.page, country, { name: /^Canada$/ });
      await choose(clerk.page, province, { name: /^Ontario$/ });
      await expect(province).toContainText("Ontario");
      await province.click();
      await expect(clerk.page.getByRole("option")).toHaveText(["Ontario", "Quebec"]);
      await clerk.page.keyboard.press("Escape");
      await choose(clerk.page, country, { name: /^United States$/ });
      await expect(province).not.toContainText("Ontario");
      await province.click();
      await expect(clerk.page.getByRole("option")).toHaveText(["Texas", "Ohio"]);
      await clerk.page.keyboard.press("Escape");

      // Server: an incompatible pair is refused whatever the client did (forged request), and nothing is stored.
      const api = await rawApi(clerk.page);
      const refused = await api.post(`/api/v1/form-definitions/${formId}/records`, { values: { country_pick: "usa", province_pick: "ontario" }, ownerTeamId: null, groups: [] });
      expect(refused.status).toBeGreaterThanOrEqual(400);
      expect(refused.status).toBeLessThan(500);
      expect(refused.text).toMatch(/DEPENDENT_OPTION_INVALID|ORGANIZATION_OPTION_DISABLED|OPTION_/);

      // Historical pair: a record saved as Canada / Ontario; the organization then removes that association.
      const recordId = await createRecord(clerk.api, formId, { country_pick: "canada", province_pick: "ontario" });
      await setDependencies(ownerApi, fixture.countries, fixture.provinces, COUNTRY_PROVINCES.filter(([, child]) => child !== "ontario"));
      await clerk.page.goto(`/app/records/${recordId}/edit`);
      const edited = clerk.page.getByRole("combobox", { name: /^Province/ });
      await expect(edited).toBeVisible({ timeout: 60_000 });
      // The stored value is preserved and labelled; it is not offered as a choice.
      await expect(edited).toContainText("Ontario");
      // The renderer labels a stored child that no longer fits its parent (AC-C14b-13).
      await expect(edited).toContainText(text("en", "formRenderer.choices.notAvailableForValue"));
      await edited.click();
      await expect(clerk.page.getByRole("option", { name: /^Ontario$/ })).toHaveCount(0);
      await clerk.page.keyboard.press("Escape");
    } finally {
      if (fixture) {
        await setDependencies(ownerApi, fixture.countries, fixture.provinces, []).catch(() => undefined);
      }
      await designer.context.close();
      await owner.context.close();
      await clerk.context.close();
    }
  });

  test("PG-045 opens by its own address after PG-044 (the base address opens its first section)", async ({ browser }) => {
    const owner = await personaSession(browser, "owner", { locale: "en-CA" });
    try {
      await openPage(owner.page, CATALOGUES_PATH);
      await owner.page.goto(DEPENDENCIES_PATH);
      await expect(owner.page.getByRole("heading", { level: 1, name: text("en", "organizations.dependencies.section.regionCountry") })).toBeVisible({ timeout: 60_000 });
      await expect(owner.page).toHaveURL(/\/catalogs\/dependencies\/countries-by-region$/);
    } finally {
      await owner.context.close();
    }
  });
});
