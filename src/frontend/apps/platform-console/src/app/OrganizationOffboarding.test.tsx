import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { setCsrfToken } from "../api/client";
import type { OffboardingCaseDetail, OffboardingDecisionResponse } from "../api/offboardingTypes";
import { App } from "./App";

vi.setConfig({ testTimeout: 30_000 });

/** C17 offboarding: the operator queue and case; a decision is previewed (exact statement), reviewed, then signed through the BFF. */

const ORG = "01a16640-87f6-7488-a1f1-000000000001";
const CASE = "01a194c3-cbb0-70ef-8e74-31d8e5d30001";
const SHA = "e".repeat(64);

interface Call {
  method: string;
  path: string;
  body: Record<string, unknown> | null;
}

const sessionBody = () => ({
  platformOperatorId: "01a194d8-7599-75e4-936d-94caa17075d7",
  displayName: "Morgan Operator (synthetic)",
  issuerUri: "https://platform-operators.dev.enterpriseforms.invalid/",
  subjectIdentifier: "dev-platform-operator-morgan",
  operatorStatus: "Active",
  permissions: [],
  activeOperatorCount: 3,
  authenticationMode: "SyntheticDevelopment",
  evidenceAssurance: "SyntheticDevelopment",
  environmentNotice: "Development operators.",
  csrfToken: "csrf-token-1",
  idleExpiresOn: new Date(Date.now() + 15 * 60_000).toISOString(),
  absoluteExpiresOn: new Date(Date.now() + 120 * 60_000).toISOString(),
});

const caseStatus = (over: Record<string, unknown> = {}) => ({
  caseId: CASE, organizationId: ORG, state: "Approved", interruptedState: null, nextStage: "Freeze", canWithdraw: true, requestedByAuthorityUserId: "u1", reason: "Contract ended",
  requestedOn: "2026-12-04T09:00:00Z", verifiedOn: "2026-12-04T09:10:00Z", approvedOn: "2026-12-04T09:20:00Z", frozenOn: null, exportedOn: null, exportJobId: null, holdsEvaluatedOn: null,
  legalHoldDetermination: null, revokedOn: null, dispositionAuthorizedOn: null, dispositionReportedOn: null, completedOn: null, closedOn: null, closureReason: null, receiptAvailable: false, caseRevision: 3,
  ...over,
});

const detail = (over: Record<string, unknown> = {}): OffboardingCaseDetail => ({
  case: caseStatus(over), organizationDisplayName: "Harbour Legal", approvalsRecorded: 0, approvalsRequired: 2, approvals: [], revokedSessionCount: null, revokedUnlockCount: null,
  revokedExportAuthorizationCount: null, removedRelationshipCount: null, revocationSecurityCommandId: null, dispositionReportJson: null, receiptSha256: null, lastFailureCode: null,
  organizationWriteFenceEnabled: false, dispositionEvidenceState: "NotBound", dispositionEvidenceGeneration: 0, correlationId: "x",
}) as OffboardingCaseDetail;


const DIGEST = "a".repeat(64);
const inventory = (over: Record<string, unknown> = {}) => ({
  inventoryKind: "Binding", inventorySha256: DIGEST, stored: true, exportFidelity: "Partial", includedRecordCount: 10, includedDocumentVersionCount: 20, withheldProtectedDocumentCount: 2,
  withheldProtectedDocumentVersionCount: 3, excludedChallengedRecordCount: 1, quarantinedRecordCount: 0, unexportableDocumentVersionCount: 0, organizationDeletedRecordCount: 4,
  destroyedWithoutTransferCount: 9, destructionAcknowledgementRequired: true, retainedVersionEvidence: "AuthorityVerified", inventoryJson: "{}", includedRetainedVersionCount: 5,
  withheldRetainedVersionCount: 1, recordValueHistoryRecordCount: 2, recordValueHistoryRevisionCount: 6, fullFidelityPreservation: false, ...over,
});

const decision = (over: Partial<OffboardingDecisionResponse> = {}): OffboardingDecisionResponse => ({
  dryRun: true, eligible: true, refusalCode: null, refusalDetail: null, caseId: CASE, organizationId: ORG, decision: "approve", stage: "Freeze", statementJson: '{"stage":"Freeze"}', statementSha256: SHA,
  outcome: "Eligible", case: null, archiveState: null, correlationId: "x", ...over,
});

function installFetch(handler: (call: Call) => { status: number; body?: unknown } | undefined) {
  const calls: Call[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: string, init?: RequestInit) => {
      const url = new URL(input, "http://127.0.0.1:8095");
      const call: Call = { method: init?.method ?? "GET", path: url.pathname.replace("/console-api/v1", "") + url.search, body: init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : null };
      calls.push(call);
      const answer = (call.path === "/session" ? { status: 200, body: sessionBody() } : handler(call)) ?? { status: 404, body: { errorCode: "NOT_FOUND" } };
      return new Response(JSON.stringify(answer.body ?? {}), { status: answer.status, headers: { "Content-Type": "application/json" } });
    }),
  );
  return calls;
}

beforeEach(() => {
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} });
  setCsrfToken("");
});
afterEach(() => vi.unstubAllGlobals());

describe("Organization offboarding (Platform Console)", () => {
  it("lists cases with the awaited stage and opens a case from the navigation", async () => {
    window.history.replaceState(null, "", "/platform/offboarding");
    const calls = installFetch((call) =>
      call.path.startsWith("/offboarding?")
        ? { status: 200, body: { items: [{ caseId: CASE, organizationId: ORG, organizationDisplayName: "Harbour Legal", state: "Approved", nextStage: "Freeze", approvalsRecorded: 1, approvalsRequired: 2, requestedOn: "2026-12-04T09:00:00Z", caseRevision: 3 }], nextCursor: null, limit: 15, status: "All", approvalAssurance: "x", correlationId: "x" } }
        : undefined,
    );
    render(<App />);
    expect(await screen.findByText("Freeze changes (approvals 1 of 2)", {}, { timeout: 15_000 })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Offboarding" })).toHaveAttribute("aria-current", "page");
    expect(calls.some((c) => c.path === "/offboarding?limit=15")).toBe(true);
  });

  it("previews the exact statement, requires the review, and submits the fingerprint it showed", async () => {
    window.history.replaceState(null, "", `/platform/offboarding/${CASE}`);
    const calls = installFetch((call) => {
      if (call.path === `/offboarding/${CASE}`) return { status: 200, body: detail() };
      if (call.path === `/offboarding/${CASE}/preview`) return { status: 200, body: decision() };
      if (call.path === `/offboarding/${CASE}/approve`) return { status: 200, body: decision({ dryRun: false, outcome: "ApprovalRecorded" }) };
      return undefined;
    });
    const user = userEvent.setup();
    render(<App />);
    await user.type(await screen.findByRole("textbox", { name: /Your justification/ }, { timeout: 15_000 }), "Verified with the customer by phone");
    await user.click(screen.getByRole("button", { name: "Approve stage: Freeze changes" }));
    expect(await screen.findByText(/needs two different operators/, {}, { timeout: 15_000 })).toBeInTheDocument();
    const confirm = screen.getAllByRole("button", { name: "Approve" }).at(-1)!;
    expect(confirm).toBeDisabled();
    await user.click(screen.getByRole("checkbox"));
    await user.click(confirm);
    expect(await screen.findByText("Your approval was recorded. A different operator must approve this stage.", {}, { timeout: 15_000 })).toBeInTheDocument();
    const submitted = calls.find((c) => c.path === `/offboarding/${CASE}/approve`)!;
    expect(submitted.body).toMatchObject({ stage: "Freeze", expectedStatementSha256: SHA, justification: "Verified with the customer by phone" });
    expect(calls.find((c) => c.path === `/offboarding/${CASE}/preview`)!.body).toMatchObject({ decision: "approve", stage: "Freeze" });
  });

  it("offers no cancellation once access is revoked", async () => {
    window.history.replaceState(null, "", `/platform/offboarding/${CASE}`);
    installFetch((call) => (call.path === `/offboarding/${CASE}` ? { status: 200, body: detail({ state: "Revoked", nextStage: "AuthorizeDisposition", frozenOn: "2026-12-04T10:00:00Z", revokedOn: "2026-12-04T11:00:00Z" }) } : undefined));
    render(<App />);
    expect(await screen.findByText(/the case can no longer be cancelled/, {}, { timeout: 15_000 })).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("button", { name: "Cancel the case" })).toBeNull());
  });

  it("shows the exclusion inventory and requires each operator's own acknowledgement before AuthorizeDisposition, sending the digest it was given for (DS-2b)", async () => {
    window.history.replaceState(null, "", `/platform/offboarding/${CASE}`);
    const body = { ...detail({ state: "Revoked", nextStage: "AuthorizeDisposition", revokedOn: "2026-12-04T11:00:00Z" }), exclusionInventory: inventory(), dispositionEvidenceState: "NotBound" };
    const calls = installFetch((call) => {
      if (call.path === `/offboarding/${CASE}`) return { status: 200, body };
      if (call.path === `/offboarding/${CASE}/preview`) return { status: 200, body: decision({ stage: "AuthorizeDisposition", stageInventory: inventory() as never }) };
      if (call.path === `/offboarding/${CASE}/approve`) return { status: 200, body: decision({ dryRun: false, outcome: "ApprovalRecorded", invalidatedApprovalIds: ["x"] }) };
      return undefined;
    });
    const user = userEvent.setup();
    render(<App />);
    expect(await screen.findByText("Export fidelity: Partial", {}, { timeout: 15_000 })).toBeInTheDocument();
    expect(screen.getByText("Not a full-fidelity preservation")).toBeInTheDocument();
    await user.type(await screen.findByRole("textbox", { name: /Your justification/ }), "Reviewed the inventory with legal");
    const approve = screen.getByRole("button", { name: "Approve stage: Authorize disposition" });
    expect(approve).toBeDisabled();
    await user.click(screen.getByRole("checkbox", { name: "I acknowledge that 9 items will be destroyed without transfer" }));
    await user.click(approve);
    await screen.findAllByText(/needs two different operators/, {}, { timeout: 15_000 });
    expect(calls.find((c) => c.path === `/offboarding/${CASE}/preview`)!.body).toMatchObject({ acknowledgeDestructionWithoutTransfer: true, acknowledgedExclusionInventorySha256: DIGEST });
    await user.click(screen.getAllByRole("checkbox").at(-1)!);
    await user.click(screen.getAllByRole("button", { name: "Approve" }).at(-1)!);
    expect(await screen.findByText(/1 earlier approvals no longer match/, {}, { timeout: 15_000 })).toBeInTheDocument();
    expect(calls.find((c) => c.path === `/offboarding/${CASE}/approve`)!.body).toMatchObject({ acknowledgeDestructionWithoutTransfer: true, acknowledgedExclusionInventorySha256: DIGEST });
  });

  it("blocks Revoke while the retained document versions are unverified and says why (DS-2b)", async () => {
    window.history.replaceState(null, "", `/platform/offboarding/${CASE}`);
    installFetch((call) => (call.path === `/offboarding/${CASE}` ? { status: 200, body: { ...detail({ state: "HoldsEvaluated", nextStage: "Revoke" }), exclusionInventory: inventory({ exportFidelity: "Unverified", retainedVersionEvidence: "NotVerified", includedRetainedVersionCount: null, withheldRetainedVersionCount: null, destructionAcknowledgementRequired: false }) } } : undefined));
    render(<App />);
    expect(await screen.findByText(/has not verified the export's retained document versions/, {}, { timeout: 15_000 })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Approve stage: Revoke all access" })).toBeDisabled();
    expect(screen.getByText("Export fidelity: Unverified")).toBeInTheDocument();
  });
});
