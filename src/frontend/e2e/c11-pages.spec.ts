import AxeBuilder from "@axe-core/playwright";
import { expect, test, type APIResponse, type Page } from "@playwright/test";
import { signIn, signOut, type Persona } from "./support";

/**
 * Phase C11 focused Stage B (WP-0 Section 12, AC-C11-12; PB-14), PREPARED, NOT RUN under C-204: automated axe checks (WCAG 2.0/2.1/2.2 A and AA)
 * of PG-004 welcome, PG-009 notifications and tasks and PG-065 access requests through the real application, API and Authority, at 320, 768 and
 * 1440 px, and at 640 px and 320 px for a 1280 px window zoomed to 200% and 400%; no horizontal scrolling. The setup creates a reader's access
 * request on a clerk's record, so PG-065 has a pending row for the reader and an approvable row for the clerk. The zero-grant welcome path is the
 * reader before any share. Manual NVDA and VoiceOver review remains a Phase C19 obligation.
 */
const run = Date.now().toString(36);

const VIEWPORTS = [
  { name: "320-mobile", width: 320, height: 900 },
  { name: "768-tablet", width: 768, height: 1000 },
  { name: "1440-desktop", width: 1440, height: 900 },
  { name: "1280-zoom200", width: 640, height: 900 },
  { name: "1280-zoom400", width: 320, height: 450 },
];

type Json = Record<string, unknown>;

async function ok(response: APIResponse): Promise<Json> {
  expect(response.ok(), `${response.url()} → ${response.status()}: ${await response.text()}`).toBe(true);
  return (await response.json()) as Json;
}

async function apiAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = () => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": `e2e-c11-${run}-${Math.random().toString(36).slice(2)}` });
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

async function axeScan(page: Page, label: string) {
  const results = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).disableRules(["region"]).analyze();
  expect(results.violations.map((v) => `${label}: ${v.id} (${v.impact}) ${v.nodes.map((n) => n.target.join(" ")).slice(0, 3).join("; ")}`)).toEqual([]);
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow, `${label}: horizontal scrolling`).toBeLessThanOrEqual(1);
}

test.describe.configure({ mode: "serial" });

test.describe("Phase C11 collaboration pages (automated accessibility)", () => {
  let recordId = "";

  test("zero-grant welcome: a member without shares sees only positive guidance and no organization data", async ({ page }) => {
    await signIn(page, "reader");
    await page.goto("/app/welcome");
    await expect(page.getByRole("heading", { level: 1, name: "Welcome" })).toBeVisible();
    await expect(page.getByText(/Nothing is shared automatically/)).toBeVisible();
    await signOut(page);
  });

  test("setup: a published form, a clerk's record shared to the reader and the reader's access request", async ({ page }) => {
    test.setTimeout(180_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const clerkId = await userId(designer, /Casey Clerk/);
    const readerId = await userId(designer, /Reader/);
    const name = `C11 pages ${run}`;
    const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: name, formDefinitionDescription: `synthetic C11 ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] });
    const formId = (created["summary"] as Json)["formDefinitionId"] as string;
    const subject = (await designer.post(`/api/v1/form-definitions/${formId}/fields`, { fieldKey: "subject_line", fieldDisplayName: "Subject", fieldDescription: "", fieldDataType: "String", options: null, groupDefinitionId: null }))["fieldDefinitionId"] as string;
    const detail = await designer.get(`/api/v1/form-definitions/${formId}`);
    const draft = detail["draft"] as Json | null;
    const sections = [{ sectionKey: "main", title: "Main", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: subject, control: "text", label: "Subject", required: false, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} }] }];
    const saved = await designer.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify({ layoutSchemaVersion: 2, title: name, sections }) });
    await designer.post(`/api/v1/form-definitions/${formId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: "C11 accessibility e2e" });
    await signOut(page);

    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    const record = await clerk.post(`/api/v1/form-definitions/${formId}/records`, { values: { subject_line: `C11 pages ${run}` }, ownerTeamId: null, groups: [] });
    recordId = record["formRecordId"] as string;
    await expect(async () => {
      await clerk.post(`/api/v1/form-records/${recordId}/shares`, { recipientUserId: readerId, recipientTeamId: null, recipientRole: "Reader", fieldKeys: ["subject_line"], useDevelopmentStepUp: true });
    }).toPass({ timeout: 60_000 });
    await signOut(page);

    await signIn(page, "reader");
    const reader = await apiAs(page);
    await expect(async () => {
      await reader.post(`/api/v1/form-records/${recordId}/access-requests`, { requestedAccessRole: "Contributor", requestReasonCode: "EditingRequired" });
    }).toPass({ timeout: 60_000 });
    await signOut(page);
  });

  const pages: { name: string; persona: Persona; path: () => string; ready: RegExp }[] = [
    { name: "PG-004 Welcome", persona: "reader", path: () => "/app/welcome", ready: /Your organization and role/ },
    { name: "PG-009 Notifications (reader)", persona: "reader", path: () => "/app/notifications", ready: /A record was shared with you|No notifications/ },
    { name: "PG-009 Notifications (clerk)", persona: "clerk", path: () => "/app/notifications", ready: /Access requests to review/ },
    { name: "PG-065 Access requests (reader)", persona: "reader", path: () => "/app/access-requests", ready: /My pending requests/ },
    { name: "PG-065 Access requests (clerk)", persona: "clerk", path: () => "/app/access-requests", ready: /Requests I may approve/ },
  ];

  for (const target of pages) {
    test(`${target.name} has no automated accessibility violations at every width and zoom`, async ({ page }) => {
      test.setTimeout(240_000);
      await signIn(page, target.persona);
      for (const viewport of VIEWPORTS) {
        await page.setViewportSize({ width: viewport.width, height: viewport.height });
        await page.goto(target.path());
        await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
        await expect(page.getByText(target.ready).first()).toBeVisible();
        await page.waitForLoadState("networkidle");
        await axeScan(page, `${target.name} @ ${viewport.name}`);
      }

      await signOut(page);
    });
  }

  test("the record page offers Request more access to a share recipient", async ({ page }) => {
    await signIn(page, "reader");
    await page.goto(`/app/records/${recordId}`);
    await expect(page.getByRole("button", { name: "Request more access" })).toBeVisible();
    await signOut(page);
  });
});
