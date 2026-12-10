import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

/** BL-DOCSEC-01 DS-2b: the document collection with Protected documents and the upload security choice. */

Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;
globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;

const enqueue = vi.fn();
const pinApi = { state: vi.fn(), verify: vi.fn() };
const detail = vi.fn();
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ documents: { remove: vi.fn(), get: detail } }),
  useRuntime: () => ({ uploads: { enqueue, retry: vi.fn(), pause: vi.fn(), cancel: vi.fn(), dismiss: vi.fn() } }),
}));
vi.mock("../../jobs", () => ({ useUploadItems: () => [], phaseTone: () => "neutral" }));
vi.mock("../api/documentPinApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/documentPinApi")>()), useDocumentPinApi: () => pinApi }));
const { DocumentCollection } = await import("./DocumentCollection");

const document = (id: string, name: string, level: string): DocumentSummaryResponse => ({ fileAttachmentId: id, fieldDefinitionId: "f1", originalFileName: name, currentVersionNumber: 1, detectedContentType: "application/pdf", plaintextSizeBytes: 2048, scanVerdict: "Clean", attachmentLifecycleState: "Ready", uploadedOn: "2026-11-30T12:00:00Z", uploadedByUserId: "u1", inAcceptedManifest: true, documentSecurityLevel: level });

function renderCollection(documents: DocumentSummaryResponse[], canEdit = false, security?: { permittedDocumentSecurityLevels: ("Secured" | "Protected")[]; minimumDocumentSecurityLevel: "Secured" | "Protected"; defaultDocumentSecurityLevel: "Secured" | "Protected" }) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><DocumentCollection formRecordId="rec" fieldDefinitionId="f1" label="Evidence" documents={documents} policy={undefined} canEdit={canEdit} contentRevision={1} onChanged={vi.fn()} documentSecurity={security} /></QueryClientProvider>);
}

beforeEach(() => vi.clearAllMocks());

describe("DocumentCollection document security", () => {
  it("shows a locked Protected document with an Unlock action instead of a download link, and a Secured one as before", async () => {
    pinApi.state.mockResolvedValue({ documentSecurityLevel: "Protected", pinProtectionState: "Active", registrationRevision: 1, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: null, callerLockedOutUntil: null });
    renderCollection([document("a1", "locked.pdf", "Protected"), document("a2", "plain.pdf", "Secured")]);
    const locked = (await screen.findByText("locked.pdf")).closest("tr")!;
    expect(await within(locked).findByText("Protected, locked")).toBeInTheDocument();
    expect(within(locked).getByRole("button", { name: "Unlock" })).toBeInTheDocument();
    expect(within(locked).queryByRole("link", { name: "Download" })).toBeNull();
    const plain = screen.getByText("plain.pdf").closest("tr")!;
    expect(within(plain).getByText("Secured")).toBeInTheDocument();
    expect(within(plain).getByRole("link", { name: "Download" })).toBeInTheDocument();
  });

  it("shows an unlocked Protected document with its expiry and a download action", async () => {
    pinApi.state.mockResolvedValue({ documentSecurityLevel: "Protected", pinProtectionState: "Active", registrationRevision: 1, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: new Date(Date.now() + 600_000).toISOString(), callerLockedOutUntil: null });
    renderCollection([document("a1", "open.pdf", "Protected")]);
    const row = (await screen.findByText("open.pdf")).closest("tr")!;
    expect(await within(row).findByText(/^Protected, unlocked until/)).toBeInTheDocument();
    expect(within(row).getByRole("button", { name: "Download" })).toBeInTheDocument();
  });

  it("asks for the level before a field that permits Protected uploads, and passes the choice to the upload manager", async () => {
    renderCollection([], true, { permittedDocumentSecurityLevels: ["Secured", "Protected"], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" });
    const input = (await screen.findByLabelText("Choose files for Evidence")) as HTMLInputElement;
    await userEvent.upload(input, new File(["x"], "new.pdf", { type: "application/pdf" }));
    expect(enqueue).not.toHaveBeenCalled();
    const dialog = await screen.findByRole("dialog", { name: "Choose the document security" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Upload" }));
    expect(enqueue).toHaveBeenCalledTimes(1);
    expect(enqueue.mock.calls[0]![2]).toEqual({ level: "Secured", documentPin: undefined });
  });

  it("uploads straight away when the field permits only Secured", async () => {
    renderCollection([], true, { permittedDocumentSecurityLevels: ["Secured"], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" });
    await userEvent.upload(await screen.findByLabelText("Choose files for Evidence"), new File(["x"], "new.pdf", { type: "application/pdf" }));
    expect(enqueue).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  const lockedState = { documentSecurityLevel: "Protected", pinProtectionState: "Active", registrationRevision: 1, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: null, callerLockedOutUntil: null };
  const unlockedState = { ...lockedState, callerUnlockExpiresOn: new Date(Date.now() + 600_000).toISOString() };

  it("replacing a locked Protected document unlocks first, then enqueues with no level and no PIN", async () => {
    pinApi.state.mockResolvedValue(lockedState);
    pinApi.verify.mockResolvedValue({ unlockExpiresOn: new Date(Date.now() + 600_000).toISOString() });
    renderCollection([document("a1", "locked.pdf", "Protected")], true);
    const row = (await screen.findByText("locked.pdf")).closest("tr")!;
    await userEvent.click(within(row).getByRole("button", { name: /More actions/ }));
    await userEvent.click(await screen.findByText("Replace"));
    await userEvent.upload(screen.getByLabelText("Choose the replacement file for locked.pdf"), new File(["x"], "new.pdf", { type: "application/pdf" }));
    expect(enqueue).not.toHaveBeenCalled();
    const dialog = await screen.findByRole("dialog", { name: "Unlock locked.pdf" });
    await userEvent.type(within(dialog).getByLabelText(/^PIN/), "482915");
    await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));
    await vi.waitFor(() => expect(enqueue).toHaveBeenCalledTimes(1));
    expect(enqueue.mock.calls[0]![1]).toMatchObject({ replacesFileAttachmentId: "a1" });
    expect(enqueue.mock.calls[0]![2]).toBeUndefined();
    expect(JSON.stringify(enqueue.mock.calls)).not.toContain("482915");
  });

  it("replacing an unlocked Protected document enqueues at once, with no level chooser", async () => {
    pinApi.state.mockResolvedValue(unlockedState);
    renderCollection([document("a1", "open.pdf", "Protected")], true, { permittedDocumentSecurityLevels: ["Secured", "Protected"], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" });
    const row = (await screen.findByText("open.pdf")).closest("tr")!;
    await userEvent.click(within(row).getByRole("button", { name: /More actions/ }));
    await userEvent.click(await screen.findByText("Replace"));
    await userEvent.upload(screen.getByLabelText("Choose the replacement file for open.pdf"), new File(["x"], "new.pdf", { type: "application/pdf" }));
    await vi.waitFor(() => expect(enqueue).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(enqueue.mock.calls[0]![2]).toBeUndefined();
  });

  it("a version download of a locked Protected document asks for the unlock first", async () => {
    pinApi.state.mockResolvedValue(lockedState);
    detail.mockResolvedValue({ result: { document: document("a1", "locked.pdf", "Protected"), versions: [{ fileAttachmentVersionId: "v1", versionNumber: 1, originalFileName: "locked.pdf", detectedContentType: "application/pdf", plaintextSizeBytes: 2048, scanVerdict: "Clean", scannerName: "ClamAV", versionState: "Current", uploadedOn: "2026-11-30T12:00:00Z", isDisposedByRetention: false }] } });
    renderCollection([document("a1", "locked.pdf", "Protected")]);
    const row = (await screen.findByText("locked.pdf")).closest("tr")!;
    await userEvent.click(within(row).getByRole("button", { name: /More actions/ }));
    await userEvent.click(await screen.findByText("Versions"));
    expect(screen.queryByRole("link", { name: "Download v1" })).toBeNull();
    await userEvent.click(await screen.findByRole("button", { name: "Download v1" }));
    expect(await screen.findByRole("dialog", { name: "Unlock locked.pdf" })).toBeInTheDocument();
  });
});
