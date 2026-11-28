import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * C11 WP2/WP3 (PG-009, PG-004): an unavailable notification carries no detail or link; task sections appear only with their capability; the
 * welcome guide shows no organization data and its dismissal sends the preference revision it read.
 */

let capabilities: string[] = [];
const api = {
  notifications: { list: vi.fn(), read: vi.fn(), dismiss: vi.fn() },
  accessRequests: { approvable: vi.fn() },
  organization: { membershipRequests: vi.fn(), ownerProposals: vi.fn(), ownerRecoveryNotice: vi.fn() },
  security: { incidents: vi.fn() },
  preferences: { welcome: vi.fn(), updateWelcome: vi.fn() },
  dashboard: { forms: vi.fn() },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ session: { organizationDisplayName: "Northwind" }, hasCapability: (c: string) => capabilities.includes(c) }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, className }: { children: ReactNode; className?: string }) => <a className={className}>{children}</a>,
}));

const { NotificationsPage } = await import("./NotificationsPage");
const { WelcomePage } = await import("./WelcomePage");

const renderWith = (node: ReactNode) =>
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>{node}</QueryClientProvider>);

describe("C11 PG-009 and PG-004", () => {
  beforeEach(() => {
    capabilities = [];
    Object.values(api).forEach((group) => Object.values(group).forEach((fn) => fn.mockReset()));
  });

  it("an unavailable notification reads generically, with no record, form or link; no task section without its capability", async () => {
    api.notifications.list.mockResolvedValue({
      result: {
        items: [
          { userNotificationId: "n1", notificationKindName: "Unavailable", targetAvailable: false, formRecordId: null, formDefinitionName: null, uploadSessionId: null, notificationCreatedOn: "2026-11-27T10:00:00Z", isRead: false },
          { userNotificationId: "n2", notificationKindName: "ShareGranted", targetAvailable: true, formRecordId: "r1", formDefinitionName: "Inspection", uploadSessionId: null, notificationCreatedOn: "2026-11-27T09:00:00Z", isRead: true },
        ],
        nextCursor: null,
        incomplete: false,
      },
    });
    renderWith(<NotificationsPage />);

    expect(await screen.findByText("An item is no longer available")).toBeTruthy();
    expect(screen.getByText("A record was shared with you")).toBeTruthy();
    expect([...document.querySelectorAll("a")].map((link) => link.textContent)).toEqual(["Inspection"]);
    expect(screen.queryByText("Access requests to review")).toBeNull();
    expect(screen.queryByText("Security incidents assigned to you")).toBeNull();
    expect(api.security.incidents).not.toHaveBeenCalled();
    expect(api.organization.membershipRequests).not.toHaveBeenCalled();
  });

  it("a Security Administrator sees incidents assigned to them, asked for with assignedToMe", async () => {
    capabilities = ["security.administer"];
    api.notifications.list.mockResolvedValue({ result: { items: [], nextCursor: null, incomplete: false } });
    api.security.incidents.mockResolvedValue({ result: { items: [], totalCount: 1, pageStart: 1, pageSize: 5, nextToken: null, previousToken: null } });
    renderWith(<NotificationsPage />);

    expect(await screen.findByText("Security incidents assigned to you")).toBeTruthy();
    await waitFor(() => expect(api.security.incidents).toHaveBeenCalledWith(expect.objectContaining({ assignedToMe: true, status: "Open" }), expect.anything()));
  });

  it("the welcome guide shows positive empty states for a member with no forms and dismissal sends the revision it read", async () => {
    api.preferences.welcome.mockResolvedValue({ result: { checklistDismissed: false, checklistDismissedOn: null, preferenceRevision: 4 } });
    api.preferences.updateWelcome.mockResolvedValue({ result: { checklistDismissed: true, checklistDismissedOn: "2026-11-28T10:00:00Z", preferenceRevision: 5 } });
    api.dashboard.forms.mockResolvedValue({ result: { items: [], totalCount: 0, pageStart: 0, pageSize: 5, nextToken: null, previousToken: null } });
    renderWith(<WelcomePage />);

    expect(await screen.findByText(/No forms are available to you yet/)).toBeTruthy();
    expect(screen.getByText(/Nothing is shared automatically/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Hide the guide from the dashboard" }));
    await waitFor(() => expect(api.preferences.updateWelcome).toHaveBeenCalledWith(true, 4));
    expect(await screen.findByRole("button", { name: "Show the guide on the dashboard" })).toBeTruthy();
  });
});
