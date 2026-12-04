import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { en } from "../i18n/en";
import { fr } from "../i18n/fr";

/** C17 organization offboarding: the owner page renders only what the Authority reports and confirms only after the server recorded it. */

vi.setConfig({ testTimeout: 30_000 });
Element.prototype.hasPointerCapture = () => false;
Element.prototype.scrollIntoView = () => undefined;
if (typeof globalThis.ResizeObserver === "undefined") {
  globalThis.ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  } as unknown as typeof ResizeObserver;
}

const api = { get: vi.fn(), request: vi.fn(), withdraw: vi.fn(), receipt: vi.fn() };
vi.mock("../api/offboardingApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/offboardingApi")>()), useOffboardingApi: () => api }));
vi.mock("../../organizations", () => ({ OrganizationLayout: ({ title, children }: { title: string; children: ReactNode }) => <main><h1>{title}</h1>{children}</main> }));

const { OrganizationOffboardingPage } = await import("./OrganizationOffboardingPage");

const CASE = "01a194c3-cbb0-70ef-8e74-31d8e5d30001";
const baseCase = {
  caseId: CASE, state: "Requested", interruptedState: null, nextStage: "Verify", canWithdraw: true, requestedByUserId: "u1", requestedByDisplayName: "Ada Owner",
  reason: "Contract ends this month", requestedOn: "2026-12-04T09:00:00Z", verifiedOn: null, approvedOn: null, frozenOn: null, exportedOn: null, exportJobId: null,
  holdsEvaluatedOn: null, legalHoldDetermination: null, revokedOn: null, dispositionAuthorizedOn: null, dispositionReportedOn: null, completedOn: null, closedOn: null,
  closureReason: null, receiptAvailable: false, caseRevision: 1,
};

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={client}><OrganizationOffboardingPage /></QueryClientProvider>);
}

describe("OrganizationOffboardingPage", () => {
  beforeEach(() => vi.clearAllMocks());

  it("has the same keys in English and French", () => {
    expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
  });

  it("lets an owner request offboarding only with an explanation and the step-up, and confirms after the server recorded it", async () => {
    api.get.mockResolvedValueOnce({ case: null, canRequest: true, stepUpOperational: true }).mockResolvedValue({ case: baseCase, canRequest: false, stepUpOperational: true });
    api.request.mockResolvedValue({ case: baseCase, canRequest: false, stepUpOperational: true });
    renderPage();
    expect(await screen.findByText("This organization has not requested offboarding.")).toBeInTheDocument();
    const submit = screen.getByRole("button", { name: "Request offboarding" });
    expect(submit).toBeDisabled();
    await userEvent.type(screen.getByLabelText(/Why is the organization leaving/), "Contract ends this month");
    expect(submit).toBeDisabled(); // the step-up is still missing
    await userEvent.click(screen.getByRole("checkbox", { name: /development-only step-up/ }));
    await userEvent.click(submit);
    await waitFor(() => expect(api.request).toHaveBeenCalledWith("Contract ends this month", true));
    expect(await screen.findByText("Your request was recorded. The platform operators will verify it.")).toBeInTheDocument();
    expect(await screen.findByText("Verification of the request")).toBeInTheDocument();
  });

  it("shows a revoked case without a withdrawal and the receipt of a completed case on demand", async () => {
    api.get.mockResolvedValue({ case: { ...baseCase, state: "Completed", nextStage: null, canWithdraw: false, frozenOn: "2026-12-04T10:00:00Z", revokedOn: "2026-12-04T11:00:00Z", completedOn: "2026-12-04T12:00:00Z", receiptAvailable: true }, canRequest: false, stepUpOperational: true });
    api.receipt.mockResolvedValue({ caseId: CASE, receiptJson: "{}", receiptSha256: "a".repeat(64), completedOn: "2026-12-04T12:00:00Z", attestations: [{ platformOperatorId: "o1", evidenceSha256: "b".repeat(64), recordedOn: "2026-12-04T12:00:00Z" }, { platformOperatorId: "o2", evidenceSha256: "c".repeat(64), recordedOn: "2026-12-04T12:00:00Z" }],
      classes: [{ className: "AuthoritySecurityJournal", status: "RetainedByImmutableAuditPolicy", scheduledDeletionOn: null, evidenceSource: "AuthorityPolicy", deletedCount: null, retainedCount: null, noteCode: null }] });
    renderPage();
    expect((await screen.findAllByText("Completed")).length).toBeGreaterThan(0);
    expect(screen.getByText(/All access was revoked/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Withdraw the request" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Request offboarding" })).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "Show the closure receipt" }));
    expect(await screen.findByText("Retained as immutable security evidence")).toBeInTheDocument();
    expect(screen.getByText("Signed by 2 platform operators")).toBeInTheDocument();
  });

  it("tells a member who is not an owner that only owners can request, with no form", async () => {
    api.get.mockResolvedValue({ case: null, canRequest: false, stepUpOperational: true });
    renderPage();
    expect(await screen.findByText("Only an Organization Owner can request offboarding.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Request offboarding" })).toBeNull();
  });
});
