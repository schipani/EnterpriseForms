import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";

Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;

/** Phase C16 (OD-AI-9): an earlier document version deleted by an approved retention purge is shown as such and never offered for download. */

const get = vi.fn();
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ documents: { remove: vi.fn(), get } }),
  useRuntime: () => ({ uploads: { enqueue: vi.fn(), retry: vi.fn(), pause: vi.fn(), cancel: vi.fn(), dismiss: vi.fn() } }),
}));
vi.mock("../../jobs", () => ({ useUploadItems: () => [], phaseTone: () => "neutral" }));

const { DocumentCollection } = await import("./DocumentCollection");

const document: DocumentSummaryResponse = {
  fileAttachmentId: "a1",
  fieldDefinitionId: "f1",
  originalFileName: "statement.pdf",
  currentVersionNumber: 2,
  detectedContentType: "application/pdf",
  plaintextSizeBytes: 2048,
  scanVerdict: "Clean",
  attachmentLifecycleState: "Ready",
  uploadedOn: "2026-11-30T12:00:00Z",
  uploadedByUserId: "u1",
  inAcceptedManifest: false,
};

const version = (versionNumber: number, versionState: string, isDisposedByRetention: boolean) => ({
  fileAttachmentVersionId: `v${versionNumber}`,
  versionNumber,
  originalFileName: "statement.pdf",
  detectedContentType: "application/pdf",
  plaintextSizeBytes: 2048,
  scanVerdict: "Clean",
  scannerName: "ClamAV",
  uploadedOn: "2026-11-30T12:00:00Z",
  uploadedByUserId: "u1",
  versionState,
  contentRevision: versionNumber,
  isDisposedByRetention,
});

describe("document versions disposed by retention", () => {
  it("labels the disposed version and offers no download for it", async () => {
    get.mockResolvedValue({ result: { document, versions: [version(2, "Current", false), version(1, "Superseded", true)] } });
    const user = userEvent.setup();
    render(
      <QueryClientProvider client={new QueryClient()}>
        <DocumentCollection formRecordId="r1" fieldDefinitionId="f1" label="Files" documents={[document]} policy={undefined} canEdit={false} contentRevision={3} onChanged={vi.fn()} />
      </QueryClientProvider>,
    );
    await user.click(screen.getByRole("button", { name: "More actions for statement.pdf" }));
    await user.click(await screen.findByRole("menuitem", { name: "Version history" }));
    const list = await screen.findByRole("list", { name: "Document versions" });
    expect(within(list).getByText("Removed under the retention policy: it can no longer be downloaded")).toBeInTheDocument();
    expect(within(list).queryByRole("button", { name: "Download version 1" })).not.toBeInTheDocument();
    expect(within(list).getByRole("button", { name: "Download version 2" })).toBeInTheDocument();
  });
});
