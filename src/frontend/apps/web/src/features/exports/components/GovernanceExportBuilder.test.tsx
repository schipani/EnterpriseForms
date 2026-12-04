import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { DataGovernanceGrantResponse } from "../api/governanceApi";

/**
 * Phase C17 (OD-AI-15): the governance export builder offers only the caller's approved, unused grants of the chosen intent, takes the scope
 * and history option from the grant (never edited here), and submits a full-fidelity JSON archive naming the grant, after step-up.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const GRANT = "0199a2b3-c4d5-7e6f-8123-456789abc901";

const grant = (overrides: Partial<DataGovernanceGrantResponse>): DataGovernanceGrantResponse => ({
  dataGovernanceGrantId: GRANT,
  organizationId: ORG,
  exportIntent: "MigrationPackage",
  grantScopeKind: "Organization",
  formDefinitionId: null,
  targetOrganizationId: null,
  recordHistoryIncluded: true,
  grantRequestReason: "Move to the new environment",
  requestedByDisplayName: "Owner",
  grantRequestedOn: "2026-12-04T10:00:00Z",
  grantExpiresOn: "2026-12-05T10:00:00Z",
  grantStatus: "Approved",
  approvedByDisplayName: "Approver",
  grantDecidedOn: "2026-12-04T11:00:00Z",
  targetApproved: false,
  executedExportJobId: null,
  grantExecutedOn: null,
  grantRevokedOn: null,
  isCallerRequester: true,
  canDecide: false,
  canApproveAsTarget: false,
  canRevoke: true,
  canWithdraw: true,
  ...overrides,
});

const api = { exports: { create: vi.fn() } };
const governance = { list: vi.fn(), request: vi.fn(), decide: vi.fn() };
const navigate = vi.fn();
const track = vi.fn();

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG }, hasCapability: () => true }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => navigate,
}));
vi.mock("../api/governanceApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/governanceApi")>()),
  useDataGovernanceApi: () => governance,
}));
vi.mock("./ExportRunnerProvider", () => ({ useExportRunner: () => ({ track }) }));

const { GovernanceExportBuilder } = await import("./GovernanceExportBuilder");

function renderBuilder(intent: "FullTenantAuthorized" | "MigrationPackage") {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
      <GovernanceExportBuilder intent={intent} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe("C17 governance export builder", () => {
  it("submits a full-fidelity archive naming the approved grant, with its scope and history, only after step-up", async () => {
    governance.list.mockResolvedValue({ items: [grant({}), grant({ dataGovernanceGrantId: "0199a2b3-c4d5-7e6f-8123-456789abc902", grantStatus: "Requested" })] });
    api.exports.create.mockResolvedValue({ result: { exportJobId: "job-1" } });
    renderBuilder("MigrationPackage");
    expect(await screen.findByText("Includes earlier versions of each record.")).toBeInTheDocument();
    const submit = screen.getByRole("button", { name: "Start the export" });
    expect(submit).toBeDisabled();
    await userEvent.click(screen.getByRole("checkbox", { name: /step-up/ }));
    await userEvent.click(submit);
    expect(api.exports.create).toHaveBeenCalledWith(
      expect.objectContaining({ exportIntent: "MigrationPackage", exportFormat: "JsonArchive", scopeKind: "Organization", formDefinitionId: null, documentsIncluded: true, relatedRecordsIncluded: true, selectedFieldDefinitionIds: null, dataGovernanceGrantId: GRANT, recordHistoryIncluded: true, useDevelopmentStepUp: true }),
      expect.any(String),
    );
    expect(track).toHaveBeenCalled();
  });

  it("offers no grant of another intent, an unapproved one, someone else's or one awaiting its target organization", async () => {
    governance.list.mockResolvedValue({
      items: [grant({}), grant({ exportIntent: "FullTenantAuthorized", isCallerRequester: false }), grant({ exportIntent: "FullTenantAuthorized", grantStatus: "Executed" }), grant({ exportIntent: "FullTenantAuthorized", targetOrganizationId: ORG })],
    });
    renderBuilder("FullTenantAuthorized");
    expect(await screen.findByText("You have no approved, unused grant for this kind of export.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Start the export" })).toBeDisabled();
  });
});
