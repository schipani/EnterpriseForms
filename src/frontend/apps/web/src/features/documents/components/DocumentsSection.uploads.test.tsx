import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import type { UploadItem } from "@enterpriseforms/upload-manager";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import axe from "axe-core";

/** Documents section redesign: upload rows (owner refinements 1, 2, 6, 10) and the client-side search and filter. */

Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;
globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;

const uploads = { enqueue: vi.fn(), retry: vi.fn(), pause: vi.fn(), cancel: vi.fn(), dismiss: vi.fn() };
let items: UploadItem[] = [];
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ documents: { remove: vi.fn(), get: vi.fn() } }),
  useRuntime: () => ({ uploads }),
}));
vi.mock("../../jobs", () => ({ useUploadItems: () => items, phaseTone: () => "neutral" }));
const { DocumentCollection } = await import("./DocumentCollection");

async function axeViolations(container: Element) {
  const result = await axe.run(container, { runOnly: { type: "tag", values: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] }, rules: { "color-contrast": { enabled: false }, region: { enabled: false } } });
  return result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(", ")}`);
}

const item = (over: Partial<UploadItem>): UploadItem => ({ clientUploadId: "c1", uploadSessionId: "s1", formRecordId: "rec", fieldDefinitionId: "f1", replacesFileAttachmentId: null, expectedLayoutVersionId: null, fileName: "report.pdf", sizeBytes: 10_000_000, contentType: "application/pdf", phase: "Transferring", transferredBytes: 4_000_000, chunkCount: 10, receivedChunks: 4, processingStage: null, scanVerdict: null, fileAttachmentId: null, versionNumber: null, errorCode: null, errorDetail: null, startedAt: 0, updatedAt: 0, hasBytes: true, requestedDocumentSecurityLevel: null, awaitsPin: false, ...over });
const doc = (id: string, name: string, over: Partial<DocumentSummaryResponse> = {}): DocumentSummaryResponse => ({ fileAttachmentId: id, fieldDefinitionId: "f1", originalFileName: name, currentVersionNumber: 1, detectedContentType: "application/pdf", plaintextSizeBytes: 2048, scanVerdict: "Clean", attachmentLifecycleState: "Ready", uploadedOn: "2026-11-30T12:00:00Z", uploadedByUserId: "u1", inAcceptedManifest: true, documentSecurityLevel: "Secured", ...over });

function renderSection(documents: DocumentSummaryResponse[], onChanged = vi.fn()) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(<QueryClientProvider client={client}><DocumentCollection formRecordId="rec" fieldDefinitionId="f1" label="Evidence" documents={documents} policy={{ maxFiles: 20, maxFileSizeBytes: 50 * 1024 * 1024, allowedContentTypes: ["application/pdf", "image/jpeg"] } as never} canEdit contentRevision={1} onChanged={onChanged} /></QueryClientProvider>);
  return { ...view, onChanged, rerender: (next: DocumentSummaryResponse[]) => view.rerender(<QueryClientProvider client={client}><DocumentCollection formRecordId="rec" fieldDefinitionId="f1" label="Evidence" documents={next} policy={{ maxFiles: 20, maxFileSizeBytes: 50 * 1024 * 1024, allowedContentTypes: ["application/pdf", "image/jpeg"] } as never} canEdit contentRevision={1} onChanged={onChanged} /></QueryClientProvider>) };
}

beforeEach(() => {
  vi.clearAllMocks();
  items = [];
});

describe("Documents section uploads", () => {
  it("shows a transfer with its progress bar, pause and cancel, and no axe violations", async () => {
    items = [item({})];
    renderSection([]);
    const row = (await screen.findByText("report.pdf")).closest("li")!;
    expect(within(row).getByRole("progressbar", { name: "Uploading report.pdf" })).toHaveAttribute("aria-valuenow", "40");
    expect(within(row).getByText(/3\.8 MB of 9\.5 MB/)).toBeInTheDocument();
    await userEvent.click(within(row).getByRole("button", { name: "Pause report.pdf" }));
    expect(uploads.pause).toHaveBeenCalledWith("c1");
    expect(await axeViolations(document.body)).toEqual([]);
  });

  it("a failed upload is a neutral card with a red status, the reason, and a retry", async () => {
    items = [item({ phase: "Failed", errorCode: "NETWORK" })];
    renderSection([]);
    const row = (await screen.findByText("report.pdf")).closest("li")!;
    expect(row.className).toContain("bg-surface");
    expect(within(row).getByText("Upload failed").className).toContain("text-danger");
    await userEvent.click(within(row).getByRole("button", { name: "Try again" }));
    expect(uploads.retry).toHaveBeenCalledWith("c1");
    await userEvent.click(within(row).getByRole("button", { name: "Remove from list: report.pdf" }));
    expect(uploads.dismiss).toHaveBeenCalledWith("c1");
  });

  it("a Protected upload refused for its PIN rule asks for another PIN", async () => {
    items = [item({ phase: "Failed", errorCode: "DOCUMENT_PIN_SEQUENTIAL", requestedDocumentSecurityLevel: "Protected" })];
    renderSection([]);
    const row = (await screen.findByText("report.pdf")).closest("li")!;
    await userEvent.click(within(row).getByRole("button", { name: "Choose another PIN" }));
    expect(await screen.findByRole("dialog", { name: "Choose another PIN" })).toBeInTheDocument();
  });

  it("refuses a file of a type the field does not accept, in the browser, as a failed card", async () => {
    renderSection([]);
    await screen.findByRole("button", { name: "Browse files for Evidence" });
    const picker = window.document.querySelector<HTMLInputElement>('input[type="file"]')!;
    await userEvent.upload(picker, new File(["x"], "notes.docx", { type: "application/vnd.openxmlformats-officedocument.wordprocessingml.document" }), { applyAccept: false });
    const row = (await screen.findByText("notes.docx")).closest("li")!;
    expect(within(row).getByText("This type of file is not accepted here. Accepted: PDF or JPEG.")).toBeInTheDocument();
    expect(uploads.enqueue).not.toHaveBeenCalled();
  });

  it("keeps a finished upload until the record lists its document and version, then removes it", async () => {
    items = [item({ phase: "Ready", fileAttachmentId: "a9", versionNumber: 1, transferredBytes: 10_000_000 })];
    const view = renderSection([doc("a1", "older.pdf")]);
    expect(await screen.findByText(/Adding to the record/)).toBeInTheDocument();
    await vi.waitFor(() => expect(view.onChanged).toHaveBeenCalled());
    view.rerender([doc("a1", "older.pdf"), doc("a9", "report.pdf", { inAcceptedManifest: false })]);
    expect(screen.getByText(/Adding to the record/)).toBeInTheDocument();
    view.rerender([doc("a1", "older.pdf"), doc("a9", "report.pdf")]);
    expect(screen.queryByText(/Adding to the record/)).toBeNull();
    expect(screen.getByRole("list", { name: "Evidence" })).toHaveTextContent("report.pdf");
  });

  it("says when a just-uploaded document is hidden by the search, and clears it", async () => {
    items = [item({ phase: "Ready", fileAttachmentId: "a9", versionNumber: 1 })];
    renderSection([doc("a1", "older.pdf"), doc("a9", "report.pdf")]);
    await userEvent.type(screen.getByRole("searchbox", { name: "Search documents" }), "older");
    expect(await screen.findByText("1 new document is not shown because of the current search or filter.")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Clear search and filter" }));
    expect(screen.getByRole("list", { name: "Evidence" })).toHaveTextContent("report.pdf");
  });

  it("filters Protected documents through the checked Filter menu", async () => {
    renderSection([doc("a1", "plain.pdf"), doc("a2", "locked.pdf", { documentSecurityLevel: "Protected" })]);
    await userEvent.click(screen.getByRole("button", { name: "Filter" }));
    await userEvent.click(await screen.findByRole("menuitemcheckbox", { name: "Protected" }));
    const list = screen.getByRole("list", { name: "Evidence" });
    expect(list).toHaveTextContent("locked.pdf");
    expect(list).not.toHaveTextContent("plain.pdf");
    expect(screen.getByRole("button", { name: "Filter: Protected" })).toBeInTheDocument();
  });
  it("an upload whose server session ended offers to choose the file again, not a retry that would read the same session", async () => {
    items = [item({ phase: "Failed", errorCode: "Expired", errorDetail: "x" })];
    renderSection([]);
    const card = (await screen.findByText("report.pdf")).closest("li")!;
    expect(within(card).queryByRole("button", { name: "Try again" })).toBeNull();
    await userEvent.click(within(card).getByRole("button", { name: "Choose the file again" }));
    expect(uploads.dismiss).toHaveBeenCalledWith("c1");
    expect(uploads.retry).not.toHaveBeenCalled();
  });

  it("announces which files failed in the single live region", async () => {
    items = [item({ phase: "Failed", errorCode: "UPLOAD_FAILED", errorDetail: "x" })];
    renderSection([]);
    const status = await screen.findByRole("status");
    expect(status).toHaveTextContent("1 failed. Upload failed: report.pdf");
  });
});
