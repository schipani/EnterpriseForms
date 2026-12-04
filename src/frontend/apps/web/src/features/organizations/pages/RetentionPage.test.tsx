import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, within } from "@testing-library/react";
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
  retentionAuthorityScope: vi.fn(),
};

const forms = { list: vi.fn() };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ organization, forms }),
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
  Element.prototype.scrollIntoView ??= () => undefined;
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
    organization.retentionAuthorityScope.mockResolvedValue({ result: authorityScope(true) });
    renderPage();
    await user.click(await screen.findByRole("button", { name: "Decide on the purge" }));
    const dialog = await screen.findByRole("dialog");
    // C16-AIR-R04: the approver sees the scope the Authority holds.
    expect(await within(dialog).findByText("Scope held by the Authority")).toBeInTheDocument();
    expect(within(dialog).getByText("The whole organization")).toBeInTheDocument();
    const approve = within(dialog).getByRole("button", { name: "Approve" });
    expect(approve).toBeDisabled();
    await user.click(within(dialog).getByRole("checkbox", { name: /development-only step-up/ }));
    await user.click(approve);
    expect(organization.decideRetentionPurge).toHaveBeenCalledWith("p-1", { approve: true, decisionReasonText: null, useDevelopmentStepUp: true });
  });

  it("cannot approve when the Authority holds a different scope", async () => {
    const user = userEvent.setup();
    organization.retention.mockResolvedValue({ result: overview([proposal({})]) });
    organization.retentionAuthorityScope.mockResolvedValue({ result: authorityScope(false) });
    renderPage();
    await user.click(await screen.findByRole("button", { name: "Decide on the purge" }));
    const dialog = await screen.findByRole("dialog");
    expect(await within(dialog).findByText(/is not the scope of this proposal/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole("checkbox", { name: /development-only step-up/ }));
    expect(within(dialog).getByRole("button", { name: "Approve" })).toBeDisabled();
  });
});

function authorityScope(matches: boolean) {
  return {
    retentionPurgeProposalId: "p-1",
    scopeKind: "Organization",
    formDefinitionId: null,
    formDefinitionName: null,
    cutoffs: [{ categoryName: "ArchivedRecords", cutoffOn: "2026-01-01T00:00:00Z" }],
    authorizationStatus: "Proposed",
    matchesProposal: matches,
  };
}

describe("RetentionPage legal hold form", () => {
  it("picks a form from the forms list and validates a record identifier before placing a hold", async () => {
    const user = userEvent.setup();
    organization.retention.mockResolvedValue({ result: overview([]) });
    renderPage();
    await screen.findByText("No legal holds.");
    const place = screen.getByRole("button", { name: "Place a legal hold" });
    forms.list.mockResolvedValue({ result: [{ formDefinitionId: "f-1", formDefinitionName: "Inspection" }] });
    fireEvent.keyDown(screen.getByRole("combobox", { name: "Scope" }), { key: "ArrowDown" });
    fireEvent.click(await screen.findByRole("option", { name: "One form's records" }));
    fireEvent.keyDown(await screen.findByRole("combobox", { name: /^Form/ }), { key: "ArrowDown" });
    fireEvent.click(await screen.findByRole("option", { name: "Inspection" }));
    expect(forms.list).toHaveBeenCalled();


    fireEvent.keyDown(screen.getByRole("combobox", { name: "Scope" }), { key: "ArrowDown" });
    fireEvent.click(await screen.findByRole("option", { name: "One record" }));
    await user.type(screen.getByRole("textbox", { name: /Reason \(matter or reference\)/ }), "Litigation matter 2026-114");
    const recordField = screen.getByRole("textbox", { name: /Record identifier/ });
    await user.type(recordField, "REC-1234");
    expect(screen.getByText(/Enter a record identifier in the format/)).toBeInTheDocument();
    expect(place).toBeDisabled();
    await user.clear(recordField);
    await user.type(recordField, "0193a2b4-5c6d-7e8f-9a0b-1c2d3e4f5a6b");
    // C16-AIR-01: the Authority holds the hold and requires step-up.
    expect(place).toBeDisabled();
    await user.click(screen.getByRole("checkbox", { name: /development-only step-up/ }));
    expect(place).toBeEnabled();
    organization.placeLegalHold.mockResolvedValue({ result: {} });
    await user.click(place);
    expect(organization.placeLegalHold).toHaveBeenCalledWith(expect.objectContaining({ holdScopeName: "Record", formRecordId: "0193a2b4-5c6d-7e8f-9a0b-1c2d3e4f5a6b", useDevelopmentStepUp: true }));
  });
});
