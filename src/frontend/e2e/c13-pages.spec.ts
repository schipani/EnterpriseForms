import AxeBuilder from "@axe-core/playwright";
import { expect, test, type APIResponse, type Locator, type Page } from "@playwright/test";
import { signIn, signOut, type Persona } from "./support";

/**
 * Phase C13 focused Stage B (WP-0 §6 AC-C13-19, §12; PB-14), PREPARED, NOT RUN (C13-WP4): automated axe checks (WCAG 2.0/2.1/2.2 A and AA)
 * of PG-076 (Import Center) and the PG-026 import cards through the real application, API and Authority, in live states, at 320, 768 and
 * 1440 px and at 640 px and 320 px for a 1280 px window zoomed to 200% and 400%; no horizontal scrolling; the statement that processing pauses
 * when every tab is closed; keyboard operation; per-card refresh (one card re-reads only its own import); and focus returning to the card
 * heading after cancel.
 *
 * Live states (server state in brackets): Draft [Uploaded], DryRunReady [Validated], ReviewRequired, Running [Approved/Processing, advanced
 * by the browser's own tab], Paused [approved in another session: Resume here], PartiallyCompleted, Completed, Failed [a refused source]
 * and Cancelled. The open-job limit is 3 per user (WP-0 §3.6), so the open states are spread over three importers: the clerk holds Draft,
 * DryRunReady and ReviewRequired; the owner holds the Paused import; the reader runs a 400-row import that the 5 records/s pacing keeps
 * running for over a minute. The security administrator grants `record_importer` (step-up); the designer makes the three importers form
 * users (create_record). Manual NVDA and VoiceOver review remains a Phase C19 obligation.
 */
const run = Date.now().toString(36);

const VIEWPORTS = [
  { name: "320-mobile", width: 320, height: 900 },
  { name: "768-tablet", width: 768, height: 1000 },
  { name: "1440-desktop", width: 1440, height: 900 },
  { name: "1280-zoom200", width: 640, height: 900 },
  { name: "1280-zoom400", width: 320, height: 450 },
];

const PAUSE_STATEMENT = /pauses when every tab is closed and resumes from the last committed record/;
const CHUNK_BYTES = 4 * 1024 * 1024;

type Json = Record<string, unknown>;

async function ok(response: APIResponse): Promise<Json> {
  expect(response.ok(), `${response.url()} → ${response.status()}: ${await response.text()}`).toBe(true);
  return response.status() === 204 ? {} : ((await response.json()) as Json);
}

async function apiAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = (key?: string, extra: Record<string, string> = {}) => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": key ?? `e2e-c13-${run}-${Math.random().toString(36).slice(2)}`, ...extra });
  return {
    get: async (path: string) => ok(await page.request.get(path)),
    post: async (path: string, data: unknown, extra: Record<string, string> = {}) => ok(await page.request.post(path, { data, headers: headers(undefined, extra) })),
    put: async (path: string, data: unknown, extra: Record<string, string> = {}) => ok(await page.request.put(path, { data, headers: headers(undefined, extra) })),
    raw: {
      post: (path: string, data: unknown, extra: Record<string, string> = {}) => page.request.post(path, { data, headers: headers(undefined, extra) }),
      putBytes: (path: string, bytes: Buffer) => page.request.put(path, { data: bytes, headers: headers(undefined, { "Content-Type": "application/octet-stream" }) }),
    },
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

const ifMatch = (job: Json) => ({ "If-Match": `"${String(job["importJobId"])}:${String(job["importJobRevision"])}"` });

/** Creates an import and sends `content` in 1-based 4 MiB chunks; returns the job after `source/complete` (or the refusal's job). */
async function createWithSource(api: Api, formId: string, content: Buffer, expectComplete = true): Promise<Json> {
  const created = await api.post("/api/v1/imports", { targetFormDefinitionId: formId });
  const id = created["importJobId"] as string;
  const chunks = Math.max(1, Math.ceil(content.length / CHUNK_BYTES));
  for (let n = 1; n <= chunks; n++) {
    await ok(await api.raw.putBytes(`/api/v1/imports/${id}/source/chunks/${n}`, content.subarray((n - 1) * CHUNK_BYTES, n * CHUNK_BYTES)));
  }
  const completed = await api.raw.post(`/api/v1/imports/${id}/source/complete`, { chunkCount: chunks, sourceBytes: content.length });
  if (expectComplete) {
    return (await ok(completed)) as Json;
  }
  expect(completed.ok(), "a refused source").toBe(false);
  return api.get(`/api/v1/imports/${id}`);
}

/** Maps every CSV column by index to the given targets (field keys, "DoNotImport" or "SourceRecordKey") and runs the dry run. */
async function mapAndDryRun(api: Api, job: Json, targets: string[], duplicateDetection = false): Promise<Json> {
  const id = job["importJobId"] as string;
  const columns = targets.map((target, columnIndex) => (target === "DoNotImport" || target === "SourceRecordKey" ? { columnIndex, target, fieldKey: null } : { columnIndex, target: "Field", fieldKey: target }));
  const mapped = await api.put(`/api/v1/imports/${id}/mapping`, { columns, excludedSourceKeys: null, excludeFieldsNotInTargetVersion: false, presets: { dateFormat: "yyyy-MM-dd", numberFormat: "Invariant", timeZone: "America/Toronto" }, ownerSubjectKind: "User", ownerTeamId: null, duplicateDetection }, ifMatch(job));
  let dryRun: Json = {};
  await expect(async () => {
    dryRun = await api.post(`/api/v1/imports/${id}/dry-run`, {});
  }).toPass({ timeout: 60_000 });
  expect(mapped["mappingConfigured"]).toBe(true);
  return dryRun;
}

async function approve(api: Api, job: Json): Promise<Json> {
  return api.post(`/api/v1/imports/${String(job["importJobId"])}/approve`, { useDevelopmentStepUp: true }, ifMatch(job));
}

/** Advances an approved import from this session until it ends (retrying a busy lease or a paused outage). */
async function runToEnd(page: Page, api: Api, job: Json): Promise<Json> {
  const id = job["importJobId"] as string;
  for (let attempt = 0; attempt < 600; attempt++) {
    const response = await api.raw.post(`/api/v1/imports/${id}/advance`, {});
    if (response.ok()) {
      const next = (await response.json()) as Json;
      if (!["Approved", "Processing", "Paused"].includes(next["importJobState"] as string)) return next;
    } else if (![409, 503].includes(response.status())) {
      return api.get(`/api/v1/imports/${id}`);
    }
    await page.waitForTimeout(500);
  }
  throw new Error("the import did not end");
}

const csv = (lines: string[]) => Buffer.from(`${lines.join("\r\n")}\r\n`, "utf8");

test.describe.configure({ mode: "serial" });

test.describe("Phase C13 import pages (automated accessibility, live states)", () => {
  let formId = "";
  const jobs: Record<string, string> = {};

  test("setup: a published form, import permission for three importers and imports in every live state", async ({ page }) => {
    test.setTimeout(600_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const clerkId = await userId(designer, /Casey Clerk/);
    const ownerId = await userId(designer, /Avery Owner/);
    const readerId = await userId(designer, /Riley Reader/);
    const name = `C13 pages ${run}`;
    const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: name, formDefinitionDescription: `synthetic C13 ${run}`, formUserUserIds: [clerkId, ownerId, readerId], formUserTeamIds: [] });
    formId = (created["summary"] as Json)["formDefinitionId"] as string;
    const subject = (await designer.post(`/api/v1/form-definitions/${formId}/fields`, { fieldKey: "subject_line", fieldDisplayName: "Subject", fieldDescription: "", fieldDataType: "String", options: null, groupDefinitionId: null }))["fieldDefinitionId"] as string;
    // An optional dropdown: deactivating one of its options after an approval produces an execution-time data error (the PartiallyCompleted import).
    const status = await designer.post(`/api/v1/form-definitions/${formId}/fields`, { fieldKey: "case_status", fieldDisplayName: "Status", fieldDescription: "", fieldDataType: "Option", options: [{ optionKey: "open", optionDisplayText: "Open" }, { optionKey: "closed", optionDisplayText: "Closed" }], groupDefinitionId: null });
    const statusId = status["fieldDefinitionId"] as string;
    const statusOptions = status["options"] as Array<{ fieldOptionId: string; optionKey: string; optionDisplayText: string }>;
    const detail = await designer.get(`/api/v1/form-definitions/${formId}`);
    const draft = detail["draft"] as Json | null;
    const sections = [
      {
        sectionKey: "main",
        title: "Main",
        gridColumns: 4,
        elements: [
          { kind: "field", fieldDefinitionId: subject, control: "text", label: "Subject", required: true, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} },
          { kind: "field", fieldDefinitionId: statusId, control: "select", label: "Status", required: false, layout: { columnSpan: 4, startOnNewRow: false }, validation: {}, optionsSnapshot: statusOptions.map((o, index) => ({ fieldOptionId: o.fieldOptionId, label: o.optionDisplayText, sortOrder: index + 1 })) },
        ],
      },
    ];
    const saved = await designer.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify({ layoutSchemaVersion: 2, title: name, sections }) });
    await designer.post(`/api/v1/form-definitions/${formId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: "C13 accessibility e2e" });
    const closed = statusOptions.find((o) => o.optionKey === "closed")!;
    await signOut(page);

    await signIn(page, "security");
    const security = await apiAs(page);
    await expect(async () => {
      await security.put(`/api/v1/form-definitions/${formId}/record-importers`, { grantUserIds: [clerkId, ownerId, readerId], revokeUserIds: [], useDevelopmentStepUp: true });
    }).toPass({ timeout: 60_000 });
    await signOut(page);

    // The clerk: the four terminal states first (they do not count against the open-job limit), then Draft, DryRunReady and ReviewRequired.
    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    const completed = await createWithSource(clerk, formId, csv(["subject_line", `C13 completed ${run} a`, `C13 completed ${run} b`]));
    jobs["completed"] = (await runToEnd(page, clerk, await approve(clerk, await mapAndDryRun(clerk, completed, ["subject_line"]))))["importJobId"] as string;
    // Every row passes the dry run; after the approval the designer deactivates "closed" through the real API, so at execution the second
    // row is a per-item data error and the import ends PartiallyCompleted (an empty required value would instead be refused by the dry run
    // and never run, so the import would end Completed).
    const partial = await createWithSource(clerk, formId, csv(["subject_line,case_status,note", `C13 partial ${run} a,open,x`, `C13 partial ${run} b,closed,y`, `C13 partial ${run} c,open,z`]));
    const partialDryRun = await mapAndDryRun(clerk, partial, ["subject_line", "case_status", "DoNotImport"]);
    expect(partialDryRun["importJobState"]).toBe("Validated");
    expect(Number(partialDryRun["validItemCount"])).toBe(3);
    const partialId = (await approve(clerk, partialDryRun))["importJobId"] as string;
    await signOut(page);
    await signIn(page, "designer");
    await (await apiAs(page)).put(`/api/v1/form-definitions/${formId}/fields/${statusId}/options`, { changes: [{ fieldOptionId: closed.fieldOptionId, optionKey: "closed", optionDisplayText: "Closed", optionSortOrder: 2, isActive: false }] });
    await signOut(page);
    await signIn(page, "clerk");
    const clerkAgain = await apiAs(page);
    // A new sign-in is a new session: the approval follows the importer only through Resume here (rebind with step-up).
    const rebound = await clerkAgain.post(`/api/v1/imports/${partialId}/rebind`, { useDevelopmentStepUp: true });
    const partialEnd = await runToEnd(page, clerkAgain, rebound);
    expect(partialEnd["importJobState"]).toBe("PartiallyCompleted");
    expect(Number(partialEnd["committedItemCount"])).toBe(2);
    jobs["partial"] = partialEnd["importJobId"] as string;
    const failed = await createWithSource(clerkAgain, formId, Buffer.from([0x00, 0x01, 0x02, 0xff, 0xfe]), false);
    expect(failed["importJobState"]).toBe("Failed");
    jobs["failed"] = failed["importJobId"] as string;
    const cancelled = await createWithSource(clerkAgain, formId, csv(["subject_line", `C13 cancelled ${run}`]));
    jobs["cancelled"] = (await clerkAgain.post(`/api/v1/imports/${String(cancelled["importJobId"])}/cancel`, {}))["importJobId"] as string;
    // Two columns, so the mapping step has an owner column to offer only as Do not import (ownership is never taken from the file).
    jobs["draft"] = (await createWithSource(clerkAgain, formId, csv(["subject_line,owner", `C13 draft ${run},avery.owner`])))["importJobId"] as string;
    const validated = await mapAndDryRun(clerkAgain, await createWithSource(clerkAgain, formId, csv(["subject_line", `C13 validated ${run}`])), ["subject_line"]);
    expect(validated["importJobState"]).toBe("Validated");
    jobs["validated"] = validated["importJobId"] as string;
    const review = await mapAndDryRun(clerkAgain, await createWithSource(clerkAgain, formId, csv(["subject_line,source_key", `C13 review ${run} a,K1`, `C13 review ${run} b,K1`])), ["subject_line", "SourceRecordKey"], true);
    expect(review["importJobState"]).toBe("ReviewRequired");
    jobs["review"] = review["importJobId"] as string;
    await signOut(page);

    // The owner approves in this session and signs out: the next session sees the import paused, bound to another session (Resume here).
    await signIn(page, "owner");
    const owner = await apiAs(page);
    jobs["paused"] = (await approve(owner, await mapAndDryRun(owner, await createWithSource(owner, formId, csv(["subject_line", `C13 paused ${run}`])), ["subject_line"])))["importJobId"] as string;
    await signOut(page);
    for (const key of ["completed", "partial", "failed", "cancelled", "draft", "validated", "review", "paused"]) {
      expect(jobs[key], key).toBeTruthy();
    }
  });

  const job = (key: string) => () => `/app/imports/new?job=${jobs[key]}`;
  // `readyHeading`: the ready text is a step heading whose words the always-rendered step list also holds, so the heading role is required.
  const pages: { name: string; persona: Persona; path: () => string; ready: RegExp; readyHeading?: boolean; pauseStatement?: boolean }[] = [
    { name: "PG-076 start", persona: "clerk", path: () => "/app/imports/new", ready: /1\. Choose the target form and the file/, pauseStatement: true },
    { name: "PG-076 Draft", persona: "clerk", path: job("draft"), ready: /2\. Map the source/ },
    { name: "PG-076 DryRunReady", persona: "clerk", path: job("validated"), ready: /^4\. Review and approve$/, readyHeading: true, pauseStatement: true },
    { name: "PG-076 ReviewRequired", persona: "clerk", path: job("review"), ready: /Possible duplicates/, pauseStatement: true },
    { name: "PG-076 Paused (approved in another session)", persona: "owner", path: job("paused"), ready: /Approved in another session|5\. Importing/, pauseStatement: true },
    { name: "PG-076 PartiallyCompleted", persona: "clerk", path: job("partial"), ready: /The import partially completed/ },
    { name: "PG-076 Completed", persona: "clerk", path: job("completed"), ready: /The import completed/ },
    { name: "PG-076 Failed", persona: "clerk", path: job("failed"), ready: /The import failed/ },
    { name: "PG-076 Cancelled", persona: "clerk", path: job("cancelled"), ready: /The import was cancelled/ },
    { name: "PG-026 import cards (clerk)", persona: "clerk", path: () => "/app/jobs", ready: /CSV import/, pauseStatement: true },
    { name: "PG-026 import card (owner, paused)", persona: "owner", path: () => "/app/jobs", ready: /CSV import/, pauseStatement: true },
  ];

  for (const target of pages) {
    test(`${target.name} has no automated accessibility violations at every width and zoom`, async ({ page }) => {
      test.setTimeout(240_000);
      await signIn(page, target.persona);
      for (const viewport of VIEWPORTS) {
        await page.setViewportSize({ width: viewport.width, height: viewport.height });
        await page.goto(target.path());
        await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
        await expect(target.readyHeading ? page.getByRole("heading", { level: 2, name: target.ready }) : page.getByText(target.ready).first()).toBeVisible();
        if (target.pauseStatement) {
          await expect(page.getByText(PAUSE_STATEMENT).first()).toBeVisible();
        }
        await page.waitForLoadState("networkidle");
        await axeScan(page, `${target.name} @ ${viewport.name}`);
      }
      await signOut(page);
    });
  }

  test("Running: an approved 400-row import advances in this tab; PG-076 and its PG-026 card pass axe while it runs", async ({ page }) => {
    test.setTimeout(300_000);
    await signIn(page, "reader");
    const reader = await apiAs(page);
    const rows = Array.from({ length: 400 }, (_, index) => `C13 running ${run} ${index + 1}`);
    const running = await approve(reader, await mapAndDryRun(reader, await createWithSource(reader, formId, csv(["subject_line", ...rows])), ["subject_line"]));
    const id = running["importJobId"] as string;
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto(`/app/imports/new?job=${id}`);
      await expect(page.getByText(/5\. Importing|Import finished/).first()).toBeVisible();
      await expect(page.getByText(PAUSE_STATEMENT).first().or(page.getByText(/The import completed/))).toBeVisible();
      await axeScan(page, `PG-076 Running @ ${viewport.name}`);
      await page.goto("/app/jobs");
      await expect(page.getByRole("article", { name: /CSV import/ }).first()).toBeVisible();
      await axeScan(page, `PG-026 Running @ ${viewport.name}`);
    }
    await signOut(page);
  });

  test("PG-076 is operable with the keyboard: the approval needs the step-up checkbox", async ({ page }) => {
    await signIn(page, "clerk");
    await page.goto(`/app/imports/new?job=${jobs["validated"]}`);
    const approveButton = page.getByRole("button", { name: "Approve and start the import" });
    await expect(approveButton).toBeDisabled();
    const stepUp = page.getByRole("checkbox", { name: "Confirm with the development-only step-up" });
    await stepUp.focus();
    await page.keyboard.press("Space");
    await expect(stepUp).toBeChecked();
    await expect(approveButton).toBeEnabled();
    await page.keyboard.press("Space");
    await expect(stepUp).not.toBeChecked();
    await signOut(page);
  });

  test("PG-026 refreshes one import card on its own", async ({ page }) => {
    await signIn(page, "clerk");
    await page.goto("/app/jobs");
    const card = page.getByRole("article", { name: /CSV import/ }).filter({ hasText: "Dry run complete" }).first();
    await expect(card).toBeVisible();
    const refresh = card.getByRole("button", { name: /^Refresh CSV import/ });
    await refresh.focus();
    await expect(refresh).toBeFocused();
    const own = page.waitForRequest((request) => request.method() === "GET" && request.url().endsWith(`/api/v1/imports/${jobs["validated"]}`));
    await page.keyboard.press("Enter");
    await own;
    await expect(page.getByRole("heading", { level: 1, name: "My jobs" })).toBeVisible();
    await signOut(page);
  });

  test("cancel returns focus to the card heading on PG-026 and to the step heading on PG-076", async ({ page }) => {
    await signIn(page, "clerk");
    await page.goto("/app/jobs");
    const card = page.getByRole("article", { name: /CSV import/ }).filter({ hasText: "Ready to map" }).first();
    await card.getByRole("button", { name: "Cancel import" }).click();
    const dialog = page.getByRole("dialog", { name: "Cancel this import?" });
    await dialog.getByRole("button", { name: "Cancel import" }).click();
    await expect(dialog).toBeHidden();
    await expect(page.locator(":focus")).toHaveText("CSV import");
    await expect(page.getByText(/You cancelled the import/).first()).toBeVisible();

    await page.goto(`/app/imports/new?job=${jobs["review"]}`);
    await page.getByRole("button", { name: "Cancel import" }).click();
    await page.getByRole("dialog", { name: "Cancel this import?" }).getByRole("button", { name: "Cancel import" }).click();
    await expect(page.getByRole("heading", { level: 2, name: "Import finished" })).toBeFocused();
    await signOut(page);
  });
});

// ---------------------------------------------------------------------------------------------------------------------------------------
// AC-C13-19 `Stale` (WP-0 §18.8; C-221): an approved import whose target form is published again stops Stale at its next step. It has its
// own form, so publishing that form again touches none of the jobs above; it can run alone with --grep "Stale state".

/** The stop text of `IMPORT_FORM_VERSION_CHANGED` (PG-076 outcome and PG-026 card). */
const STALE_COPY = /The form was published again after the import was approved, so it stopped\. Start a new import to run a new dry run against the current version\./;

/** Saves `layoutJson` as the form's draft and publishes it over `expectedCurrentVersionNumber` (the setup's draft/publish calls, any version). */
async function publishLayout(api: Api, formId: string, layoutJson: string, expectedCurrentVersionNumber: number, changeReason: string): Promise<Json> {
  const draft = (await api.get(`/api/v1/form-definitions/${formId}`))["draft"] as Json | null;
  const saved = await api.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson });
  return api.post(`/api/v1/form-definitions/${formId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber, changeReason });
}

/**
 * Keyboard reachability from a freshly loaded page: the first Tab lands on the skip link, Enter moves into main, and Tab alone then reaches
 * every target (each counted once it has had focus). A page that itself moves focus into main on load (a finished import focuses its
 * "Import finished" heading, the PG-076 focus contract) is tabbed from that heading instead.
 */
async function expectReachableWithTab(page: Page, targets: { label: string; locator: Locator }[], limit = 400) {
  for (const target of targets) {
    await expect(target.locator, target.label).toBeVisible();
  }
  const focusedInMain = await page.evaluate(() => {
    const active = document.activeElement;
    return active !== null && active !== document.body && active.closest("main") !== null;
  });
  if (focusedInMain) {
    await expect(page.getByRole("main").locator(":focus")).toHaveCount(1);
  } else {
    await expect(async () => {
      if (await page.evaluate(() => document.activeElement === document.body || document.activeElement === null)) {
        await page.keyboard.press("Tab");
      }
      await expect(page.locator(":focus")).toHaveText(/Skip to main content/, { timeout: 1_000 });
    }).toPass({ timeout: 15_000 });
    await page.keyboard.press("Enter");
  }
  const pending = new Set(targets.map((target) => target.label));
  for (let press = 0; press < limit && pending.size > 0; press++) {
    await page.keyboard.press("Tab");
    for (const target of targets) {
      if (pending.has(target.label) && (await target.locator.evaluate((element) => element === document.activeElement))) {
        pending.delete(target.label);
      }
    }
  }
  expect([...pending], "actions not reachable with Tab").toEqual([]);
}

test.describe("Phase C13 import pages: the Stale state (AC-C13-19)", () => {
  let staleFormId = "";
  let staleJobId = "";
  let staleVersionId = "";
  const staleCard = (page: Page) => page.getByRole("article", { name: /CSV import/ }).filter({ hasText: "The form changed" }).first();

  test("Stale state setup: an approved import whose form is published again stops Stale at its next step", async ({ page, browser }) => {
    test.setTimeout(300_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const clerkId = await userId(designer, /Casey Clerk/);
    const name = `C13 stale ${run}`;
    const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: name, formDefinitionDescription: `synthetic C13 stale ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] });
    staleFormId = (created["summary"] as Json)["formDefinitionId"] as string;
    const subject = (await designer.post(`/api/v1/form-definitions/${staleFormId}/fields`, { fieldKey: "subject_line", fieldDisplayName: "Subject", fieldDescription: "", fieldDataType: "String", options: null, groupDefinitionId: null }))["fieldDefinitionId"] as string;
    const layout = (sectionTitle: string, label: string) =>
      JSON.stringify({
        layoutSchemaVersion: 2,
        title: name,
        sections: [{ sectionKey: "main", title: sectionTitle, gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: subject, control: "text", label, required: true, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} }] }],
      });
    await publishLayout(designer, staleFormId, layout("Main", "Subject"), 0, "C13 stale e2e v1");
    await signOut(page);

    await signIn(page, "security");
    const security = await apiAs(page);
    await expect(async () => {
      await security.put(`/api/v1/form-definitions/${staleFormId}/record-importers`, { grantUserIds: [clerkId], revokeUserIds: [], useDevelopmentStepUp: true });
    }).toPass({ timeout: 60_000 });
    await signOut(page);

    // The clerk approves in this session (which then holds the approval) and stays signed in; nothing in this tab advances the import
    // (the tab's runner tracks only the jobs it found at sign-in and the ones PG-076 or PG-026 show).
    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    const approved = await approve(clerk, await mapAndDryRun(clerk, await createWithSource(clerk, staleFormId, csv(["subject_line", `C13 stale ${run}`])), ["subject_line"]));
    expect(approved["importJobState"]).toBe("Approved");
    staleJobId = approved["importJobId"] as string;
    staleVersionId = approved["targetFormVersionId"] as string;
    expect(staleVersionId).toBeTruthy();

    // Meanwhile the designer publishes the form again (v2) from another browser (as Stage B's RepublishAccusedAsync does).
    const designerContext = await browser.newContext();
    const designerPage = await designerContext.newPage();
    await signIn(designerPage, "designer");
    await publishLayout(await apiAs(designerPage), staleFormId, layout("Main (v2)", "Subject line"), 1, "C13 stale e2e v2: published again after the approval");
    await signOut(designerPage);
    await designerContext.close();

    // The next step from the approving session is refused with IMPORT_FORM_VERSION_CHANGED (a paced or unavailable step is retried) and
    // the import is Stale: nothing was imported.
    await expect(async () => {
      const step = await clerk.raw.post(`/api/v1/imports/${staleJobId}/advance`, {});
      expect(step.status(), await step.text()).toBe(409);
      expect(((await step.json()) as Json)["title"]).toBe("IMPORT_FORM_VERSION_CHANGED");
    }).toPass({ timeout: 60_000, intervals: [500, 1_000, 2_000] });
    const stale = await clerk.get(`/api/v1/imports/${staleJobId}`);
    expect(stale["importJobState"]).toBe("Stale");
    expect([stale["stateReasonCode"], stale["lastErrorCode"]]).toContain("IMPORT_FORM_VERSION_CHANGED");
    expect(Number(stale["committedItemCount"])).toBe(0);
    await signOut(page);
  });

  test("PG-076 in the Stale state has no automated accessibility violations at every width and zoom", async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, "clerk");
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto(`/app/imports/new?job=${staleJobId}`);
      await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
      await expect(page.getByRole("heading", { level: 2, name: "Import finished" })).toBeVisible();
      await expect(page.getByText("The form changed").first()).toBeVisible();
      await expect(page.getByText(STALE_COPY).first()).toBeVisible();
      await expect(page.getByRole("main").getByRole("link", { name: "Start another import" })).toBeVisible();
      await page.waitForLoadState("networkidle");
      await axeScan(page, `PG-076 Stale @ ${viewport.name}`);
    }
    await signOut(page);
  });

  test("PG-026 with a Stale import card has no automated accessibility violations at every width and zoom", async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, "clerk");
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto("/app/jobs");
      await expect(page.getByRole("heading", { level: 1, name: "My jobs" })).toBeVisible();
      const card = staleCard(page);
      await expect(card).toBeVisible();
      await expect(card.getByText("Form changed", { exact: true })).toBeVisible();
      await expect(card.getByText(STALE_COPY)).toBeVisible();
      await page.waitForLoadState("networkidle");
      await axeScan(page, `PG-026 Stale @ ${viewport.name}`);
    }
    await signOut(page);
  });

  test("Stale PG-076: every action is reachable with Tab and Start another import begins a new dry run, by keyboard", async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, "clerk");
    await page.goto(`/app/imports/new?job=${staleJobId}`);
    await expect(page.getByText(STALE_COPY).first()).toBeVisible();
    const main = page.getByRole("main");
    const startAnother = main.getByRole("link", { name: "Start another import" });
    const reports = main.getByRole("link", { name: /^Download the / });
    await expectReachableWithTab(page, [
      { label: "Start another import", locator: startAnother },
      { label: "My Records", locator: main.getByRole("link", { name: "My Records" }) },
      ...Array.from({ length: await reports.count() }, (_, index) => ({ label: `report link ${index + 1}`, locator: reports.nth(index) })),
    ]);

    // Enter on the focused action opens a new import (step 1), not the stopped one.
    await startAnother.focus();
    await expect(startAnother).toBeFocused();
    await page.keyboard.press("Enter");
    await expect(page).toHaveURL(/\/app\/imports\/new$/);
    await expect(page.getByText(/1\. Choose the target form and the file/).first()).toBeVisible();
    await expect(page.getByRole("combobox", { name: "Target form" })).toBeVisible();

    // The new dry run runs against the current (republished) version and is ready for approval; PG-076 shows the review step. The new
    // import is cancelled afterwards so it does not hold an open-job slot.
    const clerk = await apiAs(page);
    const fresh = await mapAndDryRun(clerk, await createWithSource(clerk, staleFormId, csv(["subject_line", `C13 stale ${run} again`])), ["subject_line"]);
    expect(fresh["importJobState"]).toBe("Validated");
    expect(fresh["targetFormVersionId"]).toBeTruthy();
    expect(fresh["targetFormVersionId"]).not.toBe(staleVersionId);
    await page.goto(`/app/imports/new?job=${String(fresh["importJobId"])}`);
    await expect(page.getByRole("heading", { level: 2, name: /^4\. Review and approve$/ })).toBeVisible();
    await clerk.post(`/api/v1/imports/${String(fresh["importJobId"])}/cancel`, {});
    await signOut(page);
  });

  test("Stale PG-026: the card's actions are reachable with Tab, Refresh re-reads only its import and New import opens step 1, by keyboard", async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, "clerk");
    await page.goto("/app/jobs");
    const card = staleCard(page);
    await expect(card.getByText(STALE_COPY)).toBeVisible();
    const refresh = card.getByRole("button", { name: /^Refresh CSV import/ });
    const newImport = page.getByRole("main").getByRole("link", { name: "New import" });
    const reports = card.getByRole("link", { name: /^Download the / });
    await expectReachableWithTab(page, [
      { label: "New import", locator: newImport },
      { label: "Refresh (Stale card)", locator: refresh },
      ...Array.from({ length: await reports.count() }, (_, index) => ({ label: `card report link ${index + 1}`, locator: reports.nth(index) })),
    ]);

    await refresh.focus();
    await expect(refresh).toBeFocused();
    const own = page.waitForRequest((request) => request.method() === "GET" && request.url().endsWith(`/api/v1/imports/${staleJobId}`));
    await page.keyboard.press("Enter");
    await own;
    await expect(card.getByText(STALE_COPY)).toBeVisible();

    await newImport.focus();
    await expect(newImport).toBeFocused();
    await page.keyboard.press("Enter");
    await expect(page).toHaveURL(/\/app\/imports\/new$/);
    await expect(page.getByText(/1\. Choose the target form and the file/).first()).toBeVisible();
    await signOut(page);
  });
});
