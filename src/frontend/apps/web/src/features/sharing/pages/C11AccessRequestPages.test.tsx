import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * C11 WP1 (PG-065, WP-0 Sections 3.1, 3.1.1, 5): a collapsed request shows only "Unavailable item"; the requester never sees who decided;
 * the request dialog offers only the fixed reason codes and sends the code, never text; decline sends the request ETag revision.
 */

const recordId = "0199a2b3-c4d5-7e6f-8123-456789abcdef";

const api = {
  accessRequests: { mine: vi.fn(), approvable: vi.fn(), submit: vi.fn(), decline: vi.fn(), cancel: vi.fn(), approve: vi.fn() },
  records: { projection: vi.fn() },
  organization: { users: vi.fn() },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, className }: { children: ReactNode; className?: string }) => <a className={className}>{children}</a>,
}));

const { AccessRequestsPage } = await import("./AccessRequestsPage");
const { RequestAccessDialog } = await import("../components/AccessRequestDialogs");

const renderWith = (node: ReactNode) =>
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>{node}</QueryClientProvider>);

const row = (overrides: Record<string, unknown>) => ({
  recordAccessRequestId: "req-1", targetAvailable: true, formRecordId: recordId, formDefinitionName: "Inspection", requestedAccessRole: "Contributor", requestedShareExpiresOn: null,
  requestReasonCode: "EditingRequired", requestStatusName: "Submitted", approvalPending: false, requestRevision: 2, requestSubmittedOn: "2026-11-27T10:00:00Z", requestResolvedOn: null,
  requesterUserId: null, requesterDisplayName: null, fulfillingRecordShareId: null, ...overrides,
});

describe("C11 PG-065 access requests", () => {
  beforeEach(() => {
    Object.values(api).forEach((group) => Object.values(group).forEach((fn) => fn.mockReset()));
  });

  it("shows a collapsed request only as an unavailable item and names no decider", async () => {
    api.accessRequests.mine.mockResolvedValue({
      result: { items: [row({}), row({ recordAccessRequestId: "req-2", targetAvailable: false, formRecordId: null, formDefinitionName: null, requestStatusName: "Closed", requestRevision: 0 })], nextCursor: null, incomplete: false },
    });
    api.accessRequests.approvable.mockResolvedValue({ result: { items: [], nextCursor: null, incomplete: false } });
    renderWith(<AccessRequestsPage />);

    const history = await screen.findByRole("table", { name: "Your earlier access requests" });
    expect(within(history).getByText("Unavailable item")).toBeTruthy();
    expect(within(history).getByText("Closed")).toBeTruthy();
    expect(within(history).queryByText("Inspection")).toBeNull();
    const pending = screen.getByRole("table", { name: "Your pending access requests" });
    expect(within(pending).getByText("I need to edit this record")).toBeTruthy();
    expect(screen.queryByText(/declined by/i)).toBeNull();
  });

  it("an approver declines with the request revision and sees an incompleteness notice when the list was truncated", async () => {
    api.accessRequests.mine.mockResolvedValue({ result: { items: [], nextCursor: null, incomplete: false } });
    api.accessRequests.approvable.mockResolvedValue({ result: { items: [row({ requesterUserId: "u-1", requesterDisplayName: "Riley" })], nextCursor: null, incomplete: true } });
    api.accessRequests.decline.mockResolvedValue({ result: row({ requestStatusName: "Declined" }) });
    renderWith(<AccessRequestsPage />);

    expect(await screen.findByText(/This list may be incomplete/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Decline the request from Riley" }));
    fireEvent.click(await screen.findByRole("button", { name: "Decline request" }));
    await waitFor(() => expect(api.accessRequests.decline).toHaveBeenCalledWith("req-1", 2));
  });

  it("a pending approval offers no decision buttons", async () => {
    api.accessRequests.mine.mockResolvedValue({ result: { items: [], nextCursor: null, incomplete: false } });
    api.accessRequests.approvable.mockResolvedValue({ result: { items: [row({ requesterDisplayName: "Riley", approvalPending: true })], nextCursor: null, incomplete: false } });
    renderWith(<AccessRequestsPage />);

    const table = await screen.findByRole("table", { name: "Access requests waiting for your decision" });
    expect(within(table).getByText("Approval pending")).toBeTruthy();
    expect(within(table).queryByRole("button", { name: /Approve/ })).toBeNull();
  });

  it("the request dialog sends only a role and an allowlisted reason code", async () => {
    api.accessRequests.submit.mockResolvedValue({ result: row({}) });
    renderWith(<RequestAccessDialog formRecordId={recordId} onClose={() => undefined} />);

    expect(screen.queryByRole("textbox")).toBeNull(); // no free-text reason (C-204)
    fireEvent.click(screen.getByRole("button", { name: "Send request" }));
    await waitFor(() => expect(api.accessRequests.submit).toHaveBeenCalledWith(recordId, { requestedAccessRole: "Reader" }));
    expect(await screen.findByText("Request sent")).toBeTruthy();
  });
});
