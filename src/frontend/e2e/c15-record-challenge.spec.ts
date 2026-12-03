import { expect, test, type APIResponse, type Page } from "@playwright/test";
import { signIn, signOut } from "./support";

/**
 * Phase C15 smoke test (CLAUDE.md §4C.5; C15 plan "Frontend"): the record owner enables a passphrase challenge from the record's Access tab,
 * is then asked to unlock the record like everyone else, and a reader the record is shared with sees the locked state in a separate session,
 * unlocks it with the passphrase given out of band and sees the content. The passphrase is typed into the UI only. Runs only on the isolated
 * Testing stack (the Playwright config and the global setup refuse anything else).
 */
const run = Date.now().toString(36);
const PASSPHRASE = `c15 smoke passphrase ${run}`;
const SUBJECT = `C15 challenge ${run}`;

type Json = Record<string, unknown>;

async function ok(response: APIResponse): Promise<Json> {
  expect(response.ok(), `${response.url()} → ${response.status()}: ${await response.text()}`).toBe(true);
  return (await response.json()) as Json;
}

async function apiAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = () => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": `e2e-c15-${run}-${Math.random().toString(36).slice(2)}` });
  return {
    get: async (path: string) => ok(await page.request.get(path)),
    post: async (path: string, data: unknown) => ok(await page.request.post(path, { data, headers: headers() })),
    put: async (path: string, data: unknown) => ok(await page.request.put(path, { data, headers: headers() })),
  };
}

type Api = Awaited<ReturnType<typeof apiAs>>;

async function userId(api: Api, displayName: RegExp): Promise<string> {
  const users = (await api.get("/api/v1/users")) as unknown as Array<{ userId: string; displayName: string }>;
  const user = users.find((candidate) => displayName.test(candidate.displayName));
  expect(user, `directory user ${displayName}`).toBeTruthy();
  return user!.userId;
}

async function unlock(page: Page) {
  await expect(page.getByText("This record is protected by a passphrase")).toBeVisible();
  await expect(page.getByText(SUBJECT)).toHaveCount(0);
  await page.getByRole("button", { name: "Unlock record" }).click();
  const dialog = page.getByRole("dialog", { name: "Unlock record" });
  await dialog.getByLabel("Passphrase").fill(PASSPHRASE);
  await dialog.getByRole("button", { name: "Unlock", exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText(SUBJECT).first()).toBeVisible();
  await expect(page.getByText("Passphrase protected")).toBeVisible();
}

test.describe.configure({ mode: "serial" });

test.describe("Phase C15 record access challenge (smoke)", () => {
  let recordId = "";

  test("setup: a published form and a clerk's record shared to the reader", async ({ page }) => {
    test.setTimeout(180_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const clerkId = await userId(designer, /Casey Clerk/);
    const readerId = await userId(designer, /Reader/);
    const name = `C15 challenge ${run}`;
    const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: name, formDefinitionDescription: `synthetic C15 ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] });
    const formId = (created["summary"] as Json)["formDefinitionId"] as string;
    const subject = (await designer.post(`/api/v1/form-definitions/${formId}/fields`, { fieldKey: "subject_line", fieldDisplayName: "Subject", fieldDescription: "", fieldDataType: "String", options: null, groupDefinitionId: null }))["fieldDefinitionId"] as string;
    const detail = await designer.get(`/api/v1/form-definitions/${formId}`);
    const draft = detail["draft"] as Json | null;
    const sections = [{ sectionKey: "main", title: "Main", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: subject, control: "text", label: "Subject", required: false, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} }] }];
    const saved = await designer.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify({ layoutSchemaVersion: 2, title: name, sections }) });
    await designer.post(`/api/v1/form-definitions/${formId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: "C15 challenge smoke" });
    await signOut(page);

    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    const record = await clerk.post(`/api/v1/form-definitions/${formId}/records`, { values: { subject_line: SUBJECT }, ownerTeamId: null, groups: [] });
    recordId = record["formRecordId"] as string;
    await expect(async () => {
      await clerk.post(`/api/v1/form-records/${recordId}/shares`, { recipientUserId: readerId, recipientTeamId: null, recipientRole: "Reader", fieldKeys: ["subject_line"], useDevelopmentStepUp: true });
    }).toPass({ timeout: 60_000 });
    await signOut(page);
  });

  test("the owner enables the passphrase, then must unlock the record too", async ({ page }) => {
    test.setTimeout(180_000);
    await signIn(page, "clerk");
    await page.goto(`/app/records/${recordId}?tab=sharing`);
    const card = page.getByRole("region", { name: "Record security" });
    await card.getByRole("button", { name: "Enable passphrase" }).click();
    const dialog = page.getByRole("dialog", { name: "Enable the passphrase challenge" });
    await dialog.getByLabel("New passphrase").fill(PASSPHRASE);
    await dialog.getByLabel("Confirm the passphrase").fill(PASSPHRASE);
    await dialog.getByRole("checkbox", { name: "Confirm with the development-only step-up" }).click();
    await dialog.getByRole("button", { name: "Enable", exact: true }).click();
    await expect(dialog).toBeHidden();

    // Enabling ends every unlock, including the owner's own: the record is now locked for the owner as well.
    await page.goto(`/app/records/${recordId}`);
    await unlock(page);
    await signOut(page);
  });

  test("in a separate session, the reader sees the locked state, unlocks with the passphrase and sees the content", async ({ page }) => {
    test.setTimeout(180_000);
    await signIn(page, "reader");
    await page.goto(`/app/records/${recordId}`);
    // A wrong passphrase is refused with one generic message.
    await page.getByRole("button", { name: "Unlock record" }).click();
    const dialog = page.getByRole("dialog", { name: "Unlock record" });
    await dialog.getByLabel("Passphrase").fill("not the passphrase at all");
    await dialog.getByRole("button", { name: "Unlock", exact: true }).click();
    await expect(dialog.getByText("The passphrase could not be verified. Check it and try again.")).toBeVisible();
    await dialog.getByRole("button", { name: "Cancel" }).click();
    await expect(dialog).toBeHidden();

    await unlock(page);
    // The passphrase never reaches the address or browser storage.
    expect(page.url()).not.toContain(encodeURIComponent(PASSPHRASE));
    const stored = await page.evaluate(() => JSON.stringify({ local: { ...localStorage }, session: { ...sessionStorage } }));
    expect(stored).not.toContain(PASSPHRASE);
    await signOut(page);
  });
});
