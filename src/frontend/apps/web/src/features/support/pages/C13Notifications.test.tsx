import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

/**
 * Phase C13 (WP-0 §3.12): the three import notification kinds (ImportReviewRequired, ImportCompleted, ImportFailed) read as fixed sentences
 * and link to PG-026, where every import has its own card; no form, file or value is shown.
 */

const api = { notifications: { list: vi.fn(), read: vi.fn(), dismiss: vi.fn() } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ session: { organizationDisplayName: "Northwind" }, hasCapability: () => false }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
}));

const { NotificationsPage } = await import("./NotificationsPage");

describe("C13 import notifications on PG-009", () => {
  it("each import kind has its own sentence and links to My jobs", async () => {
    const base = { targetAvailable: true, formRecordId: null, formDefinitionName: null, uploadSessionId: null, exportJobId: null, notificationCreatedOn: "2026-11-29T10:00:00Z", isRead: false };
    api.notifications.list.mockResolvedValue({
      result: {
        items: [
          { ...base, userNotificationId: "n1", notificationKindName: "ImportReviewRequired" },
          { ...base, userNotificationId: "n2", notificationKindName: "ImportCompleted", isRead: true },
          { ...base, userNotificationId: "n3", notificationKindName: "ImportFailed" },
        ],
        nextCursor: null,
        incomplete: false,
      },
    });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <NotificationsPage />
      </QueryClientProvider>,
    );
    expect(await screen.findByText("Your import needs your review")).toBeInTheDocument();
    expect(screen.getByText("Your import finished")).toBeInTheDocument();
    expect(screen.getByText("Your import stopped")).toBeInTheDocument();
    const links = screen.getAllByRole("link", { name: "Open my jobs" });
    expect(links).toHaveLength(3);
    links.forEach((link) => expect(link).toHaveAttribute("href", "/app/jobs"));
  });
});
