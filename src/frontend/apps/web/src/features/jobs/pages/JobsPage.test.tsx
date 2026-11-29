import type { ExportJobResponse } from "@enterpriseforms/api-client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C12 PG-026 page (review findings 6 and 11a): the export pages shown are bound to the organization, so a tenant switch starts
 * from the first page and never sends a cursor of the previous organization; upload cards show their state and failure as sentences and
 * never the server's internal detail.
 */

const ORG_A = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const ORG_B = "0199a2b3-c4d5-7e6f-8123-456789abc999";

function exportJob(id: string, organizationId: string): ExportJobResponse {
  return { exportJobId: id, organizationId, exportJobState: "Ready", jobRevision: 1, exportFormat: "JsonArchive", createdOn: "2026-11-28T10:00:00Z" } as ExportJobResponse;
}

let organizationId = ORG_A;
const api = {
  exports: { mine: vi.fn<(cursor?: string) => Promise<{ result: { items: ExportJobResponse[]; nextCursor: string | null } }>>() },
  uploads: { mine: vi.fn<() => Promise<{ result: unknown[] }>>() },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId }, hasCapability: () => true }),
}));

vi.mock("../../exports", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../../exports")>()),
  useExportRunner: () => null,
}));

vi.mock("../components/ExportJobCard", () => ({
  ExportJobCard: ({ initial }: { initial: ExportJobResponse }) => <p>{`export ${initial.exportJobId}`}</p>,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="#">{children}</a>,
  useRouterState: ({ select }: { select: (state: { location: { state: Record<string, unknown> } }) => unknown }) => select({ location: { state: {} } }),
}));

const { JobsPage } = await import("./JobsPage");

beforeEach(() => {
  vi.clearAllMocks();
  organizationId = ORG_A;
  api.exports.mine.mockImplementation(async (cursor?: string) => {
    if (organizationId === ORG_A) {
      return cursor === "a-page-2" ? { result: { items: [exportJob("a2", ORG_A)], nextCursor: null } } : { result: { items: [exportJob("a1", ORG_A)], nextCursor: "a-page-2" } };
    }
    return { result: { items: [exportJob("b1", ORG_B)], nextCursor: null } };
  });
  api.uploads.mine.mockResolvedValue({ result: [] });
});

describe("PG-026 My jobs", () => {
  it("starts again from the first page after an organization change and never sends the previous organization's cursor (review finding 11a)", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const tree = () => (
      <QueryClientProvider client={client}>
        <JobsPage />
      </QueryClientProvider>
    );
    const { rerender } = render(tree());
    expect(await screen.findByText("export a1")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Show older exports" }));
    expect(await screen.findByText("export a2")).toBeInTheDocument();
    expect(api.exports.mine).toHaveBeenCalledWith("a-page-2", expect.anything());

    api.exports.mine.mockClear();
    organizationId = ORG_B;
    rerender(tree());
    expect(await screen.findByText("export b1")).toBeInTheDocument();
    await waitFor(() => expect(api.exports.mine).toHaveBeenCalled());
    expect(api.exports.mine.mock.calls.every(([cursor]) => cursor === undefined)).toBe(true);
    expect(screen.queryByRole("list", { name: "Older exports" })).toBeNull();
  });

  it("shows an upload's state and failure as sentences, never the server's code or detail (review finding 6)", async () => {
    api.exports.mine.mockResolvedValue({ result: { items: [], nextCursor: null } });
    api.uploads.mine.mockResolvedValue({
      result: [
        { uploadSessionId: "u1", originalFileName: "scan.pdf", sessionState: "Failed", failureReasonCode: "PROCESSING_ERROR:Npgsql connection reset at 10.0.0.4", sessionExpiresOn: "2026-11-29T10:00:00Z", receivedChunkIndexes: [0], expectedChunkCount: 1 },
        { uploadSessionId: "u2", originalFileName: "photo.png", sessionState: "Processing", failureReasonCode: null, sessionExpiresOn: "2026-11-29T10:00:00Z", receivedChunkIndexes: [0, 1], expectedChunkCount: 2 },
      ],
    });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <JobsPage />
      </QueryClientProvider>,
    );
    expect(await screen.findByText("The file could not be processed, so it was not added to the record. Upload it again later.")).toBeInTheDocument();
    expect(screen.getByText("Failed")).toBeInTheDocument();
    expect(screen.getByText("Being scanned and encrypted")).toBeInTheDocument();
    expect(screen.queryByText(/Npgsql|PROCESSING_ERROR/)).toBeNull();
    expect(screen.queryByText("Processing")).toBeNull();
  });
});
