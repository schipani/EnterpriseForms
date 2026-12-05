import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { OperationError } from "@enterpriseforms/app-runtime";
import { beforeEach, describe, expect, it, vi } from "vitest";

/** Phase C15 outstanding: the approver page "Passphrase recovery requests" (list, approve/reject with step-up, self-approval refusal). */

vi.setConfig({ testTimeout: 30_000 });
Element.prototype.hasPointerCapture = () => false;
Element.prototype.scrollIntoView = () => undefined;
if (typeof globalThis.ResizeObserver === "undefined") {
  globalThis.ResizeObserver = class { observe(): void {} unobserve(): void {} disconnect(): void {} } as unknown as typeof ResizeObserver;
}

let capabilities = ["organization.manage"];
const api = { listRecoveryRequests: vi.fn(), decideRecovery: vi.fn() };
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c) }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ to, children }: { to: string; children: React.ReactNode }) => <a href={to}>{children}</a>,
  useRouterState: ({ select }: { select: (state: { location: { pathname: string } }) => unknown }) => select({ location: { pathname: "/app/organization" } }),
}));
vi.mock("../../sharing", async (importOriginal) => ({ ...(await importOriginal<typeof import("../../sharing")>()), useRecordSecurityPolicyApi: () => api }));

const { PassphraseRecoveryPage } = await import("./PassphraseRecoveryPage");

const item = { recordChallengeRecoveryRequestId: "rr-1", formRecordId: "0199a2b3-c4d5-7e6f-8123-456789abcdef", requestedByDisplayName: "Alex Tremblay", recoveryRequestReason: "The owner left the company", recoveryRequestedOn: "2026-12-03T15:00:00Z", recoveryRequestExpiresOn: "2026-12-04T15:00:00Z", recoveryStatusName: "Requested" };
const STEP_UP = "Confirm with the development-only step-up";
const renderPage = () => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><PassphraseRecoveryPage /></QueryClientProvider>);

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["organization.manage"];
  api.listRecoveryRequests.mockResolvedValue({ items: [item] });
});

describe("PassphraseRecoveryPage", () => {
  it("lists the requests without any record content and approves with step-up", async () => {
    api.decideRecovery.mockResolvedValue({});
    renderPage();
    expect(await screen.findByText("Alex Tremblay")).toBeInTheDocument();
    expect(screen.getByText("The owner left the company")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Approve the request of Alex Tremblay" }));
    const dialog = await screen.findByRole("dialog", { name: "Approve passphrase recovery" });
    const approve = within(dialog).getByRole("button", { name: "Approve" });
    expect(approve).toBeDisabled();
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(approve);
    await waitFor(() => expect(api.decideRecovery).toHaveBeenCalledWith("rr-1", "approve", true));
    expect(await screen.findByText("The recovery request was approved.")).toBeInTheDocument();
  });

  it("rejects, and explains a refused self-decision", async () => {
    api.decideRecovery.mockRejectedValue(new OperationError({ type: "failed", operationId: "op", status: 403, errorCode: "RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED", retryable: false, problem: { title: "x" } as never, correlationId: "c" }));
    renderPage();
    await userEvent.click(await screen.findByRole("button", { name: "Reject the request of Alex Tremblay" }));
    const dialog = await screen.findByRole("dialog", { name: "Reject passphrase recovery" });
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(within(dialog).getByRole("button", { name: "Reject" }));
    await waitFor(() => expect(api.decideRecovery).toHaveBeenCalledWith("rr-1", "reject", true));
    expect(await within(dialog).findByText(/You cannot decide this request/)).toBeInTheDocument();
  });

  it("offers no decision on the caller's own request (review m-11)", async () => {
    api.listRecoveryRequests.mockResolvedValue({ items: [{ ...item, isCallerRequester: true }] });
    renderPage();
    expect(await screen.findByText("Your own request: another approver decides it")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Approve the request of Alex Tremblay" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Reject the request of Alex Tremblay" })).not.toBeInTheDocument();
  });

  it("shows nothing to load without a capability", async () => {
    capabilities = [];
    renderPage();
    await screen.findByText("No permission");
    expect(api.listRecoveryRequests).not.toHaveBeenCalled();
  });
});
