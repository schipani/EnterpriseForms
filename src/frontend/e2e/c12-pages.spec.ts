import AxeBuilder from "@axe-core/playwright";
import { expect, test, type APIResponse, type Page } from "@playwright/test";
import { signIn, signOut, type Persona } from "./support";

/**
 * Phase C12 focused Stage B (WP-0 §12, AC-C12-13; PB-14), PREPARED, NOT RUN (C12-WP4): automated axe checks (WCAG 2.0/2.1/2.2 A and AA) of
 * PG-068 (authorized export builder) and PG-026 (personal exports and jobs) through the real application, API and Authority, at 320, 768
 * and 1440 px, and at 640 px and 320 px for a 1280 px window zoomed to 200% and 400%; no horizontal scrolling; keyboard operation of the
 * builder; and per-card refresh on PG-026 (one card re-reads only its own export). The setup publishes a synthetic form, creates a clerk's
 * record, has the security administrator grant the clerk `record_exporter` (step-up) and submits one export. A single record reaches
 * PG-068 the way people reach it, through "Export this record" on PG-016: the record id travels in navigation state, never in the address
 * (C12 review finding 4). Manual NVDA and VoiceOver review remains a Phase C19 obligation.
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
  return response.status() === 204 ? {} : ((await response.json()) as Json);
}

async function apiAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = (key?: string) => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": key ?? `e2e-c12-${run}-${Math.random().toString(36).slice(2)}` });
  return {
    get: async (path: string) => ok(await page.request.get(path)),
    post: async (path: string, data: unknown, key?: string) => ok(await page.request.post(path, { data, headers: headers(key) })),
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

/** PG-016 → PG-068: the record's "Export this record" action hands the record over in navigation state. */
async function openRecordExport(page: Page, formRecordId: string) {
  await page.goto(`/app/records/${formRecordId}`);
  await page.getByRole("link", { name: "Export this record" }).click();
  await expect(page).toHaveURL(/\/app\/exports\/new$/);
  await expect(page.getByText("This record.")).toBeVisible();
}

test.describe.configure({ mode: "serial" });

test.describe("Phase C12 export pages (automated accessibility)", () => {
  let recordId = "";
  let exportJobId = "";

  test("setup: a published form, a clerk's record, export permission for the clerk and one submitted export", async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const clerkId = await userId(designer, /Casey Clerk/);
    const name = `C12 pages ${run}`;
    const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: name, formDefinitionDescription: `synthetic C12 ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] });
    const formId = (created["summary"] as Json)["formDefinitionId"] as string;
    const subject = (await designer.post(`/api/v1/form-definitions/${formId}/fields`, { fieldKey: "subject_line", fieldDisplayName: "Subject", fieldDescription: "", fieldDataType: "String", options: null, groupDefinitionId: null }))["fieldDefinitionId"] as string;
    const detail = await designer.get(`/api/v1/form-definitions/${formId}`);
    const draft = detail["draft"] as Json | null;
    const sections = [{ sectionKey: "main", title: "Main", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: subject, control: "text", label: "Subject", required: false, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} }] }];
    const saved = await designer.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify({ layoutSchemaVersion: 2, title: name, sections }) });
    await designer.post(`/api/v1/form-definitions/${formId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: "C12 accessibility e2e" });
    await signOut(page);

    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    const record = await clerk.post(`/api/v1/form-definitions/${formId}/records`, { values: { subject_line: `C12 pages ${run}` }, ownerTeamId: null, groups: [] });
    recordId = record["formRecordId"] as string;
    await signOut(page);

    await signIn(page, "security");
    const security = await apiAs(page);
    await expect(async () => {
      await security.put(`/api/v1/form-definitions/${formId}/record-exporters`, { grantUserIds: [clerkId], revokeUserIds: [], useDevelopmentStepUp: true });
    }).toPass({ timeout: 60_000 });
    await signOut(page);

    await signIn(page, "clerk");
    const exporter = await apiAs(page);
    const key = `e2e-c12-export-${run}`;
    await expect(async () => {
      const job = await exporter.post(
        "/api/v1/exports",
        { exportIntent: "AuthorizedProjection", exportFormat: "JsonArchive", scopeKind: "RecordList", formDefinitionId: null, formRecordIds: [recordId], documentsIncluded: false, relatedRecordsIncluded: false, selectedFieldDefinitionIds: null, presentationIanaTimeZoneId: "America/Toronto", useDevelopmentStepUp: true },
        key,
      );
      exportJobId = job["exportJobId"] as string;
    }).toPass({ timeout: 60_000 });
    expect(exportJobId).not.toBe("");
    await signOut(page);
  });

  const pages: { name: string; persona: Persona; path: () => string; open?: (page: Page) => Promise<void>; ready: RegExp }[] = [
    { name: "PG-068 New export (one record)", persona: "clerk", path: () => `/app/records/${recordId}`, open: (page) => openRecordExport(page, recordId), ready: /readable in \d+ record|You can read no field/ },
    { name: "PG-068 New export (no scope)", persona: "clerk", path: () => "/app/exports/new", ready: /Choose a form to export/ },
    { name: "PG-026 My jobs", persona: "clerk", path: () => "/app/jobs", ready: /JSON archive export/ },
  ];

  for (const target of pages) {
    test(`${target.name} has no automated accessibility violations at every width and zoom`, async ({ page }) => {
      test.setTimeout(240_000);
      await signIn(page, target.persona);
      for (const viewport of VIEWPORTS) {
        await page.setViewportSize({ width: viewport.width, height: viewport.height });
        if (target.open) {
          await target.open(page);
        } else {
          await page.goto(target.path());
        }
        await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
        await expect(page.getByText(target.ready).first()).toBeVisible();
        await page.waitForLoadState("networkidle");
        await axeScan(page, `${target.name} @ ${viewport.name}`);
      }
      await signOut(page);
    });
  }

  test("PG-068 is operable with the keyboard: choosing CSV disables documents and related records", async ({ page }) => {
    await signIn(page, "clerk");
    await openRecordExport(page, recordId);
    await expect(page.getByText(/readable in \d+ record|You can read no field/).first()).toBeVisible();
    const json = page.getByRole("radio", { name: /JSON archive/ });
    await json.focus();
    await page.keyboard.press("ArrowDown");
    await expect(page.getByRole("radio", { name: /CSV \(lossy\)/ })).toBeChecked();
    await expect(page.getByRole("checkbox", { name: "Include documents" })).toBeDisabled();
    await expect(page.getByRole("checkbox", { name: "Include related records" })).toBeDisabled();
    await expect(page.getByText(/CSV is lossy/)).toBeVisible();
    const stepUp = page.getByRole("checkbox", { name: "Confirm with the development-only step-up" });
    await stepUp.focus();
    await page.keyboard.press("Space");
    await expect(stepUp).toBeChecked();
    await signOut(page);
  });

  test("PG-026 refreshes one export card on its own", async ({ page }) => {
    await signIn(page, "clerk");
    await page.goto("/app/jobs");
    const card = page.getByRole("article", { name: /JSON archive export/ }).first();
    await expect(card).toBeVisible();
    const refresh = card.getByRole("button", { name: /^Refresh JSON archive export/ });
    await refresh.focus();
    await expect(refresh).toBeFocused();
    const own = page.waitForRequest((request) => request.method() === "GET" && request.url().includes(`/api/v1/exports/${exportJobId}`) && !request.url().includes("/manifest-signature"));
    await page.keyboard.press("Enter");
    await own;
    await expect(page.getByRole("heading", { level: 1, name: "My jobs" })).toBeVisible();
    await signOut(page);
  });
});
