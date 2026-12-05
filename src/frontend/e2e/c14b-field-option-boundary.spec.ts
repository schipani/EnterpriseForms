import { expect, test } from "@playwright/test";
import { createMultilingualForm, personaSession, userIdOf } from "./c14-support";
import { messagePattern } from "./c14-catalogs";
import { entryRow, openCatalogues, rawApi, readPolicies, run, setAvailability, workspaceOf } from "./c14b-support";

/**
 * Phase C14b OD-C14b-9 C, the visible behaviour of the field-option boundary (AC-C14b-28; WP-0 §3.2, §3.8, §3.11): the Field options
 * card of PG-044 lists only forms the OrganizationOwner holds a direct grant on; an unreadable form is refused exactly like a
 * nonexistent one; and restrictions the organization still has on forms the owner can no longer read are shown as a count with
 * guidance — never their forms, fields or options. The Authority-side rules (direct versus team grants, published-only options,
 * re-enabling a designer-deactivated option) are the Stage B and Authority tests of the same AC.
 *
 * The forms are created per run; the option restriction is lifted and the owner's grant restored in `finally`.
 * Isolated Testing stack only.
 */

test("the Field options card lists only readable forms and counts, without naming, the restrictions on forms the owner cannot read (AC-C14b-28)", async ({ browser }) => {
  const designer = await personaSession(browser, "designer", { locale: "en-CA" });
  const owner = await personaSession(browser, "owner", { locale: "en-CA" });
  const ownerApi = await rawApi(owner.page);
  const designerRaw = await rawApi(designer.page);
  let readableId = "";
  let ownerId = "";
  let restricted: { catalogOptionId: string } | null = null;
  let revoked = false;
  try {
    ownerId = await userIdOf(designer.api, /Avery Owner/);
    const clerkId = await userIdOf(designer.api, /Casey Clerk/);
    const optionKeys = { readable: `readable_${run}`, hidden: `hidden_${run}` };
    const spec = (name: string, optionKey: string) => ({
      name,
      sourceLanguage: "en",
      title: name,
      sectionTitle: "Case",
      fields: [{ key: "case_status", name: "Case status", type: "Option" as const, options: [{ key: optionKey, text: "First choice" }, { key: `${optionKey}_b`, text: "Second choice" }] }],
    });
    const readable = await createMultilingualForm(designer.api, spec(`C14b Readable ${run}`, optionKeys.readable), [clerkId, ownerId]);
    const unreadable = await createMultilingualForm(designer.api, spec(`C14b Unreadable ${run}`, optionKeys.hidden), [clerkId]);
    readableId = readable.formDefinitionId;

    // The card lists the readable form's options and nothing of the other form.
    const policies = await readPolicies(ownerApi, "FIELD_OPTION");
    expect(policies.entries.some((entry) => entry.formDefinitionId === readable.formDefinitionId)).toBe(true);
    expect(policies.entries.some((entry) => entry.formDefinitionId === unreadable.formDefinitionId)).toBe(false);
    const card = await openCatalogues(owner.page, "FIELD_OPTION");
    await expect(entryRow(card, optionKeys.readable)).toBeVisible({ timeout: 60_000 });
    await expect(card.locator(`[data-entry-key="${optionKeys.hidden}"]`)).toHaveCount(0);

    // An unreadable form id is refused exactly like one that does not exist (same status and code).
    const missing = await ownerApi.get(`/api/v1/organization/catalog-options/FIELD_OPTION/policies?formDefinitionId=00000000-0000-7000-8000-000000000b14`);
    const hidden = await ownerApi.get(`/api/v1/organization/catalog-options/FIELD_OPTION/policies?formDefinitionId=${unreadable.formDefinitionId}`);
    expect(hidden.status).toBe(missing.status);
    expect(hidden.body["code"]).toEqual(missing.body["code"]);
    expect(hidden.text).not.toContain(optionKeys.hidden);

    // The owner restricts one option of the readable form, then loses the grant on that form: the restriction stays in force and is
    // only counted (policy rows only; no form, field or option names).
    restricted = policies.entries.find((entry) => entry.optionKey === `${optionKeys.readable}_b` && entry.formDefinitionId === readable.formDefinitionId) ?? null;
    expect(restricted, "the readable form's second option is listed").toBeTruthy();
    await setAvailability(ownerApi, "FIELD_OPTION", new Map([[restricted!.catalogOptionId, false]]), `restrict an option ${run}`);
    const revokedAccess = await designerRaw.post(`/api/v1/form-definitions/${readableId}/access`, { grantUserIds: [], grantTeamIds: [], revokeUserIds: [ownerId], revokeTeamIds: [], changeReason: `C14b boundary ${run}` });
    expect(revokedAccess.status, revokedAccess.text).toBeLessThan(300);
    revoked = true;

    await expect(async () => {
      const after = await readPolicies(ownerApi, "FIELD_OPTION");
      expect(after.entries.some((entry) => entry.formDefinitionId === readableId)).toBe(false);
      expect(after.unreadableFormRestrictionCount ?? 0).toBeGreaterThanOrEqual(1);
    }).toPass({ timeout: 60_000 });
    await owner.page.reload();
    const reloaded = workspaceOf(owner.page, "FIELD_OPTION");
    await expect(reloaded).toBeVisible({ timeout: 60_000 });
    const notice = reloaded.getByTestId("unreadable-restrictions");
    await expect(notice).toBeVisible({ timeout: 60_000 });
    await expect(reloaded.getByText(messagePattern("en", "organizations.catalogs.fieldOption.unreadableTitle", {}, { anchored: false })).first()).toBeVisible();
    // The notice names neither the form nor its option.
    const shown = (await reloaded.textContent()) ?? "";
    expect(shown).not.toContain(`C14b Readable ${run}`);
    expect(shown).not.toContain(optionKeys.readable);
  } finally {
    if (revoked && ownerId) {
      await designerRaw.post(`/api/v1/form-definitions/${readableId}/access`, { grantUserIds: [ownerId], grantTeamIds: [], revokeUserIds: [], revokeTeamIds: [], changeReason: `C14b boundary restore ${run}` }).catch(() => undefined);
    }
    if (restricted) {
      await expect(async () => {
        await setAvailability(ownerApi, "FIELD_OPTION", new Map([[restricted!.catalogOptionId, true]]), `restore ${run}`);
      })
        .toPass({ timeout: 30_000 })
        .catch(() => undefined);
    }
    await designer.context.close();
    await owner.context.close();
  }
});
