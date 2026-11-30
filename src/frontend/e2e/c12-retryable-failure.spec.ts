import AxeBuilder from "@axe-core/playwright";
import { expect, test, type APIResponse, type Locator, type Page } from "@playwright/test";
import { execFileSync } from "node:child_process";
import { VERIFIED_ORIGIN_VARIABLE } from "./isolation";
import { signIn, signOut } from "./support";

/**
 * Phase C12 R4 retryable Failed card (owner decision 2026-11-30, C-223; PHASE_C12_WP0_EXPORT_CENTER_PROPOSAL.md §20.3). PREPARED, the
 * verification run is pending. Test-only: no product code or configuration changes, the production defaults apply unchanged.
 *
 * A retryable `Failed` export is reached through the application's own behaviour under a controlled infrastructure outage, never through a
 * database write: an authorized whole-form export of 26 records commits its first part (the server's step bound is 25 records), then the
 * isolated stack's blob storage (Azurite) is stopped. Every further step the person's session requests fails retryably with
 * `503 STORAGE_UNAVAILABLE`; the fifth consecutive transient failure (`Exports:MaximumConsecutiveFailures`, default 5, not overridden in
 * compose.security-test.yaml) makes the job `Failed` with the retryable code STORAGE_UNAVAILABLE (WP-0 §3.6). Storage is restored in a
 * `finally` block and again in `afterEach`, so a failing or timed-out test never leaves the stack without storage. The outage steps are the
 * runner's own `POST /exports/{id}/advance` requests made from the person's session without a backoff, because the server counts each
 * transient step and has no backoff of its own; the browser runner would wait 10 + 20 + 40 + 80 s between them (WP-0 §3.6) for the same
 * result. Everything after setup runs in one session, because the export's Authority authorization is bound to the submitting session and
 * Retry continues that authorization. Stopping and starting Azurite is the Stage B mechanism (C12ExportFailureRecoveryTests, DocMo1MissingObjectStageBTests); its blobs
 * live in the container's writable layer, so they survive the stop.
 *
 * PG-026 then shows the Failed card with its retryable status text and a Retry control. Checked: axe (WCAG 2.0/2.1/2.2 A and AA) at 320,
 * 768 and 1440 px and at 640 and 320 px for a 1280 px window zoomed to 200% and 400%, with no horizontal scrolling; Retry reachable with
 * Tab from the card's own Refresh control at every size; Retry operated with Enter; focus on the card heading after a successful retry (the
 * ExportJobCard contract: the retry mutation focuses the heading); the job continuing from its last committed part (Failed → Generating
 * with the records already processed kept) and this tab's runner completing it to Ready.
 *
 * Safety: the storage container is acted on only after the isolation global setup verified this run's origin and only when its compose
 * labels name the isolated `enterpriseforms-sectest` stack's `azurite` service (E2E_AZURITE_CONTAINER overrides the container name).
 */
const run = Date.now().toString(36);

const VIEWPORTS = [
  { name: "320-mobile", width: 320, height: 900 },
  { name: "768-tablet", width: 768, height: 1000 },
  { name: "1440-desktop", width: 1440, height: 900 },
  { name: "1280-zoom200", width: 640, height: 900 },
  { name: "1280-zoom400", width: 320, height: 450 },
];

const RECORD_COUNT = 26;
const MAXIMUM_CONSECUTIVE_FAILURES = 5;
const OPEN_STATES = ["Admitted", "Generating", "Publishing"];
const RETRYABLE_TEXT = "Encrypted storage was unavailable. You can retry the export.";

type Json = Record<string, unknown>;

async function ok(response: APIResponse): Promise<Json> {
  expect(response.ok(), `${response.url()} → ${response.status()}: ${await response.text()}`).toBe(true);
  return response.status() === 204 ? {} : ((await response.json()) as Json);
}

async function apiAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = (key?: string) => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": key ?? `e2e-c12-r4-${run}-${Math.random().toString(36).slice(2)}` });
  return {
    get: async (path: string) => ok(await page.request.get(path)),
    post: async (path: string, data: unknown, key?: string) => ok(await page.request.post(path, { data, headers: headers(key) })),
    put: async (path: string, data: unknown) => ok(await page.request.put(path, { data, headers: headers() })),
    /** A call of the person's own session that may legitimately be refused (the caller inspects the status). */
    raw: (path: string, data: unknown, extra: Record<string, string> = {}) => page.request.post(path, { data, headers: { ...headers(), ...extra } }),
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

// ---- Controlled storage outage (isolated stack only) ----

const STORAGE_CONTAINER = process.env["E2E_AZURITE_CONTAINER"] ?? "enterpriseforms-sectest-azurite-1";
const ISOLATED_PROJECT = "enterpriseforms-sectest";

function docker(args: string[], timeoutMs = 120_000): string {
  return execFileSync("docker", args, { stdio: ["ignore", "pipe", "pipe"], timeout: timeoutMs }).toString().trim();
}

/** Refuses unless the isolation global setup verified this run and the container is the isolated stack's own Azurite. */
function assertIsolatedStorage(): void {
  expect(process.env[VERIFIED_ORIGIN_VARIABLE], "the isolation global setup verified this run's origin").toBeTruthy();
  const labels = docker(["inspect", "--format", '{{index .Config.Labels "com.docker.compose.project"}}|{{index .Config.Labels "com.docker.compose.service"}}', STORAGE_CONTAINER]);
  expect(labels, `${STORAGE_CONTAINER} must be the ${ISOLATED_PROJECT} stack's azurite service`).toBe(`${ISOLATED_PROJECT}|azurite`);
}

function storageRunning(): boolean {
  return docker(["inspect", "--format", "{{.State.Running}}", STORAGE_CONTAINER]) === "true";
}

/** Azurite's blob endpoint accepts connections inside its own container (the image runs on Node.js). */
function storageListening(): boolean {
  try {
    docker(["exec", STORAGE_CONTAINER, "node", "-e", "require('net').connect(10000,'127.0.0.1').on('connect',()=>process.exit(0)).on('error',()=>process.exit(1))"], 15_000);
    return true;
  } catch {
    return false;
  }
}

let storageStopped = false;

function stopStorage(): void {
  assertIsolatedStorage();
  storageStopped = true;
  docker(["stop", "--time", "10", STORAGE_CONTAINER]);
  expect(storageRunning(), "storage stopped").toBe(false);
}

/** Idempotent: starts the container if it is not running and waits until its blob endpoint listens. */
async function restoreStorage(): Promise<void> {
  if (!storageRunning()) {
    docker(["start", STORAGE_CONTAINER]);
  }
  await expect.poll(() => storageListening(), { message: "storage listens again", timeout: 90_000, intervals: [500, 1_000, 2_000] }).toBe(true);
  storageStopped = false;
}

// ---- Export helpers ----

async function jobOf(api: Api, exportJobId: string): Promise<Json> {
  return api.get(`/api/v1/exports/${exportJobId}`);
}

/** Cancels every open export of the signed-in person (headroom under the limit of 3; a reused stack may hold open exports of earlier runs). */
async function cancelOpenExports(page: Page, api: Api) {
  const mine = (await api.get("/api/v1/me/export-jobs"))["items"] as Json[];
  for (const job of mine.filter((candidate) => OPEN_STATES.includes(candidate["exportJobState"] as string))) {
    const id = job["exportJobId"] as string;
    const current = await page.request.get(`/api/v1/exports/${id}`);
    const etag = current.headers()["etag"] ?? `"${id}:${String((await current.json())["jobRevision"])}"`;
    const cancelled = await api.raw(`/api/v1/exports/${id}/cancel`, {}, { "If-Match": etag });
    expect([200, 409], `cancel leftover export ${id}: ${await cancelled.text()}`).toContain(cancelled.status());
  }
}

/** The newest export card on PG-026 that failed and offers Retry (the list is newest first; this run's export is the newest). */
function retryableFailedCard(page: Page): Locator {
  return page
    .getByRole("list", { name: "Your exports, newest first" })
    .getByRole("article")
    .filter({ hasText: "The export failed" })
    .filter({ has: page.getByRole("button", { name: "Retry", exact: true }) })
    .first();
}

test.describe.configure({ mode: "serial" });

test.describe("Phase C12 R4: retryable Failed export card through a controlled storage outage", () => {
  let formId = "";
  let exportJobId = "";
  let processedBeforeOutage = 0;

  test.afterEach(async () => {
    // Whatever happened in the test (failure or timeout), the shared isolated stack keeps its storage for later specs.
    if (storageStopped) {
      await restoreStorage();
    }
  });

  test("setup: a published form with 26 of the clerk's records and export permission for the clerk", async ({ page }) => {
    test.setTimeout(300_000);
    await signIn(page, "designer");
    const designer = await apiAs(page);
    const clerkId = await userId(designer, /Casey Clerk/);
    const name = `C12 R4 retry ${run}`;
    const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: name, formDefinitionDescription: `synthetic C12 R4 ${run}`, formUserUserIds: [clerkId], formUserTeamIds: [] });
    formId = (created["summary"] as Json)["formDefinitionId"] as string;
    const subject = (await designer.post(`/api/v1/form-definitions/${formId}/fields`, { fieldKey: "subject_line", fieldDisplayName: "Subject", fieldDescription: "", fieldDataType: "String", options: null, groupDefinitionId: null }))["fieldDefinitionId"] as string;
    const detail = await designer.get(`/api/v1/form-definitions/${formId}`);
    const draft = detail["draft"] as Json | null;
    const sections = [{ sectionKey: "main", title: "Main", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: subject, control: "text", label: "Subject", required: false, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} }] }];
    const saved = await designer.put(`/api/v1/form-definitions/${formId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify({ layoutSchemaVersion: 2, title: name, sections }) });
    await designer.post(`/api/v1/form-definitions/${formId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: "C12 R4 retryable failure e2e" });
    await signOut(page);

    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    let last = "";
    for (let index = 1; index <= RECORD_COUNT; index++) {
      await expect(async () => {
        const record = await clerk.post(`/api/v1/form-definitions/${formId}/records`, { values: { subject_line: `C12 R4 ${run} ${String(index).padStart(2, "0")}` }, ownerTeamId: null, groups: [] });
        last = record["formRecordId"] as string;
      }).toPass({ timeout: 60_000 });
    }
    // The last record is committed (content revision accepted by the Authority) before the export is submitted.
    await expect(async () => {
      const projection = await clerk.get(`/api/v1/form-records/${last}/projection`);
      expect(Number((projection["record"] as Json)["contentRevision"])).toBeGreaterThanOrEqual(1);
    }).toPass({ timeout: 60_000 });
    await signOut(page);

    await signIn(page, "security");
    const security = await apiAs(page);
    await expect(async () => {
      await security.put(`/api/v1/form-definitions/${formId}/record-exporters`, { grantUserIds: [clerkId], revokeUserIds: [], useDevelopmentStepUp: true });
    }).toPass({ timeout: 60_000 });
    await signOut(page);
  });

  test("a storage outage makes the export Failed with a retryable code; on PG-026 the card shows it, passes axe at every width and zoom, and Retry from the keyboard continues it to Ready", async ({ page }) => {
    test.setTimeout(600_000);
    // One session throughout: the export's Authority authorization is bound to the session that submits it, and Retry continues that
    // authorization, so this tab's runner can complete the job after the retry. The export is submitted after sign-in without reloading the
    // application and PG-026 is opened only once the job is Failed, so the runner (which discovers open exports only when it starts, and
    // PG-026 tracks only open ones) never advances it during the outage: every outage step below is one this test requests.
    await signIn(page, "clerk");
    const clerk = await apiAs(page);
    await cancelOpenExports(page, clerk);

    await expect(async () => {
      // A refused submission is replayed with the same answer for the same key, so a retry after a refusal uses a new key.
      const job = await clerk.post(
        "/api/v1/exports",
        { exportIntent: "AuthorizedProjection", exportFormat: "JsonArchive", scopeKind: "Form", formDefinitionId: formId, formRecordIds: null, documentsIncluded: false, relatedRecordsIncluded: false, selectedFieldDefinitionIds: null, presentationIanaTimeZoneId: "America/Toronto", useDevelopmentStepUp: true },
        `e2e-c12-r4-export-${run}-${Math.random().toString(36).slice(2)}`,
      );
      exportJobId = job["exportJobId"] as string;
    }).toPass({ timeout: 60_000 });
    expect(exportJobId).toMatch(/^[0-9a-f-]{36}$/);

    // One healthy step: Admitted → Generating, the first part committed (at most 25 of the 26 records). It also proves storage works before
    // the outage (the blob containers exist and the API has reached them).
    await expect(async () => {
      const answer = await clerk.raw(`/api/v1/exports/${exportJobId}/advance`, { resumeInThisSession: false, useDevelopmentStepUp: false });
      expect(answer.status(), `healthy step: ${await answer.text()}`).toBe(200);
    }).toPass({ timeout: 90_000, intervals: [3_000] });
    const healthy = await jobOf(clerk, exportJobId);
    expect(healthy["exportJobState"]).toBe("Generating");
    expect(Number(healthy["totalRecordCount"])).toBe(RECORD_COUNT);
    processedBeforeOutage = Number(healthy["processedRecordCount"]);
    expect(processedBeforeOutage).toBeGreaterThan(0);
    expect(processedBeforeOutage).toBeLessThan(RECORD_COUNT);
    expect(Number(healthy["committedPartCount"])).toBeGreaterThanOrEqual(1);

    stopStorage();
    try {
      const codes: string[] = [];
      for (let attempt = 0; attempt < MAXIMUM_CONSECUTIVE_FAILURES + 3; attempt++) {
        const job = await jobOf(clerk, exportJobId);
        if (job["exportJobState"] === "Failed") {
          break;
        }
        expect(job["exportJobState"], "the job stays open while it fails retryably").toBe("Generating");
        const answer = await clerk.raw(`/api/v1/exports/${exportJobId}/advance`, { resumeInThisSession: false, useDevelopmentStepUp: false });
        const body = await answer.text();
        expect(answer.status(), `step ${attempt + 1} during the outage: ${body}`).toBe(503);
        codes.push(String((JSON.parse(body) as Json)["title"]));
      }
      // Four classified storage outages, then the fifth makes the job Failed (the answer says so; the job keeps the retryable cause).
      expect(codes).toEqual([...Array<string>(MAXIMUM_CONSECUTIVE_FAILURES - 1).fill("STORAGE_UNAVAILABLE"), "EXPORT_NOT_RETRYABLE"]);
      const failed = await jobOf(clerk, exportJobId);
      expect(failed["exportJobState"]).toBe("Failed");
      expect(failed["lastErrorCode"]).toBe("STORAGE_UNAVAILABLE");
      expect(failed["retryable"]).toBe(true);
      // Fail closed: nothing was processed or committed while storage was unavailable.
      expect(Number(failed["processedRecordCount"])).toBe(processedBeforeOutage);
      expect(Number(failed["committedPartCount"])).toBe(Number(healthy["committedPartCount"]));
    } finally {
      await restoreStorage();
    }

    // PG-026 at every width and zoom: Failed, the retryable status text, Retry, reachable with Tab, no axe violation.
    for (const viewport of VIEWPORTS) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto("/app/jobs");
      await expect(page.getByRole("heading", { level: 1, name: "My jobs" })).toBeVisible();
      const card = retryableFailedCard(page);
      await expect(card.getByText("Failed", { exact: true })).toBeVisible();
      await expect(card.getByText(RETRYABLE_TEXT)).toBeVisible();
      await expect(card.getByRole("status").filter({ hasText: /^JSON archive export: Failed$/ })).toHaveCount(1);
      const retry = card.getByRole("button", { name: "Retry", exact: true });
      await expect(retry).toBeVisible();
      // Reachable with the keyboard: Tab from the card's own Refresh control reaches Retry (nothing else of the card lies between them).
      await card.getByRole("button", { name: /^Refresh JSON archive export/ }).focus();
      for (let presses = 0; presses < 6 && !(await retry.evaluate((element) => element === document.activeElement)); presses++) {
        await page.keyboard.press("Tab");
      }
      await expect(retry, `${viewport.name}: Retry reachable with Tab`).toBeFocused();
      await page.waitForLoadState("networkidle");
      await axeScan(page, `PG-026 retryable Failed card @ ${viewport.name}`);
    }

    // Retry from the keyboard at the desktop size. The card node is marked so it can be followed after its state changes.
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto("/app/jobs");
    await retryableFailedCard(page).evaluate((element) => element.setAttribute("data-e2e-retry-target", "true"));
    const card = page.locator('article[data-e2e-retry-target="true"]');
    const retry = card.getByRole("button", { name: "Retry", exact: true });
    await card.getByRole("button", { name: /^Refresh JSON archive export/ }).focus();
    for (let presses = 0; presses < 6 && !(await retry.evaluate((element) => element === document.activeElement)); presses++) {
      await page.keyboard.press("Tab");
    }
    await expect(retry).toBeFocused();
    const retried = page.waitForResponse((response) => response.request().method() === "POST" && response.url().includes(`/api/v1/exports/${exportJobId}/retry`));
    await page.keyboard.press("Enter");
    const response = await retried;
    expect(response.status(), `retry: ${await response.text()}`).toBe(200);
    const continued = (await response.json()) as Json;
    // Continues from the last committed part: Failed → Generating with the records already processed kept.
    expect(continued["exportJobState"]).toBe("Generating");
    expect(Number(continued["processedRecordCount"])).toBe(processedBeforeOutage);

    // Focus management (ExportJobCard contract): the Retry control is gone, so focus moves to the card heading.
    await expect(card.getByRole("button", { name: "Retry", exact: true })).toHaveCount(0);
    await expect
      .poll(() =>
        page.evaluate(() => {
          const active = document.activeElement;
          return active?.getAttribute("tabindex") === "-1" && active.closest("h2") !== null && active.closest('article[data-e2e-retry-target="true"]') !== null;
        }),
      )
      .toBe(true);
    await expect(card.getByText("The export failed")).toHaveCount(0);

    // This tab's runner continues the job (Retry tracks it; the job is bound to this session): it reaches Ready without further action.
    const ready = card.getByText("Ready to download", { exact: true });
    await expect(ready).toBeVisible({ timeout: 180_000 });
    await expect(card.getByRole("button", { name: "Download" })).toBeVisible();

    const done = await jobOf(clerk, exportJobId);
    expect(done["exportJobState"]).toBe("Ready");
    expect(Number(done["processedRecordCount"])).toBe(RECORD_COUNT);
    expect(Number(done["committedPartCount"])).toBeGreaterThanOrEqual(2);
    await page.waitForLoadState("networkidle");
    await axeScan(page, "PG-026 card after retry (Ready) @ 1440-desktop");
    await signOut(page);
  });
});
