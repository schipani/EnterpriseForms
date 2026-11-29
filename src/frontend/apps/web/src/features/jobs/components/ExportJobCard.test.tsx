import type { ExportJobResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C12 PG-026 export cards (WP-0 §3.5, §3.6, §3.8.1, §3.9; AC-C12-13): state text, the paused notice and Resume here, cancel and
 * retry sending the ETag revision, and a download that is authorized with step-up and then left to the browser (a navigation to the
 * content URL; no script reads the file).
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const JOB = "0199a2b3-c4d5-7e6f-8123-456789abc001";

function job(state: string, revision: number, overrides: Partial<ExportJobResponse> = {}): ExportJobResponse {
  return {
    exportJobId: JOB,
    organizationId: ORG,
    exportIntent: "AuthorizedProjection",
    exportFormat: "JsonArchive",
    scopeKind: "RecordList",
    formDefinitionId: null,
    documentsIncluded: true,
    relatedRecordsIncluded: false,
    presentationIanaTimeZoneId: "America/Toronto",
    exportJobState: state,
    jobRevision: revision,
    totalRecordCount: 4,
    processedRecordCount: 1,
    publishedRecordCount: 0,
    committedPartCount: 1,
    exportedDocumentCount: 2,
    artifactPlaintextBytes: 4096,
    manifestSha256: state === "Ready" ? "ab".repeat(32) : null,
    lastErrorCode: null,
    retryable: false,
    invalidationReasonCode: null,
    createdOn: "2026-11-28T10:00:00Z",
    generationDeadlineOn: "2026-11-29T10:00:00Z",
    scopeExpiresOn: null,
    readyOn: null,
    expiresOn: state === "Ready" ? "2026-11-29T10:00:00Z" : null,
    terminalOn: null,
    lossy: false,
    ...overrides,
  };
}

const api = {
  exports: {
    get: vi.fn(),
    cancel: vi.fn(),
    retry: vi.fn(),
    advance: vi.fn(),
    authorizeDownload: vi.fn(),
    manifestSignature: vi.fn(),
    signingKeys: vi.fn(),
  },
};

const runner = { observe: vi.fn(), track: vi.fn(), resumeHere: vi.fn() };
let entry: { phase: string; job: ExportJobResponse | null; consecutiveFailures: number; nextAttemptAt: number | null } | undefined;

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG }, hasCapability: () => true }),
}));

vi.mock("../../exports", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../../exports")>()),
  useExportRunner: () => runner,
  useExportRunnerEntry: () => entry,
}));

vi.mock("@tanstack/react-router", () => ({ Link: ({ children }: { children: ReactNode }) => <a href="#">{children}</a> }));

const { ExportJobCard } = await import("./ExportJobCard");

function renderCard(initial: ExportJobResponse) {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
      <ExportJobCard initial={initial} />
    </QueryClientProvider>,
  );
}

const failure = (status: number, code: string) => new OperationError({ type: "failed", operationId: "op", status, errorCode: code, retryable: false, problem: { title: code } });

beforeEach(() => {
  vi.clearAllMocks();
  entry = undefined;
  api.exports.get.mockImplementation(async () => ({ result: job("Generating", 1) }));
  api.exports.manifestSignature.mockResolvedValue({ result: { signingKeyName: "export-manifest-seal-v1", signingKeyVersion: 2, statement: {}, statementBase64: "", statementCopyIsAuthoritative: false, algorithm: "ES256", signatureBase64: "" } });
  api.exports.signingKeys.mockResolvedValue({ result: { algorithm: "ES256", domain: "EnterpriseForms/ExportManifestSeal/v1", signingAvailable: true, keys: [{ keyName: "export-manifest-seal-v1", keyVersion: 2, subjectPublicKeyInfoBase64: "", sha256Fingerprint: "cd".repeat(32), notBefore: null, notAfter: null, currentSigningKey: true }] } });
});

afterEach(() => vi.restoreAllMocks());

describe("PG-026 export card", () => {
  it("shows the paused notice when nothing in this browser advances an open export", async () => {
    renderCard(job("Generating", 1));
    expect(screen.getByText("Generating")).toBeInTheDocument();
    expect(screen.getByText("Paused — open EnterpriseForms to continue")).toBeInTheDocument();
    expect(screen.getByRole("progressbar", { name: "Records processed" })).toHaveAttribute("aria-valuenow", "25");
    expect(screen.queryByRole("button", { name: "Resume here" })).toBeNull();
  });

  it("does not say paused while this tab advances it", () => {
    entry = { phase: "advancing", job: null, consecutiveFailures: 0, nextAttemptAt: null };
    renderCard(job("Generating", 1));
    expect(screen.queryByText("Paused — open EnterpriseForms to continue")).toBeNull();
  });

  it("offers Resume here with step-up when the export is bound to another session", async () => {
    entry = { phase: "resume-required", job: null, consecutiveFailures: 0, nextAttemptAt: null };
    runner.resumeHere.mockResolvedValue(job("Generating", 2));
    renderCard(job("Generating", 1));
    await userEvent.click(screen.getByRole("button", { name: "Resume here" }));
    const dialog = await screen.findByRole("dialog");
    const confirm = within(dialog).getByRole("button", { name: "Resume here" });
    expect(confirm).toBeDisabled();
    await userEvent.click(within(dialog).getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(confirm);
    await waitFor(() => expect(runner.resumeHere).toHaveBeenCalledWith(JOB, true));
  });

  it("cancel sends the ETag revision; on a stale ETag it reads the job once and cancels what is there", async () => {
    api.exports.cancel.mockRejectedValueOnce(failure(412, "PRECONDITION_FAILED")).mockResolvedValueOnce({ result: job("Cancelled", 9) });
    // The card's own read on mount returns the revision it shows; the runner then moves the job on to revision 8.
    api.exports.get.mockResolvedValueOnce({ result: job("Generating", 3) }).mockResolvedValue({ result: job("Generating", 8) });
    renderCard(job("Generating", 3));
    await waitFor(() => expect(api.exports.get).toHaveBeenCalledTimes(1));
    await userEvent.click(screen.getByRole("button", { name: "Cancel export" }));
    const dialog = await screen.findByRole("dialog");
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel export" }));
    await waitFor(() => expect(api.exports.cancel).toHaveBeenCalledTimes(2));
    expect(api.exports.cancel.mock.calls[0]).toEqual([JOB, 3]);
    expect(api.exports.cancel.mock.calls[1]).toEqual([JOB, 8]);
    expect(await screen.findByText("The export was cancelled")).toBeInTheDocument();
    expect(runner.observe).toHaveBeenCalledWith(expect.objectContaining({ exportJobState: "Cancelled" }));
  });

  it("retry is offered only for a retryable failure, sends the revision and hands the job back to the runner", async () => {
    api.exports.retry.mockResolvedValue({ result: job("Generating", 6) });
    const { unmount } = renderCard(job("Failed", 5, { lastErrorCode: "INTEGRITY_VERIFICATION_FAILED", retryable: false }));
    expect(screen.getByText(/failed integrity verification/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Retry" })).toBeNull();
    unmount();
    renderCard(job("Failed", 5, { lastErrorCode: "STORAGE_UNAVAILABLE", retryable: true }));
    await userEvent.click(screen.getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(api.exports.retry).toHaveBeenCalledWith(JOB, 5));
    expect(runner.track).toHaveBeenCalledWith(expect.objectContaining({ exportJobState: "Generating" }));
  });

  it("explains FIELD_NOT_EXPORTABLE as a reason to choose fields explicitly", () => {
    renderCard(job("Failed", 5, { lastErrorCode: "FIELD_NOT_EXPORTABLE" }));
    expect(screen.getByText(/choose the fields explicitly/)).toBeInTheDocument();
  });

  it("an invalidated export says why and offers no download, cancel or retry", () => {
    renderCard(job("Invalidated", 7, { invalidationReasonCode: "CONTENT_CHANGED" }));
    expect(screen.getByText("No longer available")).toBeInTheDocument();
    expect(screen.getByText(/changed after it was exported/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Download|Cancel export|Retry/ })).toBeNull();
  });

  it("a Ready export shows the digest, organization and key fingerprint, and downloads by browser navigation after a step-up authorization", async () => {
    const clicks: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (this: HTMLAnchorElement) {
      clicks.push(this.getAttribute("href") ?? "");
    });
    api.exports.authorizeDownload.mockResolvedValue({ result: { downloadAuthorizationId: "auth-1", expiresOn: "2026-11-28T10:05:00Z" } });
    api.exports.get.mockResolvedValue({ result: job("Ready", 12) });
    renderCard(job("Ready", 12));
    expect(screen.getByText("ab".repeat(32))).toBeInTheDocument();
    expect(screen.getByText(ORG)).toBeInTheDocument();
    expect(await screen.findByText("cd".repeat(32))).toBeInTheDocument();
    expect(screen.getByText("How to verify this export")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Download" }));
    const dialog = await screen.findByRole("dialog");
    await userEvent.click(within(dialog).getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(within(dialog).getByRole("button", { name: "Download" }));
    await waitFor(() => expect(clicks).toEqual([`/api/v1/exports/${JOB}/content?downloadAuthorizationId=auth-1`]));
    expect(api.exports.authorizeDownload).toHaveBeenCalledWith(JOB, true);
    expect(await screen.findByText("Your download started")).toBeInTheDocument();
  });

  it("a Ready CSV export links its signature file", async () => {
    api.exports.get.mockResolvedValue({ result: job("Ready", 12, { exportFormat: "Csv", lossy: true }) });
    renderCard(job("Ready", 12, { exportFormat: "Csv", lossy: true }));
    expect(screen.getByRole("link", { name: "Download the signature file (manifest.signature.json)" })).toHaveAttribute("href", `/api/v1/exports/${JOB}/manifest-signature`);
  });
});
