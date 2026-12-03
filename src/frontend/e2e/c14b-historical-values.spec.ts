import { expect, test, type Page } from "@playwright/test";
import { choose, createRecord, personaSession, setLanguagePreference, userIdOf } from "./c14-support";
import { text } from "./c14-catalogs";
import { createListBoundForm, listPolicyEntries, rawApi, run, setAvailability } from "./c14b-support";

/**
 * Phase C14b historical disabled values (AC-C14b-05, -06; WP-0 §3.6, §3.11; CLAUDE.md §4G scenarios 3–5): a value saved before the
 * organization disabled it keeps its stored value and historical label, shows « Désactivé par l'organisation » / "Disabled by
 * organization", cannot be chosen again, and blocks the next save of the entity (also when only another field changed) with a
 * field-level error until it is replaced; the rejected save changes nothing. English and French.
 *
 * Per-run list, form and record; the list's options are enabled again in `finally`, and the clerk's language preference is restored.
 * Isolated Testing stack only.
 */

const LANGUAGES = ["en", "fr"] as const;

const statusInstruction = (language: "en" | "fr") => text(language, "formRenderer.choices.historicalInstruction");

async function openEdit(page: Page, recordId: string) {
  await page.goto(`/app/records/${recordId}/edit`);
  const status = page.getByRole("combobox", { name: /^(Status|État)/ });
  await expect(status).toBeVisible({ timeout: 60_000 });
  return status;
}

for (const language of LANGUAGES) {
  test(`a saved value the organization disabled stays visible, is not selectable and blocks the save until replaced (${language}; AC-C14b-05, AC-C14b-06)`, async ({ browser }) => {
    const designer = await personaSession(browser, "designer", { locale: "en-CA" });
    const owner = await personaSession(browser, "owner", { locale: "en-CA" });
    const ownerApi = await rawApi(owner.page);
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    let entries: Awaited<ReturnType<typeof listPolicyEntries>> | null = null;
    let listId = "";
    try {
      const clerkId = await userIdOf(designer.api, /Casey Clerk/);
      const fixture = await createListBoundForm(designer.api, `Historical ${language}`, { open: "Open", pending: "Pending", closed: "Closed" }, [clerkId]);
      listId = fixture.list.optionListId;
      const formId = fixture.form.formDefinitionId;
      const recordId = await createRecord(clerk.api, formId, { subject_line: `Historical ${run}`, status_pick: "pending" });
      if (language === "fr") {
        await setLanguagePreference(clerk.api, "Explicit", "fr");
      }

      // The organization disables "Pending" after it was saved.
      entries = await listPolicyEntries(ownerApi, fixture.list);
      await setAvailability(ownerApi, "LIST_OPTION", new Map([[entries.get("pending")!.catalogOptionId, false]]), `disable a saved value ${run}`, { optionListId: listId });

      // Read-only view: the stored value and its historical label, marked; the saved value is unchanged.
      await clerk.page.goto(`/app/records/${recordId}`);
      await expect(clerk.page.getByText("Pending").first()).toBeVisible({ timeout: 60_000 });
      await expect(clerk.page.getByText(text(language, "presentation.availability.DisabledByOrganization")).first()).toBeVisible();

      // Edit view: not selectable, with the instruction to replace it.
      const status = await openEdit(clerk.page, recordId);
      await expect(status).toContainText("Pending");
      await expect(clerk.page.getByText(statusInstruction(language)).first()).toBeVisible();
      await status.click();
      const pendingOption = clerk.page.getByRole("option", { name: /Pending/ });
      if ((await pendingOption.count()) > 0) {
        await expect(pendingOption.first()).toBeDisabled();
      }
      await expect(clerk.page.getByRole("option", { name: /^Open$/ })).toBeVisible();
      await clerk.page.keyboard.press("Escape");

      // Changing only the Subject still fails: the disabled value is in the effective editable scope. Field-level error, nothing saved.
      await clerk.page.getByRole("textbox", { name: /^(Subject|Objet)/ }).fill(`Changed ${run}`);
      await clerk.page.getByRole("button", { name: text(language, "formRecords.edit.save") }).click();
      await expect(clerk.page.getByRole("alert").filter({ hasText: /Pending|Status|État|ORGANIZATION_OPTION_DISABLED|Désactivé|disabled|désactiv/i }).first()).toBeVisible({ timeout: 30_000 });
      const stored = await clerk.api.get(`/api/v1/form-records/${recordId}/projection`);
      expect(JSON.stringify(stored)).toContain('"stringValue":"pending"');
      expect(JSON.stringify(stored)).not.toContain(`Changed ${run}`);

      // Replace the value and the save goes through; the changed text is stored with the new choice.
      await choose(clerk.page, clerk.page.getByRole("combobox", { name: /^(Status|État)/ }), { name: /^Open$/ });
      await clerk.page.getByRole("button", { name: text(language, "formRecords.edit.save") }).click();
      await expect(async () => {
        const after = JSON.stringify(await clerk.api.get(`/api/v1/form-records/${recordId}/projection`));
        expect(after).toContain(`Changed ${run}`);
        expect(after).not.toContain('"stringValue":"pending"');
      }).toPass({ timeout: 60_000 });
    } finally {
      if (entries) {
        await setAvailability(ownerApi, "LIST_OPTION", new Map([...entries.values()].map((entry) => [entry.catalogOptionId, true])), `restore ${run}`, { optionListId: listId }).catch(() => undefined);
      }
      await setLanguagePreference(clerk.api, "OrganizationDefault").catch(() => undefined);
      await designer.context.close();
      await owner.context.close();
      await clerk.context.close();
    }
  });
}

test("re-enabling a disabled value makes it selectable again and the stored value never changed (AC-C14b-09, AC-C14b-19)", async ({ browser }) => {
  const designer = await personaSession(browser, "designer", { locale: "en-CA" });
  const owner = await personaSession(browser, "owner", { locale: "en-CA" });
  const ownerApi = await rawApi(owner.page);
  const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
  let entries: Awaited<ReturnType<typeof listPolicyEntries>> | null = null;
  let listId = "";
  try {
    const clerkId = await userIdOf(designer.api, /Casey Clerk/);
    const fixture = await createListBoundForm(designer.api, "Reenable", { open: "Open", pending: "Pending" }, [clerkId]);
    listId = fixture.list.optionListId;
    const recordId = await createRecord(clerk.api, fixture.form.formDefinitionId, { subject_line: `Reenable ${run}`, status_pick: "pending" });
    const before = JSON.stringify((await clerk.api.get(`/api/v1/form-records/${recordId}/projection`))["values"]);
    entries = await listPolicyEntries(ownerApi, fixture.list);
    const pending = entries.get("pending")!.catalogOptionId;
    await setAvailability(ownerApi, "LIST_OPTION", new Map([[pending, false]]), `disable ${run}`, { optionListId: listId });
    await setAvailability(ownerApi, "LIST_OPTION", new Map([[pending, true]]), `enable ${run}`, { optionListId: listId });
    const status = await openEdit(clerk.page, recordId);
    await status.click();
    await expect(clerk.page.getByRole("option", { name: /^Pending$/ })).toBeVisible();
    await clerk.page.keyboard.press("Escape");
    await expect(clerk.page.getByText(text("en", "presentation.availability.DisabledByOrganization"))).toHaveCount(0);
    expect(JSON.stringify((await clerk.api.get(`/api/v1/form-records/${recordId}/projection`))["values"])).toBe(before);
  } finally {
    if (entries) {
      await setAvailability(ownerApi, "LIST_OPTION", new Map([...entries.values()].map((entry) => [entry.catalogOptionId, true])), `restore ${run}`, { optionListId: listId }).catch(() => undefined);
    }
    await designer.context.close();
    await owner.context.close();
    await clerk.context.close();
  }
});
