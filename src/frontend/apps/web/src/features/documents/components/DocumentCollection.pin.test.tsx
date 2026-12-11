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

/** The hidden native file inputs: the drop zone's picker first, the replacement picker last (neither is a tab stop). */
const pickers = () => [...window.document.querySelectorAll<HTMLInputElement>('input[type="file"]')];
const rowOf = async (name: string) => (await screen.findByText(name)).closest("li")!;

describe("DocumentCollection document security", () => {
  it("shows a locked Protected document with an Unlock action instead of a download, and a Secured one with a download", async () => {
    pinApi.state.mockResolvedValue({ documentSecurityLevel: "Protected", pinProtectionState: "Active", registrationRevision: 1, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: null, callerLockedOutUntil: null });
    renderCollection([document("a1", "locked.pdf", "Protected"), document("a2", "plain.pdf", "Secured")]);
    const locked = await rowOf("locked.pdf");
    expect(await within(locked).findByText("Protected · Locked")).toBeInTheDocument();
    expect(within(locked).getByRole("button", { name: "Unlock locked.pdf" })).toBeInTheDocument();
    expect(within(locked).queryByRole("button", { name: "Download locked.pdf" })).toBeNull();
    const plain = await rowOf("plain.pdf");
    expect(within(plain).queryByText(/Protected/)).toBeNull();
    expect(within(plain).getByRole("button", { name: "Download plain.pdf" })).toBeInTheDocument();
  });

  it("shows an unlocked Protected document with its expiry and a download action", async () => {
    pinApi.state.mockResolvedValue({ documentSecurityLevel: "Protected", pinProtectionState: "Active", registrationRevision: 1, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: new Date(Date.now() + 600_000).toISOString(), callerLockedOutUntil: null });
    renderCollection([document("a1", "open.pdf", "Protected")]);
    const row = await rowOf("open.pdf");
    expect(await within(row).findByText(/^Protected · Unlocked until/)).toBeInTheDocument();
    expect(within(row).getByRole("button", { name: "Download open.pdf" })).toBeInTheDocument();
  });

  it("asks for the level before a field that permits Protected uploads, and passes the choice to the upload manager", async () => {
    renderCollection([], true, { permittedDocumentSecurityLevels: ["Secured", "Protected"], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" });
    expect(await screen.findByRole("button", { name: "Browse files for Evidence" })).toBeInTheDocument();
    await userEvent.upload(pickers()[0]!, new File(["x"], "new.pdf", { type: "application/pdf" }));
    expect(enqueue).not.toHaveBeenCalled();
    const dialog = await screen.findByRole("dialog", { name: "Choose document security" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Upload" }));
    expect(enqueue).toHaveBeenCalledTimes(1);
    expect(enqueue.mock.calls[0]![2]).toEqual({ level: "Secured", documentPin: undefined });
  });

  it("uploads straight away when the field permits only Secured", async () => {
    renderCollection([], true, { permittedDocumentSecurityLevels: ["Secured"], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" });
    await screen.findByRole("button", { name: "Browse files for Evidence" });
    await userEvent.upload(pickers()[0]!, new File(["x"], "new.pdf", { type: "application/pdf" }));
    expect(enqueue).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("returns focus to the row's menu button when a dialogue opened from that menu closes", async () => {
    pinApi.state.mockResolvedValue({ documentSecurityLevel: "Secured", pinProtectionState: "NotProtected", registrationRevision: 0, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: null, callerLockedOutUntil: null });
    detail.mockResolvedValue({ result: { versions: [] } });
    renderCollection([document("a1", "first.pdf", "Secured"), document("a2", "second.pdf", "Secured")], true);
    const trigger = within(await rowOf("second.pdf")).getByRole("button", { name: "More actions for second.pdf" });
    for (const item of [/Version history/, /^Remove/]) {
      await userEvent.click(trigger);
      await userEvent.click(await screen.findByRole("menuitem", { name: item }));
      await screen.findByRole("dialog");
      await userEvent.keyboard("{Escape}");
      await vi.waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
      expect(trigger).toHaveFocus();
    }
  });

  it("the drop zone has one keyboard stop: the file inputs are not focusable", async () => {
    renderCollection([], true);
    await screen.findByRole("button", { name: "Browse files for Evidence" });
    for (const input of pickers()) {
      expect(input.hidden).toBe(true);
      expect(input.tabIndex).toBe(-1);
    }
  });

  const lockedState = { documentSecurityLevel: "Protected", pinProtectionState: "Active", registrationRevision: 1, canManagePin: false, callerBlocked: false, callerUnlockExpiresOn: null, callerLockedOutUntil: null };
  const unlockedState = { ...lockedState, callerUnlockExpiresOn: new Date(Date.now() + 600_000).toISOString() };

  it("replacing a locked Protected document unlocks first, then enqueues with no level and no PIN", async () => {
    pinApi.state.mockResolvedValue(lockedState);
    pinApi.verify.mockResolvedValue({ unlockExpiresOn: new Date(Date.now() + 600_000).toISOString() });
    renderCollection([document("a1", "locked.pdf", "Protected")], true);
    const row = await rowOf("locked.pdf");
    await userEvent.click(within(row).getByRole("button", { name: /More actions/ }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "Replace with a new version" }));
    await userEvent.upload(pickers().at(-1)!, new File(["x"], "new.pdf", { type: "application/pdf" }));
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
    const row = await rowOf("open.pdf");
    await userEvent.click(within(row).getByRole("button", { name: /More actions/ }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "Replace with a new version" }));
    await userEvent.upload(pickers().at(-1)!, new File(["x"], "new.pdf", { type: "application/pdf" }));
    await vi.waitFor(() => expect(enqueue).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(enqueue.mock.calls[0]![2]).toBeUndefined();
  });

  it("the version history of a locked Protected document offers Unlock instead of version downloads", async () => {
    pinApi.state.mockResolvedValue(lockedState);
    detail.mockResolvedValue({ result: { document: document("a1", "locked.pdf", "Protected"), versions: [{ fileAttachmentVersionId: "v1", versionNumber: 1, originalFileName: "locked.pdf", detectedContentType: "application/pdf", plaintextSizeBytes: 2048, scanVerdict: "Clean", scannerName: "ClamAV", versionState: "Current", uploadedOn: "2026-11-30T12:00:00Z", isDisposedByRetention: false }] } });
    renderCollection([document("a1", "locked.pdf", "Protected")]);
    const row = await rowOf("locked.pdf");
    await within(row).findByText("Protected · Locked");
    await userEvent.click(within(row).getByRole("button", { name: /More actions/ }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "Version history" }));
    await screen.findByRole("list", { name: "Document versions" });
    expect(screen.queryByRole("button", { name: "Download version 1" })).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "Unlock to download" }));
    expect(await screen.findByRole("dialog", { name: "Unlock locked.pdf" })).toBeInTheDocument();
  });

  it("an unlocked Protected document's version download is checked against the current unlock", async () => {
    pinApi.state.mockResolvedValueOnce(unlockedState).mockResolvedValue(lockedState);
    detail.mockResolvedValue({ result: { document: document("a1", "open.pdf", "Protected"), versions: [{ fileAttachmentVersionId: "v1", versionNumber: 1, originalFileName: "open.pdf", detectedContentType: "application/pdf", plaintextSizeBytes: 2048, scanVerdict: "Clean", scannerName: "ClamAV", versionState: "Current", uploadedOn: "2026-11-30T12:00:00Z", isDisposedByRetention: false }] } });
    renderCollection([document("a1", "open.pdf", "Protected")]);
    const row = await rowOf("open.pdf");
    await within(row).findByText(/^Protected · Unlocked until/);
    await userEvent.click(within(row).getByRole("button", { name: /More actions/ }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "Version history" }));
    await userEvent.click(await screen.findByRole("button", { name: "Download version 1" }));
    expect(await screen.findByRole("dialog", { name: "Unlock open.pdf" })).toBeInTheDocument();
  });
});
