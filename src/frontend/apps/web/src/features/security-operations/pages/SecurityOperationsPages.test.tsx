import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

// Phase C16 (PG-057, PG-059, SD-2): capability-gated pages; each card makes its own request and shows counts only.
const security = { overview: vi.fn() };
const execute = vi.fn();
let capabilities: string[] = [];

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ security }),
  useRuntime: () => ({ coordinator: { execute } }),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c) }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ to, children, className }: { to: string; children: ReactNode; className?: string }) => <a href={to} className={className}>{children}</a> }));

const { SecurityAuthorityPage } = await import("./SecurityAuthorityPage");
const { SecurityJobOperationsPage } = await import("./SecurityJobOperationsPage");
const { SecuritySummarySection } = await import("../components/SecuritySummarySection");

const computedOn = "2026-12-01T12:00:00Z";
const overview: Record<string, unknown> = {
  gate: { section: "gate", authorizationBasis: "b", computedOn, gate: { authorizationRevision: 15, projectionAppliedRevision: 15, contentIntegrityRevision: 40, gateState: "Ready", integrityQuarantined: false } },
  commands: { section: "commands", authorizationBasis: "b", computedOn, commands: { stateCounts: [{ commandState: "Pending", commandCount: 0 }], oldestUnresolvedCreatedOn: null, oldestUnresolvedAgeSeconds: null, commands: [], listLimit: 20, listStatement: "x" } },
  archive: { section: "archive", authorizationBasis: "b", computedOn, archive: { streams: [{ streamName: "content", pendingCount: 0, anchoredCount: 7, verificationFailedCount: 0, oldestPendingCreatedOn: null, oldestPendingAgeSeconds: null, lastAnchoredOn: computedOn }], archiveStatement: "x" } },
};

function renderWith(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>);
}

function card(name: string) {
  return screen.getByRole("heading", { level: 2, name }).closest("section")!;
}

beforeEach(() => {
  vi.clearAllMocks();
  security.overview.mockImplementation((section: string) => Promise.resolve({ result: overview[section] }));
  execute.mockImplementation((operation: { endpointKey: string; pathParams?: Record<string, string> }) => {
    if (operation.endpointKey === "security.overview") {
      return Promise.resolve({ result: { section: "trust", authorizationBasis: "b", computedOn, trust: { signingProviderName: "VaultTransit", currentSigningKeyVersion: 3, minimumVerificationKeyVersion: 2, keyUsagePaused: false, quarantinedRecordCount: 4, integrityIncidentCount: 6, latestIntegrityIncidentOn: computedOn, trustStatement: "x" } } });
    }
    if (operation.endpointKey === "security.jobQueue") {
      return Promise.resolve({ result: { queueName: operation.pathParams!.queue, states: [{ jobStateName: "Failed", jobCount: 2, oldestCreatedOn: computedOn, oldestAgeSeconds: 7200, retriedJobCount: 1 }], totalJobCount: 2, computedOn } });
    }
    if (operation.endpointKey === "security.summary") {
      return Promise.resolve({ result: { openIncidentCount: 3, investigatingIncidentCount: 1, activeCriticalIncidentCount: 2, activeHighIncidentCount: 0, confirmedIntegrityFailureCount: 5, closedIncidentCount: 9, computedOn, coverageStatementCode: "SECURITY_INCIDENTS_NOT_A_SCAN" } });
    }
    return Promise.reject(new Error("unexpected " + operation.endpointKey));
  });
});

describe("PG-057 Authority trust health", () => {
  it("shows the gate, signing and integrity counts, archive and commands to a Security Administrator", async () => {
    capabilities = ["security.administer"];
    renderWith(<SecurityAuthorityPage />);
    expect(await within(card("Signing and integrity")).findByText("VaultTransit")).toBeInTheDocument();
    expect(within(card("Signing and integrity")).getByText("4")).toBeInTheDocument();
    expect(within(card("Signing and integrity")).getByText("6")).toBeInTheDocument();
    expect(await within(card("Archive delivery")).findByText(/Content journal/)).toBeInTheDocument();
    expect(security.overview.mock.calls.map((c) => c[0]).sort()).toEqual(["archive", "commands", "gate"]);
    expect(execute).toHaveBeenCalledTimes(1);
  });

  it("requests nothing without the capability", () => {
    capabilities = ["audit.view"];
    renderWith(<SecurityAuthorityPage />);
    expect(screen.getByText("Authority trust health is available to Security Administrators.")).toBeInTheDocument();
    expect(security.overview).not.toHaveBeenCalled();
    expect(execute).not.toHaveBeenCalled();
  });
});

describe("PG-059 Job and queue operations", () => {
  it("loads each queue on its own and shows per-state counts", async () => {
    capabilities = ["security.administer"];
    renderWith(<SecurityJobOperationsPage />);
    expect(await within(card("Document processing")).findByText("Failed")).toBeInTheDocument();
    expect(await within(card("Exports")).findByText("Failed")).toBeInTheDocument();
    expect(await within(card("Imports")).findByText("Failed")).toBeInTheDocument();
    const queues = execute.mock.calls.map((c) => c[0]).filter((o) => o.endpointKey === "security.jobQueue").map((o) => o.pathParams.queue).sort();
    expect(queues).toEqual(["documents", "exports", "imports"]);
  });

  it("a refused queue says it is not available to the role", async () => {
    capabilities = ["security.administer"];
    execute.mockRejectedValue(new OperationError({ type: "failed", operationId: "op", status: 403, errorCode: "SECURITY_ADMINISTRATION_FORBIDDEN", retryable: false }));
    renderWith(<SecurityJobOperationsPage />);
    expect(await within(card("Imports")).findByText(/Not available to your role/)).toBeInTheDocument();
  });

  it("requests nothing without the capability", () => {
    capabilities = ["security.summary.view"];
    renderWith(<SecurityJobOperationsPage />);
    expect(screen.getByText("Job and queue operations are available to Security Administrators.")).toBeInTheDocument();
    expect(execute).not.toHaveBeenCalled();
  });
});

describe("SD-2 security summary", () => {
  it("shows counts only", async () => {
    renderWith(<SecuritySummarySection />);
    expect(await within(card("Security summary")).findByText("9")).toBeInTheDocument();
    expect(within(card("Security summary")).getByText("Closed incidents")).toBeInTheDocument();
    expect(within(card("Security summary")).queryByRole("link")).not.toBeInTheDocument();
  });
});
