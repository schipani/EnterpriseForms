import AxeBuilder from "@axe-core/playwright";
import { expect, test, type APIResponse, type Page } from "@playwright/test";
import { signIn, signOut } from "./support";

/**
 * PB-14 automated design validation (docs/testing/PB14_UI_DESIGN_ACCEPTANCE_TESTS.csv): axe-core WCAG 2.2 AA scans and
 * reflow checks at 320/768/1440 px plus the 200%/400% zoom equivalents (CSS viewport 720/320 px wide), keyboard-only
 * navigation of the dashboard, a record, the designer (incl. dialog focus trap and keyboard reorder), the upload
 * tray and the component gallery. Human NVDA/VoiceOver review (PB14-16/17) is tracked separately in
 * docs/ui/PB14_MANUAL_ACCEPTANCE_CHECKLIST.md — this file does not claim it.
 *
 * C12-VF1 R8: the spec is self-contained. It no longer relies on the record and forms of accused-workflow.spec.ts: its setup publishes
 * its own AccusedAddress and Accused forms (fields, a related list and a document collection, so a record has the Details, Related
 * records, Documents, Sharing and access, Activity and History tabs) and the clerk's Accused record through the business API, with the
 * personas' own sessions (the calls the SPA makes). The former single scan test is split per surface, each with its own time budget, so
 * the heavy component-gallery scans no longer exhaust a shared budget; every surface, width and zoom of the former test is still scanned.
 */
const VIEWPORTS = [
  { id: "PB14-10", name: "320 phone", width: 320, height: 720 },
  { id: "PB14-11", name: "768 tablet", width: 768, height: 1024 },
  { id: "PB14-12", name: "1440 desktop", width: 1440, height: 900 },
  { id: "PB14-13", name: "200% zoom equivalent (720 css px)", width: 720, height: 600 },
  { id: "PB14-14", name: "400% zoom equivalent (320 css px, 256 tall)", width: 320, height: 256 },
] as const;

const run = Date.now().toString(36);
const accusedFormName = `Accused pb14 ${run}`;

type Json = Record<string, unknown>;

async function ok(response: APIResponse): Promise<Json> {
  expect(response.ok(), `${response.url()} → ${response.status()}: ${await response.text()}`).toBe(true);
  return response.status() === 204 ? {} : ((await response.json()) as Json);
}

/** The persona's own session (cookie + CSRF token), exactly as the SPA uses it. */
async function apiAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = () => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": `e2e-pb14-${run}-${Math.random().toString(36).slice(2)}` });
  return {
    get: async (path: string) => ok(await page.request.get(path)),
    post: async (path: string, data: unknown) => ok(await page.request.post(path, { data, headers: headers() })),
    put: async (path: string, data: unknown) => ok(await page.request.put(path, { data, headers: headers() })),
  };
}

type Api = Awaited<ReturnType<typeof apiAs>>;

const field = (id: string, control: string, label: string, columnSpan: number, extra: Json = {}) => ({ kind: "field", fieldDefinitionId: id, control, label, required: false, layout: { columnSpan, startOnNewRow: false }, validation: {}, ...extra });

async function addField(api: Api, formId: string, fieldKey: string, fieldDisplayName: string, fieldDataType: string): Promise<string> {
  return (await api.post(`/api/v1/form-definitions/${formId}/fields`, { fieldKey, fieldDisplayName, fieldDescription: "", fieldDataType, options: null }))["fieldDefinitionId"] as string;
}

async function publishLayout(api: Api, formId: string, title: string, sections: Json[], reason: string) {
  const draft = (await api.get(`/api/v1/form-definitions/${formId}`))["draft"] as Json | null;
  const saved = await api.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify({ layoutSchemaVersion: 2, title, sections }) });
  await api.post(`/api/v1/form-definitions/${formId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: reason });
}

async function scan(page: Page, label: string, include?: string) {
  const builder = new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"]).disableRules(["region"]);
  const results = await (include ? builder.include(include) : builder).analyze();
  const violations = results.violations.filter((v) => v.impact === "serious" || v.impact === "critical" || v.tags.some((t) => t.startsWith("wcag")));
  expect(violations.map((v) => `${label}: ${v.id} (${v.impact}) ${v.nodes.map((n) => n.target.join(" ")).slice(0, 3).join("; ")}`)).toEqual([]);
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow, `${label}: horizontal overflow`).toBeLessThanOrEqual(0);
}

test.describe.configure({ mode: "serial" });

test.describe("PB-14 automated accessibility and responsive validation", () => {
  let recordId = "";

  test("setup: the designer publishes AccusedAddress and Accused (related list, document collection); the clerk creates an Accused record", async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const users = (await designer.get("/api/v1/users")) as unknown as Array<{ userId: string; displayName: string }>;
    const clerkId = users.find((user) => /Casey Clerk/.test(user.displayName))?.userId;
    expect(clerkId, "directory user Casey Clerk").toBeTruthy();

    const addressName = `AccusedAddress pb14 ${run}`;
    const address = ((await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: addressName, formDefinitionDescription: `synthetic PB-14 ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] }))["summary"] as Json)["formDefinitionId"] as string;
    const street = await addField(designer, address, "street_address", "Street address", "String");
    const city = await addField(designer, address, "city_name", "City", "String");
    await publishLayout(designer, address, addressName, [{ sectionKey: "main", title: "Address", gridColumns: 4, elements: [field(street, "text", "Street address", 4), field(city, "text", "City", 2)] }], "PB-14 address layout");

    const accused = ((await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: accusedFormName, formDefinitionDescription: `synthetic PB-14 ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] }))["summary"] as Json)["formDefinitionId"] as string;
    const given = await addField(designer, accused, "given_name", "Given name", "String");
    const family = await addField(designer, accused, "family_name", "Family name", "String");
    const birth = await addField(designer, accused, "date_of_birth", "Date of birth", "Date");
    const documents = await addField(designer, accused, "case_documents", "Case documents", "File");
    const relationship = await designer.post(`/api/v1/form-definitions/${accused}/relationships`, { childFormDefinitionId: address, relationshipDefinitionKey: "accused_address_list", relationshipDisplayName: "Addresses", minimumChildCount: 0, maximumChildCount: 10 });
    await publishLayout(
      designer,
      accused,
      accusedFormName,
      [
        { sectionKey: "identity", title: "Identity", gridColumns: 4, elements: [field(given, "text", "Given name", 2), field(family, "text", "Family name", 2), field(birth, "date", "Date of birth", 2)] },
        {
          sectionKey: "related",
          title: "Related",
          gridColumns: 4,
          elements: [
            { kind: "relatedFormList", formRelationshipDefinitionId: relationship["formRelationshipDefinitionId"], label: "Addresses", layout: { columnSpan: 4, startOnNewRow: true }, summaryFieldKeys: ["street_address", "city_name"] },
            { kind: "documentCollection", fieldDefinitionId: documents, label: "Case documents", layout: { columnSpan: 4, startOnNewRow: true }, upload: { allowMultiple: true, maxFiles: 10, maxFileSizeBytes: 20 * 1024 * 1024, allowedContentTypes: ["application/pdf", "text/plain"] } },
          ],
        },
      ],
      "PB-14 accused layout",
    );
    await signOut(page);

    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    await expect(async () => {
      recordId = (await clerk.post(`/api/v1/form-definitions/${accused}/records`, { values: { given_name: "Avery", family_name: `Pb14 ${run}`, date_of_birth: "1990-02-28" }, ownerTeamId: null, groups: [] }))["formRecordId"] as string;
    }).toPass({ timeout: 60_000 });
    await expect(async () => {
      const projection = await clerk.get(`/api/v1/form-records/${recordId}/projection`);
      expect(Number((projection["record"] as Json)["contentRevision"])).toBeGreaterThan(0);
    }).toPass({ timeout: 60_000 });
    await signOut(page);
  });

  /** The seeded record, reached through My Records first (the list page is part of the scanned flow). */
  async function openSeededRecord(page: Page): Promise<string> {
    expect(recordId, "the setup's Accused record").not.toBe("");
    await page.goto("/app/records");
    await expect(page.getByRole("heading", { level: 1, name: "My Records" })).toBeVisible();
    await page.goto(`/app/records/${recordId}`);
    await expect(page.getByText("Integrity: Verified")).toBeVisible({ timeout: 60_000 });
    return page.url();
  }

  /** The seeded Accused form's designer, opened from the forms catalog. */
  async function openSeededDesigner(page: Page): Promise<void> {
    await page.goto("/app/forms");
    await page.getByRole("row", { name: new RegExp(`^${accusedFormName}`) }).getByRole("link", { name: "Design" }).first().click();
    await expect(page.getByRole("tab", { name: "Design" })).toBeVisible();
  }

  test("login passes axe WCAG 2.2 AA at every width (PB14-10..14)", async ({ page }) => {
    test.setTimeout(180_000);
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto("/login");
      await expect(page.getByRole("heading", { level: 1, name: "Sign in", exact: true })).toBeVisible();
      await scan(page, `${viewport.id} login @${viewport.name}`);
    }
  });

  test("dashboard, records, record details, record access and uploads pass axe WCAG 2.2 AA at every width (PB14-10..14, 22, 23)", async ({ page }) => {
    test.setTimeout(420_000);
    await page.setViewportSize({ width: 1440, height: 900 });
    await signIn(page, "clerk");
    const recordUrl = await openSeededRecord(page);
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto("/app/dashboard");
      await expect(page.getByRole("heading", { name: /Welcome/ })).toBeVisible();
      await scan(page, `${viewport.id} dashboard @${viewport.name}`);
      await page.goto("/app/records");
      await expect(page.getByRole("heading", { level: 1, name: "My Records" })).toBeVisible();
      await scan(page, `${viewport.id} records @${viewport.name}`);
      await page.goto(recordUrl);
      await expect(page.getByText("Integrity: Verified")).toBeVisible({ timeout: 60_000 });
      await scan(page, `${viewport.id} record details @${viewport.name}`);
      await page.getByRole("tab", { name: "Sharing and access" }).click();
      await expect(page.getByText("Your permissions on this record")).toBeVisible();
      await scan(page, `${viewport.id} record access @${viewport.name}`);
      await page.goto("/app/uploads");
      await expect(page.getByRole("heading", { level: 1, name: "Upload Centre" })).toBeVisible();
      await scan(page, `${viewport.id} uploads @${viewport.name}`);
    }
    // C12-VF1 F1 corrected: this signs out at the last width scanned, the 320x256 (400% zoom) viewport.
    await signOut(page);
  });

  test("the component gallery passes axe WCAG 2.2 AA at every width (PB14-10..14, 32)", async ({ page }) => {
    // The development-only gallery renders every shared control and state, so each scan is the heaviest of this file: its own budget.
    test.setTimeout(600_000);
    await page.setViewportSize({ width: 1440, height: 900 });
    await signIn(page, "clerk");
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto("/app/gallery");
      await expect(page.getByRole("heading", { name: "Component gallery" })).toBeVisible();
      await scan(page, `${viewport.id} gallery @${viewport.name}`);
    }
    await signOut(page);
  });

  test("the designer (design view, inspector, Configure Field, fields, form permissions, Edit and Add field dialogs) passes axe WCAG 2.2 AA at every width (PB14-10..14)", async ({ page }) => {
    test.setTimeout(600_000);
    await page.setViewportSize({ width: 1440, height: 900 });
    await signIn(page, "designer");
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await openSeededDesigner(page);
      // C1 designer rebuild: the Design view (sections canvas + inspector) is the default view.
      await scan(page, `${viewport.id} designer design view @${viewport.name}`);
      // Select a tile so the Field Properties inspector is rendered (on narrow widths it is behind the Properties pane switch).
      await page.getByRole("region", { name: "Form canvas" }).locator("button[aria-keyshortcuts]").first().click();
      if (viewport.width < 1024) {
        await page.getByRole("button", { name: "Properties", exact: true }).click();
      }
      const inspector = page.getByRole("complementary", { name: /Properties$/ });
      await expect(inspector).toBeVisible();
      await scan(page, `${viewport.id} designer quick inspector @${viewport.name}`);
      // Phase C3 designer UX refinement: Validation/Conditional Rules/Security & Encryption/Advanced (and, for a
      // dropdown field, Dropdown Choices) live in the large Configure Field modal
      // (90vw/1200px, full-screen below sm — this exercises exactly that at the 200%/400% zoom equivalent
      // viewports), opened from the quick inspector's prominent button. There is no General tab: label, type, help
      // text and placeholder live only in the quick inspector, scanned above.
      await inspector.getByRole("button", { name: "Configure Field" }).click();
      const configModal = page.getByRole("dialog", { name: /^Configure /i });
      await expect(configModal).toBeVisible();
      for (const tabName of ["Validation", "Conditional Rules", "Placement & Alignment", "Security & Encryption", "Advanced"]) {
        await configModal.getByRole("tab", { name: tabName }).click();
        await scan(page, `${viewport.id} designer configure field ${tabName} tab @${viewport.name}`);
      }
      await configModal.getByRole("button", { name: "Cancel" }).click();
      await expect(configModal).toBeHidden();
      if (viewport.width < 1024) {
        await page.getByRole("button", { name: "Canvas", exact: true }).click();
      }
      await page.getByRole("tab", { name: /^Fields/ }).click();
      await scan(page, `${viewport.id} designer fields @${viewport.name}`);
      // New owner-acceptance UI: the Form permissions tab and the Edit field dialog get the same scans.
      await page.getByRole("tab", { name: "Form permissions" }).click();
      await expect(page.getByText(/Source: Authorization Authority/)).toBeVisible();
      await scan(page, `${viewport.id} designer form permissions @${viewport.name}`);
      await page.getByRole("tab", { name: /^Fields/ }).click();
      await page.getByRole("button", { name: /^Edit (?!name of )/ }).first().click();
      const editDialog = page.getByRole("dialog", { name: /^Edit / });
      await expect(editDialog).toBeVisible();
      await scan(page, `${viewport.id} edit field dialog general tab @${viewport.name}`);
      // C1-UX §C: each tab of the Edit Field dialog (General/Validation/Rules/Security & Encryption/Advanced) gets its own scan.
      for (const tabName of ["Validation", "Rules", "Security & Encryption", "Advanced"]) {
        await editDialog.getByRole("tab", { name: tabName }).click();
        await scan(page, `${viewport.id} edit field dialog ${tabName} tab @${viewport.name}`);
      }
      await page.keyboard.press("Escape");
      await expect(page.getByRole("dialog", { name: /^Edit / })).toBeHidden();
      // Phase 1B: the Security & Encryption section of the Add field dialog.
      await page.getByRole("button", { name: "Add field", exact: true }).click();
      const add = page.getByRole("dialog", { name: "Add field" });
      await expect(add.getByRole("group", { name: "Security & Encryption" })).toBeVisible();
      await scan(page, `${viewport.id} add field dialog with security section @${viewport.name}`);
      await page.keyboard.press("Escape");
      await expect(add).toBeHidden();
    }
    await signOut(page);
  });

  test("the organization data-protection policy card passes axe WCAG 2.2 AA at every width (PB14-10..14)", async ({ page }) => {
    test.setTimeout(180_000);
    // Phase 1B: the organization data-protection policy card (owner).
    await page.setViewportSize({ width: 1440, height: 900 });
    await signIn(page, "owner");
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto("/app/organization/data-protection");
      await expect(page.getByRole("region", { name: "Data protection policy" })).toBeVisible();
      await scan(page, `${viewport.id} organization data-protection policy @${viewport.name}`);
    }
  });

  /**
   * C12-VF1 F1: at 400% zoom (a 320x256 CSS px viewport) the account menu used to run off the bottom of the screen, so "Sign out" could
   * not be reached with a pointer. The menu is now bounded by the room below its trigger and scrolls inside itself: every action stays
   * reachable by pointer and by keyboard, and choosing Sign out ends the session.
   */
  test("at 400% zoom (320x256) every account menu action, including Sign out, is reachable by pointer and keyboard (PB14-14, C12-VF1 F1)", async ({ page }) => {
    test.setTimeout(180_000);
    const zoom = { width: 320, height: 256 };
    const actions = ["My Profile", "Preferences", "My jobs", "Sign out"];
    const openAtTop = async () => {
      await page.setViewportSize(zoom);
      await page.goto("/app/dashboard");
      await expect(page.getByRole("heading", { name: /Welcome/ })).toBeVisible();
      await page.evaluate(() => window.scrollTo(0, 0)); // the full header, which holds the account menu, is shown at the top
      return page.getByRole("button", { name: /Account menu/ });
    };

    // Pointer: open the menu with a click; it never extends past the viewport, each action can be scrolled to and Sign out is clicked.
    await page.setViewportSize({ width: 1440, height: 900 });
    await signIn(page, "clerk");
    await (await openAtTop()).click();
    const menu = page.getByRole("menu");
    await expect(menu).toBeVisible();
    const box = await menu.boundingBox();
    expect(box, "the open account menu").not.toBeNull();
    expect(box!.y).toBeGreaterThanOrEqual(0);
    expect(box!.y + box!.height).toBeLessThanOrEqual(zoom.height + 1);
    // Scoped to the open menu: a modal Radix menu marks the rest of the page aria-hidden and inert (no pointer, Tab stays in the menu),
    // which axe's aria-hidden-focus recognises for dialogs but not for role=menu (C12-VF1 review M1). The page is scanned closed above.
    await scan(page, "account menu open at 320x256", '[role="menu"]');
    for (const name of actions) {
      const item = menu.getByRole("menuitem", { name });
      await item.scrollIntoViewIfNeeded();
      await expect(item).toBeInViewport();
    }
    await menu.getByRole("menuitem", { name: "Sign out" }).click();
    await expect(page.getByRole("heading", { level: 1, name: "Sign in", exact: true })).toBeVisible();

    // Keyboard: Enter opens the menu on its first action, the arrows walk every action (each scrolled into view) and Enter on Sign out
    // signs out.
    await signIn(page, "clerk");
    const account = await openAtTop();
    await account.focus();
    await page.keyboard.press("Enter");
    await expect(menu).toBeVisible();
    for (const [index, name] of actions.entries()) {
      if (index > 0) {
        await page.keyboard.press("ArrowDown");
      }
      const item = menu.getByRole("menuitem", { name });
      await expect(item).toBeFocused();
      await expect(item).toBeInViewport();
    }
    // Escape closes the menu and returns focus to its button; the menu opens again on Sign out with End.
    await page.keyboard.press("Escape");
    await expect(menu).toBeHidden();
    await expect(account).toBeFocused();
    await page.keyboard.press("Enter");
    await expect(menu).toBeVisible();
    await page.keyboard.press("End");
    await expect(menu.getByRole("menuitem", { name: "Sign out" })).toBeFocused();
    await expect(menu.getByRole("menuitem", { name: "Sign out" })).toBeInViewport();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("heading", { level: 1, name: "Sign in", exact: true })).toBeVisible();
  });

  test("keyboard only: skip link, tabs, dialog focus trap and designer reorder (PB14-15, 25, 29)", async ({ page }) => {
    test.setTimeout(180_000);
    await page.setViewportSize({ width: 1440, height: 900 });
    await signIn(page, "clerk");
    // Skip link is the first focusable element on every page and lands in main.
    await page.goto("/app/dashboard");
    await expect(page.getByRole("heading", { name: /Welcome/ })).toBeVisible();
    // A freshly loaded document has no focused element; the first Tab must land on the skip link.
    await expect(async () => {
      if (await page.evaluate(() => document.activeElement === document.body || document.activeElement === null)) {
        await page.keyboard.press("Tab");
      }
      await expect(page.locator(":focus")).toHaveText(/Skip to main content/, { timeout: 1_000 });
    }).toPass({ timeout: 15_000 });
    await page.keyboard.press("Enter");
    expect(await page.evaluate(() => document.activeElement?.closest("main") !== null || document.activeElement?.tagName === "MAIN")).toBe(true);

    // Record tabs follow the WAI-ARIA tabs pattern: arrow keys move the active tab without a mouse.
    const recordUrl = await openSeededRecord(page);
    // Accused records have Details, Related records, Documents, Sharing and access, Activity and History (C-30, C10).
    await page.getByRole("tab", { name: "Details" }).focus();
    await page.keyboard.press("ArrowRight");
    await expect(page.getByRole("tab", { name: "Related records" })).toHaveAttribute("aria-selected", "true");
    await page.keyboard.press("ArrowRight");
    await expect(page.getByRole("tab", { name: "Documents" })).toHaveAttribute("aria-selected", "true");
    await page.keyboard.press("ArrowRight");
    await expect(page.getByRole("tab", { name: "Sharing and access" })).toHaveAttribute("aria-selected", "true");
    await expect(page.getByText("Your permissions on this record")).toBeVisible();
    await page.keyboard.press("ArrowRight");
    await expect(page.getByRole("tab", { name: "Activity" })).toHaveAttribute("aria-selected", "true");
    expect(recordUrl).toContain("/app/records/");
    await signOut(page);

    // Designer: dialog traps focus and closes on Escape, returning focus to the opener.
    await signIn(page, "designer");
    await openSeededDesigner(page);
    await page.getByRole("tab", { name: /^Fields/ }).click();
    const opener = page.getByRole("button", { name: "Add field", exact: true });
    await opener.focus();
    await page.keyboard.press("Enter");
    const dialog = page.getByRole("dialog", { name: "Add field" });
    await expect(dialog).toBeVisible();
    for (let i = 0; i < 25; i++) {
      await page.keyboard.press("Tab");
      expect(await page.evaluate(() => document.activeElement?.closest("[role=dialog]") !== null)).toBe(true);
    }
    await page.keyboard.press("Escape");
    await expect(dialog).toBeHidden();
    await expect(opener).toBeFocused();

    // Designer: keyboard reorder (Alt+ArrowDown on a focused tile, no pointer) changes element order deterministically.
    await page.getByRole("tab", { name: "Design" }).click();
    const tiles = page.getByRole("region", { name: "Form canvas" }).getByRole("list").first().locator("button[aria-keyshortcuts]");
    const before = await tiles.allTextContents();
    expect(before.length).toBeGreaterThan(1);
    await tiles.first().focus();
    await page.keyboard.press("Alt+ArrowDown");
    await expect.poll(async () => (await tiles.allTextContents())[1]).toBe(before[0]);
    const after = await tiles.allTextContents();
    expect(after[0]).toBe(before[1]);
    await expect(tiles.nth(1)).toBeFocused();
    await expect(page.getByText("Unsaved changes")).toBeVisible();
  });

  test("forced-colors and prefers-reduced-motion do not hide focus or state (PB14-30)", async ({ browser }) => {
    const context = await browser.newContext({ colorScheme: "light", forcedColors: "active", reducedMotion: "reduce", viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    await page.goto("/login");
    const persona = page.getByRole("button", { name: /\(reader\)$/ });
    await expect(persona).toBeVisible();
    await persona.focus();
    expect(await page.evaluate(() => document.activeElement?.tagName)).toBe("BUTTON");
    // Focus must be conveyed by an outline (forced-colors mode drops box-shadow rings), not by colour alone.
    const outline = await page.evaluate(() => getComputedStyle(document.activeElement as Element).outlineStyle);
    expect(outline).not.toBe("none");
    await scan(page, "PB14-30 login forced-colors");
    await context.close();
  });
});
