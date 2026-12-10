import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import type { UploadItem } from "@enterpriseforms/upload-manager";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Final acceptance item 1: the Documents section's state belongs to one record. The record route keeps its page mounted when only the record
 * changes, so these tests move between two records of the same form and File field, the case where the field-only key used to keep state.
 */

Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;
globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;

const uploads = { enqueue: vi.fn(), retry: vi.fn(), pause: vi.fn(), cancel: vi.fn(), dismiss: vi.fn() };
const pinApi = { state: vi.fn(), verify: vi.fn() };
let items: UploadItem[] = [];
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ documents: { remove: vi.fn(), get: vi.fn() } }),
  useRuntime: () => ({ uploads }),
}));
vi.mock("../../jobs", () => ({ useUploadItems: () => items, phaseTone: () => "neutral" }));
vi.mock("../api/documentPinApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/documentPinApi")>()), useDocumentPinApi: () => pinApi }));
const { DocumentCollection } = await import("./DocumentCollection");

const FIELD = "f1";
const doc = (id: string, name: string): DocumentSummaryResponse => ({ fileAttachmentId: id, fieldDefinitionId: FIELD, originalFileName: name, currentVersionNumber: 1, detectedContentType: "application/pdf", plaintextSizeBytes: 2048, scanVerdict: "Clean", attachmentLifecycleState: "Ready", uploadedOn: "2026-11-30T12:00:00Z", uploadedByUserId: "u1", inAcceptedManifest: true, documentSecurityLevel: "Secured" });
const upload = (id: string, formRecordId: string, fileName: string): UploadItem => ({ clientUploadId: id, uploadSessionId: `s-${id}`, formRecordId, fieldDefinitionId: FIELD, replacesFileAttachmentId: null, expectedLayoutVersionId: null, fileName, sizeBytes: 10_000_000, contentType: "application/pdf", phase: "Transferring", transferredBytes: 4_000_000, chunkCount: 10, receivedChunks: 4, processingStage: null, scanVerdict: null, fileAttachmentId: null, versionNumber: null, errorCode: null, errorDetail: null, startedAt: 0, updatedAt: 0, hasBytes: true, requestedDocumentSecurityLevel: null, awaitsPin: false });
const records: Record<string, DocumentSummaryResponse[]> = {
  recA: [doc("a1", "alpha.pdf"), doc("a2", "beta.pdf")],
  recB: [doc("b1", "gamma.pdf"), doc("b2", "delta.pdf")],
};
const security = { permittedDocumentSecurityLevels: ["Secured", "Protected"] as ("Secured" | "Protected")[], minimumDocumentSecurityLevel: "Secured" as const, defaultDocumentSecurityLevel: "Secured" as const };

/** The record page as the router keeps it: one mounted tree whose record changes, with the page's own key (record and field). */
function section(formRecordId: string) {
  return <DocumentCollection key={`${formRecordId}:${FIELD}`} formRecordId={formRecordId} fieldDefinitionId={FIELD} label="Evidence" documents={records[formRecordId]!} policy={{ maxFiles: 20, maxFileSizeBytes: 50 * 1024 * 1024, allowedContentTypes: ["application/pdf"] } as never} documentSecurity={security} canEdit contentRevision={1} onChanged={vi.fn()} />;
}
function renderRecord(formRecordId: string, withPageKey = true) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const tree = (id: string) => <QueryClientProvider client={client}>{withPageKey ? section(id) : <DocumentCollection formRecordId={id} fieldDefinitionId={FIELD} label="Evidence" documents={records[id]!} policy={{ maxFiles: 20, maxFileSizeBytes: 50 * 1024 * 1024, allowedContentTypes: ["application/pdf"] } as never} documentSecurity={security} canEdit contentRevision={1} onChanged={vi.fn()} />}</QueryClientProvider>;
  const view = render(tree(formRecordId));
  return { ...view, moveTo: (id: string) => view.rerender(tree(id)) };
}
const pickers = () => [...window.document.querySelectorAll<HTMLInputElement>('input[type="file"]')];

/** Leaves record A with a search, a filter, a refused file and an open security choice. */
async function dirtyRecordA() {
  await userEvent.type(await screen.findByRole("searchbox", { name: "Search documents" }), "alpha");
  await userEvent.click(screen.getByRole("button", { name: "Filter" }));
  await userEvent.click(await screen.findByRole("menuitemcheckbox", { name: "Protected" }));
  await userEvent.upload(pickers()[0]!, new File(["x"], "notes.txt", { type: "text/plain" }), { applyAccept: false });
  expect(await screen.findByText("notes.txt")).toBeInTheDocument();
  await userEvent.upload(pickers()[0]!, new File(["x"], "pending.pdf", { type: "application/pdf" }));
  expect(await screen.findByRole("dialog", { name: "Choose document security" })).toBeInTheDocument();
}

beforeEach(() => {
  vi.clearAllMocks();
  pinApi.state.mockResolvedValue({ documentSecurityLevel: "Secured", pinProtectionState: "NotProtected", registrationRevision: 0, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: null, callerLockedOutUntil: null });
  items = [upload("ua", "recA", "uploading-to-a.pdf"), upload("ub", "recB", "uploading-to-b.pdf")];
});

describe("Documents section isolation between records of the same form and field", () => {
  for (const [name, withPageKey] of [["with the record page's key", true], ["even when a caller keys it by field only", false]] as const) {
    it(`starts clean on another record: search, filter, refused files, pending security choice and uploads (${name})`, async () => {
      const view = renderRecord("recA", withPageKey);
      expect(await screen.findByText("uploading-to-a.pdf")).toBeInTheDocument();
      expect(screen.queryByText("uploading-to-b.pdf")).toBeNull();
      await dirtyRecordA();

      view.moveTo("recB");
      expect(await screen.findByText("gamma.pdf")).toBeInTheDocument();
      expect(screen.getByText("delta.pdf")).toBeInTheDocument();
      expect(screen.getByRole("searchbox", { name: "Search documents" })).toHaveValue("");
      expect(screen.getByRole("button", { name: "Filter" })).toBeInTheDocument();
      expect(screen.queryByText("notes.txt")).toBeNull();
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(screen.getByText("uploading-to-b.pdf")).toBeInTheDocument();
      expect(screen.queryByText("uploading-to-a.pdf")).toBeNull();
      expect(uploads.enqueue).not.toHaveBeenCalled();

      // Back on record A: its own upload is shown again; the abandoned choice is not resumed and nothing was uploaded for it.
      view.moveTo("recA");
      expect(await screen.findByText("uploading-to-a.pdf")).toBeInTheDocument();
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(screen.queryByText("notes.txt")).toBeNull();
      expect(uploads.enqueue).not.toHaveBeenCalled();
    });
  }
});
