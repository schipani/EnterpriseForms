import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

/** Phase C12 (WP-0 §3.9, I-4): the two export notification kinds read as fixed sentences and link to PG-026, never to a record. */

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

describe("C12 export notifications on PG-009", () => {
  it("ExportReady and ExportInvalidated link to My jobs and carry no record, form or scope", async () => {
    const base = { targetAvailable: true, formRecordId: null, formDefinitionName: null, uploadSessionId: null, notificationCreatedOn: "2026-11-28T10:00:00Z", isRead: false };
    api.notifications.list.mockResolvedValue({
      result: {
        items: [
          { ...base, userNotificationId: "n1", notificationKindName: "ExportReady", exportJobId: "0199a2b3-c4d5-7e6f-8123-456789abc001" },
          { ...base, userNotificationId: "n2", notificationKindName: "ExportInvalidated", exportJobId: "0199a2b3-c4d5-7e6f-8123-456789abc002" },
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
    expect(await screen.findByText("Your export is ready")).toBeInTheDocument();
    expect(screen.getByText("Your export is no longer available")).toBeInTheDocument();
    const links = screen.getAllByRole("link", { name: "Open my jobs" });
    expect(links).toHaveLength(2);
    links.forEach((link) => expect(link).toHaveAttribute("href", "/app/jobs"));
  });
});
