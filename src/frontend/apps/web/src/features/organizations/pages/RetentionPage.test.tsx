import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const organization = {
  retention: vi.fn(),
  updateRetentionPolicy: vi.fn(),
  placeLegalHold: vi.fn(),
  releaseLegalHold: vi.fn(),
  retentionEligibility: vi.fn(),
  proposeRetentionPurge: vi.fn(),
  decideRetentionPurge: vi.fn(),
  withdrawRetentionPurge: vi.fn(),
  retentionRunReport: vi.fn(),
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ organization }),
  useSession: () => ({ hasCapability: (c: string) => c === "security.administer" }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ to, children }: { to: string; children: React.ReactNode }) => <a href={to}>{children}</a> }));

const { RetentionPage } = await import("./RetentionPage");

const proposal = (overrides: Record<string, unknown>) => ({
  retentionPurgeProposalId: "p-1",
  proposalScopeName: "Organization",
  formDefinitionId: null,
  formDefinitionName: null,
  categoryNames: ["ArchivedRecords"],
  proposalStatusName: "Proposed",
  proposalReasonText: "Annual retention review",
  estimatedItemCount: 4,
  proposedByUserId: "u-1",
  proposedByDisplayName: "Olivia Owner",
  proposedOn: "2026-12-01T10:00:00Z",
  proposalExpiresOn: "2026-12-31T10:00:00Z",
  decidedByUserId: null,
  decidedByDisplayName: null,
  decidedOn: null,
  isCallerProposer: false,
  retentionPurgeRunId: null,
  ...overrides,
});

const overview = (proposals: unknown[]) => ({
  canManagePolicies: false,
  canAdminister: true,
  policies: [{ retentionCategoryName: "ArchivedRecords", retentionPeriodDays: null, isPolicyEnabled: false, policyRevision: 0, modifiedOn: null }],
  holds: [],
  proposals,
  runs: [],
});

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RetentionPage />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} });
});

describe("RetentionPage", () => {
  it("shows a category without a period as kept indefinitely and read-only for a security administrator", async () => {
    organization.retention.mockResolvedValue({ result: overview([]) });
    renderPage();
    expect(await screen.findByText(/Kept indefinitely/)).toBeInTheDocument();
    expect(screen.getByText("Only the organization owner can change retention periods.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Save the retention period/ })).not.toBeInTheDocument();
  });

  it("never offers the proposer an approval of their own purge", async () => {
    organization.retention.mockResolvedValue({ result: overview([proposal({ isCallerProposer: true })]) });
    renderPage();
    const table = await screen.findByRole("table", { name: "Purge proposals" });
    expect(within(table).getByText("Your proposal: another administrator must decide it.")).toBeInTheDocument();
    expect(within(table).queryByRole("button", { name: "Decide on the purge" })).not.toBeInTheDocument();
    expect(within(table).getByRole("button", { name: "Withdraw" })).toBeInTheDocument();
  });

  it("approves another administrator's purge only with the step-up confirmation", async () => {
    const user = userEvent.setup();
    organization.retention.mockResolvedValue({ result: overview([proposal({})]) });
    organization.decideRetentionPurge.mockResolvedValue({ result: proposal({ proposalStatusName: "Approved" }) });
    renderPage();
    await user.click(await screen.findByRole("button", { name: "Decide on the purge" }));
    const dialog = await screen.findByRole("dialog");
    const approve = within(dialog).getByRole("button", { name: "Approve" });
    expect(approve).toBeDisabled();
    await user.click(within(dialog).getByRole("checkbox", { name: /development-only step-up/ }));
    await user.click(approve);
    expect(organization.decideRetentionPurge).toHaveBeenCalledWith("p-1", { approve: true, decisionReasonText: null, useDevelopmentStepUp: true });
  });
});
