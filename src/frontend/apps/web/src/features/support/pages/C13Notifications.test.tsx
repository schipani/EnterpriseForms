import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

/**
 * Phase C13 (WP-0 §3.12): the three import notification kinds (ImportReviewRequired, ImportCompleted, ImportFailed) read as fixed sentences
 * and open their own import in PG-076 (`/app/imports/new?job=<id>`); without an import job id they fall back to PG-026. No form, file or
 * value is shown.
 */

const api = { notifications: { list: vi.fn(), read: vi.fn(), dismiss: vi.fn() } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ session: { organizationDisplayName: "Northwind" }, hasCapability: () => false }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to, search }: { children: ReactNode; to: string; search?: Record<string, string> }) => <a href={`${to}${search?.["job"] ? `?job=${search["job"]}` : ""}`}>{children}</a>,
}));

const { NotificationsPage } = await import("./NotificationsPage");

describe("C13 import notifications on PG-009", () => {
  const base = { targetAvailable: true, formRecordId: null, formDefinitionName: null, uploadSessionId: null, exportJobId: null, notificationCreatedOn: "2026-11-29T10:00:00Z", isRead: false };

  function renderPage() {
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <NotificationsPage />
      </QueryClientProvider>,
    );
  }

  it("each import kind has its own sentence and opens its own import in the Import Center", async () => {
    api.notifications.list.mockResolvedValue({
      result: {
        items: [
          { ...base, userNotificationId: "n1", notificationKindName: "ImportReviewRequired", importJobId: "0199a2b3-0000-7000-8000-000000000001" },
          { ...base, userNotificationId: "n2", notificationKindName: "ImportCompleted", importJobId: "0199a2b3-0000-7000-8000-000000000002", isRead: true },
          { ...base, userNotificationId: "n3", notificationKindName: "ImportFailed", importJobId: "0199a2b3-0000-7000-8000-000000000003" },
        ],
        nextCursor: null,
        incomplete: false,
      },
    });
    renderPage();
    expect(await screen.findByText("Your import needs your review")).toBeInTheDocument();
    expect(screen.getByText("Your import finished")).toBeInTheDocument();
    expect(screen.getByText("Your import stopped")).toBeInTheDocument();
    const links = screen.getAllByRole("link", { name: "Open the import" });
    expect(links.map((link) => link.getAttribute("href"))).toEqual([
      "/app/imports/new?job=0199a2b3-0000-7000-8000-000000000001",
      "/app/imports/new?job=0199a2b3-0000-7000-8000-000000000002",
      "/app/imports/new?job=0199a2b3-0000-7000-8000-000000000003",
    ]);
    expect(screen.queryByRole("link", { name: "Open my jobs" })).not.toBeInTheDocument();
  });

  it("an import notification without an import job id links to My jobs", async () => {
    api.notifications.list.mockResolvedValue({
      result: { items: [{ ...base, userNotificationId: "n4", notificationKindName: "ImportCompleted", importJobId: null }], nextCursor: null, incomplete: false },
    });
    renderPage();
    expect(await screen.findByText("Your import finished")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Open my jobs" })).toHaveAttribute("href", "/app/jobs");
  });
});
