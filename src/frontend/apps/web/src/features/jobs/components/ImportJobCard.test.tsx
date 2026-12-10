import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C13 PG-026 import cards (WP-0 §3.2, §3.6, §3.12; AC-C13-19): one card per state (ReviewRequired, Processing, Paused, resume
 * required, Completed, PartiallyCompleted, Failed, Cancelled), the statement that processing pauses when every tab is closed, counts from
 * Authority evidence, Pause in this tab, Resume here with step-up, report links, independent refresh of one card, and focus returning to the
 * card heading after cancel.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const JOB = "0199a2b3-c4d5-7e6f-8123-456789abc001";

function importJob(state: string, revision: number, overrides: Partial<ImportJobResponse> = {}): ImportJobResponse {
  return {
    importJobId: JOB,
    organizationId: ORG,
    targetFormDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abcf00",
    targetFormVersionId: "0199a2b3-c4d5-7e6f-8123-456789abcf01",
    sourceFormat: "Csv",
    importJobState: state,
    importJobRevision: revision,
    eTag: `"${JOB}:${revision}"`,
    sourceBytes: 2048,
    receivedChunkNumbers: [1],
    itemCount: 4,
    validItemCount: 4,
    errorItemCount: 0,
    excludedItemCount: 0,
    documentEntryCount: 0,
    committedItemCount: 1,
    registeredOnlyItemCount: 1,
    notStartedItemCount: 2,
    rejectedDocumentCount: 0,
    sourceWithheldDocumentCount: 0,
    partialSource: false,
    committedDocumentVersionCount: 0,
    ownerSubjectKind: "User",
    ownerTeamId: null,
    duplicateDetectionEnabled: false,
    mappingConfigured: true,
    lastErrorCode: null,
    stateReasonCode: null,
    retryable: false,
    createdOn: "2026-11-29T10:00:00Z",
    dryRunCompletedOn: "2026-11-29T10:01:00Z",
    approvedOn: ["Approved", "Processing", "Paused", "Completed", "PartiallyCompleted", "Failed", "Cancelled"].includes(state) ? "2026-11-29T10:02:00Z" : null,
    expiresOn: "2026-11-30T10:02:00Z",
    terminalOn: null,
    processingPausesWhenTabsClosed: true,
    availableReports: ["DryRun"],
    collisionGroups: [],
    rowIssues: [],
    outcomesProvisional: false,
    outcomesCorrectionStopped: false,
    ...overrides,
  };
}

const api = { imports: { get: vi.fn(), cancel: vi.fn(), rebind: vi.fn() } };
const runner = { observe: vi.fn(), track: vi.fn(), resumeHere: vi.fn(), pauseHere: vi.fn(), continueHere: vi.fn() };
let entry: { phase: string; job: ImportJobResponse | null; consecutiveFailures: number; nextAttemptAt: number | null; lastErrorCode: string | null; transfer: null } | undefined;

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG }, hasCapability: () => true }),
}));

vi.mock("../../imports", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../../imports")>()),
  useImportRunner: () => runner,
  useImportRunnerEntry: () => entry,
}));

vi.mock("@tanstack/react-router", () => ({ Link: ({ children, to, search }: { children: ReactNode; to: string; search?: Record<string, string> }) => <a href={`${to}${search?.["job"] ? `?job=${search["job"]}` : ""}`}>{children}</a> }));

const { ImportJobCard } = await import("./ImportJobCard");

const PAUSE = /pauses when every tab is closed and resumes from the last committed record/;

function renderCard(initial: ImportJobResponse) {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
      <ImportJobCard initial={initial} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  entry = undefined;
  api.imports.get.mockImplementation(async () => ({ result: importJob("Processing", 1) }));
});

describe("PG-026 import card", () => {
  it("ReviewRequired: the pause statement, the dry-run counts and a link back to the Import Center for this job", () => {
    renderCard(importJob("ReviewRequired", 3, { collisionGroups: [{ collisionGroup: 1, collisionKind: "WithinSource", rowNumbers: [2, 3], choice: null }] }));
    const card = screen.getByRole("article", { name: /CSV import, created/ });
    expect(within(card).getByText("Review required")).toBeInTheDocument();
    expect(within(card).getByText(PAUSE)).toBeInTheDocument();
    expect(within(card).getByText(/Possible duplicates need your choice/)).toBeInTheDocument();
    expect(within(card).getByRole("link", { name: "Continue in the Import Centre" })).toHaveAttribute("href", `/app/imports/new?job=${JOB}`);
    expect(within(card).getByRole("link", { name: /dry-run report/ })).toHaveAttribute("href", `/api/v1/imports/${JOB}/reports/DryRun`);
  });

  it("Processing in this tab: progress from Authority evidence and Pause", async () => {
    entry = { phase: "advancing", job: null, consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
    renderCard(importJob("Processing", 5));
    expect(screen.getByRole("progressbar", { name: "Records imported" })).toHaveAttribute("aria-valuenow", "25");
    expect(screen.getByText("Registered, content not committed")).toBeInTheDocument();
    expect(screen.getByText(PAUSE)).toBeInTheDocument();
    expect(screen.queryByText("Paused — open EnterpriseForms to continue")).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "Pause" }));
    expect(runner.pauseHere).toHaveBeenCalledWith(JOB);
  });

  it("Paused with nothing advancing it in this browser: the paused notice; paused in this tab offers Continue here", async () => {
    const { unmount } = renderCard(importJob("Paused", 6, { lastErrorCode: "AUTHORITY_UNAVAILABLE" }));
    expect(screen.getByText("Paused — open EnterpriseForms to continue")).toBeInTheDocument();
    unmount();
    entry = { phase: "paused-here", job: null, consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
    renderCard(importJob("Processing", 6));
    expect(screen.getByText("Paused in this tab")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Continue here" }));
    expect(runner.continueHere).toHaveBeenCalledWith(JOB);
  });

  it("approved in another session: Resume here needs the step-up and rebinds through the runner", async () => {
    entry = { phase: "resume-required", job: null, consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: "IMPORT_RESUME_REQUIRED", transfer: null };
    runner.resumeHere.mockResolvedValue(importJob("Processing", 9));
    renderCard(importJob("Paused", 8));
    await userEvent.click(screen.getByRole("button", { name: "Resume here" }));
    const dialog = await screen.findByRole("dialog", { name: "Resume this import here?" });
    const confirm = within(dialog).getByRole("button", { name: "Resume here" });
    expect(confirm).toBeDisabled();
    await userEvent.click(within(dialog).getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(confirm);
    await waitFor(() => expect(runner.resumeHere).toHaveBeenCalledWith(JOB, true));
  });

  it("terminal states: Completed, PartiallyCompleted, Failed (expired) and Cancelled show their outcome and no pause statement", () => {
    const cases: [ImportJobResponse, RegExp][] = [
      [importJob("Completed", 20, { committedItemCount: 4, notStartedItemCount: 0, registeredOnlyItemCount: 0, availableReports: ["DryRun", "Execution"] }), /The import completed/],
      [importJob("PartiallyCompleted", 21, { rejectedDocumentCount: 1 }), /The import partially completed/],
      [importJob("Failed", 22, { stateReasonCode: "IMPORT_EXPIRED", lastErrorCode: "IMPORT_EXPIRED" }), /The approval expired before the import finished/],
      [importJob("Cancelled", 23), /You cancelled the import/],
    ];
    for (const [job, text] of cases) {
      const { unmount } = renderCard(job);
      expect(screen.getByText(text)).toBeInTheDocument();
      expect(screen.queryByText(PAUSE)).toBeNull();
      expect(screen.queryByRole("button", { name: "Cancel import" })).toBeNull();
      unmount();
    }
    renderCard(cases[0]![0]);
    expect(screen.getByRole("link", { name: /import report/ })).toHaveAttribute("href", `/api/v1/imports/${JOB}/reports/Execution`);
  });

  it("an import that ended without the authorization service's evidence says its counts are provisional (WP-0 §3.14)", () => {
    const { unmount } = renderCard(importJob("Failed", 24, { lastErrorCode: "AUTHORITY_UNAVAILABLE", stateReasonCode: "AUTHORITY_UNAVAILABLE", terminalOn: "2026-11-29T11:00:00Z", outcomesProvisional: true, committedItemCount: 0 }));
    expect(screen.getByText("Counts not confirmed yet")).toBeInTheDocument();
    expect(screen.getByText(/these counts and the report are provisional/)).toBeInTheDocument();
    unmount();
    const stopped = renderCard(importJob("Failed", 26, { lastErrorCode: "IMPORT_AUTHORIZATION_REPOINTED", terminalOn: "2026-11-29T11:00:00Z", outcomesProvisional: true, outcomesCorrectionStopped: true }));
    expect(screen.getByText(/will not be corrected automatically/)).toBeInTheDocument();
    expect(screen.queryByText(/corrected automatically from the authorization service/)).toBeNull();
    stopped.unmount();
    renderCard(importJob("Failed", 25, { lastErrorCode: "AUTHORITY_UNAVAILABLE", terminalOn: "2026-11-29T11:00:00Z", outcomesProvisional: false }));
    expect(screen.queryByText("Counts not confirmed yet")).toBeNull();
  });

  it("refreshes only its own import", async () => {
    renderCard(importJob("Validated", 4));
    api.imports.get.mockClear();
    await userEvent.click(screen.getByRole("button", { name: /^Refresh CSV import created/ }));
    await waitFor(() => expect(api.imports.get).toHaveBeenCalledTimes(1));
    expect(api.imports.get.mock.calls[0]![0]).toBe(JOB);
  });

  it("cancel: the dialog confirms, the card records the result and focus returns to the card heading", async () => {
    api.imports.get.mockImplementation(async () => ({ result: importJob("Validated", 4) }));
    api.imports.cancel.mockResolvedValue({ result: importJob("Cancelled", 10) });
    renderCard(importJob("Validated", 4));
    await userEvent.click(screen.getByRole("button", { name: "Cancel import" }));
    const dialog = await screen.findByRole("dialog", { name: "Cancel this import?" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel import" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(api.imports.cancel).toHaveBeenCalledWith(JOB);
    expect(runner.observe).toHaveBeenCalledWith(expect.objectContaining({ importJobState: "Cancelled" }));
    await waitFor(() => expect(screen.getByText("CSV import", { selector: "span" })).toHaveFocus());
    expect(screen.getByText(/You cancelled the import/)).toBeInTheDocument();
  });
});

describe("PG-026 import card (second AI review f1, f2, f3)", () => {
  it("Pause and Continue here move the focus to the card heading instead of dropping it", async () => {
    entry = { phase: "advancing", job: null, consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
    const { unmount } = renderCard(importJob("Processing", 5));
    await userEvent.click(screen.getByRole("button", { name: "Pause" }));
    expect(runner.pauseHere).toHaveBeenCalledWith(JOB);
    expect(screen.getByText("CSV import")).toHaveFocus();
    unmount();
    entry = { phase: "paused-here", job: null, consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
    renderCard(importJob("Processing", 5));
    await userEvent.click(screen.getByRole("button", { name: "Continue here" }));
    expect(runner.continueHere).toHaveBeenCalledWith(JOB);
    expect(screen.getByText("CSV import")).toHaveFocus();
  });

  it("a refused cancel (409, the import moved on) reads the card's import again, as its sentence says", async () => {
    api.imports.cancel.mockRejectedValue(new OperationError({ type: "failed", operationId: "op", status: 409, errorCode: "IMPORT_STATE_INVALID", retryable: false }));
    renderCard(importJob("Validated", 3));
    const before = api.imports.get.mock.calls.length;
    await userEvent.click(screen.getByRole("button", { name: "Cancel import" }));
    const dialog = await screen.findByRole("dialog", { name: "Cancel this import?" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel import" }));
    expect(await within(dialog).findByText(/It has been refreshed/)).toBeInTheDocument();
    await waitFor(() => expect(api.imports.get.mock.calls.length).toBeGreaterThan(before));
  });

  it("an import whose source format is not known yet is titled Import, not Import import", () => {
    renderCard(importJob("Created", 1, { sourceFormat: null, mappingConfigured: false, dryRunCompletedOn: null }));
    expect(screen.getByRole("article", { name: /^Import, created/ })).toBeInTheDocument();
    expect(screen.queryByText(/Import import/)).toBeNull();
  });
});
