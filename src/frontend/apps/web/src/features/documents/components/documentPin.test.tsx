import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import axe from "axe-core";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/** BL-DOCSEC-01 DS-2b: the document unlock, security panel commands and upload security choice. */

vi.setConfig({ testTimeout: 30_000 });
Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;
globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;

const pinApi = { state: vi.fn(), verify: vi.fn(), protect: vi.fn(), change: vi.fn(), remove: vi.fn(), readmit: vi.fn() };
vi.mock("../api/documentPinApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/documentPinApi")>()), useDocumentPinApi: () => pinApi }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ organization: { users: async () => ({ result: [{ userId: "u-2", displayName: "Riley Chen" }] }) } }),
}));

const { UnlockDocumentDialog } = await import("./UnlockDocumentDialog");
const { PinCommandDialog } = await import("./PinCommandDialog");
const { UploadSecurityDialog } = await import("./UploadSecurityDialog");
const { DocumentSecurityBadge } = await import("./DocumentSecurityBadge");

const PIN = "482915";
const problem = (status: number, errorCode: string, extra: Record<string, unknown> = {}) => new OperationError({ type: "failed", operationId: "op", status, errorCode, retryable: false, problem: { title: errorCode, ...extra } as never, correlationId: "corr-1" });

function renderWithClient(node: React.ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return { client, ...render(<QueryClientProvider client={client}>{node}</QueryClientProvider>) };
}
async function axeViolations(container: Element) {
  const result = await axe.run(container, { runOnly: { type: "tag", values: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] }, rules: { "color-contrast": { enabled: false }, region: { enabled: false } } });
  return result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(", ")}`);
}
const cacheText = (client: QueryClient) => JSON.stringify({ q: client.getQueryCache().getAll().map((x) => [x.queryKey, x.state.data]), m: client.getMutationCache().getAll().map((x) => [x.state.variables, x.state.data]) });

describe("UnlockDocumentDialog", () => {
  let setItem: ReturnType<typeof vi.spyOn>;
  beforeEach(() => {
    vi.clearAllMocks();
    setItem = vi.spyOn(Storage.prototype, "setItem");
  });
  afterEach(() => setItem.mockRestore());

  const open = (onClose = vi.fn(), onUnlocked = vi.fn()) => ({ onClose, onUnlocked, ...renderWithClient(<UnlockDocumentDialog formRecordId="rec" fileAttachmentId="att" fileName="statement.pdf" onClose={onClose} onUnlocked={onUnlocked} />) });

  it("sends the PIN once, clears the field before the answer, closes, and leaves no trace in storage or caches; passes axe", async () => {
    let resolve: (value: { unlockExpiresOn: string }) => void = () => undefined;
    pinApi.verify.mockImplementation(() => new Promise((r) => (resolve = r)));
    const { client, onClose, onUnlocked } = open();
    const dialog = await screen.findByRole("dialog", { name: "Unlock statement.pdf" });
    expect(await axeViolations(document.body)).toEqual([]);
    const input = within(dialog).getByLabelText(/^PIN/);
    expect(input).toHaveAttribute("type", "password");
    expect(input).toHaveAttribute("autocomplete", "off");
    expect(input).toHaveAttribute("inputmode", "numeric");
    expect(within(dialog).getByRole("button", { name: "Unlock" })).toBeDisabled();
    await userEvent.type(input, PIN);
    await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));
    expect(pinApi.verify).toHaveBeenCalledWith("rec", "att", PIN, 15);
    expect(input).toHaveValue("");
    resolve({ unlockExpiresOn: new Date(Date.now() + 900_000).toISOString() });
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(onUnlocked).toHaveBeenCalled();
    expect(cacheText(client)).not.toContain(PIN);
    expect(document.body.innerHTML).not.toContain(PIN);
    for (const call of setItem.mock.calls) {
      expect(String(call[1])).not.toContain(PIN);
    }
  });

  it("keeps digits only", async () => {
    open();
    const input = await screen.findByLabelText(/^PIN/);
    await userEvent.type(input, "12-ab 3456789012345");
    expect(input).toHaveValue("123456789012");
  });

  it("answers a wrong PIN generically, without any count of attempts left", async () => {
    pinApi.verify.mockRejectedValue(problem(403, "DOCUMENT_PIN_FAILED", { remainingAttempts: 2 }));
    open();
    await userEvent.type(await screen.findByLabelText(/^PIN/), PIN);
    await userEvent.click(screen.getByRole("button", { name: "Unlock" }));
    expect(await screen.findByText("The PIN could not be verified. Check it and try again.")).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/attempts? (left|remaining)|remaining/i);
  });

  it("shows when a lockout ends, from the PIN state when the problem does not say", async () => {
    pinApi.verify.mockRejectedValue(problem(429, "DOCUMENT_PIN_LOCKED"));
    pinApi.state.mockResolvedValue({ callerLockedOutUntil: "2030-01-01T15:00:00Z" });
    open();
    await userEvent.type(await screen.findByLabelText(/^PIN/), PIN);
    await userEvent.click(screen.getByRole("button", { name: "Unlock" }));
    expect(await screen.findByText(/Too many incorrect PINs\. You can try again after/)).toBeInTheDocument();
  });

  it.each([
    ["DOCUMENT_PIN_USER_BLOCKED", "You cannot unlock this document"],
    ["DOCUMENT_PIN_RESET_REQUIRED", "This document's PIN must be set again"],
  ])("%s ends the attempt and says who can help", async (code, title) => {
    pinApi.verify.mockRejectedValue(problem(403, code));
    open();
    await userEvent.type(await screen.findByLabelText(/^PIN/), PIN);
    await userEvent.click(screen.getByRole("button", { name: "Unlock" }));
    expect(await screen.findByText(title)).toBeInTheDocument();
    expect(screen.getByLabelText(/^PIN/)).toBeDisabled();
    expect(screen.getByRole("button", { name: "Unlock" })).toBeDisabled();
  });
});

describe("PinCommandDialog", () => {
  beforeEach(() => vi.clearAllMocks());
  const state = { documentSecurityLevel: "Secured" as const, pinProtectionState: null, registrationRevision: 4, canManagePin: true, callerBlocked: false };
  const open = (command: "protect" | "change" | "remove" | "readmit" = "protect", onDone = vi.fn()) => ({ onDone, ...renderWithClient(<PinCommandDialog command={command} formRecordId="rec" fileAttachmentId="att" state={state} onClose={vi.fn()} onDone={onDone} />) });

  it("protects with the registration revision, a confirmed PIN and the step-up; clears the PIN; keeps it out of the caches", async () => {
    pinApi.protect.mockResolvedValue({ ...state, documentSecurityLevel: "Protected", pinProtectionState: "Active", registrationRevision: 5 });
    const { client, onDone } = open();
    const dialog = await screen.findByRole("dialog");
    expect(await axeViolations(document.body)).toEqual([]);
    const submit = within(dialog).getByRole("button", { name: "Protect" });
    expect(submit).toBeDisabled();
    await userEvent.type(within(dialog).getByLabelText(/^New PIN/), PIN);
    await userEvent.type(within(dialog).getByLabelText(/^Confirm the PIN/), PIN);
    expect(submit).toBeDisabled();
    await userEvent.click(within(dialog).getByRole("checkbox"));
    await userEvent.click(submit);
    await waitFor(() => expect(onDone).toHaveBeenCalled());
    expect(pinApi.protect).toHaveBeenCalledWith("rec", "att", 4, PIN, { useDevelopmentStepUp: true });
    expect(cacheText(client)).not.toContain(PIN);
  });

  it("rejects two different PINs", async () => {
    open();
    await userEvent.type(await screen.findByLabelText(/^New PIN/), PIN);
    await userEvent.type(screen.getByLabelText(/^Confirm the PIN/), "111222");
    expect(await screen.findByText("The two PINs do not match")).toBeInTheDocument();
  });

  it("shows the server's PIN rule as the field's error", async () => {
    pinApi.protect.mockRejectedValue(problem(400, "DOCUMENT_PIN_SEQUENTIAL"));
    open();
    await userEvent.type(await screen.findByLabelText(/^New PIN/), "123456");
    await userEvent.type(screen.getByLabelText(/^Confirm the PIN/), "123456");
    await userEvent.click(screen.getByRole("checkbox"));
    await userEvent.click(screen.getByRole("button", { name: "Protect" }));
    expect(await screen.findByText(/cannot be a run of consecutive digits/)).toBeInTheDocument();
  });

  it("explains a stale registration revision and reads the state again", async () => {
    pinApi.protect.mockRejectedValue(problem(412, "DOCUMENT_REGISTRATION_REVISION_STALE"));
    const { client } = open();
    const invalidate = vi.spyOn(client, "invalidateQueries");
    await userEvent.type(await screen.findByLabelText(/^New PIN/), PIN);
    await userEvent.type(screen.getByLabelText(/^Confirm the PIN/), PIN);
    await userEvent.click(screen.getByRole("checkbox"));
    await userEvent.click(screen.getByRole("button", { name: "Protect" }));
    expect(await screen.findByText(/security of this document changed/)).toBeInTheDocument();
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["document-pin", "rec", "att"] });
  });

  it("removal needs the acknowledgement as well as the step-up", async () => {
    pinApi.remove.mockResolvedValue({ ...state, registrationRevision: 6 });
    const { onDone } = open("remove");
    const submit = await screen.findByRole("button", { name: "Remove protection" });
    const [acknowledge, stepUp] = screen.getAllByRole("checkbox");
    await userEvent.click(stepUp!);
    expect(submit).toBeDisabled();
    await userEvent.click(acknowledge!);
    await userEvent.click(submit);
    await waitFor(() => expect(onDone).toHaveBeenCalled());
    expect(pinApi.remove).toHaveBeenCalledWith("rec", "att", 4, { useDevelopmentStepUp: true });
  });

  it("readmits the chosen person", async () => {
    pinApi.readmit.mockResolvedValue(state);
    const { onDone } = open("readmit");
    await screen.findByRole("dialog");
    await userEvent.click(await screen.findByRole("combobox", { name: /Person to readmit/ }));
    await userEvent.click(await screen.findByRole("option", { name: "Riley Chen" }));
    await userEvent.click(screen.getByRole("checkbox"));
    await userEvent.click(screen.getByRole("button", { name: "Readmit" }));
    await waitFor(() => expect(onDone).toHaveBeenCalled());
    expect(pinApi.readmit).toHaveBeenCalledWith("rec", "att", 4, "u-2", { useDevelopmentStepUp: true });
  });
});

describe("UploadSecurityDialog", () => {
  it("offers the permitted levels with the default selected; Protected asks for a confirmed PIN and returns it once", async () => {
    const onConfirm = vi.fn();
    render(<UploadSecurityDialog fileCount={2} permittedLevels={["Secured", "Protected"]} defaultLevel="Secured" onConfirm={onConfirm} onCancel={vi.fn()} />);
    const dialog = await screen.findByRole("dialog", { name: "Choose the document security" });
    expect(await axeViolations(document.body)).toEqual([]);
    expect(within(dialog).getByRole("radio", { name: /Secured/ })).toBeChecked();
    expect(within(dialog).getByRole("button", { name: "Upload" })).toBeEnabled();
    await userEvent.click(within(dialog).getByRole("radio", { name: /Protected/ }));
    const upload = within(dialog).getByRole("button", { name: "Upload" });
    expect(upload).toBeDisabled();
    await userEvent.type(within(dialog).getByLabelText(/^PIN/), PIN);
    await userEvent.type(within(dialog).getByLabelText(/^Confirm the PIN/), PIN);
    await userEvent.click(upload);
    expect(onConfirm).toHaveBeenCalledWith({ level: "Protected", documentPin: PIN });
  });

  it("a Protected-only field cannot fall back to Secured", async () => {
    render(<UploadSecurityDialog fileCount={1} permittedLevels={["Protected"]} defaultLevel="Protected" onConfirm={vi.fn()} onCancel={vi.fn()} />);
    expect(screen.queryByRole("radio", { name: /Secured/ })).toBeNull();
    expect(await screen.findByRole("button", { name: "Upload" })).toBeDisabled();
  });
});

describe("DocumentSecurityBadge", () => {
  const view = (over: Partial<import("../model/documentSecurity").DocumentSecurityView>) => ({ level: "Protected" as const, pinProtectionState: "Active" as const, unlocked: false, unlockExpiresOn: null, ...over });
  it("names every state in text", () => {
    const { rerender } = render(<DocumentSecurityBadge view={view({ level: "Secured", pinProtectionState: null })} />);
    expect(screen.getByText("Secured")).toBeInTheDocument();
    rerender(<DocumentSecurityBadge view={view({})} />);
    expect(screen.getByText("Protected, locked")).toBeInTheDocument();
    rerender(<DocumentSecurityBadge view={view({ unlocked: true, unlockExpiresOn: new Date(Date.now() + 60_000).toISOString() })} />);
    expect(screen.getByText(/^Protected, unlocked until/)).toBeInTheDocument();
    rerender(<DocumentSecurityBadge view={view({ pinProtectionState: "PinResetRequired" })} />);
    expect(screen.getByText("Protected, PIN reset required")).toBeInTheDocument();
  });
});
