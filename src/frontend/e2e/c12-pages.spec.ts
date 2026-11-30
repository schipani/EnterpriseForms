import AxeBuilder from "@axe-core/playwright";
import { expect, test, type APIResponse, type Locator, type Page } from "@playwright/test";
import { execFileSync } from "node:child_process";
import { signIn, signOut, type Persona } from "./support";

/**
 * Phase C12 focused Stage B (WP-0 §12, AC-C12-13; PB-14), PREPARED, NOT RUN (C12-WP4): automated axe checks (WCAG 2.0/2.1/2.2 A and AA) of
 * PG-068 (authorized export builder) and PG-026 (personal exports and jobs) through the real application, API and Authority, at 320, 768
 * and 1440 px, and at 640 px and 320 px for a 1280 px window zoomed to 200% and 400%; no horizontal scrolling; keyboard operation of the
 * builder; and per-card refresh on PG-026 (one card re-reads only its own export). The setup publishes a synthetic form, creates a clerk's
 * record, has the security administrator grant the clerk `record_exporter` (step-up) and submits one export. A single record reaches
 * PG-068 the way people reach it, through "Export this record" on PG-016: the record id travels in navigation state, never in the address
 * (C12 review finding 4). Manual NVDA and VoiceOver review remains a Phase C19 obligation.
 *
 * C12-VF1 R4 (PHASE_C12_WP0_EXPORT_CENTER_PROPOSAL.md §18): the same axe checks on LIVE export cards of PG-026, produced through the real
 * API on the disposable stack (never mocked), and the cancellation dialog with focus return:
 *  - Generating, paused (resume required): a whole-form export of 26 records advanced by exactly one step (the server's step bound is 25
 *    records) in one session, then viewed from a new session of the same person: the Authority answers EXPORT_RESUME_REQUIRED, so the card
 *    shows "Generating" with the "Paused" notice and "Resume here";
 *  - Invalidated: an export advanced to Publishing, then its record is edited by its owner; the next step is refused and the job is
 *    Invalidated with CONTENT_CHANGED (the Stage B C12ExportRevocationTests mechanism);
 *  - Failed: no browser or API action can make an authorized export fail permanently (refused submissions are never listed; the other
 *    Failed causes are infrastructure outages, a field without an Authority-held classification or more than 1,000 history entries). This
 *    spec therefore uses the stack's own hostile-database container (`attacker-sql`, the same mechanism as the Stage B test
 *    C12ExportHostileDatabaseTests.DeletingAValueRowCannotForgeACompleteExport): after the export is authorized, the value rows of its own
 *    synthetic record are deleted as a BusinessDb administrator could, and the next step fails with INTEGRITY_VERIFICATION_FAILED (Failed,
 *    not retryable). It writes only to a record this run created, and it records a security incident for that record;
 *  - Cancelled: the Generating card is cancelled through its confirmation dialog.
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

/** Raw calls of the persona's own session that may legitimately be refused (the caller inspects the status). */
async function rawAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = (extra: Record<string, string> = {}) => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": `e2e-c12-live-${run}-${Math.random().toString(36).slice(2)}`, ...extra });
  return {
    post: (path: string, data: unknown, extra?: Record<string, string>) => page.request.post(path, { data, headers: headers(extra) }),
    patch: (path: string, data: unknown) => page.request.patch(path, { data, headers: headers() }),
  };
}

type Raw = Awaited<ReturnType<typeof rawAs>>;

const OPEN_STATES = ["Admitted", "Generating", "Publishing"];

async function jobOf(api: Api, exportJobId: string): Promise<Json> {
  return api.get(`/api/v1/exports/${exportJobId}`);
}

/**
 * Advances (the app-shell runner's own bounded step) until `until(state)` holds or the job leaves the open states. A retryable 503 counts
 * towards the server's own consecutive-failure limit (5 makes the job Failed), so at most `transientBudget` of them are tolerated.
 */
async function advanceUntil(api: Api, raw: Raw, exportJobId: string, until: (state: string) => boolean, transientBudget = 2): Promise<Json> {
  let transient = 0;
  for (let step = 0; step < 20; step++) {
    const job = await jobOf(api, exportJobId);
    const state = job["exportJobState"] as string;
    if (until(state) || !OPEN_STATES.includes(state)) {
      return job;
    }
    const answer = await raw.post(`/api/v1/exports/${exportJobId}/advance`, { resumeInThisSession: false, useDevelopmentStepUp: false });
    if (answer.status() === 503) {
      transient += 1;
      expect(transient, `advance ${exportJobId}: too many transient refusals (${await answer.text()})`).toBeLessThanOrEqual(transientBudget);
      await new Promise((resolve) => setTimeout(resolve, 3_000));
    }
  }
  return jobOf(api, exportJobId);
}

async function submitExport(api: Api, scope: Json): Promise<string> {
  let exportJobId = "";
  await expect(async () => {
    // A refused submission is replayed with the same answer for the same key, so a retry after a refusal uses a new key.
    const key = `e2e-c12-live-export-${run}-${Math.random().toString(36).slice(2)}`;
    const job = await api.post(
      "/api/v1/exports",
      { exportIntent: "AuthorizedProjection", exportFormat: "JsonArchive", formDefinitionId: null, formRecordIds: null, documentsIncluded: false, relatedRecordsIncluded: false, selectedFieldDefinitionIds: null, presentationIanaTimeZoneId: "America/Toronto", useDevelopmentStepUp: true, ...scope },
      key,
    );
    exportJobId = job["exportJobId"] as string;
  }).toPass({ timeout: 60_000 });
  expect(exportJobId).not.toBe("");
  return exportJobId;
}

async function createRecord(api: Api, formId: string, subject: string): Promise<string> {
  let formRecordId = "";
  await expect(async () => {
    const record = await api.post(`/api/v1/form-definitions/${formId}/records`, { values: { subject_line: subject }, ownerTeamId: null, groups: [] });
    formRecordId = record["formRecordId"] as string;
  }).toPass({ timeout: 60_000 });
  return formRecordId;
}

async function contentRevision(api: Api, formRecordId: string, atLeast = 1): Promise<number> {
  let revision = 0;
  await expect(async () => {
    const projection = await api.get(`/api/v1/form-records/${formRecordId}/projection`);
    revision = Number((projection["record"] as Json)["contentRevision"]);
    expect(revision).toBeGreaterThanOrEqual(atLeast);
  }).toPass({ timeout: 60_000 });
  return revision;
}

/**
 * A hostile BusinessDb administrator's write through the stack's `attacker-sql` container (see the header). The user triggers of the
 * value tables are disabled around the statement, as a DBA can (the Stage B HostileSql helper), so the write lands and what is proven is
 * the Authority-side verification. Returns the number of deleted value rows.
 */
function hostileDeleteValues(formRecordId: string): number {
  expect(formRecordId).toMatch(/^[0-9a-f-]{36}$/);
  const container = process.env["E2E_ATTACKER_SQL_CONTAINER"] ?? "enterpriseforms-sectest-attacker-sql-1";
  const tables = ["field_encrypted_values", "field_string_values"];
  const sql = [
    ...tables.map((table) => `ALTER TABLE ${table} DISABLE TRIGGER USER;`),
    `WITH e AS (DELETE FROM field_encrypted_values WHERE form_record_id = '${formRecordId}' RETURNING 1), s AS (DELETE FROM field_string_values WHERE form_record_id = '${formRecordId}' RETURNING 1) SELECT (SELECT count(*) FROM e) + (SELECT count(*) FROM s);`,
    ...tables.map((table) => `ALTER TABLE ${table} ENABLE TRIGGER USER;`),
  ].join("\n");
  const output = execFileSync("docker", ["exec", "-i", container, "psql", "-v", "ON_ERROR_STOP=1", "-qAt"], { input: sql, stdio: ["pipe", "pipe", "pipe"] }).toString();
  const counts = output.split(/\s+/).filter((line) => /^\d+$/.test(line));
  return Number(counts[counts.length - 1] ?? "0");
}

/** The newest export card on PG-026 that matches every filter (the list is newest first). */
function exportCard(page: Page, ...filters: Array<{ hasText?: string | RegExp; has?: Locator }>): Locator {
  let cards = page.getByRole("list", { name: "Your exports, newest first" }).getByRole("article");
  for (const filter of filters) {
    cards = cards.filter(filter);
  }
  return cards.first();
}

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
  let formId = "";
  let generatingJobId = "";
  let invalidatedJobId = "";
  let failedJobId = "";

  test("setup: a published form, a clerk's record, export permission for the clerk and one submitted export", async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const clerkId = await userId(designer, /Casey Clerk/);
    const name = `C12 pages ${run}`;
    const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: name, formDefinitionDescription: `synthetic C12 ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] });
    formId = (created["summary"] as Json)["formDefinitionId"] as string;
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

  // ---- C12-VF1 R4: live export states on PG-026 (see the header for how each state is produced) ----

  test("live states setup: a Generating export bound to an ended session, an Invalidated export and a Failed export", async ({ page }) => {
    test.setTimeout(420_000);
    // Session A. Nothing here reloads the application, so this tab's export runner (which discovers open exports only when it starts)
    // never advances the jobs submitted below; signing out ends session A, to which they stay bound.
    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    const raw = await rawAs(page);

    // Headroom under the limit of 3 open exports per person (a reused stack may hold open exports of earlier runs): cancel every open
    // export of the clerk except this run's setup export.
    const mine = (await clerk.get("/api/v1/me/export-jobs"))["items"] as Json[];
    for (const job of mine.filter((candidate) => OPEN_STATES.includes(candidate["exportJobState"] as string) && candidate["exportJobId"] !== exportJobId)) {
      const id = job["exportJobId"] as string;
      const current = await page.request.get(`/api/v1/exports/${id}`);
      const etag = current.headers()["etag"] ?? `"${id}:${String((await current.json())["jobRevision"])}"`;
      const cancelled = await raw.post(`/api/v1/exports/${id}/cancel`, {}, { "If-Match": etag });
      expect([200, 409], `cancel leftover export ${id}: ${await cancelled.text()}`).toContain(cancelled.status());
    }

    // Generating: 25 more records make the form's scope 26 records; one step processes at most 25 of them.
    let last = "";
    for (let index = 1; index <= 25; index++) {
      last = await createRecord(clerk, formId, `C12 live ${run} ${String(index).padStart(2, "0")}`);
    }
    await contentRevision(clerk, last);
    generatingJobId = await submitExport(clerk, { scopeKind: "Form", formDefinitionId: formId });
    const generating = await advanceUntil(clerk, raw, generatingJobId, (state) => state === "Generating");
    expect(generating["exportJobState"]).toBe("Generating");
    expect(Number(generating["processedRecordCount"])).toBeLessThan(Number(generating["totalRecordCount"]));
    expect(Number(generating["totalRecordCount"])).toBe(26);

    // Invalidated (CONTENT_CHANGED): the export reaches Publishing, then the owner edits its record; the next step is refused.
    const changed = await createRecord(clerk, formId, `C12 live ${run} changed`);
    const before = await contentRevision(clerk, changed);
    invalidatedJobId = await submitExport(clerk, { scopeKind: "RecordList", formRecordIds: [changed] });
    expect((await advanceUntil(clerk, raw, invalidatedJobId, (state) => state === "Publishing"))["exportJobState"]).toBe("Publishing");
    const edited = await raw.patch(`/api/v1/form-records/${changed}`, { expectedContentRevision: before, values: { subject_line: `C12 live ${run} edited` }, groups: [] });
    expect(edited.ok(), `edit ${changed}: ${await edited.text()}`).toBe(true);
    await contentRevision(clerk, changed, before + 1);
    const invalidated = await advanceUntil(clerk, raw, invalidatedJobId, () => false);
    expect(invalidated["exportJobState"]).toBe("Invalidated");
    expect(invalidated["invalidationReasonCode"]).toBe("CONTENT_CHANGED");

    // Failed (INTEGRITY_VERIFICATION_FAILED): authorized first, then a hostile BusinessDb write removes its record's value rows.
    const tampered = await createRecord(clerk, formId, `C12 live ${run} tampered`);
    await contentRevision(clerk, tampered);
    failedJobId = await submitExport(clerk, { scopeKind: "RecordList", formRecordIds: [tampered] });
    expect(hostileDeleteValues(tampered), "value rows removed by the hostile write").toBeGreaterThanOrEqual(1);
    const failed = await advanceUntil(clerk, raw, failedJobId, () => false);
    expect(failed["exportJobState"]).toBe("Failed");
    expect(failed["lastErrorCode"]).toBe("INTEGRITY_VERIFICATION_FAILED");
    expect(failed["retryable"]).toBe(false);
    await signOut(page);
  });

  /** PG-026 in a new session: the live cards produced by the setup above. */
  async function openLiveJobs(page: Page) {
    await page.goto("/app/jobs");
    await expect(page.getByRole("heading", { level: 1, name: "My jobs" })).toBeVisible();
    const generating = exportCard(page, { hasText: "a whole form" }, { has: page.getByText("Generating", { exact: true }) });
    // The job is bound to the ended session A: this tab's runner is answered EXPORT_RESUME_REQUIRED and the card says so.
    await expect(generating.getByText("Paused — open EnterpriseForms to continue")).toBeVisible({ timeout: 60_000 });
    await expect(generating.getByRole("button", { name: "Resume here" })).toBeVisible();
    await expect(generating.getByRole("progressbar", { name: "Records processed" })).toBeVisible();
    await expect(generating.getByText(/^\d+ of 26 records/)).toBeVisible();
    const invalidated = exportCard(page, { hasText: "The export is no longer available" });
    await expect(invalidated.getByText("No longer available", { exact: true })).toBeVisible();
    await expect(invalidated.getByText(/changed after it was exported/)).toBeVisible();
    const failed = exportCard(page, { hasText: "The export failed" });
    await expect(failed.getByText("Failed", { exact: true })).toBeVisible();
    await expect(failed.getByText(/failed integrity verification, so nothing was exported/)).toBeVisible();
    await expect(failed.getByRole("button", { name: "Retry" })).toHaveCount(0);
    await page.waitForLoadState("networkidle");
    return { generating, invalidated, failed };
  }

  test("PG-026 live Generating (paused, resume required), Invalidated and Failed cards have no automated accessibility violations at every width and zoom", async ({ page }) => {
    test.setTimeout(300_000);
    await signIn(page, "clerk");
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await openLiveJobs(page);
      await axeScan(page, `PG-026 live states @ ${viewport.name}`);
    }
    await signOut(page);
  });

  test("PG-026 cancellation dialog: axe at every width and zoom, focus back on Cancel export when kept, on the card heading after cancelling; the Cancelled card has no violations", async ({ page }) => {
    test.setTimeout(360_000);
    await signIn(page, "clerk");
    let cardName = "";
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      const { generating } = await openLiveJobs(page);
      cardName = (await generating.getAttribute("aria-label")) ?? "";
      expect(cardName).toMatch(/^JSON archive export, created /);
      // Opened from the keyboard (on a narrow scrolled page the pinned compact header could intercept a pointer click).
      const trigger = generating.getByRole("button", { name: "Cancel export" });
      await trigger.focus();
      await page.keyboard.press("Enter");
      const dialog = page.getByRole("dialog", { name: "Cancel this export?" });
      await expect(dialog).toBeVisible();
      await expect(dialog.getByText(/Its authorization is withdrawn at once/)).toBeVisible();
      await axeScan(page, `PG-026 cancellation dialog @ ${viewport.name}`);
      await dialog.getByRole("button", { name: "Keep it" }).click();
      await expect(dialog).toBeHidden();
      await expect(trigger).toBeFocused();
    }

    // Confirm: the export is cancelled and, its Cancel control being gone, focus moves to the card's heading.
    await page.setViewportSize({ width: 1440, height: 900 });
    await openLiveJobs(page);
    // Several cards can share the accessible name (same kind, created in the same minute): mark this card's node and follow it.
    await page.getByRole("article", { name: cardName, exact: true }).filter({ has: page.getByRole("button", { name: "Cancel export" }) }).filter({ hasText: "a whole form" }).first()
      .evaluate((element) => element.setAttribute("data-e2e-cancel-target", "true"));
    const card = page.locator('article[data-e2e-cancel-target="true"]');
    await card.getByRole("button", { name: "Cancel export" }).focus();
    await page.keyboard.press("Enter");
    const dialog = page.getByRole("dialog", { name: "Cancel this export?" });
    await dialog.getByRole("button", { name: "Cancel export" }).click();
    await expect(dialog).toBeHidden();
    await expect(card.getByText("The export was cancelled")).toBeVisible();
    await expect(card.getByText("Cancelled", { exact: true })).toBeVisible();
    // Several cards can share the accessible name (same kind, created in the same minute): check that focus is on this card's heading.
    await expect.poll(() => page.evaluate(() => {
      const active = document.activeElement;
      return active?.getAttribute("tabindex") === "-1" && active.closest("h2") !== null && (active.closest("article")?.textContent ?? "").includes("The export was cancelled");
    })).toBe(true);
    await expect(card.getByRole("button", { name: "Cancel export" })).toHaveCount(0);

    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto("/app/jobs");
      const cancelled = page.getByRole("article", { name: cardName, exact: true }).filter({ hasText: "The export was cancelled" }).first();
      await expect(cancelled.getByText("The export was cancelled")).toBeVisible();
      await expect(cancelled.getByText("Its encrypted file is deleted.")).toBeVisible();
      await page.waitForLoadState("networkidle");
      await axeScan(page, `PG-026 Cancelled card @ ${viewport.name}`);
    }
    await signOut(page);
  });
});
